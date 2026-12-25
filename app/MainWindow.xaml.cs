using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace CruxDesk;

public partial class MainWindow : Window {
  readonly string _chatsFile = Path.Combine(App.Data, "chats.json");
  readonly string _profilesFile = Path.Combine(App.Data, "profiles.json");
  readonly string _prefsFile = Path.Combine(App.Data, "prefs.json");
  readonly List<Chat> _chats;
  readonly Dictionary<string, Dictionary<string, string>> _saved;
  readonly Prefs _prefs;
  readonly Engine _engine = new();
  readonly List<Attachment> _pending = new();
  readonly Dictionary<string, TextBlock> _stats = new();
  readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
  readonly Meter _meter = new();
  readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
  readonly Queue<(Chat Chat, Msg User)> _queue = new();
  readonly HashSet<Msg> _waiting = new();
  readonly List<(Setting Setting, FrameworkElement Row, Action Fill)> _rows = new();
  readonly Dictionary<string, Expander> _groups = new();
  readonly Dictionary<string, Expander> _advanced = new();
  readonly List<Action> _pickers = new();

  static readonly (string Tab, string[] Groups)[] _tabMap = {
    ("Model", new[] { "Model and memory", "Context" }),
    (
      "Speed",
      new[] { "Processor and speed", "Expert cache", "Speculative decoding", "Hot switch" }
    ),
    ("Replies", new[] { "Sampling", "Replies and output" }),
    ("Chats and files", new[] { "Prompts and snapshots", "Documents, images and tools" }),
    ("Server and safety", new[] { "Server and extras", "Safety" }),
    ("Engine tuning", new[] { "Vulkan and kernels", "Workgroup overrides" }),
  };
  readonly Dictionary<string, StackPanel> _tabPanels = new();
  readonly Dictionary<string, TabItem> _tabItems = new();

  Dictionary<string, string> _values;
  DateTime _lastUsed = DateTime.UtcNow;
  Chat _chat;
  double _readSeconds;
  double _writeSpeed;
  DashboardWindow _dashboard;
  ApiWindow _apiWindow;
  bool _launching;
  Chat _runChat;
  TextBox _runLive;
  TextBlock _runStatus;
  CancellationTokenSource _busy;
  CancellationTokenSource _loading;
  string _slotOwner;
  Resume _resume;
  bool _filling;
  string _engineDir =>
    _values.GetValueOrDefault("engineDir") is { Length: > 0 } d
      ? d
      : Path.Combine(App.Root, "engine");

  string _slotDir =>
    _values.GetValueOrDefault("snapshotDir") is { Length: > 0 } d
      ? d
      : Path.Combine(App.Data, "slots");

  Release _update;
  string _probedEngine;

  public MainWindow() {
    InitializeComponent();
    _chats = Store.Load<List<Chat>>(_chatsFile);
    _saved = Store.Load<Dictionary<string, Dictionary<string, string>>>(_profilesFile);
    _prefs = Store.Load<Prefs>(_prefsFile);
    _values = Merge(_prefs.Values ?? Settings.BuiltIn[0].Values);
    _prefs.Profile ??= Settings.BuiltIn[0].Name;
    if (_prefs.VramGiB > 0) {
      Specs.Manual = _prefs.VramGiB;
    }
    ApplyTheme();

    BuildStats();

    BuildSettings();
    FillProfiles();

    WireModelsButton();
    WireFitButton();
    WireToolButtons();
    OpenApi.Click += (_, _) => {
      ShowApiWindow();
    };
    WireUpdates();
    WireToolbar();
    WireInput();

    WireProfiles();
    ExportProfile.Click += (_, _) => {
      ExportProfileFile();
    };
    ImportProfile.Click += (_, _) => {
      ImportProfileFile();
    };
    Search.TextChanged += (_, _) => Filter();
    ShowCommand.Click += (_, _) => {
      ShowLoadCommand();
    };

    WireEngineAndClosing();

    if (_chats.Count == 0) {
      _chats.Add(new Chat());
    }
    _chat = _chats[0];
    ListChats();
    RenderChat();
    UpdateMemory();
    UpdateStatus();
  }

  void WireEngineAndClosing() {
    _engine.Changed += () =>
      Dispatcher.BeginInvoke(() => {
        if (_engine.Status == Engine.State.Off) {
          _slotOwner = null;
          if (_engine.StopReason is { Length: > 0 } why) {
            Warn(why);
          }
        }
        UpdateStatus();
      });
    _tick.Tick += (_, _) => {
      OnTick();
    };
    _tick.Start();
    Closing += (_, _) => {
      _loading?.Cancel();
      _busy?.Cancel();
      _engine.Stop();
      SaveChats();
      SavePrefs();
    };
  }

  void BuildStats() {
    foreach (
      var (key, label) in new[] {
        ("tps", "Tokens per second"),
        ("prefill", "Prefill time"),
        ("cache", "Prompt cache hit"),
        ("expert", "Expert cache hit"),
        ("vram", "Graphics memory"),
        ("ram", "Free RAM"),
      }
    ) {
      var p = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
      var value = Text("–", "T1", 13);
      value.FontFamily = new FontFamily("Cascadia Mono, Consolas");
      p.Children.Add(Text(label, "T3", 11));
      p.Children.Add(value);
      _stats[key] = value;
      Stats.Children.Add(p);
    }
  }

  void WireModelsButton() {
    OpenModels.Click += (_, _) =>
      new ModelWindow(
        _values["model"],
        _prefs.ModelFolders
          ?? new[] { Path.GetDirectoryName(_values["model"]) }
            .Where(d => !string.IsNullOrEmpty(d))
            .ToList(),
        _prefs.DownloadFolder ?? Path.Combine(App.Data, "models"),
        path => {
          bool changed = _values["model"] != path;
          _values["model"] = path;
          FillSettings();
          SavePrefs();
          UpdateStatus();
          if (changed) {
            SwitchNotice();
          }
        },
        path => {
          _values["mmproj"] = path;
          FillSettings();
          SavePrefs();
          UpdateStatus();
        },
        (scan, into) => {
          _prefs.ModelFolders = scan;
          _prefs.DownloadFolder = into;
          SavePrefs();
        },
        Estimates()
      ) {
        Owner = this,
      }.Show();
  }

  void WireToolButtons() {
    OpenPerformance.Click += (_, _) => {
      if (_dashboard is { IsLoaded: true }) {
        _dashboard.Activate();
        return;
      }
      (_dashboard = new DashboardWindow(_meter) { Owner = this }).Show();
    };
    OpenOptimize.Click += (_, _) => {
      if (_busy != null || _loading != null) {
        Warn("Wait for the model to finish first.");
        return;
      }
      if (
        _engine.Status != Engine.State.Off
        && !Confirm("Unload the model first? Tuning and quality checks load it themselves.")
      ) {
        return;
      }
      _engine.Stop();
      var window = new OptimizeWindow(
        _engine,
        new(_values),
        _engineDir,
        _prefs.ModelFolders
          ?? new[] { Path.GetDirectoryName(_values["model"]) }
            .Where(d => !string.IsNullOrEmpty(d))
            .ToList(),
        (name, best) => {
          _saved[name] = new(best);
          Store.Save(_profilesFile, _saved);
          _prefs.Profile = name;
          _values = Merge(best);
          FillProfiles();
          FillSettings();
          SavePrefs();
          UpdateStatus();
        }
      ) {
        Owner = this,
      };
      if (_findShared) {
        _findShared = false;
        window.Loaded += (_, _) => window.FindShared();
      }
      window.ShowDialog();
    };
  }

  void ShowApiWindow() {
    if (_apiWindow is { IsLoaded: true }) {
      _apiWindow.Close();
    }
    if (Engines.Of(_values) == Family.External) {
      _apiWindow = new ApiWindow(
        "You chose a server that is already running, so CruxDesk provides no "
          + "API of its own. Other programs should talk to that server directly. "
          + "To let them use a model through CruxDesk, change Engine under "
          + "Settings > Model and memory to CruxVK or llama.cpp.",
        ("Server address", Engines.ServerUrl(_values), true)
      ) {
        Owner = this,
      };
      _apiWindow.Show();
      return;
    }
    string url = $"http://127.0.0.1:{_values["port"]}/v1";
    string key = _values["apiKey"].Trim() == "" ? "" : " -H \"Authorization: Bearer YOUR_KEY\"";
    _apiWindow = new ApiWindow(
      "Point any program that speaks the OpenAI API at the base URL. The "
        + "engine serves one request at a time, so a program and the chat here "
        + "wait for each other. "
        + (
          On("apiLan")
            ? "Other devices on your network can also reach it at this PC's address "
              + "on the same port, using the API key."
            : "Only programs on this PC can reach it. To allow other devices, turn "
              + "on \"Allow other devices on your network\" in Settings."
        ),
      ("Base URL", url, true),
      (
        "API key",
        key == ""
          ? "None set. Add one under Settings > Server and extras."
          : "The one set in Settings (the test command below shows YOUR_KEY in its " + "place).",
        false
      ),
      (
        "Model running",
        _engine.Status == Engine.State.Ready ? "Yes" : "No: press Load model first.",
        false
      ),
      ("Test command (in PowerShell)", $"curl.exe {url}/models{key}", true)
    ) {
      Owner = this,
    };
    _apiWindow.Show();
  }

  void WireUpdates() {
    UpdateAtStart.IsChecked = !_prefs.SkipUpdateCheck;
    UpdateAtStart.Click += (_, _) => {
      _prefs.SkipUpdateCheck = UpdateAtStart.IsChecked != true;
      SavePrefs();
    };
    UpdateButton.ToolTip = $"You have version {Updater.Current}";
    UpdateButton.Click += async (_, _) => await UpdateClicked();
    Loaded += (_, _) => {
      if (
        Specs.VramGiB <= 0
        && !_prefs.VramAsked
        && Environment.GetEnvironmentVariable("CRUXDESK_DATA") == null
      ) {
        AskVram();
      }
      OfferSharedSettings();
    };
    Loaded += async (_, _) => {
      if (!_prefs.SkipUpdateCheck && Environment.GetEnvironmentVariable("CRUXDESK_DATA") == null) {
        await CheckForUpdate(quiet: true);
      }
    };
  }

  bool _findShared;

  void OfferSharedSettings() {
    if (
      _prefs.CommunityAsked
      || Specs.VramGiB <= 0
      || Environment.GetEnvironmentVariable("CRUXDESK_DATA") != null
    ) {
      return;
    }
    _prefs.CommunityAsked = true;
    SavePrefs();
    if (
      Confirm(
        "Look for settings other people measured on your graphics card? This "
          + "downloads "
          + "a list from GitHub. You can also do it later under Optimize > "
          + "Community."
      )
    ) {
      _findShared = true;
      OpenOptimize.RaiseEvent(
        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
      );
    }
  }

