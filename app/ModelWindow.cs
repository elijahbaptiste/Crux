using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace CruxDesk;

public class ModelWindow : Window {
  readonly StackPanel _local = new() { Margin = new Thickness(16, 12, 16, 16) };
  readonly StackPanel _repos = new();
  readonly StackPanel _files = new();
  readonly TextBox _query = new();
  readonly TextBox _folders = new();
  readonly TextBox _into = new();
  readonly TextBlock _status = new() {
    TextWrapping = TextWrapping.Wrap,
    Margin = new Thickness(16, 8, 16, 12),
  };
  readonly Action<string> _use;
  readonly Action<string> _useImages;
  readonly TabControl _tabs;
  readonly EstimateHost _estimates;

  CancellationTokenSource _download;

  readonly Action<List<string>, string> _saveFolders;

  public ModelWindow(
    string current,
    List<string> scan,
    string downloadFolder,
    Action<string> use,
    Action<string> useImages,
    Action<List<string>, string> saveFolders,
    EstimateHost estimates
  ) {
    this._use = use;
    _estimates = estimates;
    _saveFolders = saveFolders;
    this._useImages = useImages;
    Title = "Models";
    Width = 900;
    Height = 640;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    _status.SetResourceReference(TextBlock.ForegroundProperty, "T2");
    SetResourceReference(BackgroundProperty, "Bg");
    SetResourceReference(ForegroundProperty, "T1");
    _folders.Text = string.Join("; ", scan);
    _into.Text = downloadFolder;
    _tabs = new TabControl();
    _tabs.Items.Add(new TabItem { Header = "On this PC", Content = LocalTab(current) });
    _tabs.Items.Add(new TabItem { Header = "Download", Content = DownloadTab() });
    var root = new DockPanel();
    root.SetResourceReference(Panel.BackgroundProperty, "Bg");
    DockPanel.SetDock(_status, Dock.Bottom);
    root.Children.Add(_status);
    root.Children.Add(_tabs);
    Content = root;
    Loaded += async (_, _) => {
      await ShowLocal(FoldersToScan(), current);
      if (_local.Children.Count == 0) {
        _tabs.SelectedIndex = 1;
      }
    };
    Closing += (_, _) => {
      SaveFolders();
      _download?.Cancel();
    };
  }

  List<string> Folders() {
    return _folders
      .Text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .ToList();
  }

  List<string> FoldersToScan() {
    return Folders().Append(_into.Text.Trim()).ToList();
  }

  void SaveFolders() {
    _saveFolders(Folders(), _into.Text.Trim());
  }

  DockPanel LocalTab(string current) {
    var mine = new DockPanel();
    var bar = new DockPanel { Margin = new Thickness(16, 16, 16, 0) };
    var rescan = new Button { Content = "Scan", Margin = new Thickness(8, 0, 0, 0) };
    rescan.Click += async (_, _) => {
      SaveFolders();
      await ShowLocal(FoldersToScan(), current);
    };
    DockPanel.SetDock(rescan, Dock.Right);
    bar.Children.Add(rescan);
    bar.Children.Add(Labelled("Folders to look in (separate with ;)", _folders));
    DockPanel.SetDock(bar, Dock.Top);
    mine.Children.Add(bar);
    mine.Children.Add(new ScrollViewer { Content = _local });

    return mine;
  }

  DockPanel DownloadTab() {
    var get = new DockPanel();
    var top = new StackPanel { Margin = new Thickness(16, 16, 16, 0) };
    top.Children.Add(Labelled("Save downloads to", _into));
    var line = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
    var go = new Button {
      Content = "Search Hugging Face",
      Style = (Style)Application.Current.FindResource("Primary"),
      Margin = new Thickness(8, 0, 0, 0),
      IsDefault = true,
    };
    go.Click += async (_, _) => await ShowSearch();
    DockPanel.SetDock(go, Dock.Right);
    line.Children.Add(go);
    line.Children.Add(_query);
    top.Children.Add(line);
    DockPanel.SetDock(top, Dock.Top);
    get.Children.Add(top);
    var split = new Grid { Margin = new Thickness(16, 0, 16, 0) };
    split.ColumnDefinitions.Add(new ColumnDefinition());
    split.ColumnDefinitions.Add(new ColumnDefinition());
    var right = new ScrollViewer { Content = _files };
    Grid.SetColumn(right, 1);
    split.Children.Add(new ScrollViewer { Content = _repos });
    split.Children.Add(right);
    get.Children.Add(split);

    return get;
  }

