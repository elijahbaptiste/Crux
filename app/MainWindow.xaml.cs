using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace CruxDesk;

public class Attachment { public string Name { get; set; } public string Text { get; set; } public string Image { get; set; } } // Image: a data: address
public class Msg
{
    public string Role { get; set; }
    public string Content { get; set; } = "";
    public string Thinking { get; set; }
    public string Note { get; set; }
    public List<Attachment> Files { get; set; }
}
public class Chat
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = "New chat";
    public List<Msg> Messages { get; set; } = new();
    public string Summary { get; set; }   // stands in for the first Summarized messages in what the model reads
    public int Summarized { get; set; }
    public override string ToString() => Title;
}
public class Prefs
{
    public string Profile { get; set; }
    public Dictionary<string, string> Values { get; set; }
    public bool Light { get; set; }
    public bool SkipUpdateCheck { get; set; }
    public List<string> ModelFolders { get; set; }
    public string DownloadFolder { get; set; }
    public double VramGiB { get; set; }   // typed in when Windows cannot report it
    public bool VramAsked { get; set; }
}

public partial class MainWindow : Window
{
    readonly string chatsFile = Path.Combine(App.Data, "chats.json"), profilesFile = Path.Combine(App.Data, "profiles.json"), prefsFile = Path.Combine(App.Data, "prefs.json");
    readonly List<Chat> chats;
    readonly Dictionary<string, Dictionary<string, string>> saved; // user profiles
    readonly Prefs prefs;
    Dictionary<string, string> values;
    readonly Engine engine = new();
    readonly List<Attachment> pending = new();
    readonly Dictionary<string, TextBlock> stats = new();
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(1) };
    DateTime lastUsed = DateTime.UtcNow;
    Chat chat;
    readonly Meter meter = new();
    readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    double readSeconds, writeSpeed;
    DashboardWindow dashboard; ApiWindow apiWindow;
    bool launching;                                        // a send is in progress: loading, searching or answering
    readonly Queue<(Chat Chat, Msg User)> queue = new();   // messages from other chats, answered in order
    readonly HashSet<Msg> waiting = new();
    Chat runChat; TextBox runLive; TextBlock runStatus;    // the reply being written, drawn again if you come back to its chat
    CancellationTokenSource busy, loading;
    string slotOwner; // chat whose state is in the engine's slot
    bool filling;     // true while the code itself sets controls

    string EngineDir => values.GetValueOrDefault("engineDir") is { Length: > 0 } d ? d : Path.Combine(App.Root, "engine");
    string SlotDir => values.GetValueOrDefault("snapshotDir") is { Length: > 0 } d ? d : Path.Combine(App.Data, "slots");
    bool On(string key) => values.GetValueOrDefault(key) == "true";

    public MainWindow()
    {
        InitializeComponent();
        chats = Store.Load<List<Chat>>(chatsFile);
        saved = Store.Load<Dictionary<string, Dictionary<string, string>>>(profilesFile);
        prefs = Store.Load<Prefs>(prefsFile);
        values = Merge(prefs.Values ?? Settings.BuiltIn[0].Values);
        prefs.Profile ??= Settings.BuiltIn[0].Name;
        if (prefs.VramGiB > 0) Specs.Manual = prefs.VramGiB;
        ApplyTheme();

        foreach (var (key, label) in new[] { ("tps", "Tokens per second"), ("prefill", "Prefill time"), ("cache", "Prompt cache hit"), ("expert", "Expert cache hit"), ("vram", "Graphics memory"), ("ram", "Free RAM") })
        {
            var p = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            var value = Text("–", "T1", 13); value.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            p.Children.Add(Text(label, "T3", 11)); p.Children.Add(value);
            stats[key] = value; Stats.Children.Add(p);
        }

        BuildSettings();
        FillProfiles();

        OpenModels.Click += (_, _) => new ModelWindow(values["model"],
            prefs.ModelFolders ?? new[] { Path.GetDirectoryName(values["model"]) }.Where(d => !string.IsNullOrEmpty(d)).ToList(),
            prefs.DownloadFolder ?? Path.Combine(App.Data, "models"),
            path => { var changed = values["model"] != path; values["model"] = path; FillSettings(); SavePrefs(); UpdateStatus(); if (changed) SwitchNotice(); },
            path => { values["mmproj"] = path; FillSettings(); SavePrefs(); UpdateStatus(); },
            (scan, into) => { prefs.ModelFolders = scan; prefs.DownloadFolder = into; SavePrefs(); }) { Owner = this }.Show();
        OpenPerformance.Click += (_, _) =>
        {
            if (dashboard is { IsLoaded: true }) { dashboard.Activate(); return; }
            (dashboard = new DashboardWindow(meter) { Owner = this }).Show();
        };
        OpenOptimize.Click += (_, _) =>
        {
            if (busy != null || loading != null) { Warn("Wait for the model to finish first."); return; }
            if (engine.Status != Engine.State.Off && !Confirm("Unload the model first? Tuning and quality checks load it themselves.")) return;
            engine.Stop();
            new OptimizeWindow(engine, new(values), EngineDir,
                prefs.ModelFolders ?? new[] { Path.GetDirectoryName(values["model"]) }.Where(d => !string.IsNullOrEmpty(d)).ToList(),
                (name, best) => { saved[name] = new(best); Store.Save(profilesFile, saved); prefs.Profile = name; values = Merge(best); FillProfiles(); FillSettings(); SavePrefs(); UpdateStatus(); }) { Owner = this }.ShowDialog();
        };
        OpenApi.Click += (_, _) =>
        {
            if (apiWindow is { IsLoaded: true }) apiWindow.Close(); // one window: reopen with fresh values
            if (Engines.Of(values) == Family.External)
            {
                apiWindow = new ApiWindow("You chose a server that is already running, so CruxDesk provides no API of its own. Other programs should talk to that server directly. To let them use a model through CruxDesk, change Engine under Settings > Model and memory to CruxVK or llama.cpp.",
                    ("Server address", Engines.ServerUrl(values), true)) { Owner = this };
                apiWindow.Show(); return;
            }
            var url = $"http://127.0.0.1:{values["port"]}/v1";
            var key = values["apiKey"].Trim() == "" ? "" : " -H \"Authorization: Bearer YOUR_KEY\"";
            apiWindow = new ApiWindow("Point any program that speaks the OpenAI API at the base URL. The engine serves one request at a time, so a program and the chat here wait for each other. " +
                (On("apiLan") ? "Other devices on your network can also reach it at this PC's address on the same port, using the API key." : "Only programs on this PC can reach it. To allow other devices, turn on \"Allow other devices on your network\" in Settings."),
                ("Base URL", url, true),
                ("API key", key == "" ? "None set. Add one under Settings > Server and extras." : "The one set in Settings (the test command below shows YOUR_KEY in its place).", false),
                ("Model running", engine.Status == Engine.State.Ready ? "Yes" : "No: press Load model first.", false),
                ("Test command (in PowerShell)", $"curl.exe {url}/models{key}", true)) { Owner = this };
            apiWindow.Show();
        };
        UpdateAtStart.IsChecked = !prefs.SkipUpdateCheck;
        UpdateAtStart.Click += (_, _) => { prefs.SkipUpdateCheck = UpdateAtStart.IsChecked != true; SavePrefs(); };
        UpdateButton.ToolTip = $"You have version {Updater.Current}";
        UpdateButton.Click += async (_, _) => await UpdateClicked();
        // test runs and screenshots stay offline
        Loaded += (_, _) => { if (Specs.VramGiB <= 0 && !prefs.VramAsked && Environment.GetEnvironmentVariable("CRUXDESK_DATA") == null) AskVram(); };
        Loaded += async (_, _) => { if (!prefs.SkipUpdateCheck && Environment.GetEnvironmentVariable("CRUXDESK_DATA") == null) await CheckForUpdate(quiet: true); };
        NewChat.Click += (_, _) => StartChat();
        ChatList.SelectionChanged += (_, _) => { if (!filling && ChatList.SelectedItem is ListBoxItem { Tag: Chat c }) { if (launching && c != runChat && c.Messages.Count > 0 && !queue.Any(q => q.Chat == c)) { Notice("Press Stop first."); ListChats(); return; } chat = c; RenderChat(); } };
        OpenSettings.Click += (_, _) => ShowDrawer(Drawer.Visibility != Visibility.Visible);
        CloseSettings.Click += (_, _) => ShowDrawer(false);
        ThemeButton.Click += (_, _) => { prefs.Light = !prefs.Light; ApplyTheme(); SavePrefs(); };
        LoadButton.Click += async (_, _) =>
        {
            if (loading != null) loading.Cancel();
            else if (engine.Status == Engine.State.Off) await LoadModel();
            else { busy?.Cancel(); engine.Stop(); }
        };
        LogButton.Click += (_, _) => ShowText("Engine log (last lines)", engine.LogTail() is { Length: > 0 } t ? t : "The engine has not printed anything yet.");
        WarningClose.Click += (_, _) => Warning.Visibility = Visibility.Collapsed;
        SendButton.Click += async (_, _) => await Send();
        StopButton.Click += (_, _) => busy?.Cancel();
        AttachButton.Click += (_, _) => { var d = new OpenFileDialog { Multiselect = true }; if (d.ShowDialog() == true) Attach(d.FileNames); };
        Input.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { Input.SelectedText = "\n"; Input.CaretIndex = Input.SelectionStart + 1; Input.SelectionLength = 0; }
            else await Send();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (busy != null) busy.Cancel(); else ShowDrawer(false); }
            if (e.Key == Key.N && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) StartChat();
        };
        PreviewDragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        PreviewDrop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) { e.Handled = true; Attach(f); } };

        TopProfile.SelectionChanged += (_, _) => PickProfile(TopProfile);
        ProfileBox.SelectionChanged += (_, _) => PickProfile(ProfileBox);
        SaveProfile.Click += (_, _) => SaveAs();
        DeleteProfile.Click += (_, _) =>
        {
            if (!saved.ContainsKey(prefs.Profile) || !Confirm($"Delete the profile \"{prefs.Profile}\"?")) return;
            saved.Remove(prefs.Profile); Store.Save(profilesFile, saved); prefs.Profile = Settings.BuiltIn[0].Name; values = WithModel(Settings.BuiltIn[0].Values);
            FillProfiles(); FillSettings(); SavePrefs();
        };
        ExportProfile.Click += (_, _) =>
        {
            var d = new SaveFileDialog { FileName = prefs.Profile + ".cruxprofile", Filter = "CruxDesk profile|*.cruxprofile" };
            if (d.ShowDialog() != true) return;
            try { File.WriteAllText(d.FileName, ProfileFile.Export(prefs.Profile, values)); }
            catch (Exception e) { Warn("Could not export: " + e.Message); }
        };
        ImportProfile.Click += (_, _) =>
        {
            var d = new OpenFileDialog { Filter = "CruxDesk profile|*.cruxprofile" };
            if (d.ShowDialog() != true) return;
            try
            {
                if (new FileInfo(d.FileName).Length > 100_000) throw new Exception("The file is too big to be a profile.");
                var (name, got) = ProfileFile.Import(File.ReadAllText(d.FileName), values);
                for (var (wanted, n) = (name, 2); saved.ContainsKey(name) || Settings.BuiltIn.Any(b => b.Name == name); n++) name = $"{wanted} ({n})";
                saved[name] = got; Store.Save(profilesFile, saved); prefs.Profile = name; values = WithModel(got);
                FillProfiles(); FillSettings(); SavePrefs(); UpdateStatus();
            }
            catch (Exception e) { Warn("Could not import: " + e.Message); }
        };
        Search.TextChanged += (_, _) => Filter();
        ShowCommand.Click += (_, _) =>
        {
            var plan = Plan();
            var shown = plan.Active && plan.Problems.Count == 0 ? plan.Values : values;
            var (args, env) = Settings.Command(shown, SlotDir);
            var problems = Settings.Validate(shown).Concat(plan.Problems).Concat(plan.Ignored.Select(i => "Ignored: " + i)).ToList();
            if (Engines.Of(values) == Family.External) { ShowText("What Load model will do", "Nothing is started. The app connects to the server at " + Engines.ServerUrl(values) + " and chats with it through the OpenAI-compatible API.\n\n" + Engines.Describe(Family.External, engine.ServerKind) + "\n\n" + string.Join("\n", problems)); return; }
            if (Engines.Of(values) == Family.LlamaCpp && Engines.Skipped.Count > 0) problems = problems.Append("Left off, because this build does not list them: " + string.Join(", ", Engines.Skipped)).ToList();
            ShowText("What Load model will run", (problems.Count > 0 ? "Fix first:\n" + string.Join("\n", problems) + "\n\n" : "") +
                string.Join("\n", env.Select(p => $"$env:{p.Key} = '{p.Value}'")) + $"\n\n& '{Path.Combine(EngineDir, "llama-server.exe")}' `\n  " +
                string.Join(" ", args.Select((a, i) => i > 0 && args[i - 1] == "--api-key" ? "YOUR_KEY" : a.Contains(' ') ? $"'{a}'" : a)));
        };

        engine.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            if (engine.Status == Engine.State.Off) { slotOwner = null; if (engine.StopReason is { Length: > 0 } why) Warn(why); }
            UpdateStatus();
        });
        tick.Tick += (_, _) =>
        {
            UpdateMemory(); UpdateStatus();
            var m = Memory.Read(); meter.Add(new(m.FreeGiB, Math.Max(0, m.VramGiB), meter.Now));
            // the Optimize window uses the engine itself, so it never counts as idle
            if (busy != null || loading != null || engine.Status != Engine.State.Ready || OwnedWindows.OfType<OptimizeWindow>().Any()) lastUsed = DateTime.UtcNow;
            else if (int.TryParse(values["unloadMinutes"], out var idle) && idle > 0 && DateTime.UtcNow - lastUsed > TimeSpan.FromMinutes(idle)) engine.Stop();
        };
        tick.Start();
        Closing += (_, _) => { loading?.Cancel(); busy?.Cancel(); engine.Stop(); SaveChats(); SavePrefs(); };

        if (chats.Count == 0) chats.Add(new Chat());
        chat = chats[0];
        ListChats(); RenderChat(); UpdateMemory(); UpdateStatus();
    }

    // ---------- look ----------
    void ApplyTheme()
    {
#pragma warning disable WPF0001
        Application.Current.ThemeMode = prefs.Light ? ThemeMode.Light : ThemeMode.Dark;
#pragma warning restore WPF0001
        var colors = prefs.Light
            ? "Bg0 #F4F4F5 Bg #FAFAFA Card #FFFFFF Raised #F0F0F2 Line #22171717 T1 #171717 T2 #525252 T3 #737373 Accent #E8960C AccentText #9A5B00 Neg #DC2626 Pos #15803D Key #7C3AED"
            : "Bg0 #0F0F10 Bg #141415 Card #19191B Raised #232325 Line #22EDEDED T1 #EDEDED T2 #A1A1A6 T3 #85858B Accent #F0A73A AccentText #F0A73A Neg #E5484D Pos #4CC38A Key #B79CFF";
        var p = colors.Split(' ');
        for (int i = 0; i < p.Length; i += 2) Application.Current.Resources[p[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(p[i + 1]));
        // the built-in controls follow the app's accent, not the one chosen in Windows
        foreach (var key in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush", "AccentFillColorSelectedTextBackgroundBrush",
            "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundFillCheckedPressed", "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderTrackValueFill" })
            Application.Current.Resources[key] = Application.Current.Resources["Accent"];
    }

    static TextBlock Text(string s, string brush = "T1", double size = 14)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
    static TextBox Selectable(string s, string brush = "T1")
    {
        var t = new TextBox { Text = s, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), MinHeight = 0 };
        t.SetResourceReference(Control.ForegroundProperty, brush);
        return t;
    }
    static Border Box(UIElement child, string fill)
    {
        var b = new Border { Child = child, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 4) };
        b.SetResourceReference(Border.BackgroundProperty, fill);
        return b;
    }

    // ---------- updates ----------
    Release update;

    async Task CheckForUpdate(bool quiet)
    {
        try
        {
            update = await Updater.Check(CancellationToken.None);
            UpdateButton.Content = update == null ? "Check for updates" : $"Update to {update.Version}";
            if (!quiet && update == null) MessageBox.Show(this, $"Version {Updater.Current} is the newest.", "CruxDesk");
        }
        catch (Exception e) { if (!quiet) Warn("Could not check for updates: " + e.Message); }
    }

    async Task UpdateClicked()
    {
        if (update == null) { await CheckForUpdate(quiet: false); return; }
        if (!Updater.CanInstall(App.Root, AppContext.BaseDirectory))
        {
            ShowText("Update available", $"Version {update.Version} is out: {update.Page}\n\nThis copy was built from source, so it does not replace itself. Pull the code and build again.");
            return;
        }
        if (busy != null || loading != null) { Warn("Wait for the model to finish first."); return; }
        if (!Confirm($"Download version {update.Version} ({update.Size / 1e6:0} MB), then close and reopen CruxDesk? Chats and profiles are kept. A loaded model is unloaded.")) return;
        UpdateButton.IsEnabled = false;
        try
        {
            long total = update.Size; var shown = DateTime.MinValue;
            var from = await Updater.Fetch(update, n =>
            {
                if ((DateTime.UtcNow - shown).TotalMilliseconds < 300) return;
                shown = DateTime.UtcNow;
                Dispatcher.BeginInvoke(() => UpdateButton.Content = $"Downloading {100 * n / total}%");
            }, CancellationToken.None);
            if (busy != null || loading != null) throw new Exception("the model is busy. Press Update again when it has finished.");
            Updater.Install(from, App.Root);
            Close();
        }
        catch (Exception e) { Warn("Update failed: " + e.Message); UpdateButton.IsEnabled = true; UpdateButton.Content = $"Update to {update.Version}"; }
    }

    // ---------- chats ----------
    void StartChat()
    {
        var empty = chats.FirstOrDefault(c => c.Messages.Count == 0);
        if (empty == null) chats.Insert(0, empty = new Chat());
        chat = empty; ListChats(); RenderChat(); Input.Focus();
    }

    void ListChats()
    {
        filling = true;
        ChatList.Items.Clear();
        foreach (var c in chats)
        {
            var row = new DockPanel { Width = 200 };
            var del = new Button { Content = "\uE711", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Padding = new Thickness(6, 0, 6, 0), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "Delete this chat" };
            del.Click += (_, _) =>
            {
                if (launching) { Notice("Press Stop first."); return; }
                if (c.Messages.Count > 0 && !Confirm($"Delete the chat \"{c.Title}\"? It is removed from this computer.")) return;
                chats.Remove(c);
                try { if (Directory.Exists(SlotDir)) foreach (var f in Directory.GetFiles(SlotDir, $"chat_{c.Id}_*.bin")) File.Delete(f); } catch { }
                if (chats.Count == 0) chats.Add(new Chat());
                if (chat == c) chat = chats[0];
                SaveChats(); ListChats(); RenderChat();
            };
            DockPanel.SetDock(del, Dock.Right); row.Children.Add(del);
            row.Children.Add(new TextBlock { Text = c.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var item = new ListBoxItem { Content = row, Tag = c };
            ChatList.Items.Add(item);
            if (c == chat) ChatList.SelectedItem = item;
        }
        filling = false;
    }

    void RenderChat()
    {
        Messages.Children.Clear();
        if (chat.Messages.Count == 0)
        {
            Messages.Children.Add(Text("New chat", "T1", 30));
            Messages.Children.Add(Text("Runs on this computer. Your chats are not sent anywhere. " + (values["model"].Trim() == "" && Engines.Of(values) != Family.External ? "First click Models in the sidebar to pick or download a model, then press Load model." : "Press Load model, then type below."), "T2"));
        }
        foreach (var m in chat.Messages)
        {
            Messages.Children.Add(Bubble(m));
            Messages.Children.Add(Actions(chat, m));
        }
        if (runChat == chat && runLive != null) { Messages.Children.Add(runLive); Messages.Children.Add(runStatus); }
        Scroll.ScrollToEnd();
    }

    FrameworkElement Bubble(Msg m)
    {
        var p = new StackPanel();
        if (m.Role == "user")
        {
            foreach (var f in m.Files ?? new()) p.Children.Add(Text(f.Image != null ? $"Image: {f.Name}" : $"Attached: {f.Name} ({f.Text.Length:N0} characters)", "T3", 12));
            p.Children.Add(Selectable(m.Content));
            if (waiting.Contains(m)) p.Children.Add(Text("Waiting for the earlier reply to finish…", "T3", 12));
            var b = Box(p, "Raised"); b.HorizontalAlignment = HorizontalAlignment.Right; b.MaxWidth = 620;
            return b;
        }
        if (!string.IsNullOrEmpty(m.Thinking)) p.Children.Add(new Expander { Header = "Thinking", Content = Selectable(m.Thinking, "T2") });
        if (!string.IsNullOrEmpty(m.Content)) p.Children.Add(Markdown.View(m.Content));
        if (!string.IsNullOrEmpty(m.Note)) p.Children.Add(Text(m.Note, "T3", 12));
        p.Margin = new Thickness(0, 8, 0, 2);
        return p;
    }

    FrameworkElement Actions(Chat c, Msg m)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = m.Role == "user" ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        void Add(string label, string tip, Action click)
        {
            var b = new Button { Content = label, ToolTip = tip, FontSize = 12, Padding = new Thickness(6, 1, 6, 1), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            b.SetResourceReference(ForegroundProperty, "T3");
            b.Click += (_, _) => { if (launching && label != "Copy") { Notice("Press Stop first."); return; } click(); };
            row.Children.Add(b);
        }
        Add("Copy", "Copy the text", () => Clipboard.SetText(m.Content ?? ""));
        if (m.Role == "user")
            Add("Edit", "Change this message in a copy of the chat. The original stays.", () =>
            {
                Branch(c, c.Messages.IndexOf(m));
                Input.Text = m.Content; pending.Clear(); pending.AddRange(m.Files ?? new()); ShowAttachments(); Input.Focus();
            });
        else
        {
            if (m == c.Messages[^1] && c.Messages.Count > 1) Add("Regenerate", "Replace this reply with a new one", async () => await Send(regenerate: true));
            Add("Branch", "Continue from here in a new chat", () => Branch(c, c.Messages.IndexOf(m) + 1));
        }
        return row;
    }

    // A new chat holding the first `count` messages of this one.
    void Branch(Chat from, int count)
    {
        var copy = new Chat { Title = from.Title + " (branch)", Messages = JsonSerializer.Deserialize<List<Msg>>(JsonSerializer.Serialize(from.Messages.Take(count))) };
        chats.Insert(0, copy); chat = copy; SaveChats(); ListChats(); RenderChat();
    }

    void Attach(IEnumerable<string> files)
    {
        foreach (var f in files)
        {
            if (!File.Exists(f)) continue;
            var name = Path.GetFileName(f);
            var ext = Path.GetExtension(f).ToLowerInvariant();
            try
            {
                if (Docs.ImageTypes.Contains(ext))
                {
                    if (values["mmproj"] == "") throw new Exception("images need a vision model and its mmproj file (Settings > Documents, images and tools).");
                    if (new FileInfo(f).Length > 8_000_000) throw new Exception("the image is over 8 MB.");
                    pending.Add(new Attachment { Name = name, Text = "", Image = $"data:image/{(ext == ".png" ? "png" : "jpeg")};base64,{Convert.ToBase64String(File.ReadAllBytes(f))}" });
                    continue;
                }
                if (new FileInfo(f).Length > 20_000_000) throw new Exception("it is over 20 MB.");
                var text = Docs.Extract(f);
                if (text.Length > 2_000_000) throw new Exception("it holds far more text than the model can read at once.");
                pending.Add(new Attachment { Name = name, Text = text });
            }
            catch (Exception e) { Warn($"{name}: {e.Message}"); }
        }
        ShowAttachments();
    }

    void ShowAttachments()
    {
        Attachments.Children.Clear();
        foreach (var a in pending.ToList())
        {
            var b = new Button { Content = $"{a.Name}  ✕", Margin = new Thickness(0, 0, 6, 6), ToolTip = "Remove" };
            b.Click += (_, _) => { pending.Remove(a); ShowAttachments(); };
            Attachments.Children.Add(b);
        }
    }

    // ---------- engines ----------
    void OpenEngineFinder() => new EngineWindow(App.Root, UseEngine) { Owner = this }.ShowDialog();

    // Sets the engine, its folder or its address, as if the user had changed those settings by hand.
    void UseEngine(EngineChoice c)
    {
        if (engine.Status != Engine.State.Off) { Warn("Unload the model first, then choose another engine."); return; }
        if (c.Kind is "cruxvk" or "llamacpp")
        {
            var bundled = string.Equals(Path.GetFullPath(c.Folder), Path.GetFullPath(Path.Combine(App.Root, "engine")), StringComparison.OrdinalIgnoreCase);
            values["engineKind"] = c.Kind; values["engineDir"] = bundled ? "" : c.Folder;
        }
        else { values["engineKind"] = "external"; values["serverUrl"] = c.Url; values["remoteModel"] = ""; }
        FillSettings(); SavePrefs(); UpdateStatus();
    }

    // ---------- hot switch ----------
    Dictionary<string, string> ProfileValues(string name) =>
        saved.TryGetValue(name, out var mine) ? Merge(mine) : Settings.BuiltIn.Where(b => b.Name == name).Select(b => Merge(b.Values)).FirstOrDefault();
    HotPlan Plan() => values.GetValueOrDefault("hsOn") != "true" ? new(false, values, new(), new()) : HotSwitch.Resolve(values, ProfileValues, HotSwitch.Supported, Limits.From(values)); // off: no memory reading on every keystroke
    // What the engine actually runs with: the two profiles combined when hot switch is on and valid, otherwise the profile being edited.
    Dictionary<string, string> Effective() => Plan() is { Active: true, Problems.Count: 0 } p ? new(p.Values) : new(values);

    string probedEngine;
    void ProbeEngine()
    {
        var exe = Path.Combine(EngineDir, "llama-server.exe");
        if (Engines.Of(values) != Family.Crux || !File.Exists(exe)) return;
        var stamp = exe + File.GetLastWriteTimeUtc(exe).Ticks;
        if (stamp == probedEngine) return;
        probedEngine = stamp;
        _ = Task.Run(() => Engines.Probe(exe)).ContinueWith(_ => Dispatcher.BeginInvoke(ApplyEngine));
    }

    // ---------- engine ----------
    async Task<bool> LoadModel()
    {
        if (loading != null) return false;
        loading = new CancellationTokenSource();
        Warning.Visibility = Visibility.Collapsed; UpdateStatus();
        try
        {
            if (values.GetValueOrDefault("hsOn") == "true" && Engines.Of(values) == Family.Crux && File.Exists(Path.Combine(EngineDir, "llama-server.exe")))
                await Task.Run(() => Engines.Probe(Path.Combine(EngineDir, "llama-server.exe")));
            var plan = Plan();
            if (plan.Problems.Count > 0) { Warn(string.Join("\n", plan.Problems)); return false; }
            if (plan.Active && plan.Ignored.Count > 0 &&
                MessageBox.Show(this, "Hot switch: these Preload profile settings are fixed when the engine starts, so they will not be used:\n\n" + string.Join("\n", plan.Ignored) + "\n\nLoad anyway?", "CruxDesk", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                return false;
            var problems = await engine.Start(EngineDir, plan.Active ? new(plan.Values) : new(values), SlotDir, loading.Token);
            if (problems.Any(x => x.StartsWith("No llama-server.exe")) && !loading.IsCancellationRequested
                && MessageBox.Show(this, "No engine was found in " + EngineDir + ".\n\nLook for engines on this PC?", "CruxDesk", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            { _ = Dispatcher.BeginInvoke(OpenEngineFinder); return false; }
            bool loaded = problems.Count == 0;
            if (!loaded && plan.Active && !loading.IsCancellationRequested) problems.Add("Hot switch is on. If the Preload profile does not fit in graphics memory, lower its batch size or turn hot switch off.");
            if (!loaded && !loading.IsCancellationRequested) Warn(string.Join("\n", problems));
            return loaded;
        }
        catch (Exception e) { engine.Stop(); Warn("Could not load the model: " + e.Message); return false; }
        finally { loading = null; UpdateStatus(); }
    }

    bool NeedsReload()
    {
        return engine.Status == Engine.State.Ready && engine.Signature != Engine.SignatureFor(Effective(), EngineDir, SlotDir);
    }

    // Only one reply is written at a time. A message typed meanwhile, in another chat, waits its turn.
    async Task Send(bool regenerate = false, (Chat Chat, Msg User)? queued = null)
    {
        if (launching && queued == null)
        {
            if (regenerate) { Notice("Press Stop first."); return; }
            var text = Input.Text.Trim();
            if (text == "" && pending.Count == 0) return;
            var c = chat;
            if (c == runChat || queue.Any(q => q.Chat == c)) { Notice("This chat is still waiting for its reply. Start a new chat to ask something else meanwhile."); return; }
            var bad = Settings.Validate(values);
            if (bad.Count > 0) { Warn(string.Join("\n", bad)); return; }
            var user = new Msg { Role = "user", Content = text, Files = pending.Count > 0 ? pending.Select(a => On("compress") && a.Image == null ? new Attachment { Name = a.Name, Text = Compressor.Compress(a.Text) } : a).ToList() : null };
            c.Messages.Add(user);
            if (c.Title == "New chat") c.Title = text.Length > 0 ? text[..Math.Min(40, text.Length)] : user.Files[0].Name;
            waiting.Add(user); queue.Enqueue((c, user));
            Input.Text = ""; pending.Clear(); ShowAttachments(); SaveChats(); ListChats(); RenderChat();
            return;
        }
        launching = true;
        try { await SendCore(regenerate, queued); }
        finally { launching = false; }
        if (queue.Count > 0) { var next = queue.Dequeue(); waiting.Remove(next.User); await Send(false, next); }
    }

    async Task SendCore(bool regenerate, (Chat Chat, Msg User)? queued)
    {
        var text = queued != null ? queued.Value.User.Content : Input.Text.Trim();
        if (queued == null && !regenerate && text == "" && pending.Count == 0) return;
        // A message that waited in the queue and cannot be sent is taken back out of its chat, so no question is left without an answer.
        void Unsend(string why)
        {
            if (queued == null) return;
            var (qc, qm) = queued.Value;
            qc.Messages.Remove(qm); SaveChats(); ListChats(); if (chat == qc) RenderChat();
            Notice($"A queued message in \"{qc.Title}\" was not sent and was removed: {why}");
        }
        var problems = Settings.Validate(values);
        if (problems.Count > 0) { Warn(string.Join("\n", problems)); Unsend(problems[0]); return; }
        if (engine.Status == Engine.State.Off || NeedsReload())
        {
            if (!On("autoLoad"))
            {
                var why = engine.Status == Engine.State.Off ? "The model is not loaded. Press Load model, then send your message again." : "Settings changed since the model was loaded. Press Unload model, then Load model, then send your message again.";
                Warn(why); Unsend(why);
                return;
            }
            if (!await LoadModel()) { Unsend("the model could not be loaded."); return; }
        }

        var c = queued?.Chat ?? chat;
        Msg old = null; // the reply being replaced, put back if nothing new arrives
        if (regenerate)
        {
            if (c.Messages.Count < 2 || c.Messages[^1].Role != "assistant") return;
            old = c.Messages[^1]; c.Messages.Remove(old); slotOwner = null;
        }
        var user = regenerate ? c.Messages[^1] : queued != null ? queued.Value.User : new Msg { Role = "user", Content = text, Files = pending.Count > 0 ? pending.Select(a => On("compress") && a.Image == null ? new Attachment { Name = a.Name, Text = Compressor.Compress(a.Text) } : a).ToList() : null };
        var reply = new Msg { Role = "assistant" };
        var v = Effective();
        if (!regenerate && queued == null) c.Messages.Add(user);
        if (c.Title == "New chat") c.Title = text.Length > 0 ? text[..Math.Min(40, text.Length)] : user.Files[0].Name;
        var live = Selectable(""); var status = Text("Working on it…", "T3", 12);
        runChat = c; runLive = live; runStatus = status;
        ListChats(); if (chat == c) RenderChat();
        busy = new CancellationTokenSource(); SetBusy(true);
        var cancel = busy.Token;
        long hits = engine.Hits, misses = engine.Misses;
        readSeconds = writeSpeed = 0; meter.Begin(clock.Elapsed.TotalSeconds);
        var content = new StringBuilder(); var thinking = new StringBuilder();
        bool accepted = false;
        try
        {
            var tools = v["tools"] == "true" ? new Tools(v["toolsFolder"], Path.Combine(App.Data, "tools-audit.log"), Approve) : null;
            if (!regenerate && v["searchFolder"] != "" && user.Content != "")
            {
                status.Text = "Searching your folder";
                var found = await Task.Run(() => Docs.Search(v["searchFolder"], user.Content, int.TryParse(v["searchTop"], out var top) ? Math.Clamp(top, 1, 20) : 5), cancel);
                if (found.Count > 0) user.Files = (user.Files ?? new()).Concat(found.Select(h => new Attachment { Name = h.Name + " (found)", Text = h.Text })).ToList();
            }
            var messages = new JsonArray();
            int images = 0;
            void Build()
            {
            messages.Clear(); images = 0;
            int skip = SmartContext.Skip(c, v["summarize"] == "true");
            var system = string.Join("\n\n", new[] { v["system"].Trim(), tools?.Note, skip > 0 ? "Summary of the earlier conversation:\n" + c.Summary : null }.Where(x => !string.IsNullOrEmpty(x)));
            if (system != "") messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });
            foreach (var m in c.Messages.Skip(skip).Where(m => m.Role == "user" || m.Content.Length > 0))
            {
                var words = string.Concat((m.Files ?? new()).Where(f => f.Image == null).Select(f => $"<document name=\"{f.Name}\">\n{f.Text}\n</document>\n\n")) + m.Content;
                var pictures = (m.Files ?? new()).Where(f => f.Image != null).ToList();
                images += pictures.Count;
                JsonNode body_ = pictures.Count == 0 ? words : new JsonArray(pictures
                    .Select(f => (JsonNode)new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = f.Image } })
                    .Append(new JsonObject { ["type"] = "text", ["text"] = words }).ToArray());
                messages.Add(new JsonObject { ["role"] = m.Role, ["content"] = body_ });
            }
            }
            Build();
            if (images > 0 && v["mmproj"] == "" && Engines.Launches(engine.Family)) throw new Exception("This chat has images, so it needs the image support file (mmproj).");

            bool think = v["thinking"] == "true";
            // shortcut: pictures cannot be counted before sending, so 1500 tokens are set aside for each
            async Task<List<int>> Count()
            {
                var countable = (JsonArray)messages.DeepClone();
                foreach (var m in countable) if (m["content"] is JsonArray parts) m["content"] = (string)parts[^1]["text"];
                return await engine.Tokens(countable, think, cancel);
            }
            var tokens = await Count();
            int ctx = int.TryParse(v["ctx"], out var x) && x > 0 ? x : int.MaxValue;
            int cut = SmartContext.Cut(c.Messages);
            if (v["summarize"] == "true" && tokens.Count + 1500 * images > ctx / 4 * 3 && cut > c.Summarized)
            {
                status.Text = "Summarizing older messages";
                c.Summary = await SmartContext.Summarize(engine, c.Messages.Take(cut).Skip(c.Summarized), c.Summary, ctx, cancel);
                c.Summarized = cut; slotOwner = null;
                Build(); tokens = await Count();
                reply.Note += "Older messages were summarized to fit. ";
            }
            int used = tokens.Count + 1500 * images;
            if (used + 256 > ctx) throw new Exception($"This is too long: {used:N0} tokens, and the context holds {ctx:N0}. Start a new chat, attach less, or raise the context size.");
            accepted = true;
            if (!regenerate && queued == null) { Input.Text = ""; pending.Clear(); ShowAttachments(); }

            int room = ctx == int.MaxValue ? -1 : ctx - used;
            if (int.TryParse(v["maxTokens"], out var max) && max > 0) room = room < 0 ? max : Math.Min(room, max);

            // Snapshots are a speed-up only: a failure is noted and the reply still runs.
            var identity = Snapshots.Identity(v);
            var chatFile = Snapshots.ChatFile(identity, c.Id);
            try
            {
                if (Engines.HasSlots(engine.Family) && int.TryParse(v["chunk"], out var chunk) && chunk > 0 && user.Files != null && images == 0)
                    await Snapshots.Prefill(engine, SlotDir, identity, tokens, chunk, s => status.Text = s, cancel);
                else if (Engines.HasSlots(engine.Family) && v["chatSnapshot"] == "true" && slotOwner != c.Id && File.Exists(Path.Combine(SlotDir, chatFile)))
                { status.Text = "Restoring this chat"; await Snapshots.Slot(engine, "restore", chatFile, cancel); }
            }
            catch (Exception e) when (e is not OperationCanceledException) { reply.Note = "Snapshot skipped: " + e.Message + ". "; }

            var body = new JsonObject
            {
                ["messages"] = messages, ["stream"] = true, ["cache_prompt"] = true, ["timings_per_token"] = true, ["return_progress"] = true,
                ["max_tokens"] = room, ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = think },
            };
            if (v["jsonSchema"].Trim() != "") body["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "reply", ["schema"] = JsonNode.Parse(v["jsonSchema"]) } };
            if (v["grammar"].Trim() != "") body["grammar"] = v["grammar"];
            Settings.Request(v, body);

            status.Text = "Reading your message…";
            var drawn = DateTime.MinValue;
            // With tools on, the model may ask for several rounds of calls before it answers.
            bool denied = false;
            for (int step = 0; step < 8; step++)
            {
            var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Args)>();
            int before = content.Length;
            body["messages"] = messages.DeepClone();
            if (tools != null && !denied) body["tools"] = Tools.Definitions(); else body.Remove("tools");
            await engine.Stream(body, j =>
            {
                if (j["prompt_progress"] is { } pp) status.Text = $"Reading: {(long)pp["processed"]:N0} of {(long)pp["total"]:N0} tokens";
                var d = j["choices"]?.AsArray().FirstOrDefault()?["delta"];
                var piece = (string)d?["content"]; var thought = (string)d?["reasoning_content"];
                if (piece != null) content.Append(piece);
                if (thought != null) thinking.Append(thought);
                if (j["timings"] is { } t) Timings(t);
                if (piece != null || thought != null) meter.Piece(clock.Elapsed.TotalSeconds);
                foreach (var tc in d?["tool_calls"]?.AsArray() ?? new JsonArray())
                {
                    int index = (int?)tc["index"] ?? 0;
                    if (!calls.TryGetValue(index, out var call)) call = ($"call_{step}_{index}", "", new StringBuilder());
                    if ((string)tc["id"] is { Length: > 0 } id) call.Id = id;
                    if ((string)tc["function"]?["name"] is { Length: > 0 } fn) call.Name = fn;
                    call.Args.Append((string)tc["function"]?["arguments"]);
                    calls[index] = call;
                }
                if ((piece != null || thought != null) && (DateTime.UtcNow - drawn).TotalMilliseconds > 100)
                {
                    drawn = DateTime.UtcNow;
                    bool stick = Scroll.ScrollableHeight - Scroll.VerticalOffset < 140;
                    live.Text = content.Length > 0 ? content.ToString() : thinking.ToString();
                    status.Text = content.Length > 0 ? "Answering" : "Thinking";
                    if (stick) Scroll.ScrollToEnd();
                }
            }, cancel);
            if (calls.Count == 0 || tools == null || denied) break;
            messages.Add(new JsonObject
            {
                ["role"] = "assistant", ["content"] = content.ToString(before, content.Length - before),
                ["tool_calls"] = new JsonArray(calls.Values.Select(k => (JsonNode)new JsonObject { ["id"] = k.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = k.Name, ["arguments"] = k.Args.ToString() } }).ToArray()),
            });
            foreach (var call in calls.Values)
            {
                status.Text = "Using " + call.Name;
                var (result, label, no) = denied ? ("Not run: the user denied an earlier action.", call.Name, true) : await tools.Run(call.Name, call.Args.ToString(), cancel);
                denied |= no; // after a "no" the model answers without tools, so it cannot keep asking
                content.Append($"\n\n`[{(no ? "denied" : "tool")}] {label.Replace('`', '\'')}`\n\n");
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = call.Id, ["content"] = result });
            }
            if (step == 7) reply.Note += "Stopped: too many tool steps in one answer. ";
            else if (int.TryParse(v["ctx"], out var limit) && (await engine.Tokens(messages, think, cancel)).Count + 256 > limit) throw new Exception("The tool results filled the context. Start a new chat or raise the context size.");
            }

            if (Engines.HasSlots(engine.Family) && v["chatSnapshot"] == "true")
                try
                {
                    status.Text = "Saving a snapshot";
                    await Snapshots.Slot(engine, "save", Snapshots.ChatFile(Snapshots.Identity(v), c.Id), cancel);
                    Snapshots.Prune(SlotDir, double.TryParse(v["snapshotGiB"], System.Globalization.CultureInfo.InvariantCulture, out var g) ? g : 6);
                }
                catch (Exception e) when (e is not OperationCanceledException) { reply.Note = "Snapshot not saved: " + e.Message + ". "; }
            slotOwner = c.Id;
        }
        catch (OperationCanceledException) { reply.Note += "Stopped."; slotOwner = null; }
        catch (Exception e)
        {
            reply.Note += engine.Status == Engine.State.Off && engine.StopReason is { Length: > 0 } why ? why : e.Message;
            slotOwner = null;
        }
        reply.Content = content.ToString(); reply.Thinking = thinking.Length > 0 ? thinking.ToString() : null;
        if (reply.Content == "" && string.IsNullOrEmpty(reply.Note)) reply.Note = "The model did not send an answer. Try again.";
        if (old != null && content.Length == 0) { c.Messages.Add(old); if (reply.Note != "Stopped.") Warn(reply.Note); }
        else if (accepted || content.Length > 0) c.Messages.Add(reply);
        else { c.Messages.Remove(user); if (!string.IsNullOrEmpty(reply.Note) && reply.Note != "Stopped.") Warn(reply.Note); }

        long h = engine.Hits - hits, miss = engine.Misses - misses;
        if (h + miss > 0) stats["expert"].Text = $"{100.0 * h / (h + miss):0.0}%";
        meter.End(clock.Elapsed.TotalSeconds, readSeconds, writeSpeed);
        busy.Dispose(); busy = null; runChat = null; runLive = null; runStatus = null; SetBusy(false); SaveChats(); ListChats(); if (chat == c) { RenderChat(); Input.Focus(); }
    }

    void Timings(JsonNode t)
    {
        double N(string k) => t[k] is { } x ? (double)x : 0;
        if (N("predicted_per_second") > 0) { writeSpeed = meter.Now = N("predicted_per_second"); stats["tps"].Text = $"{writeSpeed:0.0}"; }
        if (N("prompt_ms") > 0) { readSeconds = N("prompt_ms") / 1000; stats["prefill"].Text = $"{readSeconds:0.00} s"; }
        double total = N("cache_n") + N("prompt_n");
        if (total > 0) stats["cache"].Text = $"{100 * N("cache_n") / total:0}%";
    }

    void UpdateMemory()
    {
        var m = Memory.Read();
        stats["ram"].Text = $"{m.FreeGiB:0.0} / {m.TotalGiB:0} GB";
        stats["ram"].SetResourceReference(TextBlock.ForegroundProperty, m.FreeGiB < 2 ? "Neg" : "T1");
        stats["vram"].Text = m.VramGiB < 0 ? "unknown" : Specs.VramGiB > 0 ? $"{m.VramGiB:0.00} / {Specs.VramGiB:0.#} GB" : $"{m.VramGiB:0.00} GB";
        if (!On("cacheStats")) stats["expert"].Text = "off";
    }

    void UpdateStatus()
    {
        var s = engine.Status;
        StatusText.Text = loading != null ? "Loading the model…" : s == Engine.State.Off ? "Model not loaded"
            : busy != null ? "Answering" : NeedsReload() ? "Loaded. Settings changed, restart on next message" : "Ready";
        Lamp.SetResourceReference(Shape.FillProperty, loading != null || busy != null ? "Accent" : s == Engine.State.Ready ? "Pos" : "T3");
        LoadButton.Content = loading != null ? "Cancel loading" : s == Engine.State.Off ? "Load model" : "Unload model";
    }

    void SetBusy(bool b)
    {
        SendButton.Visibility = b ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = b ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }

    // ---------- settings ----------
    static Dictionary<string, string> Merge(Dictionary<string, string> over)
    {
        var d = Settings.Defaults();
        foreach (var p in over) if (d.ContainsKey(p.Key) && p.Value != null) d[p.Key] = p.Value;
        return d;
    }

    // a profile that names no model leaves the chosen one in place
    Dictionary<string, string> WithModel(Dictionary<string, string> over)
    {
        var d = Merge(over);
        if (d["model"] == "" && values != null) d["model"] = values["model"];
        return d;
    }

    readonly List<(Setting Setting, FrameworkElement Row, Action Fill)> rows = new();
    readonly Dictionary<string, Expander> groups = new(), advanced = new();
    readonly List<Action> pickers = new(); // drop-downs that list the saved profiles
    readonly TextBlock hotNote = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 6) };

    // The settings page is split into tabs. Inside each, the everyday settings come first and the technical ones sit under "Advanced".
    static readonly (string Tab, string[] Groups)[] TabMap =
    {
        ("Model", new[] { "Model and memory", "Context" }),
        ("Speed", new[] { "Processor and speed", "Expert cache", "Speculative decoding", "Hot switch" }),
        ("Replies", new[] { "Sampling", "Replies and output" }),
        ("Chats and files", new[] { "Prompts and snapshots", "Documents, images and tools" }),
        ("Server and safety", new[] { "Server and extras", "Safety" }),
        ("Engine tuning", new[] { "Vulkan and kernels", "Workgroup overrides" }),
    };
    readonly Dictionary<string, StackPanel> tabPanels = new();
    readonly Dictionary<string, TabItem> tabItems = new();
    static string TabOf(string group) => TabMap.FirstOrDefault(t => t.Groups.Contains(group)).Tab ?? "More";
    StackPanel PanelFor(string group)
    {
        var tab = TabOf(group);
        if (!tabPanels.TryGetValue(tab, out var panel))
        {
            panel = new StackPanel { Margin = new Thickness(8, 8, 8, 24) }; tabPanels[tab] = panel;
            var item = new TabItem { Header = tab, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
            tabItems[tab] = item; SettingsTabs.Items.Add(item);
        }
        return panel;
    }
    // A tab with nothing to show for the chosen engine or search is hidden.
    void UpdateTabs()
    {
        foreach (var (tab, item) in tabItems)
            item.Visibility = groups.Any(g => TabOf(g.Key) == tab && g.Value.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        if (SettingsTabs.SelectedItem is not TabItem { Visibility: Visibility.Visible }) SettingsTabs.SelectedItem = tabItems.Values.FirstOrDefault(i => i.Visibility == Visibility.Visible);
    }

    void BuildSettings()
    {
        Expander Drop(string title, bool open) => new() { Header = title, Content = new StackPanel(), IsExpanded = open, Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var name in Settings.Groups)
        {
            var group = Drop(name, Settings.All.Any(s => s.Group == name && Settings.Typical.Contains(s.Key))); // the everyday settings start open, the rest of a tab is folded
            groups[name] = group; PanelFor(name).Children.Add(group);
        }
        // typical settings first, so each Advanced drop-down ends up below them
        foreach (var s in Settings.All.OrderByDescending(s => Settings.Typical.Contains(s.Key)))
        {
            var group = groups[s.Group];
            var row = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
            var badge = s.Status == "" ? "" : $"  ·  {s.Status}";
            Action fill;
            if (s.Kind == Kind.Bool)
            {
                var box = new CheckBox { Content = Text(s.Label + badge) };
                box.Click += (_, _) => Set(s.Key, box.IsChecked == true ? "true" : "false");
                row.Children.Add(box); fill = () => box.IsChecked = values[s.Key] == "true";
            }
            else
            {
                row.Children.Add(Text(s.Label + badge));
                if (s.Kind == Kind.Choice)
                {
                    var box = new ComboBox { Margin = new Thickness(0, 4, 0, 0) };
                    foreach (var c in s.Choices) box.Items.Add(new ComboBoxItem { Content = c == "" ? "(engine default)" : s.Key == "engineKind" ? Engines.All.First(e => e.Id == c).Name : c, Tag = c });
                    box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem i) Set(s.Key, (string)i.Tag); };
                    row.Children.Add(box); fill = () => box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == values[s.Key]);
                }
                else if (s.Key is "hsPreload" or "hsDecode")
                {
                    var box = new ComboBox { Margin = new Thickness(0, 4, 0, 0) };
                    box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem i) Set(s.Key, (string)i.Tag); };
                    row.Children.Add(box);
                    fill = () =>
                    {
                        box.Items.Clear();
                        box.Items.Add(new ComboBoxItem { Content = s.Key == "hsDecode" ? "(the profile I am editing)" : "(none)", Tag = "" });
                        foreach (var name in Settings.BuiltIn.Select(b => b.Name).Concat(saved.Keys.OrderBy(k => k))) box.Items.Add(new ComboBoxItem { Content = name, Tag = name });
                        var now = values[s.Key];
                        if (now != "" && !box.Items.Cast<ComboBoxItem>().Any(i => (string)i.Tag == now)) box.Items.Add(new ComboBoxItem { Content = "(missing) " + now, Tag = now });
                        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == now);
                    };
                    pickers.Add(fill);
                }
                else
                {
                    var box = new TextBox();
                    if (s.Key == "system") { box.AcceptsReturn = true; box.TextWrapping = TextWrapping.Wrap; box.MinHeight = 70; }
                    box.TextChanged += (_, _) => Set(s.Key, box.Text);
                    var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                    if (s.Kind is Kind.File or Kind.Folder)
                    {
                        var browse = new Button { Content = "Browse", Margin = new Thickness(6, 0, 0, 0) };
                        browse.Click += (_, _) =>
                        {
                            if (s.Kind == Kind.File) { var d = new OpenFileDialog { Filter = "Model files|*.gguf|All files|*.*" }; if (d.ShowDialog() == true) box.Text = d.FileName; }
                            else { var d = new OpenFolderDialog(); if (d.ShowDialog() == true) box.Text = d.FolderName; }
                        };
                        DockPanel.SetDock(browse, Dock.Right); line.Children.Add(browse);
                    }
                    line.Children.Add(box); row.Children.Add(line); fill = () => box.Text = values[s.Key];
                    if (s.Key == "system")
                    {
                        var presets = new ComboBox { Margin = new Thickness(0, 4, 0, 0), ToolTip = "Start from a preset" };
                        foreach (var (name, _) in Settings.Prompts) presets.Items.Add(name);
                        presets.SelectionChanged += (_, _) => { if (presets.SelectedIndex >= 0) { box.Text = Settings.Prompts[presets.SelectedIndex].Text; presets.SelectedIndex = -1; } };
                        row.Children.Add(presets);
                    }
                }
            }
            if (s.Help != "") row.Children.Add(Text(s.Help, s.Status == "Leave off" ? "AccentText" : "T3", 12));
            if (s.Key == "engineKind")
            {
                var find = new Button { Content = "Find engines…", Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 4, 10, 4), ToolTip = "Looks for CruxVK, llama.cpp, Ollama, LM Studio and KoboldCpp on this PC" };
                find.Click += (_, _) => OpenEngineFinder();
                row.Children.Add(find);
            }
            var home = (StackPanel)group.Content;
            if (!Settings.Typical.Contains(s.Key))
            {
                if (!advanced.TryGetValue(s.Group, out var more)) { advanced[s.Group] = more = Drop("Advanced", false); home.Children.Add(more); }
                home = (StackPanel)more.Content;
            }
            home.Children.Add(row);
            rows.Add((s, row, fill));
        }
        ((StackPanel)groups["Hot switch"].Content).Children.Insert(0, hotNote);
        SettingsTabs.SelectedIndex = 0;
        FillSettings();
    }

    void FillSettings()
    {
        values["vramManual"] = prefs.VramGiB > 0 ? prefs.VramGiB.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""; // a fact about this PC, not part of a profile
        filling = true;
        foreach (var r in rows) r.Fill();
        filling = false;
        ApplyEngine();
        ShowProfileState();
    }

    // Shows only the settings the chosen engine understands, and hides a drop-down when nothing in it applies.
    void ApplyEngine()
    {
        var family = Engines.Of(values);
        // hot switch is shown for every engine but only usable on a CruxVK build that lists its options
        bool crux = family == Family.Crux, usable = crux && HotSwitch.Supported;
        foreach (var r in rows.Where(r => r.Setting.Group == "Hot switch")) r.Row.IsEnabled = usable;
        hotNote.Text = !crux ? "Hot switch is only available on the CruxVK engine."
            : usable ? "" : Engines.Flags == null ? "Checking which options this engine has…" : "This CruxVK build is too old for hot switch: its option list lacks the preload and decode options.";
        hotNote.Visibility = hotNote.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        Filter(); // shows what the engine supports and what the search box matches, and updates the tabs
        ProbeEngine();
    }

    void Set(string key, string value)
    {
        if (filling) return;
        var before = values[key];
        if (key == "vramManual")
        {
            prefs.VramGiB = double.TryParse(value.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gb) && gb >= 0.5 && gb <= 512 ? gb : 0;
            Specs.Manual = prefs.VramGiB;
        }
        values[key] = value;
        if (key == "engineKind") ApplyEngine();
        if (key is "engineKind" or "model" && before != value) SwitchNotice();
        ShowProfileState(); SavePrefs(); UpdateStatus();
    }

    void ShowProfileState()
    {
        var source = saved.GetValueOrDefault(prefs.Profile) ?? Settings.BuiltIn.FirstOrDefault(b => b.Name == prefs.Profile).Values;
        bool changed = source != null && WithModel(source).Any(p => values[p.Key] != p.Value);
        var problems = Settings.Validate(values);
        ProfileState.Text = problems.Count > 0 ? string.Join("\n", problems) : changed ? "Changed since the profile was saved. Type a name and press Save as to keep it." : "Matches the selected profile.";
        DeleteProfile.IsEnabled = saved.ContainsKey(prefs.Profile ?? "");
    }

    void FillProfiles()
    {
        filling = true;
        foreach (var box in new[] { ProfileBox, TopProfile })
        {
            box.Items.Clear();
            foreach (var name in Settings.BuiltIn.Select(b => b.Name).Concat(saved.Keys.OrderBy(k => k))) box.Items.Add(name);
            box.SelectedItem = prefs.Profile;
        }
        foreach (var fill in pickers) fill();
        ProfileName.Text = saved.ContainsKey(prefs.Profile ?? "") ? prefs.Profile : "";
        filling = false;
    }

    void PickProfile(ComboBox box)
    {
        if (filling || box.SelectedItem is not string name) return;
        var source = saved.GetValueOrDefault(name) ?? Settings.BuiltIn.FirstOrDefault(b => b.Name == name).Values;
        if (source == null) return;
        var was = (values["model"], values["engineKind"]);
        prefs.Profile = name; values = WithModel(source);
        FillProfiles(); FillSettings(); SavePrefs(); UpdateStatus();
        if (was != (values["model"], values["engineKind"])) SwitchNotice();
    }

    void SaveAs()
    {
        var name = ProfileName.Text.Trim();
        if (name == "") { Warn("Type a name for the profile first."); return; }
        if (Settings.BuiltIn.Any(b => b.Name == name)) { Warn("That name belongs to a built-in profile. Pick another."); return; }
        if (saved.ContainsKey(name) && name != prefs.Profile && !Confirm($"Replace the profile \"{name}\"?")) return;
        saved[name] = new(values); Store.Save(profilesFile, saved);
        prefs.Profile = name; FillProfiles(); ShowProfileState(); SavePrefs();
    }

    void Filter()
    {
        var q = Search.Text.Trim();
        foreach (var r in rows)
        {
            var s = r.Setting;
            bool match = Engines.Supports(s, Engines.Of(values)) && (q == "" || new[] { s.Label, s.Help, s.Key, s.Group, s.Flag, s.Env, s.Status }.Any(x => x?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
            r.Row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var g in advanced.Values.Concat(groups.Values)) // inner ones first: an outer one shows if anything inside does
        {
            bool any = ((StackPanel)g.Content).Children.Cast<FrameworkElement>().Any(c => c.Visibility == Visibility.Visible && (q == "" || !ReferenceEquals(c, hotNote))); // the hot switch note alone does not keep a group open during a search
            g.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (q != "") g.IsExpanded = any;
        }
        UpdateTabs();
    }

    void ShowDrawer(bool show)
    {
        Drawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed; // it slides over the chat, so a narrow window keeps its width
        if (show)
        {
            var slide = new TranslateTransform(400, 0); Drawer.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
        }
    }

    // ---------- small helpers ----------
    // For things the model wants to do. Cancel is the default button, so a stray Enter refuses.
    bool Approve(string title, string detail)
    {
        var box = new TextBox { Text = detail, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        var allow = new Button { Content = "Allow once", Margin = new Thickness(0, 0, 8, 0), MinWidth = 100 };
        var refuse = new Button { Content = "Cancel", IsCancel = true, IsDefault = true, MinWidth = 100 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(allow); buttons.Children.Add(refuse);
        var panel = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons); panel.Children.Add(box);
        var window = new Window { Title = title, FontFamily = FontFamily, FontSize = 14, Owner = this, Width = 700, Height = 430, Content = panel, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        allow.Click += (_, _) => window.DialogResult = true;
        window.Loaded += (_, _) => refuse.Focus();
        return window.ShowDialog() == true;
    }

    // A short message that goes away by itself.
    void Notice(string message)
    {
        Warn(message);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => { timer.Stop(); if (WarningText.Text == message) Warning.Visibility = Visibility.Collapsed; };
        timer.Start();
    }
    void SwitchNotice()
    {
        if (engine.Status != Engine.State.Off || launching)
            Notice("Changing the model or engine can make replies slower, especially if two models do not fit in graphics memory at the same time. The new one loads on your next message.");
    }
    // Asked once, when Windows cannot say how much graphics memory there is. The limits and the "fits" hints depend on it.
    void AskVram()
    {
        var box = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "Save", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var skip = new Button { Content = "Skip", IsCancel = true, MinWidth = 90 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { ok, skip } };
        var page = new StackPanel { Margin = new Thickness(20), Children = {
            Text("CruxDesk could not read how much graphics memory your PC has. Type it in GB, for example 8, so the memory limits and the \"fits on the graphics card\" hints are right. Skip if you have no dedicated graphics card or do not know.", "T1"),
            box, buttons } };
        var window = new Window { Title = "Graphics memory", FontFamily = FontFamily, FontSize = 14, Owner = this, Width = 460, SizeToContent = SizeToContent.Height, Content = page, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        window.SetResourceReference(BackgroundProperty, "Bg");
        ok.Click += (_, _) =>
        {
            if (!double.TryParse(box.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gb) || gb < 0.5 || gb > 512) { box.Focus(); return; }
            prefs.VramGiB = gb; Specs.Manual = gb; window.DialogResult = true;
        };
        window.ShowDialog();
        prefs.VramAsked = true; SavePrefs(); FillSettings();
    }

    void Warn(string message) { WarningText.Text = message; Warning.Visibility = Visibility.Visible; }
    bool Confirm(string question) => MessageBox.Show(this, question, "CruxDesk", MessageBoxButton.OKCancel) == MessageBoxResult.OK;
    void SaveChats() { try { Store.Save(chatsFile, chats); } catch (Exception e) { Warn("Chats could not be saved: " + e.Message); } }
    void SavePrefs() { prefs.Values = values; try { Store.Save(prefsFile, prefs); } catch (Exception e) { Warn("Settings could not be saved: " + e.Message); } }

    void ShowText(string title, string text)
    {
        var box = new TextBox { Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Cascadia Mono, Consolas"), Margin = new Thickness(12) };
        new Window { Title = title, FontFamily = FontFamily, FontSize = 14, Owner = this, Width = 760, Height = 460, Content = box, WindowStartupLocation = WindowStartupLocation.CenterOwner }.Show();
    }

    // --uitest <FakeEngine folder> <report>: the real Send path against the stand-in engine. Run with CRUXDESK_DATA set to a scratch folder.
    public void UiTest(string dir, string report)
    {
        ContentRendered += async (_, _) =>
        {
            var log = new List<string>();
            void Check(bool ok, string what) => log.Add((ok ? "ok   " : "FAIL ") + what);
            try
            {
                if (Environment.GetEnvironmentVariable("CRUXDESK_DATA") is not { Length: > 0 }) throw new Exception("set CRUXDESK_DATA first, so real chats are not touched");
                var work = Path.Combine(App.Data, "toolwork"); Directory.CreateDirectory(work);
                File.WriteAllText(Path.Combine(work, "cats.txt"), "The cat sleeps on the radiator.");
                values["engineDir"] = dir; values["model"] = Path.Combine(dir, "llama-server.exe"); values["port"] = "8189"; values["minFreeStart"] = "2"; values["maxVramIdle"] = "7";
                values["tools"] = "true"; values["toolsFolder"] = work; values["searchFolder"] = work; values["chatSnapshot"] = "true";
                Check(await LoadModel(), "loads " + WarningText.Text);
                Input.Text = "where does the cat sleep"; await Send();
                var reply = chat.Messages[^1];
                Check(chat.Messages.Count == 2 && reply.Content.Contains("[tool] read_file cats.txt") && reply.Content.Contains("abab"), "a tool call runs and the model then answers: " + reply.Note);
                Check(chat.Messages[0].Files?.Count == 1, "the folder search attaches the matching passage");
                await Send(regenerate: true);
                Check(chat.Messages.Count == 2 && chat.Messages[^1] != reply && chat.Messages[0].Files.Count == 1, "regenerate replaces the reply and does not attach twice");
                Branch(chat, 1); Check(chats.Count == 2 && chat.Messages.Count == 1, "branch copies into a new chat");
                engine.Stop();
            }
            catch (Exception e) { log.Add("FAIL " + e); }
            File.WriteAllLines(report, log);
            Close();
        };
    }

    // --screenshot <file.png>: render the window with settings open, then close. Used to check the layout.
    public void ScreenshotTo(string path)
    {
        ContentRendered += async (_, _) =>
        {
            bool models = Path.GetFileName(path).StartsWith("models");
            if (Path.GetFileName(path).Contains("light")) { prefs.Light = true; ApplyTheme(); } // models*.png shows the model manager instead
            if (models) OpenModels.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            else if (Path.GetFileName(path).StartsWith("optimize")) { var _ = Dispatcher.BeginInvoke(() => OpenOptimize.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent))); }
            else if (Path.GetFileName(path).StartsWith("performance"))
            {
                // made-up readings, only so the picture shows the charts with something in them
                for (int i = 0; i < 300; i++) meter.Add(new(9 - i / 100.0, 6.8 + .3 * Math.Sin(i / 30.0), i % 90 < 45 ? 11 + Math.Sin(i / 7.0) : 0));
                OpenPerformance.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            else if (Path.GetFileName(path).StartsWith("api")) OpenApi.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            else if (Path.GetFileName(path).StartsWith("log")) LogButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            else if (Path.GetFileName(path).StartsWith("command")) { ShowDrawer(true); ShowCommand.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            else if (!Path.GetFileName(path).StartsWith("chat")) ShowDrawer(true);
            await Task.Delay(models ? 4000 : 1500);
            // optimize-3.png shows the fourth tab
            if (OwnedWindows.Count > 0 && OwnedWindows[0] is OptimizeWindow o && int.TryParse(System.Text.RegularExpressions.Regex.Match(Path.GetFileName(path), @"-(\d)").Groups[1].Value, out var tab)) { o.Show(tab); await Task.Delay(500); }
            var number = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(path), @"-(\d+)").Groups[1].Value;
            if (models && number == "1" && OwnedWindows.Count > 0 && OwnedWindows[0].Content is Panel panel) { panel.Children.OfType<TabControl>().First().SelectedIndex = 1; await Task.Delay(500); }
            var root = (FrameworkElement)(OwnedWindows.Count > 0 ? OwnedWindows[0] : this).Content;
            if (Path.GetFileName(path).StartsWith("drawer"))
            {
                for (int i = 0; i < Settings.Groups.Length; i++)
                {
                    var g = groups[Settings.Groups[i]];
                    g.Visibility = i == int.Parse(number) ? Visibility.Visible : Visibility.Collapsed;
                    g.IsExpanded = true; if (advanced.TryGetValue(Settings.Groups[i], out var more)) more.IsExpanded = true;
                }
                SettingsTabs.SelectedItem = tabItems[TabOf(Settings.Groups[int.Parse(number)])];
                await Task.Delay(800);
                root = tabPanels[TabOf(Settings.Groups[int.Parse(number)])]; // the whole tab, including what would need scrolling
            }
            // painted onto the window's colour, since not every root has a background of its own
            var size = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            var picture = new DrawingVisual();
            using (var draw = picture.RenderOpen())
            {
                draw.DrawRectangle((Brush)Application.Current.Resources["Bg"], null, size);
                draw.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = size }, null, size);
            }
            var bmp = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(picture);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) png.Save(f);
            Close();
        };
    }
}