  void WireToolbar() {
    NewChat.Click += (_, _) => StartChat();
    ChatList.SelectionChanged += (_, _) => {
      if (!_filling && ChatList.SelectedItem is ListBoxItem { Tag: Chat c }) {
        if (_launching && c != _runChat && c.Messages.Count > 0 && !_queue.Any(q => q.Chat == c)) {
          Notice("Press Stop first.");
          ListChats();
          return;
        }
        _chat = c;
        RenderChat();
      }
    };
    OpenSettings.Click += (_, _) => ShowDrawer(Drawer.Visibility != Visibility.Visible);
    CloseSettings.Click += (_, _) => ShowDrawer(false);
    ThemeButton.Click += (_, _) => {
      _prefs.Light = !_prefs.Light;
      ApplyTheme();
      SavePrefs();
    };
    LoadButton.Click += async (_, _) => {
      if (_loading != null) {
        _loading.Cancel();
      } else if (_engine.Status == Engine.State.Off) {
        await LoadModel();
      } else {
        _busy?.Cancel();
        _engine.Stop();
      }
    };
    LogButton.Click += (_, _) =>
      ShowText(
        "Engine log (last lines)",
        _engine.LogTail() is { Length: > 0 } t ? t : "The engine has not printed anything yet."
      );
    WarningClose.Click += (_, _) => Warning.Visibility = Visibility.Collapsed;
    SendButton.Click += async (_, _) => await Send();
    StopButton.Click += (_, _) => _busy?.Cancel();
  }

