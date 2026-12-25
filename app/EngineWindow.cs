using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace CruxDesk;

public record EngineChoice(string Kind, string Folder, string Url);

public class EngineWindow : Window {
  readonly StackPanel _list = new();
  readonly TextBlock _status = new() {
    Margin = new Thickness(0, 8, 0, 8),
    TextWrapping = TextWrapping.Wrap,
  };
  readonly Action<EngineChoice> _choose;
  readonly string _appRoot;

  CancellationTokenSource _work;

  public EngineWindow(string appRoot, Action<EngineChoice> choose) {
    this._appRoot = appRoot;
    this._choose = choose;
    Title = "Find engines";
    Width = 680;
    Height = 640;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    var intro = new TextBlock {
      Text =
        "An engine is the program that runs the model. CruxDesk looks in the "
        + "usual places. Nothing is started until you press a button.",
      TextWrapping = TextWrapping.Wrap,
    };
    intro.SetResourceReference(TextBlock.ForegroundProperty, "T2");
    Button B(string text, bool main = false) {
      var b = new Button {
        Content = text,
        Margin = new Thickness(0, 0, 8, 0),
        Padding = new Thickness(10, 4, 10, 4),
      };
      if (main) {
        b.SetResourceReference(Button.StyleProperty, "Primary");
      }
      return b;
    }
    var scan = B("Scan again");
    var folder = B("Add a folder…");
    var server = B("Add a server…");
    var close = B("Close");
    scan.Click += async (_, _) => await Scan();
    folder.Click += (_, _) => AddFolder();
    server.Click += async (_, _) => await AddServer();
    close.Click += (_, _) => Close();
    var bar = new WrapPanel {
      Margin = new Thickness(0, 12, 0, 0),
      Children = { scan, folder, server, close },
    };
    var top = new StackPanel { Children = { intro, _status } };
    var root = new DockPanel { Margin = new Thickness(16) };
    DockPanel.SetDock(top, Dock.Top);
    DockPanel.SetDock(bar, Dock.Bottom);
    root.Children.Add(top);
    root.Children.Add(bar);
    root.Children.Add(
      new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
    );
    var back = new Grid { Children = { root } };
    back.SetResourceReference(Panel.BackgroundProperty, "Bg");
    Content = back;
    Loaded += async (_, _) => await Scan();
    Closing += (_, _) => _work?.Cancel();
  }

  void Say(string text) => _status.Text = text;

  async Task Scan() {
    _work?.Cancel();
    _work = new CancellationTokenSource();
    Say("Looking…");
    _list.Children.Clear();
    try {
      Show(await EngineFinder.Scan(_appRoot, _work.Token));
      Say("Pick the one you want to use. You can change it later in Settings.");
    } catch (OperationCanceledException) { } catch (Exception e) {
      Say("The search failed: " + e.Message);
    }
  }

