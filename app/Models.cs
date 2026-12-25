using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace CruxDesk;

public record ModelFile(string Path, long Size, string Sha256);
// A model is one file, or all the parts of a split file.
public record Model(string Name, List<ModelFile> Files)
{
    public long Size => Files.Sum(f => f.Size);
}

public static class Models
{
    public const string HuggingFace = "https://huggingface.co";
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    static readonly Regex Part = new(@"-(\d{5})-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);

    public static List<Model> Group(IEnumerable<ModelFile> files) =>
        files.Where(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            .GroupBy(f => Part.Replace(f.Path, ".gguf"), StringComparer.OrdinalIgnoreCase)
            .Select(g => new Model(g.Key, g.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(m => Part.Match(m.Files[0].Path) is not { Success: true } p || m.Files.Count == int.Parse(p.Groups[2].Value)) // hide half-downloaded splits
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public static List<Model> Local(IEnumerable<string> folders)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true };
        return Group(folders.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.gguf", options))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(f => new ModelFile(f, new FileInfo(f).Length, null)));
    }

    // A rough guide from file size alone. Context and settings change the real number.
    public static string Fit(long bytes, double ramGiB, double vramGiB = 8)
    {
        double g = bytes / (double)(1L << 30);
        if (g <= vramGiB - 1.5) return "Fits on the graphics card";
        if (g <= ramGiB * 0.6 + vramGiB - 1) return "Needs part in system memory";
        if (g <= ramGiB + vramGiB) return "Very tight: only expert (MoE) models with careful settings";
        return "Too big for this PC";
    }

    public static async Task<List<(string Id, long Downloads)>> Search(string query, CancellationToken cancel)
    {
        var json = await Http.GetStringAsync($"{HuggingFace}/api/models?filter=gguf&sort=downloads&limit=25&search={Uri.EscapeDataString(query)}", cancel);
        return JsonNode.Parse(json).AsArray().Select(m => ((string)m["id"], (long?)m["downloads"] ?? 0)).ToList();
    }

    public static async Task<List<Model>> Files(string repo, CancellationToken cancel)
    {
        var json = await Http.GetStringAsync($"{HuggingFace}/api/models/{repo}/tree/main?recursive=true", cancel);
        return Group(JsonNode.Parse(json).AsArray().Where(f => (string)f["type"] == "file")
            .Select(f => new ModelFile((string)f["path"], (long?)f["lfs"]?["size"] ?? (long)f["size"], (string)f["lfs"]?["oid"])));
    }

    // Names come from the internet: keep every one of them inside the download folder.
    public static string Target(string folder, string repo, string path)
    {
        var parts = (repo + "/" + path).Split('/', '\\');
        if (parts.Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) throw new Exception("The download has an unsafe file name.");
        return Path.Combine(new[] { folder }.Concat(parts).ToArray());
    }

    // Resumes a partial download and checks size and hash before the file gets its real name.
    public static async Task Download(string url, string target, long size, string sha256, Action<long> progress, CancellationToken cancel)
    {
        if (File.Exists(target) && new FileInfo(target).Length == size) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        var part = target + ".part";
        long have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > size) { File.Delete(part); have = 0; }
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target)));
        if (drive.AvailableFreeSpace < size - have + (1L << 30)) throw new Exception($"Not enough disk space on {drive.Name}: {(size - have) / 1e9:0.0} GB needed.");
        if (have < size)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            if (response.StatusCode != System.Net.HttpStatusCode.PartialContent) have = 0; // server ignored the range
            using var from = await response.Content.ReadAsStreamAsync(cancel);
            using var to = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create);
            var buffer = new byte[1 << 20]; int n;
            while ((n = await from.ReadAsync(buffer, cancel)) > 0) { await to.WriteAsync(buffer.AsMemory(0, n), cancel); progress(have += n); }
        }
        if (new FileInfo(part).Length != size) throw new Exception("The download ended early. Press Download again to resume.");
        if (sha256 != null)
        {
            using var f = File.OpenRead(part);
            if (!Convert.ToHexString(await SHA256.HashDataAsync(f, cancel)).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            { f.Close(); File.Delete(part); throw new Exception("The downloaded file does not match its checksum, so it was deleted."); }
        }
        File.Move(part, target, true);
    }
}