  void WireInput() {
    AttachButton.Click += (_, _) => {
      var d = new OpenFileDialog { Multiselect = true };
      if (d.ShowDialog() == true) {
        Attach(d.FileNames);
      }
    };
    Input.PreviewKeyDown += async (_, e) => {
      if (e.Key != Key.Enter) {
        return;
      }
      e.Handled = true;
      if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) {
        Input.SelectedText = "\n";
        Input.CaretIndex = Input.SelectionStart + 1;
        Input.SelectionLength = 0;
      } else {
        await Send();
      }
    };
    PreviewKeyDown += (_, e) => {
      if (e.Key == Key.Escape) {
        if (_busy != null) {
          _busy.Cancel();
        } else {
          ShowDrawer(false);
        }
      }
      if (e.Key == Key.N && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) {
        StartChat();
      }
    };
    PreviewDragOver += (_, e) => {
      if (e.Data.GetDataPresent(DataFormats.FileDrop)) {
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
      }
    };
    PreviewDrop += (_, e) => {
      if (e.Data.GetData(DataFormats.FileDrop) is string[] f) {
        e.Handled = true;
        Attach(f);
      }
    };
  }

  void WireProfiles() {
    TopProfile.SelectionChanged += (_, _) => PickProfile(TopProfile);
    ProfileBox.SelectionChanged += (_, _) => PickProfile(ProfileBox);
    SaveProfile.Click += (_, _) => SaveAs();
    DeleteProfile.Click += (_, _) => {
      if (
        !_saved.ContainsKey(_prefs.Profile)
        || !Confirm($"Delete the profile \"{_prefs.Profile}\"?")
      ) {
        return;
      }
      _saved.Remove(_prefs.Profile);
      Store.Save(_profilesFile, _saved);
      _prefs.Profile = Settings.BuiltIn[0].Name;
      _values = WithModel(Settings.BuiltIn[0].Values);
      FillProfiles();
      FillSettings();
      SavePrefs();
    };
  }

  void ExportProfileFile() {
    var d = new SaveFileDialog {
      FileName = _prefs.Profile + ".cruxprofile",
      Filter = "CruxDesk profile|*.cruxprofile",
    };
    if (d.ShowDialog() != true) {
      return;
    }
    try {
      File.WriteAllText(d.FileName, ProfileFile.Export(_prefs.Profile, _values));
    } catch (Exception e) {
      Warn("Could not export: " + e.Message);
    }
  }

  void ImportProfileFile() {
    var d = new OpenFileDialog { Filter = "CruxDesk profile|*.cruxprofile" };
    if (d.ShowDialog() != true) {
      return;
    }
    try {
      if (new FileInfo(d.FileName).Length > 100_000) {
        throw new Exception("The file is too big to be a profile.");
      }
      var (name, got) = ProfileFile.Import(File.ReadAllText(d.FileName), _values);
      for (
        var (wanted, n) = (name, 2);
        _saved.ContainsKey(name) || Settings.BuiltIn.Any(b => b.Name == name);
        n++
      ) {
        name = $"{wanted} ({n})";
      }
      _saved[name] = got;
      Store.Save(_profilesFile, _saved);
      _prefs.Profile = name;
      _values = WithModel(got);
      FillProfiles();
      FillSettings();
      SavePrefs();
      UpdateStatus();
    } catch (Exception e) {
      Warn("Could not import: " + e.Message);
    }
  }

  void ShowLoadCommand() {
    var plan = Plan();
    var shown = plan.Active && plan.Problems.Count == 0 ? plan.Values : _values;
    var (args, env) = Settings.Command(shown, _slotDir);
    var problems = Settings
      .Validate(shown)
      .Concat(plan.Problems)
      .Concat(plan.Ignored.Select(i => "Ignored: " + i))
      .ToList();
    if (Engines.Of(_values) == Family.External) {
      ShowText(
        "What Load model will do",
        "Nothing is started. The app connects to the server at "
          + Engines.ServerUrl(_values)
          + " and chats with it through the OpenAI-compatible API.\n\n"
          + Engines.Describe(Family.External, _engine.ServerKind)
          + "\n\n"
          + string.Join("\n", problems)
      );
      return;
    }
    if (Engines.Of(_values) == Family.LlamaCpp && Engines.Skipped.Count > 0) {
      problems = problems
        .Append(
          "Left off, because this build does not list them: " + string.Join(", ", Engines.Skipped)
        )
        .ToList();
    }
    ShowText(
      "What Load model will run",
      (problems.Count > 0 ? "Fix first:\n" + string.Join("\n", problems) + "\n\n" : "")
        + string.Join("\n", env.Select(p => $"$env:{p.Key} = '{p.Value}'"))
        + $"\n\n& '{Path.Combine(_engineDir, "llama-server.exe")}' `\n  "
        + string.Join(
          " ",
          args.Select(
            (a, i) =>
              i > 0 && args[i - 1] == "--api-key" ? "YOUR_KEY"
              : a.Contains(' ') ? $"'{a}'"
              : a
          )
        )
    );
  }

  void OnTick() {
    UpdateMemory();
    UpdateStatus();
    var m = Memory.Read();
    _meter.Add(new(m.FreeGiB, Math.Max(0, m.VramGiB), _meter.Now));
    if (
      _busy != null
      || _loading != null
      || _engine.Status != Engine.State.Ready
      || OwnedWindows.OfType<OptimizeWindow>().Any()
    ) {
      _lastUsed = DateTime.UtcNow;
    } else if (
      int.TryParse(_values["unloadMinutes"], out int idle)
      && idle > 0
      && DateTime.UtcNow - _lastUsed > TimeSpan.FromMinutes(idle)
    ) {
      _engine.Stop();
    }
  }

  public void UiTest(string dir, string report) {
    ContentRendered += async (_, _) => {
      var log = new List<string>();
      void Check(bool ok, string what) => log.Add((ok ? "ok   " : "FAIL ") + what);
      try {
        if (Environment.GetEnvironmentVariable("CRUXDESK_DATA") is not { Length: > 0 }) {
          throw new Exception("set CRUXDESK_DATA first, so real chats are not touched");
        }
        string work = Path.Combine(App.Data, "toolwork");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "cats.txt"), "The cat sleeps on the radiator.");
        _values["engineDir"] = dir;
        _values["model"] = Path.Combine(dir, "llama-server.exe");
        _values["port"] = "8189";
        _values["minFreeStart"] = "2";
        _values["maxVramIdle"] = "7";
        _values["tools"] = "true";
        _values["toolsFolder"] = work;
        _values["searchFolder"] = work;
        _values["chatSnapshot"] = "true";
        Check(await LoadModel(), "loads " + WarningText.Text);
        Input.Text = "where does the cat sleep";
        await Send();
        var reply = _chat.Messages[^1];
        Check(
          _chat.Messages.Count == 2
            && reply.Content.Contains("[tool] read_file cats.txt")
            && reply.Content.Contains("abab"),
          "a tool call runs and the model then answers: " + reply.Note
        );
        Check(
          _chat.Messages[0].Files?.Count == 1,
          "the folder search attaches the matching passage"
        );
        await Send(regenerate: true);
        Check(
          _chat.Messages.Count == 2
            && _chat.Messages[^1] != reply
            && _chat.Messages[0].Files.Count == 1,
          "regenerate replaces the reply and does not attach twice"
        );
        Branch(_chat, 1);
        Check(_chats.Count == 2 && _chat.Messages.Count == 1, "branch copies into a new chat");
        _engine.Stop();
      } catch (Exception e) {
        log.Add("FAIL " + e);
      }
      File.WriteAllLines(report, log);
      Close();
    };
  }

  public void ScreenshotTo(string path) {
    ContentRendered += async (_, _) => {
      _tick.Stop();
      _stats["ram"].Text = "–";
      _stats["vram"].Text = "–";
      string name = Path.GetFileName(path);
      bool models = name.StartsWith("models");
      if (name.Contains("light")) {
        _prefs.Light = true;
        ApplyTheme();
      }
      OpenScreen(name);
      await Task.Delay(models ? 4000 : 1500);
      await SelectPage(name);
      var root = (FrameworkElement)(OwnedWindows.Count > 0 ? OwnedWindows[0] : this).Content;
      if (name.StartsWith("drawer")) {
        root = await OpenDrawerGroup(NumberIn(name));
      }
      await SaveSettledPicture(root, path);
      Close();
    };
  }

  void OpenScreen(string name) {
    if (name.StartsWith("models")) {
      OpenModels.RaiseEvent(
        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
      );
    } else if (name.StartsWith("optimize")) {
      var _ = Dispatcher.BeginInvoke(() =>
        OpenOptimize.RaiseEvent(
          new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
        )
      );
    } else if (name.StartsWith("performance")) {
      for (int i = 0; i < 300; i++) {
        _meter.Add(
          new(
            9 - i / 100.0,
            6.8 + .3 * Math.Sin(i / 30.0),
            i % 90 < 45 ? 11 + Math.Sin(i / 7.0) : 0
          )
        );
      }
      OpenPerformance.RaiseEvent(
        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
      );
    } else if (name.StartsWith("api")) {
      OpenApi.RaiseEvent(
        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
      );
    } else if (name.StartsWith("log")) {
      LogButton.RaiseEvent(
        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
      );
    } else if (name.StartsWith("command")) {
      ShowDrawer(true);
      ShowCommand.RaiseEvent(
        new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
      );
    } else if (!name.StartsWith("chat")) {
      ShowDrawer(true);
    }
  }

  static string NumberIn(string name) {
    return System.Text.RegularExpressions.Regex.Match(name, @"-(\d+)").Groups[1].Value;
  }

  async Task SelectPage(string name) {
    if (
      OwnedWindows.Count > 0
      && OwnedWindows[0] is OptimizeWindow o
      && int.TryParse(
        System.Text.RegularExpressions.Regex.Match(name, @"-(\d)").Groups[1].Value,
        out int tab
      )
    ) {
      o.Show(tab);
      await Task.Delay(500);
    }
    string number = NumberIn(name);
    if (
      name.StartsWith("models")
      && number == "1"
      && OwnedWindows.Count > 0
      && OwnedWindows[0].Content is Panel panel
    ) {
      panel.Children.OfType<TabControl>().First().SelectedIndex = 1;
      await Task.Delay(500);
    }
  }

  async Task<FrameworkElement> OpenDrawerGroup(string number) {
    for (int i = 0; i < Settings.Groups.Length; i++) {
      var g = _groups[Settings.Groups[i]];
      g.Visibility = i == int.Parse(number) ? Visibility.Visible : Visibility.Collapsed;
      g.IsExpanded = true;
      if (_advanced.TryGetValue(Settings.Groups[i], out var more)) {
        more.IsExpanded = true;
      }
    }
    SettingsTabs.SelectedItem = _tabItems[TabOf(Settings.Groups[int.Parse(number)])];
    await Task.Delay(800);
    return _tabPanels[TabOf(Settings.Groups[int.Parse(number)])];
  }

  async Task SaveSettledPicture(FrameworkElement root, string path) {
    byte[] before = Array.Empty<byte>();
    int unchanged = 0;
    for (int attempt = 0; attempt < 20; attempt++) {
      root.UpdateLayout();
      SavePicture(root, path);
      byte[] now = File.ReadAllBytes(path);
      unchanged = now.SequenceEqual(before) ? unchanged + 1 : 0;
      if (unchanged == 2) {
        return;
      }
      before = now;
      await Task.Delay(500);
    }
  }

  static void SavePicture(FrameworkElement root, string path) {
    var size = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
    var picture = new DrawingVisual();
    using (var draw = picture.RenderOpen()) {
      draw.DrawRectangle((Brush)Application.Current.Resources["Bg"], null, size);
      draw.DrawRectangle(
        new VisualBrush(root) {
          Stretch = Stretch.None,
          ViewboxUnits = BrushMappingMode.Absolute,
          Viewbox = size,
        },
        null,
        size
      );
    }
    var bmp = new RenderTargetBitmap(
      (int)size.Width,
      (int)size.Height,
      96,
      96,
      PixelFormats.Pbgra32
    );
    bmp.Render(picture);
    var png = new PngBitmapEncoder();
    png.Frames.Add(BitmapFrame.Create(bmp));
    using (var f = File.Create(path)) {
      png.Save(f);
    }
  }

  bool On(string key) => _values.GetValueOrDefault(key) == "true";

  void ApplyTheme() {
#pragma warning disable WPF0001
    Application.Current.ThemeMode = _prefs.Light ? ThemeMode.Light : ThemeMode.Dark;
#pragma warning restore WPF0001
    foreach (var (name, color) in Palette.Colors(_prefs.Light)) {
      Application.Current.Resources[name] = new SolidColorBrush(
        (Color)ColorConverter.ConvertFromString(color)
      );
    }
    foreach (
      string key in new[] {
        "AccentFillColorDefaultBrush",
        "AccentFillColorSecondaryBrush",
        "AccentFillColorTertiaryBrush",
        "AccentFillColorSelectedTextBackgroundBrush",
        "CheckBoxCheckBackgroundFillChecked",
        "CheckBoxCheckBackgroundFillCheckedPointerOver",
        "CheckBoxCheckBackgroundFillCheckedPressed",
        "SliderThumbBackground",
        "SliderThumbBackgroundPointerOver",
        "SliderTrackValueFill",
      }
    ) {
      Application.Current.Resources[key] = Application.Current.Resources["Accent"];
    }
  }

  Image Logo(double size) =>
    new() {
      Source = (ImageSource)FindResource("Icon"),
      Width = size,
      Height = size,
      HorizontalAlignment = HorizontalAlignment.Left,
      Margin = new Thickness(0, 0, 0, 12),
    };

  static TextBlock Text(string s, string brush = "T1", double size = 14) {
    var t = new TextBlock {
      Text = s,
      FontSize = size,
      TextWrapping = TextWrapping.Wrap,
    };
    t.SetResourceReference(TextBlock.ForegroundProperty, brush);
    return t;
  }

  static TextBox Selectable(string s, string brush = "T1") {
    var t = new TextBox {
      Text = s,
      IsReadOnly = true,
      TextWrapping = TextWrapping.Wrap,
      BorderThickness = new Thickness(0),
      Background = Brushes.Transparent,
      Padding = new Thickness(0),
      MinHeight = 0,
    };
    t.SetResourceReference(Control.ForegroundProperty, brush);
    return t;
  }

  static Border Box(UIElement child, string fill) {
    var b = new Border {
      Child = child,
      CornerRadius = new CornerRadius(10),
      Padding = new Thickness(12, 8, 12, 8),
      Margin = new Thickness(0, 4, 0, 4),
    };
    b.SetResourceReference(Border.BackgroundProperty, fill);
    return b;
  }

  async Task CheckForUpdate(bool quiet) {
    try {
      _update = await Updater.Check(CancellationToken.None);
      UpdateButton.Content =
        _update == null ? "Check for updates" : $"Update to {_update.Version}";
      if (!quiet && _update == null) {
        MessageBox.Show(this, $"Version {Updater.Current} is the newest.", "CruxDesk");
      }
    } catch (Exception e) {
      if (!quiet) {
        Warn("Could not check for updates: " + e.Message);
      }
    }
  }

  async Task UpdateClicked() {
    if (_update == null) {
      await CheckForUpdate(quiet: false);
      return;
    }
    if (!Updater.CanInstall(App.Root, AppContext.BaseDirectory)) {
      ShowText(
        "Update available",
        $"Version {_update.Version} is out: {_update.Page}"
          + $"\n\nThis copy was built from source, so it does not replace itself. "
          + $"Pull the code and build again."
      );
      return;
    }
    if (_busy != null || _loading != null) {
      Warn("Wait for the model to finish first.");
      return;
    }
    if (
      !Confirm(
        $"Download version {_update.Version} ({_update.Size / 1e6:0}"
          + $" MB), then close and reopen CruxDesk? Chats and profiles are kept. A "
          + $"loaded model is unloaded."
      )
    ) {
      return;
    }
    UpdateButton.IsEnabled = false;
    try {
      long total = _update.Size;
      var shown = DateTime.MinValue;
      string from = await Updater.Fetch(
        _update,
        n => {
          if ((DateTime.UtcNow - shown).TotalMilliseconds < 300) {
            return;
          }
          shown = DateTime.UtcNow;
          Dispatcher.BeginInvoke(() => UpdateButton.Content = $"Downloading {100 * n / total}%");
        },
        CancellationToken.None
      );
      if (_busy != null || _loading != null) {
        throw new Exception("the model is busy. Press Update again when it has finished.");
      }
      Updater.Install(from, App.Root);
      Close();
    } catch (Exception e) {
      Warn("Update failed: " + e.Message);
      UpdateButton.IsEnabled = true;
      UpdateButton.Content = $"Update to {_update.Version}";
    }
  }

  void StartChat() {
    var empty = _chats.FirstOrDefault(c => c.Messages.Count == 0);
    if (empty == null) {
      _chats.Insert(0, empty = new Chat());
    }
    _chat = empty;
    ListChats();
    RenderChat();
    Input.Focus();
  }

  void ListChats() {
    _filling = true;
    ChatList.Items.Clear();
    foreach (var c in _chats) {
      var item = new ListBoxItem { Content = ChatRowFor(c), Tag = c };
      ChatList.Items.Add(item);
      if (c == _chat) {
        ChatList.SelectedItem = item;
      }
    }
    _filling = false;
  }

  DockPanel ChatRowFor(Chat c) {
    var row = new DockPanel { Width = 200 };
    var del = new Button {
      Content = "\uE711",
      FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
      FontSize = 10,
      Padding = new Thickness(6, 0, 6, 0),
      MinHeight = 0,
      Background = Brushes.Transparent,
      BorderThickness = new Thickness(0),
      ToolTip = "Delete this chat",
    };
    del.Click += (_, _) => DeleteChat(c);
    DockPanel.SetDock(del, Dock.Right);
    row.Children.Add(del);
    row.Children.Add(
      new TextBlock {
        Text = c.Title,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
      }
    );
    return row;
  }

  void DeleteChat(Chat c) {
    if (_launching) {
      Notice("Press Stop first.");
      return;
    }
    if (
      c.Messages.Count > 0
      && !Confirm($"Delete the chat \"{c.Title}\"? It is removed from this computer.")
    ) {
      return;
    }
    _chats.Remove(c);
    try {
      Resume.DeleteChat(_slotDir, c.Id);
    } catch { }
    if (_chats.Count == 0) {
      _chats.Add(new Chat());
    }
    if (_chat == c) {
      _chat = _chats[0];
    }
    SaveChats();
    ListChats();
    RenderChat();
  }

  void RenderChat() {
    Messages.Children.Clear();
    if (_chat.Messages.Count == 0) {
      Messages.Children.Add(Logo(64));
      Messages.Children.Add(Text("New chat", "T1", 30));
      Messages.Children.Add(
        Text(
          "Runs on this computer. Your chats are not sent anywhere. "
            + (
              _values["model"].Trim() == "" && Engines.Of(_values) != Family.External
                ? "First click Models in the sidebar to pick or download a model, then "
                  + "press Load model."
                : "Press Load model, then type below."
            ),
          "T2"
        )
      );
    }
    foreach (var m in _chat.Messages) {
      Messages.Children.Add(Bubble(m));
      Messages.Children.Add(Actions(_chat, m));
    }
    if (_runChat == _chat && _runLive != null) {
      Messages.Children.Add(_runLive);
      Messages.Children.Add(_runStatus);
    }
    Scroll.ScrollToEnd();
  }

  FrameworkElement Bubble(Msg m) {
    var p = new StackPanel();
    if (m.Role == "user") {
      foreach (var f in m.Files ?? new()) {
        p.Children.Add(
          Text(
            f.Image != null
              ? $"Image: {f.Name}"
              : $"Attached: {f.Name} ({f.Text.Length:N0} characters)",
            "T3",
            12
          )
        );
      }
      p.Children.Add(Selectable(m.Content));
      if (_waiting.Contains(m)) {
        p.Children.Add(Text("Waiting for the earlier reply to finish…", "T3", 12));
      }
      var b = Box(p, "Raised");
      b.HorizontalAlignment = HorizontalAlignment.Right;
      b.MaxWidth = 620;
      return b;
    }
    if (!string.IsNullOrEmpty(m.Thinking)) {
      p.Children.Add(
        new Expander { Header = "Thinking", Content = Selectable(m.Thinking, "T2") }
      );
    }
    if (!string.IsNullOrEmpty(m.Content)) {
      p.Children.Add(Markdown.View(m.Content));
    }
    if (!string.IsNullOrEmpty(m.Note)) {
      p.Children.Add(Text(m.Note, "T3", 12));
    }
    p.Margin = new Thickness(0, 8, 0, 2);
    return p;
  }

  FrameworkElement Actions(Chat c, Msg m) {
    var row = new StackPanel {
      Orientation = Orientation.Horizontal,
      HorizontalAlignment =
        m.Role == "user" ? HorizontalAlignment.Right : HorizontalAlignment.Left,
      Margin = new Thickness(0, 0, 0, 8),
    };
    void Add(string label, string tip, Action click) {
      var b = new Button {
        Content = label,
        ToolTip = tip,
        FontSize = 12,
        Padding = new Thickness(6, 1, 6, 1),
        MinHeight = 0,
        Background = Brushes.Transparent,
        BorderThickness = new Thickness(0),
      };
      b.SetResourceReference(ForegroundProperty, "T3");
      b.Click += (_, _) => {
        if (_launching && label != "Copy") {
          Notice("Press Stop first.");
          return;
        }
        click();
      };
      row.Children.Add(b);
    }
    Add("Copy", "Copy the text", () => Clipboard.SetText(m.Content ?? ""));
    if (m.Role == "user") {
      Add("Edit", "Change this message in a copy of the chat. The original stays.", () => {
        Branch(c, c.Messages.IndexOf(m));
        Input.Text = m.Content;
        _pending.Clear();
        _pending.AddRange(m.Files ?? new());
        ShowAttachments();
        Input.Focus();
      });
    } else {
      if (m == c.Messages[^1] && c.Messages.Count > 1) {
        Add("Regenerate", "Replace this reply with a new one", async () =>
          await Send(regenerate: true)
        );
      }
      Add("Branch", "Continue from here in a new chat", () =>
        Branch(c, c.Messages.IndexOf(m) + 1)
      );
    }
    return row;
  }

  void Branch(Chat from, int count) {
    var copy = new Chat {
      Title = from.Title + " (branch)",
      Messages = JsonSerializer.Deserialize<List<Msg>>(
        JsonSerializer.Serialize(from.Messages.Take(count))
      ),
    };
    _chats.Insert(0, copy);
    _chat = copy;
    SaveChats();
    ListChats();
    RenderChat();
  }

  void Attach(IEnumerable<string> files) {
    foreach (string f in files) {
      if (!File.Exists(f)) {
        continue;
      }
      string name = Path.GetFileName(f);
      string ext = Path.GetExtension(f).ToLowerInvariant();
      try {
        if (Docs.ImageTypes.Contains(ext)) {
          if (_values["mmproj"] == "") {
            throw new Exception(
              "images need a vision model and its mmproj file (Settings > Documents, "
                + "images and tools)."
            );
          }
          if (new FileInfo(f).Length > 8_000_000) {
            throw new Exception("the image is over 8 MB.");
          }
          _pending.Add(
            new Attachment {
              Name = name,
              Text = "",
              Image =
                $"data:image/{(ext == ".png" ? "png" : "jpeg")};base64,"
                + $"{Convert.ToBase64String(File.ReadAllBytes(f))}",
            }
          );
          continue;
        }
        if (new FileInfo(f).Length > 20_000_000) {
          throw new Exception("it is over 20 MB.");
        }
        string text = Docs.Extract(f);
        if (text.Length > 2_000_000) {
          throw new Exception("it holds far more text than the model can read at once.");
        }
        _pending.Add(new Attachment { Name = name, Text = text });
      } catch (Exception e) {
        Warn($"{name}: {e.Message}");
      }
    }
    ShowAttachments();
  }

  void ShowAttachments() {
    Attachments.Children.Clear();
    foreach (var a in _pending.ToList()) {
      var b = new Button {
        Content = $"{a.Name}  ✕",
        Margin = new Thickness(0, 0, 6, 6),
        ToolTip = "Remove",
      };
      b.Click += (_, _) => {
        _pending.Remove(a);
        ShowAttachments();
      };
      Attachments.Children.Add(b);
    }
  }

  void OpenEngineFinder() => new EngineWindow(App.Root, UseEngine) { Owner = this }.ShowDialog();

  void UseEngine(EngineChoice c) {
    if (_engine.Status != Engine.State.Off) {
      Warn("Unload the model first, then choose another engine.");
      return;
    }
    if (c.Kind is "cruxvk" or "llamacpp") {
      bool bundled = string.Equals(
        Path.GetFullPath(c.Folder),
        Path.GetFullPath(Path.Combine(App.Root, "engine")),
        StringComparison.OrdinalIgnoreCase
      );
      _values["engineKind"] = c.Kind;
      _values["engineDir"] = bundled ? "" : c.Folder;
    } else {
      _values["engineKind"] = "external";
      _values["serverUrl"] = c.Url;
      _values["remoteModel"] = "";
    }
    FillSettings();
    SavePrefs();
    UpdateStatus();
  }

  Dictionary<string, string> ProfileValues(string name) =>
    _saved.TryGetValue(name, out var mine)
      ? Merge(mine)
      : Settings.BuiltIn.Where(b => b.Name == name).Select(b => Merge(b.Values)).FirstOrDefault();

  HotPlan Plan() =>
    _values.GetValueOrDefault("hsOn") != "true"
      ? new(false, _values, new(), new())
      : HotSwitch.Resolve(_values, ProfileValues, HotSwitch.Supported, Limits.From(_values));

  Dictionary<string, string> Effective() =>
    Plan() is { Active: true, Problems.Count: 0 } p ? new(p.Values) : new(_values);

  void ProbeEngine() {
    string exe = Path.Combine(_engineDir, "llama-server.exe");
    if (Engines.Of(_values) != Family.Crux || !File.Exists(exe)) {
      return;
    }
    string stamp = exe + File.GetLastWriteTimeUtc(exe).Ticks;
    if (stamp == _probedEngine) {
      return;
    }
    _probedEngine = stamp;
    _ = Task.Run(() => Engines.Probe(exe)).ContinueWith(_ => Dispatcher.BeginInvoke(ApplyEngine));
  }

  async Task<bool> LoadModel() {
    if (_loading != null) {
      return false;
    }
    _loading = new CancellationTokenSource();
    Warning.Visibility = Visibility.Collapsed;
    UpdateStatus();
    try {
      return await StartPlanned();
    } catch (Exception e) {
      _engine.Stop();
      Warn("Could not load the model: " + e.Message);
      return false;
    } finally {
      _loading = null;
      UpdateStatus();
    }
  }

  async Task<bool> StartPlanned() {
    if (
      _values.GetValueOrDefault("hsOn") == "true"
      && Engines.Of(_values) == Family.Crux
      && File.Exists(Path.Combine(_engineDir, "llama-server.exe"))
    ) {
      await Task.Run(() => Engines.Probe(Path.Combine(_engineDir, "llama-server.exe")));
    }
    var plan = Plan();
    if (plan.Problems.Count > 0) {
      Warn(string.Join("\n", plan.Problems));
      return false;
    }
    if (plan.Active && plan.Ignored.Count > 0 && !AcceptIgnored(plan.Ignored)) {
      return false;
    }
    var problems = await _engine.Start(
      _engineDir,
      plan.Active ? new(plan.Values) : new(_values),
      _slotDir,
      _loading.Token
    );
    bool noEngine = problems.Any(x => x.StartsWith("No llama-server.exe"));
    if (noEngine && !_loading.IsCancellationRequested && OfferEngineSearch()) {
      _ = Dispatcher.BeginInvoke(OpenEngineFinder);
      return false;
    }
    bool loaded = problems.Count == 0;
    if (!loaded && plan.Active && !_loading.IsCancellationRequested) {
      problems.Add(
        "Hot switch is on. If the Preload profile does not fit in graphics "
          + "memory, lower its batch size or turn hot switch off."
      );
    }
    if (!loaded && !_loading.IsCancellationRequested) {
      Warn(string.Join("\n", problems));
    }
    return loaded;
  }

  bool AcceptIgnored(IEnumerable<string> ignored) {
    return MessageBox.Show(
        this,
        "Hot switch: these Preload profile settings are fixed when the engine "
          + "starts, so they will not be used:\n\n"
          + string.Join("\n", ignored)
          + "\n\nLoad anyway?",
        "CruxDesk",
        MessageBoxButton.OKCancel,
        MessageBoxImage.Information
      ) == MessageBoxResult.OK;
  }

  bool OfferEngineSearch() {
    return MessageBox.Show(
        this,
        "No engine was found in " + _engineDir + ".\n\nLook for engines on this PC?",
        "CruxDesk",
        MessageBoxButton.YesNo,
        MessageBoxImage.Question
      ) == MessageBoxResult.Yes;
  }

  bool NeedsReload() {
    return _engine.Status == Engine.State.Ready
      && _engine.Signature != Engine.SignatureFor(Effective(), _engineDir, _slotDir);
  }

  async Task Send(bool regenerate = false, (Chat Chat, Msg User)? queued = null) {
    if (_launching && queued == null) {
      QueueMessage(regenerate);
      return;
    }
    _launching = true;
    try {
      await SendCore(regenerate, queued);
    } finally {
      _launching = false;
    }
    if (_queue.Count > 0) {
      var next = _queue.Dequeue();
      _waiting.Remove(next.User);
      await Send(false, next);
    }
  }

  void QueueMessage(bool regenerate) {
    if (regenerate) {
      Notice("Press Stop first.");
      return;
    }
    string text = Input.Text.Trim();
    if (text == "" && _pending.Count == 0) {
      return;
    }
    var c = _chat;
    if (c == _runChat || _queue.Any(q => q.Chat == c)) {
      Notice(
        "This chat is still waiting for its reply. Start a new chat to ask "
          + "something else meanwhile."
      );
      return;
    }
    var bad = Settings.Validate(_values);
    if (bad.Count > 0) {
      Warn(string.Join("\n", bad));
      return;
    }
    var user = NewUserMessage(text);
    c.Messages.Add(user);
    if (c.Title == "New chat") {
      c.Title = text.Length > 0 ? text[..Math.Min(40, text.Length)] : user.Files[0].Name;
    }
    _waiting.Add(user);
    _queue.Enqueue((c, user));
    Input.Text = "";
    _pending.Clear();
    ShowAttachments();
    SaveChats();
    ListChats();
    RenderChat();
  }

  async Task SendCore(bool regenerate, (Chat Chat, Msg User)? queued) {
    string text = queued != null ? queued.Value.User.Content : Input.Text.Trim();
    if (queued == null && !regenerate && text == "" && _pending.Count == 0) {
      return;
    }
    if (!await ReadyToSend(queued)) {
      return;
    }

    var turn = new Turn {
      Chat = queued?.Chat ?? _chat,
      Regenerate = regenerate,
      Queued = queued != null,
    };
    if (regenerate && !TakeBackLastAnswer(turn)) {
      return;
    }
    turn.User =
      regenerate ? turn.Chat.Messages[^1]
      : queued != null ? queued.Value.User
      : NewUserMessage(text);
    BeginTurn(turn, text);
    long hits = _engine.Hits;
    long misses = _engine.Misses;
    try {
      await Answer(turn);
    } catch (OperationCanceledException) {
      turn.Reply.Note += "Stopped.";
      _slotOwner = null;
    } catch (Exception e) {
      turn.Reply.Note +=
        _engine.Status == Engine.State.Off && _engine.StopReason is { Length: > 0 } why
          ? why
          : e.Message;
      _slotOwner = null;
    }
    KeepReply(turn);
    ShowExpertHits(_engine.Hits - hits, _engine.Misses - misses);
    EndTurn(turn);
  }

  async Task<bool> ReadyToSend((Chat Chat, Msg User)? queued) {
    var problems = Settings.Validate(_values);
    if (problems.Count > 0) {
      Warn(string.Join("\n", problems));
      Unsend(queued, problems[0]);
      return false;
    }
    if (_engine.Status != Engine.State.Off && !NeedsReload()) {
      return true;
    }
    if (!On("autoLoad")) {
      string why =
        _engine.Status == Engine.State.Off
          ? "The model is not loaded. Press Load model, then send your message " + "again."
          : "Settings changed since the model was loaded. Press Unload model, then "
            + "Load model, then send your message again.";
      Warn(why);
      Unsend(queued, why);
      return false;
    }
    if (!await LoadModel()) {
      Unsend(queued, "the model could not be loaded.");
      return false;
    }
    return true;
  }

  void Unsend((Chat Chat, Msg User)? queued, string why) {
    if (queued == null) {
      return;
    }
    var (chat, message) = queued.Value;
    chat.Messages.Remove(message);
    SaveChats();
    ListChats();
    if (_chat == chat) {
      RenderChat();
    }
    Notice($"A queued message in \"{chat.Title}\" was not sent and was removed: " + $"{why}");
  }

  bool TakeBackLastAnswer(Turn turn) {
    var messages = turn.Chat.Messages;
    if (messages.Count < 2 || messages[^1].Role != "assistant") {
      return false;
    }
    turn.Old = messages[^1];
    messages.Remove(turn.Old);
    _slotOwner = null;
    return true;
  }

  Msg NewUserMessage(string text) {
    return new Msg {
      Role = "user",
      Content = text,
      Files =
        _pending.Count > 0
          ? _pending
            .Select(a =>
              On("compress") && a.Image == null
                ? new Attachment { Name = a.Name, Text = Compressor.Compress(a.Text) }
                : a
            )
            .ToList()
          : null,
    };
  }

  void BeginTurn(Turn turn, string text) {
    var chat = turn.Chat;
    turn.Values = Effective();
    if (!turn.Regenerate && !turn.Queued) {
      chat.Messages.Add(turn.User);
    }
    if (chat.Title == "New chat") {
      chat.Title = text.Length > 0 ? text[..Math.Min(40, text.Length)] : turn.User.Files[0].Name;
    }
    turn.Live = Selectable("");
    turn.Status = Text("Working on it…", "T3", 12);
    _runChat = chat;
    _runLive = turn.Live;
    _runStatus = turn.Status;
    ListChats();
    if (_chat == chat) {
      RenderChat();
    }
    _busy = new CancellationTokenSource();
    SetBusy(true);
    turn.Cancel = _busy.Token;
    _writeSpeed = 0;
    _readSeconds = _writeSpeed;
    _meter.Begin(_clock.Elapsed.TotalSeconds);
  }

  async Task Answer(Turn turn) {
    var v = turn.Values;
    turn.Tools =
      v["tools"] == "true"
        ? new Tools(v["toolsFolder"], Path.Combine(App.Data, "tools-audit.log"), Approve)
        : null;
    await SearchFolder(turn);
    BuildMessages(turn);
    if (turn.Images > 0 && v["mmproj"] == "" && Engines.Launches(_engine.Family)) {
      throw new Exception("This chat has images, so it needs the image support file (mmproj).");
    }
    turn.Think = v["thinking"] == "true";
    int ctx = int.TryParse(v["ctx"], out int x) && x > 0 ? x : int.MaxValue;
    var tokens = await FitToContext(turn, ctx);
    int used = tokens.Count + 1500 * turn.Images;
    if (used + 256 > ctx) {
      throw new Exception(
        $"This is too long: {used:N0} tokens, and the context holds {ctx:N0}"
          + $". Start a new chat, attach less, or raise the context size."
      );
    }
    Accept(turn);

    if (!await ResumeDocument(turn, tokens)) {
      await RestoreSnapshot(turn, tokens);
    }
    await StreamSteps(turn, RequestBody(turn, ctx, used));
    await SaveSnapshot(turn);
    _slotOwner = turn.Chat.Id;
  }

  async Task SearchFolder(Turn turn) {
    var v = turn.Values;
    var user = turn.User;
    if (turn.Regenerate || v["searchFolder"] == "" || user.Content == "") {
      return;
    }
    turn.Status.Text = "Searching your folder";
    var found = await Task.Run(
      () =>
        Docs.Search(
          v["searchFolder"],
          user.Content,
          int.TryParse(v["searchTop"], out int top) ? Math.Clamp(top, 1, 20) : 5
        ),
      turn.Cancel
    );
    if (found.Count > 0) {
      user.Files = (user.Files ?? new())
        .Concat(found.Select(h => new Attachment { Name = h.Name + " (found)", Text = h.Text }))
        .ToList();
    }
  }

  void BuildMessages(Turn turn) {
    var c = turn.Chat;
    bool summarize = turn.Values["summarize"] == "true";
    turn.Messages.Clear();
    turn.Images = 0;
    int skip = SmartContext.Skip(c, summarize);
    string system = string.Join(
      "\n\n",
      new[] {
        turn.Values["system"].Trim(),
        turn.Tools?.Note,
        skip > 0 ? "Summary of the earlier conversation:\n" + c.Summary : null,
      }.Where(x => !string.IsNullOrEmpty(x))
    );
    if (system != "") {
      turn.Messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });
    }
    foreach (var m in c.Messages.Skip(skip).Where(m => m.Role == "user" || m.Content.Length > 0)) {
      turn.Messages.Add(ChatMessage(turn, m));
    }
  }

  static JsonObject ChatMessage(Turn turn, Msg m) {
    string words =
      string.Concat(
        (m.Files ?? new())
          .Where(f => f.Image == null)
          .Select(f => $"<document name=\"{f.Name}\">\n{f.Text}\n</document>\n\n")
      ) + m.Content;
    var pictures = (m.Files ?? new()).Where(f => f.Image != null).ToList();
    turn.Images += pictures.Count;
    JsonNode content =
      pictures.Count == 0
        ? words
        : new JsonArray(
          pictures
            .Select(f =>
              (JsonNode)
                new JsonObject {
                  ["type"] = "image_url",
                  ["image_url"] = new JsonObject { ["url"] = f.Image },
                }
            )
            .Append(new JsonObject { ["type"] = "text", ["text"] = words })
            .ToArray()
        );
    return new JsonObject { ["role"] = m.Role, ["content"] = content };
  }

  async Task<List<int>> CountTokens(Turn turn) {
    var countable = (JsonArray)turn.Messages.DeepClone();
    foreach (var m in countable) {
      if (m["content"] is JsonArray parts) {
        m["content"] = (string)parts[^1]["text"];
      }
    }
    return await _engine.Tokens(countable, turn.Think, turn.Cancel);
  }

  async Task<List<int>> FitToContext(Turn turn, int ctx) {
    var c = turn.Chat;
    var tokens = await CountTokens(turn);
    int cut = SmartContext.Cut(c.Messages);
    bool nearlyFull = tokens.Count + 1500 * turn.Images > ctx / 4 * 3;
    if (turn.Values["summarize"] != "true" || !nearlyFull || cut <= c.Summarized) {
      return tokens;
    }
    turn.Status.Text = "Summarizing older messages";
    c.Summary = await SmartContext.Summarize(
      _engine,
      c.Messages.Take(cut).Skip(c.Summarized),
      c.Summary,
      ctx,
      turn.Cancel
    );
    c.Summarized = cut;
    _slotOwner = null;
    BuildMessages(turn);
    tokens = await CountTokens(turn);
    turn.Reply.Note += "Older messages were summarized to fit. ";
    return tokens;
  }

  void Accept(Turn turn) {
    turn.Accepted = true;
    if (!turn.Regenerate && !turn.Queued) {
      Input.Text = "";
      _pending.Clear();
      ShowAttachments();
    }
  }

  async Task<bool> ResumeDocument(Turn turn, List<int> tokens) {
    var v = turn.Values;
    if (
      v["resumeDocs"] != "true"
      || !Engines.HasSlots(_engine.Family)
      || turn.Images > 0
      || turn.Tools != null
      || v["searchFolder"] != ""
      || tokens.Count < Resume.MinTokens
      || Resume.DocumentsOnly(turn.Messages) is not { } documents
    ) {
      return false;
    }
    try {
      var start = await _engine.Tokens(documents, turn.Think, turn.Cancel);
      var request = new ResumeRequest(
        _slotDir,
        Resume.Key(_engine.Signature),
        tokens,
        Resume.SharedStart(tokens, start),
        SnapshotBudget(v),
        turn.Chat.Id,
        turn.Chat.Title,
        _slotOwner == turn.Chat.Id,
        turn.User.Files != null
      );
      _resume ??= new Resume(_engine.Post);
      var outcome = await _resume.Open(request, s => turn.Status.Text = s, turn.Cancel);
      turn.Reply.Note += ResumeNote(outcome);
      Snapshots.Prune(_slotDir, request.BudgetGiB);
      return outcome.Result != ResumeResult.NotUsed;
    } catch (Exception e) when (e is not OperationCanceledException) {
      turn.Reply.Note += "Resume skipped: " + e.Message + ". ";
      return false;
    }
  }

  static string ResumeNote(ResumeOutcome o) =>
    o.Result switch {
      ResumeResult.Restored => "Reopened the document from a saved state (experimental). ",
      ResumeResult.Saved =>
        $"Saved this document for next time: {SavedStatesWindow.Size(o.Bytes)} "
          + "on this PC, including its text. ",
      ResumeResult.NotSaved => $"The document was not saved for next time: {o.Why}. ",
      ResumeResult.Reread => $"The saved document could not be used ({o.Why}), so it was read "
        + "again. ",
      ResumeResult.Rejected =>
        "A saved state did not give the same result after reopening, so the "
          + "document was read again. Resume is off for these engine settings "
          + "until you restart the "
          + "app. ",
      _ => "",
    };

  static double SnapshotBudget(Dictionary<string, string> v) =>
    double.TryParse(
      v["snapshotGiB"],
      System.Globalization.CultureInfo.InvariantCulture,
      out double limit
    )
      ? limit
      : 6;

  async Task RestoreSnapshot(Turn turn, List<int> tokens) {
    var v = turn.Values;
    var c = turn.Chat;
    string identity = Snapshots.Identity(v);
    string chatFile = Snapshots.ChatFile(identity, c.Id);
    try {
      if (
        Engines.HasSlots(_engine.Family)
        && int.TryParse(v["chunk"], out int chunk)
        && chunk > 0
        && turn.User.Files != null
        && turn.Images == 0
      ) {
        await Snapshots.Prefill(
          _engine,
          _slotDir,
          identity,
          tokens,
          chunk,
          s => turn.Status.Text = s,
          turn.Cancel
        );
      } else if (
        Engines.HasSlots(_engine.Family)
        && v["chatSnapshot"] == "true"
        && _slotOwner != c.Id
        && File.Exists(Path.Combine(_slotDir, chatFile))
      ) {
        turn.Status.Text = "Restoring this chat";
        await Snapshots.Slot(_engine, "restore", chatFile, turn.Cancel);
      }
    } catch (Exception e) when (e is not OperationCanceledException) {
      turn.Reply.Note = "Snapshot skipped: " + e.Message + ". ";
    }
  }

  static JsonObject RequestBody(Turn turn, int ctx, int used) {
    var v = turn.Values;
    int room = ctx == int.MaxValue ? -1 : ctx - used;
    if (int.TryParse(v["maxTokens"], out int max) && max > 0) {
      room = room < 0 ? max : Math.Min(room, max);
    }
    var body = new JsonObject {
      ["messages"] = turn.Messages.DeepClone(),
      ["stream"] = true,
      ["cache_prompt"] = true,
      ["timings_per_token"] = true,
      ["return_progress"] = true,
      ["max_tokens"] = room,
      ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = turn.Think },
    };
    if (v["jsonSchema"].Trim() != "") {
      body["response_format"] = new JsonObject {
        ["type"] = "json_schema",
        ["json_schema"] = new JsonObject {
          ["name"] = "reply",
          ["schema"] = JsonNode.Parse(v["jsonSchema"]),
        },
      };
    }
    if (v["grammar"].Trim() != "") {
      body["grammar"] = v["grammar"];
    }
    Settings.Request(v, body);
    return body;
  }

  async Task StreamSteps(Turn turn, JsonObject body) {
    turn.Status.Text = "Reading your message…";
    bool denied = false;
    for (int step = 0; step < 8; step++) {
      var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Args)>();
      int before = turn.Content.Length;
      body["messages"] = turn.Messages.DeepClone();
      if (turn.Tools != null && !denied) {
        body["tools"] = Tools.Definitions();
      } else {
        body.Remove("tools");
      }
      int current = step;
      await _engine.Stream(body, j => OnDelta(turn, j, current, calls), turn.Cancel);
      if (calls.Count == 0 || turn.Tools == null || denied) {
        return;
      }
      turn.Messages.Add(ToolRequest(turn, before, calls));
      denied = await RunTools(turn, calls, denied);
      if (step == 7) {
        turn.Reply.Note += "Stopped: too many tool steps in one answer. ";
      } else if (
        int.TryParse(turn.Values["ctx"], out int limit)
        && (await _engine.Tokens(turn.Messages, turn.Think, turn.Cancel)).Count + 256 > limit
      ) {
        throw new Exception(
          "The tool results filled the context. Start a new chat or raise the " + "context size."
        );
      }
    }
  }

  void OnDelta(
    Turn turn,
    JsonNode j,
    int step,
    SortedDictionary<int, (string Id, string Name, StringBuilder Args)> calls
  ) {
    if (j["prompt_progress"] is { } progress) {
      turn.Status.Text =
        $"Reading: {(long)progress["processed"]:N0} of " + $"{(long)progress["total"]:N0} tokens";
    }
    var d = j["choices"]?.AsArray().FirstOrDefault()?["delta"];
    string piece = (string)d?["content"];
    string thought = (string)d?["reasoning_content"];
    if (piece != null) {
      turn.Content.Append(piece);
    }
    if (thought != null) {
      turn.Thinking.Append(thought);
    }
    if (j["timings"] is { } t) {
      Timings(t);
    }
    bool wrote = piece != null || thought != null;
    if (wrote) {
      _meter.Piece(_clock.Elapsed.TotalSeconds);
    }
    foreach (var tc in d?["tool_calls"]?.AsArray() ?? new JsonArray()) {
      CollectToolCall(tc, step, calls);
    }
    if (wrote && (DateTime.UtcNow - turn.Drawn).TotalMilliseconds > 100) {
      DrawReply(turn);
    }
  }

  static void CollectToolCall(
    JsonNode tc,
    int step,
    SortedDictionary<int, (string Id, string Name, StringBuilder Args)> calls
  ) {
    int index = (int?)tc["index"] ?? 0;
    if (!calls.TryGetValue(index, out var call)) {
      call = ($"call_{step}_{index}", "", new StringBuilder());
    }
    if ((string)tc["id"] is { Length: > 0 } id) {
      call.Id = id;
    }
    if ((string)tc["function"]?["name"] is { Length: > 0 } name) {
      call.Name = name;
    }
    call.Args.Append((string)tc["function"]?["arguments"]);
    calls[index] = call;
  }

  void DrawReply(Turn turn) {
    turn.Drawn = DateTime.UtcNow;
    bool stick = Scroll.ScrollableHeight - Scroll.VerticalOffset < 140;
    bool answering = turn.Content.Length > 0;
    turn.Live.Text = answering ? turn.Content.ToString() : turn.Thinking.ToString();
    turn.Status.Text = answering ? "Answering" : "Thinking";
    if (stick) {
      Scroll.ScrollToEnd();
    }
  }

  static JsonObject ToolRequest(
    Turn turn,
    int before,
    SortedDictionary<int, (string Id, string Name, StringBuilder Args)> calls
  ) {
    var requested = calls.Values.Select(k =>
      (JsonNode)
        new JsonObject {
          ["id"] = k.Id,
          ["type"] = "function",
          ["function"] = new JsonObject { ["name"] = k.Name, ["arguments"] = k.Args.ToString() },
        }
    );
    return new JsonObject {
      ["role"] = "assistant",
      ["content"] = turn.Content.ToString(before, turn.Content.Length - before),
      ["tool_calls"] = new JsonArray(requested.ToArray()),
    };
  }

  static async Task<bool> RunTools(
    Turn turn,
    SortedDictionary<int, (string Id, string Name, StringBuilder Args)> calls,
    bool denied
  ) {
    foreach (var call in calls.Values) {
      turn.Status.Text = "Using " + call.Name;
      var (result, label, no) = denied
        ? ("Not run: the user denied an earlier action.", call.Name, true)
        : await turn.Tools.Run(call.Name, call.Args.ToString(), turn.Cancel);
      denied |= no;
      turn.Content.Append($"\n\n`[{(no ? "denied" : "tool")}] {label.Replace('`', '\'')}`\n\n");
      turn.Messages.Add(
        new JsonObject {
          ["role"] = "tool",
          ["tool_call_id"] = call.Id,
          ["content"] = result,
        }
      );
    }
    return denied;
  }

  async Task SaveSnapshot(Turn turn) {
    var v = turn.Values;
    if (!Engines.HasSlots(_engine.Family) || v["chatSnapshot"] != "true") {
      return;
    }
    try {
      turn.Status.Text = "Saving a snapshot";
      string file = Snapshots.ChatFile(Snapshots.Identity(v), turn.Chat.Id);
      await Snapshots.Slot(_engine, "save", file, turn.Cancel);
      Snapshots.Prune(_slotDir, SnapshotBudget(v));
    } catch (Exception e) when (e is not OperationCanceledException) {
      turn.Reply.Note = "Snapshot not saved: " + e.Message + ". ";
    }
  }

  void KeepReply(Turn turn) {
    var reply = turn.Reply;
    var messages = turn.Chat.Messages;
    reply.Content = turn.Content.ToString();
    reply.Thinking = turn.Thinking.Length > 0 ? turn.Thinking.ToString() : null;
    if (reply.Content == "" && string.IsNullOrEmpty(reply.Note)) {
      reply.Note = "The model did not send an answer. Try again.";
    }
    if (turn.Old != null && turn.Content.Length == 0) {
      messages.Add(turn.Old);
      if (reply.Note != "Stopped.") {
        Warn(reply.Note);
      }
    } else if (turn.Accepted || turn.Content.Length > 0) {
      messages.Add(reply);
    } else {
      messages.Remove(turn.User);
      if (!string.IsNullOrEmpty(reply.Note) && reply.Note != "Stopped.") {
        Warn(reply.Note);
      }
    }
  }

  void ShowExpertHits(long hits, long misses) {
    if (hits + misses > 0) {
      _stats["expert"].Text = $"{100.0 * hits / (hits + misses):0.0}%";
    }
  }

  void EndTurn(Turn turn) {
    _meter.End(_clock.Elapsed.TotalSeconds, _readSeconds, _writeSpeed);
    _busy.Dispose();
    _busy = null;
    _runChat = null;
    _runLive = null;
    _runStatus = null;
    SetBusy(false);
    SaveChats();
    ListChats();
    if (_chat == turn.Chat) {
      RenderChat();
      Input.Focus();
    }
  }

  void Timings(JsonNode t) {
    double N(string k) => t[k] is { } x ? (double)x : 0;
    if (N("predicted_per_second") > 0) {
      _meter.Now = N("predicted_per_second");
      _writeSpeed = _meter.Now;
      _stats["tps"].Text = $"{_writeSpeed:0.0}";
    }
    if (N("prompt_ms") > 0) {
      _readSeconds = N("prompt_ms") / 1000;
      _stats["prefill"].Text = $"{_readSeconds:0.00} s";
    }
    double total = N("cache_n") + N("prompt_n");
    if (total > 0) {
      _stats["cache"].Text = $"{100 * N("cache_n") / total:0}%";
    }
  }

  void UpdateMemory() {
    var m = Memory.Read();
    _stats["ram"].Text = $"{m.FreeGiB:0.0} / {m.TotalGiB:0} GB";
    _stats["ram"]
      .SetResourceReference(TextBlock.ForegroundProperty, m.FreeGiB < 2 ? "Neg" : "T1");
    _stats["vram"].Text =
      m.VramGiB < 0 ? "unknown"
      : Specs.VramGiB > 0 ? $"{m.VramGiB:0.00} / {Specs.VramGiB:0.#} GB"
      : $"{m.VramGiB:0.00} GB";
    if (!On("cacheStats")) {
      _stats["expert"].Text = "off";
    }
  }

  void UpdateStatus() {
    var s = _engine.Status;
    StatusText.Text =
      _loading != null ? "Loading the model…"
      : s == Engine.State.Off ? "Model not loaded"
      : _busy != null ? "Answering"
      : NeedsReload() ? "Loaded. Settings changed, restart on next message"
      : "Ready";
    Lamp.SetResourceReference(
      Shape.FillProperty,
      _loading != null || _busy != null ? "Accent"
        : s == Engine.State.Ready ? "Pos"
        : "T3"
    );
    LoadButton.Content =
      _loading != null ? "Cancel loading"
      : s == Engine.State.Off ? "Load model"
      : "Unload model";
  }

  void SetBusy(bool b) {
    SendButton.Content = b ? "Queue" : "Send";
    StopButton.Visibility = b ? Visibility.Visible : Visibility.Collapsed;
    UpdateStatus();
  }

  static Dictionary<string, string> Merge(Dictionary<string, string> over) {
    var d = Settings.Defaults();
    foreach (var p in over) {
      if (d.ContainsKey(p.Key) && p.Value != null) {
        d[p.Key] = p.Value;
      }
    }
    return d;
  }

  Dictionary<string, string> WithModel(Dictionary<string, string> over) {
    var d = Merge(over);
    if (d["model"] == "" && _values != null) {
      d["model"] = _values["model"];
    }
    return d;
  }

  static string TabOf(string group) =>
    _tabMap.FirstOrDefault(t => t.Groups.Contains(group)).Tab ?? "More";

  StackPanel PanelFor(string group) {
    string tab = TabOf(group);
    if (!_tabPanels.TryGetValue(tab, out var panel)) {
      panel = new StackPanel { Margin = new Thickness(8, 8, 8, 24) };
      _tabPanels[tab] = panel;
      var item = new TabItem {
        Header = tab,
        Content = new ScrollViewer {
          Content = panel,
          VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        },
      };
      _tabItems[tab] = item;
      SettingsTabs.Items.Add(item);
    }
    return panel;
  }

  void UpdateTabs() {
    foreach (var (tab, item) in _tabItems) {
      item.Visibility = _groups.Any(g =>
        TabOf(g.Key) == tab && g.Value.Visibility == Visibility.Visible
      )
        ? Visibility.Visible
        : Visibility.Collapsed;
    }
    if (SettingsTabs.SelectedItem is not TabItem { Visibility: Visibility.Visible }) {
      SettingsTabs.SelectedItem = _tabItems.Values.FirstOrDefault(i =>
        i.Visibility == Visibility.Visible
      );
    }
  }

  static Expander Section(string title, bool open) {
    return new() {
      Header = title,
      Content = new StackPanel(),
      IsExpanded = open,
      Margin = new Thickness(0, 4, 0, 4),
      HorizontalAlignment = HorizontalAlignment.Stretch,
    };
  }

  void BuildSettings() {
    foreach (string name in Settings.Groups) {
      var group = Section(
        name,
        Settings.All.Any(s => s.Group == name && Settings.Typical.Contains(s.Key))
      );
      _groups[name] = group;
      PanelFor(name).Children.Add(group);
    }
    foreach (var s in Settings.All.OrderByDescending(s => Settings.Typical.Contains(s.Key))) {
      AddSettingRow(s);
    }
    SettingsTabs.SelectedIndex = 0;
    FillSettings();
  }

  void AddSettingRow(Setting s) {
    var row = new StackPanel { Margin = new Thickness(0, 6, 0, 10) };
    var fill = AddControl(s, row);
    if (s.Help != "") {
      row.Children.Add(Text(s.Help, s.Status == "Leave off" ? "AccentText" : "T3", 12));
    }
    if (s.Key == "engineKind") {
      row.Children.Add(FindEnginesButton());
    }
    if (s.Key == "resumeDocs") {
      row.Children.Add(SavedStatesButton());
    }
    HomeFor(s).Children.Add(row);
    _rows.Add((s, row, fill));
  }

  Action AddControl(Setting s, StackPanel row) {
    string badge = s.Status == "" ? "" : $"  ·  {s.Status}";
    if (s.Kind == Kind.Bool) {
      var box = new CheckBox { Content = Text(s.Label + badge) };
      box.Click += (_, _) => Set(s.Key, box.IsChecked == true ? "true" : "false");
      row.Children.Add(box);
      return () => box.IsChecked = _values[s.Key] == "true";
    }
    row.Children.Add(Text(s.Label + badge));
    if (s.Kind == Kind.Choice) {
      return AddChoice(s, row);
    }
    if (s.Key is "hsPreload" or "hsDecode") {
      return AddProfilePicker(s, row);
    }
    return AddInput(s, row);
  }

  ComboBox SettingCombo(Setting s, StackPanel row) {
    var box = new ComboBox { Margin = new Thickness(0, 4, 0, 0) };
    AutomationProperties.SetName(box, s.Label);
    box.SelectionChanged += (_, _) => {
      if (box.SelectedItem is ComboBoxItem i) {
        Set(s.Key, (string)i.Tag);
      }
    };
    row.Children.Add(box);
    return box;
  }

  static void Choose(ComboBox box, string tag) {
    box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag);
  }

  Action AddChoice(Setting s, StackPanel row) {
    var box = SettingCombo(s, row);
    foreach (string c in s.Choices) {
      box.Items.Add(
        new ComboBoxItem {
          Content =
            c == "" ? "(engine default)"
            : s.Key == "engineKind" ? Engines.All.First(e => e.Id == c).Name
            : c,
          Tag = c,
        }
      );
    }
    return () => Choose(box, _values[s.Key]);
  }

  Action AddProfilePicker(Setting s, StackPanel row) {
    var box = SettingCombo(s, row);
    Action fill = () => FillProfilePicker(s, box);
    _pickers.Add(fill);
    return fill;
  }

  void FillProfilePicker(Setting s, ComboBox box) {
    box.Items.Clear();
    box.Items.Add(
      new ComboBoxItem {
        Content = s.Key == "hsDecode" ? "(the profile I am editing)" : "(none)",
        Tag = "",
      }
    );
    var names = Settings.BuiltIn.Select(b => b.Name).Concat(_saved.Keys.OrderBy(k => k));
    foreach (string name in names) {
      box.Items.Add(new ComboBoxItem { Content = name, Tag = name });
    }
    string now = _values[s.Key];
    if (now != "" && !box.Items.Cast<ComboBoxItem>().Any(i => (string)i.Tag == now)) {
      box.Items.Add(new ComboBoxItem { Content = "(missing) " + now, Tag = now });
    }
    Choose(box, now);
  }

  Action AddInput(Setting s, StackPanel row) {
    var box = new TextBox();
    AutomationProperties.SetName(box, s.Label);
    if (s.Key == "system") {
      box.AcceptsReturn = true;
      box.TextWrapping = TextWrapping.Wrap;
      box.MinHeight = 70;
    }
    box.TextChanged += (_, _) => Set(s.Key, box.Text);
    var line = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
    if (s.Kind is Kind.File or Kind.Folder) {
      var browse = BrowseButton(s.Kind, box);
      DockPanel.SetDock(browse, Dock.Right);
      line.Children.Add(browse);
    }
    line.Children.Add(box);
    row.Children.Add(line);
    if (s.Key == "system") {
      row.Children.Add(PromptPresets(box));
    }
    return () => box.Text = _values[s.Key];
  }

  static Button BrowseButton(Kind kind, TextBox into) {
    var browse = new Button { Content = "Browse", Margin = new Thickness(6, 0, 0, 0) };
    browse.Click += (_, _) => {
      if (kind == Kind.File) {
        var d = new OpenFileDialog { Filter = "Model files|*.gguf|All files|*.*" };
        if (d.ShowDialog() == true) {
          into.Text = d.FileName;
        }
      } else {
        var d = new OpenFolderDialog();
        if (d.ShowDialog() == true) {
          into.Text = d.FolderName;
        }
      }
    };
    return browse;
  }

  static ComboBox PromptPresets(TextBox into) {
    var presets = new ComboBox {
      Margin = new Thickness(0, 4, 0, 0),
      ToolTip = "Start from a preset",
    };
    foreach (var (name, _) in Settings.Prompts) {
      presets.Items.Add(name);
    }
    presets.SelectionChanged += (_, _) => {
      if (presets.SelectedIndex >= 0) {
        into.Text = Settings.Prompts[presets.SelectedIndex].Text;
        presets.SelectedIndex = -1;
      }
    };
    return presets;
  }

  Button FindEnginesButton() {
    var find = new Button {
      Content = "Find engines…",
      Margin = new Thickness(0, 8, 0, 0),
      HorizontalAlignment = HorizontalAlignment.Left,
      Padding = new Thickness(10, 4, 10, 4),
      ToolTip = "Looks for CruxVK, llama.cpp, Ollama, LM Studio and KoboldCpp on this " + "PC",
    };
    find.Click += (_, _) => OpenEngineFinder();
    return find;
  }

  Button SavedStatesButton() {
    var open = new Button {
      Content = "Saved states…",
      Margin = new Thickness(0, 8, 0, 0),
      HorizontalAlignment = HorizontalAlignment.Left,
      Padding = new Thickness(10, 4, 10, 4),
      ToolTip = "See the size of saved model states and delete them",
    };
    open.Click += (_, _) => {
      if (_busy != null) {
        Warn("Wait for the model to finish first.");
        return;
      }
      new SavedStatesWindow(_slotDir, SnapshotBudget(_values)) { Owner = this }.ShowDialog();
    };
    return open;
  }

  StackPanel HomeFor(Setting s) {
    var home = (StackPanel)_groups[s.Group].Content;
    if (Settings.Typical.Contains(s.Key)) {
      return home;
    }
    if (!_advanced.TryGetValue(s.Group, out var more)) {
      more = Section("Advanced", false);
      _advanced[s.Group] = more;
      home.Children.Add(more);
    }
    return (StackPanel)more.Content;
  }

  void FillSettings() {
    _values["vramManual"] =
      _prefs.VramGiB > 0
        ? _prefs.VramGiB.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : "";
    _filling = true;
    foreach (var r in _rows) {
      r.Fill();
    }
    _filling = false;
    ApplyEngine();
    ShowProfileState();
  }

  void ApplyEngine() {
    Filter();
    ProbeEngine();
  }

  void Set(string key, string value) {
    if (_filling) {
      return;
    }
    string before = _values[key];
    if (key == "vramManual") {
      _prefs.VramGiB =
        double.TryParse(
          value.Trim().Replace(',', '.'),
          System.Globalization.NumberStyles.Float,
          System.Globalization.CultureInfo.InvariantCulture,
          out double gb
        )
        && gb >= 0.5
        && gb <= 512
          ? gb
          : 0;
      Specs.Manual = _prefs.VramGiB;
    }
    _values[key] = value;
    if (key == "engineKind") {
      ApplyEngine();
    }
    if (key is "engineKind" or "model" && before != value) {
      SwitchNotice();
    }
    ShowProfileState();
    SavePrefs();
    UpdateStatus();
  }

  void ShowProfileState() {
    var source = _saved.GetValueOrDefault(_prefs.Profile)
      ?? Settings.BuiltIn.FirstOrDefault(b => b.Name == _prefs.Profile).Values;
    bool changed = source != null && WithModel(source).Any(p => _values[p.Key] != p.Value);
    var problems = Settings.Validate(_values);
    ProfileState.Text =
      problems.Count > 0 ? string.Join("\n", problems)
      : changed
        ? "Changed since the profile was saved. Type a name and press Save as to " + "keep it."
      : "Matches the selected profile.";
    DeleteProfile.IsEnabled = _saved.ContainsKey(_prefs.Profile ?? "");
    ShowFit();
  }

  void FillProfiles() {
    _filling = true;
    foreach (var box in new[] { ProfileBox, TopProfile }) {
      box.Items.Clear();
      foreach (
        string name in Settings.BuiltIn.Select(b => b.Name).Concat(_saved.Keys.OrderBy(k => k))
      ) {
        box.Items.Add(name);
      }
      box.SelectedItem = _prefs.Profile;
    }
    foreach (var fill in _pickers) {
      fill();
    }
    ProfileName.Text = _saved.ContainsKey(_prefs.Profile ?? "") ? _prefs.Profile : "";
    _filling = false;
  }

  void PickProfile(ComboBox box) {
    if (_filling || box.SelectedItem is not string name) {
      return;
    }
    var source = _saved.GetValueOrDefault(name)
      ?? Settings.BuiltIn.FirstOrDefault(b => b.Name == name).Values;
    if (source == null) {
      return;
    }
    var was = (_values["model"], _values["engineKind"]);
    _prefs.Profile = name;
    _values = WithModel(source);
    FillProfiles();
    FillSettings();
    SavePrefs();
    UpdateStatus();
    if (was != (_values["model"], _values["engineKind"])) {
      SwitchNotice();
    }
  }

  void SaveAs() {
    string name = ProfileName.Text.Trim();
    if (name == "") {
      Warn("Type a name for the profile first.");
      return;
    }
    if (Settings.BuiltIn.Any(b => b.Name == name)) {
      Warn("That name belongs to a built-in profile. Pick another.");
      return;
    }
    if (
      _saved.ContainsKey(name)
      && name != _prefs.Profile
      && !Confirm($"Replace the profile \"{name}\"?")
    ) {
      return;
    }
    _saved[name] = new(_values);
    Store.Save(_profilesFile, _saved);
    _prefs.Profile = name;
    FillProfiles();
    ShowProfileState();
    SavePrefs();
  }

  void Filter() {
    string q = Search.Text.Trim();
    foreach (var r in _rows) {
      var s = r.Setting;
      bool match =
        Engines.Supports(s, Engines.Of(_values))
        && (s.Group != "Hot switch" || HotSwitch.Supported && Engines.Of(_values) == Family.Crux)
        && (
          q == ""
          || new[] { s.Label, s.Help, s.Key, s.Group, s.Flag, s.Env, s.Status }.Any(x =>
            x?.Contains(q, StringComparison.OrdinalIgnoreCase) == true
          )
        );
      r.Row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
    }
    foreach (var g in _advanced.Values.Concat(_groups.Values)) {
      bool any = ((StackPanel)g.Content)
        .Children.Cast<FrameworkElement>()
        .Any(c => c.Visibility == Visibility.Visible);
      g.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
      if (q != "") {
        g.IsExpanded = any;
      }
    }
    UpdateTabs();
  }

  void ShowDrawer(bool show) {
    Drawer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    if (show) {
      var slide = new TranslateTransform(400, 0);
      Drawer.RenderTransform = slide;
      slide.BeginAnimation(
        TranslateTransform.XProperty,
        new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromMilliseconds(180)) {
          EasingFunction = new System.Windows.Media.Animation.CubicEase {
            EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut,
          },
        }
      );
    }
  }

  bool Approve(string title, string detail) {
    var box = new TextBox {
      Text = detail,
      IsReadOnly = true,
      TextWrapping = TextWrapping.Wrap,
      VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
      FontFamily = new FontFamily("Cascadia Mono, Consolas"),
    };
    AutomationProperties.SetName(box, title);
    var allow = new Button {
      Content = "Allow once",
      Margin = new Thickness(0, 0, 8, 0),
      MinWidth = 100,
    };
    var refuse = new Button {
      Content = "Cancel",
      IsCancel = true,
      IsDefault = true,
      MinWidth = 100,
    };
    var buttons = new StackPanel {
      Orientation = Orientation.Horizontal,
      HorizontalAlignment = HorizontalAlignment.Right,
      Margin = new Thickness(0, 10, 0, 0),
    };
    buttons.Children.Add(allow);
    buttons.Children.Add(refuse);
    var panel = new DockPanel { Margin = new Thickness(14) };
    DockPanel.SetDock(buttons, Dock.Bottom);
    panel.Children.Add(buttons);
    panel.Children.Add(box);
    var window = new Window {
      Title = title,
      FontFamily = FontFamily,
      FontSize = 14,
      Owner = this,
      Width = 700,
      Height = 430,
      Content = panel,
      WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };
    allow.Click += (_, _) => window.DialogResult = true;
    window.Loaded += (_, _) => refuse.Focus();
    return window.ShowDialog() == true;
  }

  void Notice(string message) {
    Warn(message);
    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
    timer.Tick += (_, _) => {
      timer.Stop();
      if (WarningText.Text == message) {
        Warning.Visibility = Visibility.Collapsed;
      }
    };
    timer.Start();
  }

  void SwitchNotice() {
    if (_engine.Status != Engine.State.Off || _launching) {
      Notice(
        "Changing the model or engine can make replies slower, especially if "
          + "two models do not fit in graphics memory at the same time. The new "
          + "one loads on your next message."
      );
    }
  }

  void AskVram() {
    var box = new TextBox {
      Width = 90,
      HorizontalAlignment = HorizontalAlignment.Left,
      Margin = new Thickness(0, 10, 0, 0),
    };
    AutomationProperties.SetName(box, "Graphics memory in GiB");
    var ok = new Button {
      Content = "Save",
      IsDefault = true,
      MinWidth = 90,
      Margin = new Thickness(0, 0, 8, 0),
    };
    var skip = new Button {
      Content = "Skip",
      IsCancel = true,
      MinWidth = 90,
    };
    var window = VramWindow(box, ok, skip);
    ok.Click += (_, _) => SaveVram(box, window);
    window.ShowDialog();
    _prefs.VramAsked = true;
    SavePrefs();
    FillSettings();
  }

  Window VramWindow(TextBox box, Button ok, Button skip) {
    var buttons = new StackPanel {
      Orientation = Orientation.Horizontal,
      HorizontalAlignment = HorizontalAlignment.Right,
      Margin = new Thickness(0, 16, 0, 0),
      Children = { ok, skip },
    };
    var page = new StackPanel {
      Margin = new Thickness(20),
      Children = {
        Text(
          "CruxDesk could not read how much graphics memory your PC has. Type it "
            + "in GB, for example 8, so the memory limits and the \"fits on the "
            + "graphics card\" hints are right. Skip if you have no dedicated "
            + "graphics card or do not know.",
          "T1"
        ),
        box,
        buttons,
      },
    };
    var window = new Window {
      Title = "Graphics memory",
      FontFamily = FontFamily,
      FontSize = 14,
      Owner = this,
      Width = 460,
      SizeToContent = SizeToContent.Height,
      Content = page,
      WindowStartupLocation = WindowStartupLocation.CenterOwner,
      ResizeMode = ResizeMode.NoResize,
    };
    window.SetResourceReference(BackgroundProperty, "Bg");
    return window;
  }

  void SaveVram(TextBox box, Window window) {
    if (
      !double.TryParse(
        box.Text.Trim().Replace(',', '.'),
        System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture,
        out double gb
      )
      || gb < 0.5
      || gb > 512
    ) {
      box.Focus();
      return;
    }
    _prefs.VramGiB = gb;
    Specs.Manual = gb;
    window.DialogResult = true;
  }

  void Warn(string message) {
    WarningText.Text = message;
    Warning.Visibility = Visibility.Visible;
  }

  bool Confirm(string question) =>
    MessageBox.Show(this, question, "CruxDesk", MessageBoxButton.OKCancel) == MessageBoxResult.OK;

  void SaveChats() {
    try {
      Store.Save(_chatsFile, _chats);
    } catch (Exception e) {
      Warn("Chats could not be saved: " + e.Message);
    }
  }

  void SavePrefs() {
    _prefs.Values = _values;
    try {
      Store.Save(_prefsFile, _prefs);
    } catch (Exception e) {
      Warn("Settings could not be saved: " + e.Message);
    }
  }

  void ShowText(string title, string text) {
    var box = new TextBox {
      Text = text,
      IsReadOnly = true,
      TextWrapping = TextWrapping.Wrap,
      AcceptsReturn = true,
      VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
      FontFamily = new FontFamily("Cascadia Mono, Consolas"),
      Margin = new Thickness(12),
    };
    AutomationProperties.SetName(box, title);
    var window = new Window {
      Title = title,
      FontFamily = FontFamily,
      FontSize = 14,
      Owner = this,
      Width = 760,
      Height = 460,
      Content = box,
      WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };
    AutomationProperties.SetName(window, title);
    window.Show();
  }
}
