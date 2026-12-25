using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace CruxDesk;

public partial class OptimizeWindow {
  SharedResult _measured;
  List<string> _unshared = new();
  Button _find;

  public void FindShared() {
    _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().First(t => "Community".Equals(t.Header));
    _find.RaiseEvent(
      new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)
    );
  }

  void AddCommunityTab() {
    _find = PrimaryButton("Find settings for this PC");
    var choice = new ComboBox { Width = 380, Margin = new Thickness(0, 0, 8, 0) };
    System.Windows.Automation.AutomationProperties.SetName(choice, "Shared results");
    var use = SecondaryButton("Use these settings");
    use.IsEnabled = false;
    var output = AddPage(
      "Community",
      "Settings other people measured on the same graphics card. Pressing "
        + "Find "
        + "downloads a list from the CruxDesk project on GitHub. Nothing about "
        + "your PC "
        + "is sent, but GitHub can see which files are asked for, which names "
        + "your card.",
      "Matches for your card appear here",
      _find,
      choice,
      use
    );
    var shown = new List<Suggestion>();
    choice.SelectionChanged += (_, _) => {
      use.IsEnabled = choice.SelectedIndex >= 0;
      if (choice.SelectedIndex >= 0) {
        output.Text = Community.Describe(shown[choice.SelectedIndex]);
      }
    };
    _find.Click += async (_, _) =>
      await Busy(
        _find,
        null,
        t => Append(output, t),
        async cancel => shown = await Find(choice, output, cancel)
      );
    use.Click += (_, _) => Use(shown[choice.SelectedIndex], output);
  }

  async Task<List<Suggestion>> Find(ComboBox choice, TextBox output, CancellationToken cancel) {
    choice.Items.Clear();
    output.Text = "Reading your hardware and asking GitHub…";
    var machine = await Hardware.Read();
    var (results, skipped) = await Community.Fetch(machine.Gpu, Community.Download, cancel);
    PcReader.KeepCommunity(App.Data, results);
    var shown = Community.Suggest(results, machine, _values.GetValueOrDefault("model", ""));
    output.Text =
      shown.Count == 0
        ? $"Nothing shared yet for {machine.Gpu} with {machine.VramGiB:0}"
          + $" GB. Run the "
          + "Benchmark tab and press Share to be the first."
        : "";
    if (skipped > 0) {
      output.AppendText(
        $"\n{skipped}" + $" file(s) could not be read or were refused as unsafe or incomplete."
      );
    }
    foreach (var s in shown) {
      choice.Items.Add((s.SameModel ? "" : "Other model: ") + s.Result.Name);
    }
    if (shown.Count > 0) {
      choice.SelectedIndex = 0;
    }
    return shown;
  }

  void Use(Suggestion s, TextBox output) {
    if (
      !Ask(
        "Save these settings as a new profile and select it? Files, folders, "
          + "tools, "
          + "network and memory safety settings stay as yours."
          + (s.SameModel ? "" : "\n\nThey were measured with a different model.")
      )
    ) {
      return;
    }
    try {
      var next = s.Result.ApplyTo(_values);
      string name = $"Shared {DateTime.Now:yyyy-MM-dd HH.mm.ss}";
      _saveProfile(name, next);
      _values = new(next);
      output.AppendText($"\n\nSaved and selected the profile \"{name}\".");
    } catch (Exception e) {
      output.AppendText("\n\nNot used: " + e.Message);
    }
  }

  void AddBenchmarkTab() {
    var start = PrimaryButton("Run benchmark");
    var stop = SecondaryButton("Stop");
    var image = SecondaryButton("Save image");
    var data = SecondaryButton("Save data");
    var share = SecondaryButton("Share…");
    var card = new Image {
      Width = 480,
      Height = 270,
      Margin = new Thickness(0, 8, 0, 0),
      Visibility = Visibility.Collapsed,
    };
    System.Windows.Automation.AutomationProperties.SetName(card, "Benchmark card");
    var row = new StackPanel { Width = 700, Children = { card } };
    var log = AddPage(
      "Benchmark",
      "Loads your model, times three runs, checks the answers and makes a "
        + "card you "
        + "can post. Close other programs first.",
      "Each run appears here",
      start,
      stop,
      image,
      data,
      share,
      row
    );
    void Ready() {
      stop.IsEnabled = false;
      image.IsEnabled = data.IsEnabled = _measured != null;
      share.IsEnabled =
        _measured != null && _measured.Problems().Count == 0 && _unshared.Count == 0;
    }
    Ready();
    stop.Click += (_, _) => _work?.Cancel();
    start.Click += async (_, _) => {
      if (_work == null) {
        _measured = null;
        card.Visibility = Visibility.Collapsed;
        Ready();
      }
      await Busy(start, stop, t => Append(log, t), cancel => Measure(log, card, cancel));
      Ready();
    };
    image.Click += (_, _) => SaveImage(log);
    data.Click += (_, _) => SaveData(log);
    share.Click += (_, _) => Share(log);
  }

  async Task Measure(TextBox log, Image card, CancellationToken cancel) {
    log.Clear();
    var machine = await Hardware.Read();
    var values = new Dictionary<string, string>(_values);
    var result = await Benchmark.Run(
      _engine,
      _engineDir,
      values,
      machine,
      Slots(),
      line => Dispatcher.Invoke(() => Append(log, line)),
      cancel
    );
    _measured = result;
    SpeedBook.Record(
      App.Data,
      values,
      result.Measured.PromptPerSecond,
      result.Measured.ReplyPerSecond,
      machine.Gpu
    );
    _unshared = SharedResult.Unshared(values);
    card.Source = BenchmarkCard.Draw(result, _unshared);
    card.Visibility = Visibility.Visible;
    var bad = result.Problems();
    Append(
      log,
      bad.Count > 0 ? "Not a valid result: " + string.Join(" ", bad)
        : _unshared.Count > 0
          ? "Valid, but it cannot be shared because these settings are not in a "
            + "shared "
            + $"file: {string.Join(", ", _unshared)}."
        : "Done."
    );
  }

  void SaveImage(TextBox log) {
    var d = new Microsoft.Win32.SaveFileDialog {
      FileName = "cruxdesk-benchmark.png",
      Filter = "PNG image|*.png",
    };
    if (d.ShowDialog(this) == true) {
      Try(log, () => BenchmarkCard.Save(BenchmarkCard.Draw(_measured, _unshared), d.FileName));
    }
  }

  void SaveData(TextBox log) {
    var d = new Microsoft.Win32.SaveFileDialog {
      FileName = _measured.FileName,
      Filter = "Benchmark data|*.json",
    };
    if (d.ShowDialog(this) == true) {
      Try(log, () => File.WriteAllText(d.FileName, _measured.ToJson()));
    }
  }

  void Share(TextBox log) {
    if (_measured.Mentions(Environment.UserName, Environment.MachineName)) {
      Append(
        log,
        "Not shared: the model's file name holds your user name or this "
          + "computer's name. "
          + "Rename the file and run the benchmark again."
      );
      return;
    }
    if (!Preview(_measured.ToJson())) {
      return;
    }
    var (url, copy) = Community.Submission(_measured);
    Try(log, () => {
      if (copy) {
        Clipboard.SetText(_measured.ToJson());
        Append(log, "The data is copied. Paste it into the page that opens.");
      }
      Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    });
  }

  bool Preview(string json) {
    var window = new Window {
      Title = "What will be shared",
      Owner = this,
      Width = 640,
      Height = 560,
      WindowStartupLocation = WindowStartupLocation.CenterOwner,
    };
    var ok = PrimaryButton("Open GitHub");
    var no = SecondaryButton("Cancel");
    no.IsCancel = true;
    ok.Click += (_, _) => window.DialogResult = true;
    var lead = new TextBlock {
      Text =
        "This is everything that will be published, under your GitHub account, "
        + "for "
        + "anyone to read. Nothing is sent until you submit it on GitHub.",
      TextWrapping = TextWrapping.Wrap,
      Margin = new Thickness(0, 0, 0, 8),
    };
    var buttons = new StackPanel {
      Orientation = Orientation.Horizontal,
      HorizontalAlignment = HorizontalAlignment.Right,
      Margin = new Thickness(0, 8, 0, 0),
      Children = { no, ok },
    };
    var panel = new DockPanel { Margin = new Thickness(16) };
    DockPanel.SetDock(lead, Dock.Top);
    DockPanel.SetDock(buttons, Dock.Bottom);
    panel.Children.Add(lead);
    panel.Children.Add(buttons);
    panel.Children.Add(
      new TextBox {
        Text = json,
        IsReadOnly = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        FontFamily = new("Cascadia Mono, Consolas"),
      }
    );
    window.Content = panel;
    return window.ShowDialog() == true;
  }

  static void Try(TextBox log, Action act) {
    try {
      act();
    } catch (Exception e) {
      Append(log, e.Message);
    }
  }
}