  void Show(List<Candidate> found) {
    _list.Children.Clear();
    foreach (var c in found.OrderBy(c => c.State).ThenBy(c => c.Kind)) {
      var title = new TextBlock {
        Text =
          $"{c.Name}  ·  "
          + $"{c.State switch { Found.Ready => "Ready", Found.Installed => "Installed", _ => "Not found" }}",
        FontWeight = FontWeights.SemiBold,
      };
      var note = new TextBlock {
        Text = c.Note,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 6),
      };
      note.SetResourceReference(TextBlock.ForegroundProperty, "T2");
      var buttons = new WrapPanel();
      Button B(string text, Action act, bool main = false) {
        var b = new Button {
          Content = text,
          Margin = new Thickness(0, 0, 8, 0),
          Padding = new Thickness(10, 4, 10, 4),
        };
        if (main) {
          b.SetResourceReference(Button.StyleProperty, "Primary");
        }
        b.Click += (_, _) => act();
        buttons.Children.Add(b);
        return b;
      }
      if (c.State == Found.Ready) {
        B("Use this", () => Use(new(c.Kind, c.Folder, c.Url)), true);
      }
      if (c.Kind == "build" && c.State == Found.Ready) {
        B("Choose another folder…", AddFolder);
      }
      if (c.State == Found.Installed) {
        B(
          "Start it",
          async () => {
            Say($"Starting {c.Name}…");
            string why = await Safe(() => EngineFinder.Start(c, CancellationToken.None));
            Say(why ?? $"{c.Name} is running.");
            await Scan();
          },
          true
        );
      }
      if (c.State == Found.NotFound && c.DownloadPage != null) {
        B("Open the download page", () =>
          Process.Start(new ProcessStartInfo(c.DownloadPage) { UseShellExecute = true })
        );
      }
      if (c.State == Found.NotFound && c.Kind is "llamacpp" or "cruxvk") {
        B("Add a folder…", AddFolder);
      }
      var card = new Border {
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12),
        Margin = new Thickness(0, 0, 0, 10),
        Child = new StackPanel { Children = { title, note, buttons } },
      };
      card.SetResourceReference(Border.BorderBrushProperty, "Line");
      _list.Children.Add(card);
    }
  }

  static async Task<string> Safe(Func<Task<string>> act) {
    try {
      return await act();
    } catch (Exception e) {
      return e.Message;
    }
  }

  async void Use(EngineChoice c) {
    try {
      if (c.Kind == "build") {
        Say("Checking what kind of build this is…");
        string kind = await Task.Run(() => EngineFinder.ClassifyFolder(c.Folder));
        if (kind == null) {
          Say($"{c.Folder} no longer has llama-server.exe.");
          return;
        }
        c = c with { Kind = kind };
      }
      _choose(c);
    } catch (Exception e) {
      Say("Could not use that engine: " + e.Message);
      return;
    }
    Say(
      $"Using "
        + $"{c.Kind switch { "cruxvk" => "CruxVK", "llamacpp" => "llama.cpp", "ollama" => "Ollama", "lmstudio" => "LM Studio", "koboldcpp" => "KoboldCpp", _ => "the server" }}"
        + $". Next, pick a model: for Ollama or LM Studio load it in that "
        + $"program; otherwise use Models."
    );
  }

  void AddFolder() {
    var d = new Microsoft.Win32.OpenFolderDialog {
      Title = "Choose the folder with llama-server.exe (or the folder you unzipped)",
    };
    if (d.ShowDialog(this) != true) {
      return;
    }
    string hit = EngineFinder.FindLlamaServer(d.FolderName, 3, 800);
    if (hit == null) {
      Say(
        $"No llama-server.exe in {d.FolderName}"
          + $" or the folders inside it. Pick the folder you unzipped the engine "
          + $"into."
      );
      return;
    }
    Use(new("build", hit, null));
  }

  async Task AddServer() {
    var box = new TextBox { Width = 380, Text = "http://127.0.0.1:" };
    AutomationProperties.SetName(box, "Server address");
    var ok = new Button {
      Content = "Check and use",
      IsDefault = true,
      Margin = new Thickness(0, 12, 0, 0),
      Padding = new Thickness(10, 4, 10, 4),
    };
    var ask = new Window {
      Title = "Add a server",
      Owner = this,
      SizeToContent = SizeToContent.WidthAndHeight,
      WindowStartupLocation = WindowStartupLocation.CenterOwner,
      ResizeMode = ResizeMode.NoResize,
    };
    ask.Content = new StackPanel {
      Margin = new Thickness(16),
      Children = {
        new TextBlock {
          Text =
            "Address of a server that is already running (Ollama, LM Studio, "
            + "KoboldCpp, vLLM, ...):",
          Margin = new Thickness(0, 0, 0, 6),
        },
        box,
        ok,
      },
    };
    ok.Click += (_, _) => ask.DialogResult = true;
    if (ask.ShowDialog() != true) {
      return;
    }
    string url = EngineFinder.NormalizeUrl(box.Text);
    if (url == null) {
      Say("That is not an address. Write it like http://127.0.0.1:11434");
      return;
    }
    Say($"Checking {url}…");
    var (up, who) = await EngineFinder.Probe(url);
    if (!up) {
      Say($"Nothing answered at {url}. Start the server first, then try again.");
      return;
    }
    Use(new("external:" + who, null, url));
    Say($"{url} answered. Using it as a server." + (who == "" ? "" : $" It looks like {who}."));
  }
}