  static StackPanel Labelled(string label, TextBox box) {
    var s = new StackPanel();
    var t = new TextBlock { Text = label, FontSize = 12 };
    t.SetResourceReference(TextBlock.ForegroundProperty, "T3");
    s.Children.Add(t);
    AutomationProperties.SetName(box, label);
    s.Children.Add(box);
    return s;
  }

  static TextBlock Line(string text, string brush = "T1", double size = 14) {
    var t = new TextBlock {
      Text = text,
      FontSize = size,
      TextWrapping = TextWrapping.Wrap,
    };
    t.SetResourceReference(TextBlock.ForegroundProperty, brush);
    return t;
  }

  FrameworkElement Card(Model m, string name, string button, Action<Button> click, string repo) {
    double ram = Memory.Read().TotalGiB;
    var row = new DockPanel { Margin = new Thickness(0, 8, 8, 8) };
    var b = new Button {
      Content = button,
      VerticalAlignment = VerticalAlignment.Center,
      Margin = new Thickness(8, 0, 0, 0),
    };
    b.Click += (_, _) => click(b);
    DockPanel.SetDock(b, Dock.Right);
    row.Children.Add(b);
    var text = new StackPanel();
    text.Children.Add(
      Line(Path.GetFileName(name.Replace('/', '\\')) is { Length: > 0 } shown ? shown : name)
    );
    if (name.Contains('\\') || name.Contains('/')) {
      text.Children.Add(Line(name, "T3", 11));
    }
    string parts = m.Files.Count > 1 ? $" · {m.Files.Count} parts" : "";
    string rough = Models.Fit(m.Size, ram, Specs.VramGiB > 0 ? Specs.VramGiB : 8);
    var fit = Line($"{m.Size / 1e9:0.0} GB · {rough}{parts}", "T3", 12);
    text.Children.Add(fit);
    if (!Path.GetFileName(name).Contains("mmproj", StringComparison.OrdinalIgnoreCase)) {
      var ask = new Button {
        Content = "Will it run?",
        FontSize = 12,
        Padding = new Thickness(8, 2, 8, 2),
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 4, 0, 0),
      };
      AutomationProperties.SetName(ask, "Will it run? " + name);
      ask.Click += async (_, _) => await ShowEstimate(m, repo, ask);
      text.Children.Add(ask);
      if (repo == null) {
        _ = Judge(m, fit, parts);
      }
    }
    row.Children.Add(text);
    return row;
  }

  async Task Judge(Model m, TextBlock line, string parts) {
    var values = _estimates.Values();
    var pc = _estimates.Pc();
    var shape = await Task.Run(() => ModelReader.Local(m.Files.Select(f => f.Path).ToList()));
    if (shape == null) {
      return;
    }
    var estimate = Estimate.Of(new(m.Files[0].Path, m.Size, shape, values), pc);
    line.Text = $"{m.Size / 1e9:0.0} GB · {estimate.Headline} (estimated){parts}";
  }

  async Task ShowEstimate(Model m, string repo, Button ask) {
    ask.IsEnabled = false;
    _status.Text = "Reading the model's details…";
    try {
      var shape =
        repo == null
          ? await Task.Run(() => ModelReader.Local(m.Files.Select(f => f.Path).ToList()))
          : await ModelReader.Remote(repo, m, CancellationToken.None);
      _status.Text = "";
      new EstimateWindow(_estimates, m.Files[0].Path, m.Size, shape) { Owner = this }.Show();
    } catch (Exception e) {
      _status.Text = "Could not make an estimate: " + e.Message;
    }
    ask.IsEnabled = true;
  }

  async Task ShowLocal(List<string> scan, string current) {
    _local.Children.Clear();
    _status.Text = "Looking for models…";
    var found = await Task.Run(() => Models.Local(scan));
    foreach (var m in found) {
      bool inUse = string.Equals(m.Files[0].Path, current, StringComparison.OrdinalIgnoreCase);
      bool projector = Path.GetFileName(m.Files[0].Path)
        .Contains("mmproj", StringComparison.OrdinalIgnoreCase);
      _local.Children.Add(
        Card(
          m,
          m.Files[0].Path,
          projector ? "Use for images"
            : inUse ? "In use"
            : "Use",
          _ => {
            if (projector) {
              _useImages(m.Files[0].Path);
            } else {
              current = m.Files[0].Path;
              _use(current);
            }
            Close();
          },
          null
        )
      );
    }
    _status.Text =
      found.Count == 0
        ? "No models found in those folders yet. Search Hugging Face here to "
          + "download one, or add the folder that holds your .gguf files on the "
          + "first tab."
        : "Sizes are a rough guide. The expert settings in the built-in profiles "
          + "were tuned for one model: others may need different ones.";
  }

  async Task ShowSearch() {
    _repos.Children.Clear();
    _files.Children.Clear();
    _status.Text = "Searching…";
    try {
      var found = await Models.Search(_query.Text.Trim(), CancellationToken.None);
      foreach (var (id, downloads) in found) {
        var b = new Button {
          Content = Line($"{id}\n{downloads:N0} downloads"),
          HorizontalAlignment = HorizontalAlignment.Stretch,
          HorizontalContentAlignment = HorizontalAlignment.Left,
          Margin = new Thickness(0, 2, 8, 2),
        };
        b.Click += async (_, _) => await ShowFiles(id);
        _repos.Children.Add(b);
      }
      _status.Text =
        found.Count == 0
          ? "Nothing found."
          : "Pick a repository to see its files. Only download from publishers you " + "trust.";
    } catch (Exception e) {
      _status.Text = "Search failed: " + e.Message;
    }
  }

  async Task ShowFiles(string repo) {
    _files.Children.Clear();
    try {
      foreach (var m in await Models.Files(repo, CancellationToken.None)) {
        _files.Children.Add(Card(m, m.Name, "Download", async b => await Get(repo, m, b), repo));
      }
      _status.Text = repo;
    } catch (Exception e) {
      _status.Text = "Could not list files: " + e.Message;
    }
  }

  async Task Get(string repo, Model m, Button button) {
    if (_download != null) {
      if ((string)button.Content == "Cancel") {
        _download.Cancel();
      } else {
        _status.Text = "One download at a time.";
      }
      return;
    }
    _download = new CancellationTokenSource();
    button.Content = "Cancel";
    try {
      long done = 0;
      var clock = Stopwatch.StartNew();
      foreach (var f in m.Files) {
        string target = Models.Target(_into.Text.Trim(), repo, f.Path);
        await Models.Download(
          $"{Models.HuggingFace}/{repo}/resolve/main/"
            + $"{string.Join("/", f.Path.Split('/').Select(Uri.EscapeDataString))}",
          target,
          f.Size,
          f.Sha256,
          n => {
            if (clock.ElapsedMilliseconds < 300) {
              return;
            }
            clock.Restart();
            Dispatcher.BeginInvoke(() =>
              _status.Text =
                $"Downloading {m.Name}: {(done + n) / 1e9:0.00} of {m.Size / 1e9:0.0} GB"
            );
          },
          _download.Token
        );
        done += f.Size;
      }
      _status.Text =
        $"Downloaded and checked. Find it under \"On this PC\": "
        + $"{Models.Target(_into.Text.Trim(), repo, m.Files[0].Path)}";
      button.Content = "Done";
    } catch (OperationCanceledException) {
      _status.Text = "Download paused. Press Download to resume.";
      button.Content = "Download";
    } catch (Exception e) {
      _status.Text = e.Message;
      button.Content = "Download";
    } finally {
      _download.Dispose();
      _download = null;
    }
  }
}