public class ModelWindow : Window
{
    readonly StackPanel local = new() { Margin = new Thickness(16, 12, 16, 16) }, repos = new(), files = new();
    readonly TextBox query = new(), folders = new(), into = new();
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 8, 16, 12) };
    readonly Action<string> use, useImages;
    CancellationTokenSource download;
    readonly TabControl tabs;

    public ModelWindow(string current, List<string> scan, string downloadFolder, Action<string> use, Action<string> useImages, Action<List<string>, string> saveFolders)
    {
        this.use = use; this.useImages = useImages;
        Title = "Models"; Width = 900; Height = 640; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
        status.SetResourceReference(TextBlock.ForegroundProperty, "T2");
        SetResourceReference(BackgroundProperty, "Bg");
        SetResourceReference(ForegroundProperty, "T1");
        folders.Text = string.Join("; ", scan); into.Text = downloadFolder;
        List<string> Scan() => folders.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(into.Text.Trim()).ToList();
        void Save() => saveFolders(folders.Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(), into.Text.Trim());

        var mine = new DockPanel();
        var bar = new DockPanel { Margin = new Thickness(16, 16, 16, 0) };
        var rescan = new Button { Content = "Scan", Margin = new Thickness(8, 0, 0, 0) };
        rescan.Click += async (_, _) => { Save(); await ShowLocal(Scan(), current); };
        DockPanel.SetDock(rescan, Dock.Right); bar.Children.Add(rescan);
        bar.Children.Add(Labelled("Folders to look in (separate with ;)", folders));
        DockPanel.SetDock(bar, Dock.Top); mine.Children.Add(bar);
        mine.Children.Add(new ScrollViewer { Content = local });

        var get = new DockPanel();
        var top = new StackPanel { Margin = new Thickness(16, 16, 16, 0) };
        top.Children.Add(Labelled("Save downloads to", into));
        var line = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        var go = new Button { Content = "Search Hugging Face", Style = (Style)Application.Current.FindResource("Primary"), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
        go.Click += async (_, _) => await ShowSearch();
        DockPanel.SetDock(go, Dock.Right); line.Children.Add(go); line.Children.Add(query);
        top.Children.Add(line);
        DockPanel.SetDock(top, Dock.Top); get.Children.Add(top);
        var split = new Grid { Margin = new Thickness(16, 0, 16, 0) };
        split.ColumnDefinitions.Add(new ColumnDefinition()); split.ColumnDefinitions.Add(new ColumnDefinition());
        var right = new ScrollViewer { Content = files }; Grid.SetColumn(right, 1);
        split.Children.Add(new ScrollViewer { Content = repos }); split.Children.Add(right);
        get.Children.Add(split);

        tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "On this PC", Content = mine });
        tabs.Items.Add(new TabItem { Header = "Download", Content = get });
        var root = new DockPanel();
        root.SetResourceReference(Panel.BackgroundProperty, "Bg");
        DockPanel.SetDock(status, Dock.Bottom); root.Children.Add(status);
        root.Children.Add(tabs);
        Content = root;
        Loaded += async (_, _) => { await ShowLocal(Scan(), current); if (local.Children.Count == 0) tabs.SelectedIndex = 1; }; // nothing yet: start on Download
        Closing += (_, _) => { Save(); download?.Cancel(); }; // a partial file stays and resumes next time
    }

    static StackPanel Labelled(string label, TextBox box)
    {
        var s = new StackPanel();
        var t = new TextBlock { Text = label, FontSize = 12 }; t.SetResourceReference(TextBlock.ForegroundProperty, "T3");
        s.Children.Add(t); s.Children.Add(box);
        return s;
    }

    static TextBlock Line(string text, string brush = "T1", double size = 14)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    FrameworkElement Card(Model m, string name, string button, Action<Button> click)
    {
        var ram = Memory.Read().TotalGiB;
        var row = new DockPanel { Margin = new Thickness(0, 8, 8, 8) };
        var b = new Button { Content = button, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        b.Click += (_, _) => click(b);
        DockPanel.SetDock(b, Dock.Right); row.Children.Add(b);
        var text = new StackPanel();
        text.Children.Add(Line(Path.GetFileName(name.Replace('/', '\\')) is { Length: > 0 } shown ? shown : name));
        if (name.Contains('\\') || name.Contains('/')) text.Children.Add(Line(name, "T3", 11));
        text.Children.Add(Line($"{m.Size / 1e9:0.0} GB · {Models.Fit(m.Size, ram, Specs.VramGiB > 0 ? Specs.VramGiB : 8)}" + (m.Files.Count > 1 ? $" · {m.Files.Count} parts" : ""), "T3", 12));
        row.Children.Add(text);
        return row;
    }

    async Task ShowLocal(List<string> scan, string current)
    {
        local.Children.Clear();
        status.Text = "Looking for models…";
        var found = await Task.Run(() => Models.Local(scan));
        foreach (var m in found)
        {
            bool inUse = string.Equals(m.Files[0].Path, current, StringComparison.OrdinalIgnoreCase);
            bool projector = Path.GetFileName(m.Files[0].Path).Contains("mmproj", StringComparison.OrdinalIgnoreCase);
            local.Children.Add(Card(m, m.Files[0].Path, projector ? "Use for images" : inUse ? "In use" : "Use", _ =>
            {
                if (projector) useImages(m.Files[0].Path); else { current = m.Files[0].Path; use(current); }
                Close();
            }));
        }
        status.Text = found.Count == 0 ? "No models found in those folders yet. Search Hugging Face here to download one, or add the folder that holds your .gguf files on the first tab." : "Sizes are a rough guide. The expert settings in the built-in profiles were tuned for one model: others may need different ones.";
    }

    async Task ShowSearch()
    {
        repos.Children.Clear(); files.Children.Clear();
        status.Text = "Searching…";
        try
        {
            var found = await Models.Search(query.Text.Trim(), CancellationToken.None);
            foreach (var (id, downloads) in found)
            {
                var b = new Button { Content = Line($"{id}\n{downloads:N0} downloads"), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 8, 2) };
                b.Click += async (_, _) => await ShowFiles(id);
                repos.Children.Add(b);
            }
            status.Text = found.Count == 0 ? "Nothing found." : "Pick a repository to see its files. Only download from publishers you trust.";
        }
        catch (Exception e) { status.Text = "Search failed: " + e.Message; }
    }

    async Task ShowFiles(string repo)
    {
        files.Children.Clear();
        try
        {
            foreach (var m in await Models.Files(repo, CancellationToken.None))
                files.Children.Add(Card(m, m.Name, "Download", async b => await Get(repo, m, b)));
            status.Text = repo;
        }
        catch (Exception e) { status.Text = "Could not list files: " + e.Message; }
    }

    async Task Get(string repo, Model m, Button button)
    {
        if (download != null)
        {
            if ((string)button.Content == "Cancel") download.Cancel(); else status.Text = "One download at a time.";
            return;
        }
        download = new CancellationTokenSource(); button.Content = "Cancel";
        try
        {
            long done = 0; var clock = Stopwatch.StartNew();
            foreach (var f in m.Files)
            {
                var target = Models.Target(into.Text.Trim(), repo, f.Path);
                await Models.Download($"{Models.HuggingFace}/{repo}/resolve/main/{string.Join("/", f.Path.Split('/').Select(Uri.EscapeDataString))}", target, f.Size, f.Sha256, n =>
                {
                    if (clock.ElapsedMilliseconds < 300) return;
                    clock.Restart();
                    Dispatcher.BeginInvoke(() => status.Text = $"Downloading {m.Name}: {(done + n) / 1e9:0.00} of {m.Size / 1e9:0.0} GB");
                }, download.Token);
                done += f.Size;
            }
            status.Text = $"Downloaded and checked. Find it under \"On this PC\": {Models.Target(into.Text.Trim(), repo, m.Files[0].Path)}";
            button.Content = "Done";
        }
        catch (OperationCanceledException) { status.Text = "Download paused. Press Download to resume."; button.Content = "Download"; }
        catch (Exception e) { status.Text = e.Message; button.Content = "Download"; }
        finally { download.Dispose(); download = null; }
    }
}
