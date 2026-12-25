using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace CruxDesk;

public partial class OptimizeWindow : Window {
  const string _gguf = "GGUF model|*.gguf";
  const string _matrix = "Importance matrix|*.gguf;*.dat|All files|*.*";

  readonly TabControl _tabs = new();
  readonly Engine _engine;
  readonly string _engineDir;
  readonly List<string> _modelFolders;
  readonly Action<string, Dictionary<string, string>> _saveProfile;

  Dictionary<string, string> _values;
  CancellationTokenSource _work;
  List<Answer> _lastAnswers;
  List<Step> _recorded = new();

  public OptimizeWindow(
    Engine engine,
    Dictionary<string, string> values,
    string engineDir,
    List<string> modelFolders,
    Action<string, Dictionary<string, string>> saveProfile
  ) {
    _engine = engine;
    _values = values;
    _engineDir = engineDir;
    _modelFolders = modelFolders;
    _saveProfile = saveProfile;
    Title = "Optimize";
    Width = 760;
    Height = 600;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    AddTunerTab();
    AddHardwareTab();
    AddQualityTab();
    AddExpertsTab();
    AddQuantizeTab();
    AddTimelineTab();
    AddCommunityTab();
    AddBenchmarkTab();
    GreyOutUnavailableTabs();
    var root = new Grid();
    root.SetResourceReference(Panel.BackgroundProperty, "Bg");
    root.Children.Add(_tabs);
    Content = root;
    Closing += (_, _) => _work?.Cancel();
  }

  public void Show(int tab) => _tabs.SelectedIndex = tab;

  async Task Busy(Button go, Button stop, Action<string> say, Func<CancellationToken, Task> job) {
    if (_work != null) {
      say("Wait for the other job to finish.");
      return;
    }
    _work = new CancellationTokenSource();
    go.IsEnabled = false;
    if (stop != null) {
      stop.IsEnabled = true;
    }
    try {
      await job(_work.Token);
    } catch (OperationCanceledException) {
      say("Stopped.");
    } catch (Exception e) {
      say(e.Message);
    } finally {
      _work = null;
      go.IsEnabled = true;
      if (stop != null) {
        stop.IsEnabled = false;
      }
    }
  }

  static string QualityFile() {
    return Path.Combine(App.Data, "quality.json");
  }

  static string Slots() {
    return Path.Combine(App.Data, "slots");
  }

  static void Append(TextBox output, string line) {
    output.AppendText(line + "\n");
  }

  static Button SecondaryButton(string text) {
    return new() { Content = text, Margin = new Thickness(0, 0, 8, 0) };
  }

  static Button PrimaryButton(string text) {
    var button = SecondaryButton(text);
    button.Style = (Style)Application.Current.FindResource("Primary");
    return button;
  }

  bool Ask(string question) {
    return MessageBox.Show(
        this,
        question,
        "CruxDesk",
        MessageBoxButton.OKCancel,
        MessageBoxImage.Question,
        MessageBoxResult.Cancel
      ) == MessageBoxResult.OK;
  }

  TextBox AddPage(string header, string intro, string empty, params UIElement[] controls) {
    var bar = new WrapPanel { Margin = new Thickness(0, 12, 0, 12) };
    foreach (var c in controls) {
      bar.Children.Add(c);
    }
    var top = new StackPanel();
    var lead = new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap };
    lead.SetResourceReference(TextBlock.ForegroundProperty, "T2");
    top.Children.Add(lead);
    top.Children.Add(bar);
    var output = new TextBox {
      IsReadOnly = true,
      TextWrapping = TextWrapping.Wrap,
      VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
      FontFamily = new FontFamily("Cascadia Mono, Consolas"),
    };
    AutomationProperties.SetName(output, header + " results");
    var panel = new DockPanel { Margin = new Thickness(16) };
    DockPanel.SetDock(top, Dock.Top);
    panel.Children.Add(top);
    var hint = new TextBlock {
      Text = empty,
      HorizontalAlignment = HorizontalAlignment.Center,
      VerticalAlignment = VerticalAlignment.Center,
      IsHitTestVisible = false,
    };
    hint.SetResourceReference(TextBlock.ForegroundProperty, "T3");
    output.TextChanged += (_, _) =>
      hint.Visibility = output.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    panel.Children.Add(new Grid { Children = { output, hint } });
    _tabs.Items.Add(new TabItem { Header = header, Content = panel });
    return output;
  }

  void AddTunerTab() {
    var thorough = new CheckBox {
      Content =
        "Thorough (adds untested settings, measures each 3 times; leave it " + "overnight)",
      VerticalAlignment = VerticalAlignment.Center,
    };
    var start = PrimaryButton("Start tuning");
    var stop = SecondaryButton("Stop");
    stop.IsEnabled = false;
    var tuneLog = AddPage(
      "Auto-tuner",
      Engines.Describe(Engines.Of(_values), _engine.ServerKind)
        + "\n\nLoads the model again and again with one setting changed, "
        + "measures it, and keeps what is faster and still answers correctly. "
        + "The result is saved as a new profile. Close other programs first. "
        + "This uses the graphics card the whole time.",
      "Each try and its result appears here",
      start,
      stop,
      thorough
    );
    stop.Click += (_, _) => _work?.Cancel();
    start.Click += async (_, _) => await Tune(start, stop, thorough.IsChecked == true, tuneLog);
  }

  async Task Tune(Button start, Button stop, bool thorough, TextBox log) {
    void Say(string line) =>
      Dispatcher.Invoke(() => {
        Append(log, line);
        log.ScrollToEnd();
      });
    var bad = Settings.Validate(_values);
    if (bad.Count > 0) {
      Say(string.Join("\n", bad));
      return;
    }
    if (!ConfirmTuning(thorough)) {
      return;
    }
    await Busy(start, stop, Say, async cancel => {
      var tuner = new Tuner(_engine, _engineDir, App.Data, Say);
      var best = await tuner.Run(_values, thorough, cancel);
      if (best.All(p => _values.GetValueOrDefault(p.Key) == p.Value)) {
        Say("Done. Nothing beat your current settings.");
        return;
      }
      string name = $"Tuned {DateTime.Now:yyyy-MM-dd HH.mm}";
      _saveProfile(name, best);
      _values = new(best);
      Say($"Done. Saved and selected the profile \"{name}\".");
    });
  }

  bool ConfirmTuning(bool thorough) {
    if (Engines.Of(_values) == Family.External) {
      return Ask(
        "Start tuning? The server loads the model many times. Its settings "
          + "have not "
          + "been tried against a real LM Studio or Ollama yet, so check the "
          + "results."
      );
    }
    string warning = thorough
      ? $"\n\nThorough also tries settings never run with a real model here: "
        + $"{string.Join(", ", Tuner.UntestedNames)}"
        + $". The safety monitor stops runaway memory use, but it cannot recover "
        + $"a frozen graphics card."
      : "";
    return Ask(
      "Start tuning? The model is loaded many times and the graphics card is "
        + "busy until it finishes."
        + warning
    );
  }

  void AddHardwareTab() {
    var look = PrimaryButton("Check this PC");
    var report = AddPage(
      "Hardware",
      "What this PC has, which of your models fit, and what an upgrade would " + "change.",
      "Your hardware and model fit appear here",
      look
    );
    look.Click += async (_, _) => {
      look.IsEnabled = false;
      report.Text = "Reading your hardware…";
      try {
        var machine = await Hardware.Read();
        var values = new Dictionary<string, string>(_values);
        var pc = PcReader.Read(values, _engine.Status != Engine.State.Off, App.Data);
        report.Text = await Task.Run(() =>
          Hardware.Report(machine, Models.Local(_modelFolders), Tuner.History(App.Data), model =>
            Judged(model, values, pc)
          )
        );
      } catch (Exception e) {
        report.Text = "Could not read the hardware: " + e.Message;
      }
      look.IsEnabled = true;
    };
  }

  static string Judged(Model model, Dictionary<string, string> values, Pc pc) {
    var shape = ModelReader.Local(model.Files.Select(f => f.Path).ToList());
    if (shape == null) {
      return null;
    }
    var estimate = Estimate.Of(new(model.Files[0].Path, model.Size, shape, values), pc);
    return estimate.Use == null ? null : estimate.Headline + " with your settings (estimated)";
  }

  void AddQualityTab() {
    var check = PrimaryButton("Check quality now");
    var keep = SecondaryButton("Use as reference");
    keep.IsEnabled = false;
    var result = AddPage(
      "Quality guard",
      "Asks a few questions with known answers, including a detail hidden in "
        + "a long text. Save a reference from settings you trust, then check "
        + "again after changing anything. It is a smoke test, not a full "
        + "benchmark.",
      "Answers appear here",
      check,
      keep
    );
    check.Click += async (_, _) => {
      keep.IsEnabled = false;
      await Busy(
        check,
        null,
        t => Append(result, t),
        cancel => CheckQuality(result, keep, cancel)
      );
    };
    keep.Click += (_, _) => {
      var all = Store.Load<Dictionary<string, List<Answer>>>(QualityFile());
      all[ModelKey()] = _lastAnswers;
      Store.Save(QualityFile(), all);
      keep.IsEnabled = false;
      result.AppendText("\n\nSaved as the reference for this model.");
    };
  }

  string ModelKey() {
    return Engines.Of(_values) == Family.External
      ? "remote:" + _values.GetValueOrDefault("remoteModel", "")
      : _values["model"];
  }

  async Task CheckQuality(TextBox result, Button keep, CancellationToken cancel) {
    result.Text = "Loading the model and asking…\n";
    try {
      var problems = await _engine.Start(_engineDir, new(_values), Slots(), cancel);
      if (problems.Count > 0) {
        result.AppendText(string.Join("\n", problems));
        return;
      }
      _lastAnswers = await Quality.Run(_engine, cancel);
    } finally {
      _engine.Stop();
    }
    var reference = Store
      .Load<Dictionary<string, List<Answer>>>(QualityFile())
      .GetValueOrDefault(ModelKey());
    var (ok, summary) = Quality.Compare(
      _lastAnswers,
      reference?.Count == _lastAnswers.Count ? reference : null
    );
    result.Text =
      (ok ? "PASSED: " : "WORSE: ")
      + summary
      + "\n\n"
      + string.Join(
        "\n",
        Quality.Cases.Select(
          (c, i) =>
            $"{(_lastAnswers[i].Passed ? "ok  " : "no  ")} {c.Name}: " + $"{_lastAnswers[i].Text}"
        )
      )
      + (reference == null ? "\n\nNo reference saved for this model yet." : "");
    keep.IsEnabled = true;
  }

  void AddExpertsTab() {
    var record = PrimaryButton("Record a profile");
    var map = AddPage(
      "Experts",
      "Loads the model with expert tracing, runs your recent chat messages "
        + "through it (or the quality questions), and shows which experts they "
        + "use. Tracing is slow, so it is only for profiling.",
      "Expert use appears here",
      record
    );
    map.TextWrapping = TextWrapping.NoWrap;
    map.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
    record.Click += async (_, _) =>
      await Busy(record, null, t => Append(map, t), cancel => ProfileExperts(map, cancel));
  }

  async Task ProfileExperts(TextBox map, CancellationToken cancel) {
    string trace = Path.Combine(App.Data, "experts.bin");
    var prompts = Store
      .Load<List<Chat>>(Path.Combine(App.Data, "chats.json"))
      .SelectMany(c => c.Messages)
      .Where(m => m.Role == "user" && m.Content.Length > 0)
      .Select(m => m.Content)
      .Take(8)
      .ToList();
    if (prompts.Count == 0) {
      prompts = Quality.Cases.Select(c => c.Prompt).ToList();
    }
    var v = new Dictionary<string, string>(_values) { ["expertTrace"] = trace };
    var problems = Settings.Validate(v);
    if (problems.Count > 0) {
      map.Text = string.Join("\n", problems);
      return;
    }
    map.Text = "Loading the model and recording…\n";
    try {
      Directory.CreateDirectory(App.Data);
      problems = await _engine.Start(_engineDir, v, Slots(), cancel);
      if (problems.Count > 0) {
        map.AppendText(string.Join("\n", problems));
        return;
      }
      foreach (string p in prompts) {
        await Quality.Ask(_engine, p, null, 128, cancel);
      }
    } finally {
      _engine.Stop();
    }
    map.Text = File.Exists(trace)
      ? await Task.Run(() => Experts.Report(Experts.Read(trace), Experts.Count(trace)))
      : "The engine wrote no trace.";
  }

  static TextBox Field(string value, double width = 460) =>
    new() {
      Text = value,
      Width = width,
      Margin = new Thickness(0, 0, 6, 6),
    };

  static FrameworkElement Line(string label, params UIElement[] parts) {
    var line = new WrapPanel { Width = 700 };
    line.Children.Add(
      new TextBlock {
        Text = label,
        Width = 130,
        VerticalAlignment = VerticalAlignment.Center,
      }
    );
    foreach (var part in parts) {
      if (part is TextBox box) {
        AutomationProperties.SetName(box, label);
      }
      line.Children.Add(part);
    }
    return line;
  }

  Button Pick(TextBox into, string filter, bool save = false) {
    var b = SecondaryButton("Browse");
    b.Click += (_, _) => {
      Microsoft.Win32.FileDialog d = save
        ? new Microsoft.Win32.SaveFileDialog { OverwritePrompt = false }
        : new Microsoft.Win32.OpenFileDialog();
      d.Filter = filter;
      if (d.ShowDialog(this) == true) {
        into.Text = d.FileName;
      }
    };
    return b;
  }

  void AddQuantizeTab() {
    var source = Field("");
    var target = Field("");
    var matrix = Field("");
    var type = new ComboBox {
      ItemsSource = Quantizer.Types,
      SelectedIndex = 0,
      Width = 140,
      Margin = new Thickness(0, 0, 6, 6),
    };
    var rules = Field("");
    rules.AcceptsReturn = true;
    rules.Height = 50;
    var again = new CheckBox {
      Content = "The source is already quantized (allow it; loses quality)",
      Margin = new Thickness(0, 0, 0, 6),
    };
    var estimate = SecondaryButton("Estimate size");
    var make = PrimaryButton("Quantize");
    var build = SecondaryButton("Build matrix from my chats");
    var halt = SecondaryButton("Stop");
    halt.IsEnabled = false;
    var log = AddPage(
      "Quantize",
      "Makes a smaller copy of a model. The source should be the full F16 or "
        + "BF16 version: shrinking an already quantized model loses quality. The "
        + "source file is not changed.",
      "Progress appears here",
      Line("Source model", source, Pick(source, _gguf)),
      Line("Save as", target, Pick(target, _gguf, save: true)),
      Line("Type", type),
      Line("Importance matrix", matrix, Pick(matrix, _matrix)),
      Line("Layer rules", rules),
      Line("", again),
      Line("", estimate, make, build, halt)
    );
    var print = StreamInto(log);
    halt.Click += (_, _) => _work?.Cancel();
    Task Job(Button go, bool dry) => Busy(go, halt, print, async cancel => {
        log.Clear();
        await Quantizer.Make(
          Quantizer.Tool("llama-quantize", _engineDir),
          source.Text.Trim(),
          target.Text.Trim(),
          (string)type.SelectedItem,
          matrix.Text.Trim(),
          rules.Text,
          dry,
          print,
          cancel,
          again.IsChecked == true
        );
        print(
          dry ? "Estimate only. Nothing was written." : "Done. Add it under Models to use it."
        );
      });
    estimate.Click += async (_, _) => await Job(estimate, true);
    make.Click += async (_, _) => await Job(make, false);
    build.Click += async (_, _) => {
      if (
        !Ask(
          "Build the importance matrix? This runs the full source model on the "
            + "processor. For a large model it can take many hours."
        )
      ) {
        return;
      }
      await Busy(build, halt, print, async cancel => {
        log.Clear();
        matrix.Text = await BuildMatrix(source.Text.Trim(), print, cancel);
        print("Done. The matrix is filled in above.");
      });
    };
  }

  Action<string> StreamInto(TextBox log) {
    var lines = new ConcurrentQueue<string>();
    var pump = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
    pump.Tick += (_, _) => Drain(lines, log);
    pump.Start();
    Closed += (_, _) => pump.Stop();
    return lines.Enqueue;
  }

  static void Drain(ConcurrentQueue<string> lines, TextBox log) {
    if (lines.IsEmpty) {
      return;
    }
    var more = new System.Text.StringBuilder();
    while (lines.TryDequeue(out string l)) {
      more.AppendLine(l);
    }
    log.AppendText(more.ToString());
    if (log.Text.Length > 60_000) {
      log.Text = log.Text[^40_000..];
    }
    log.ScrollToEnd();
  }

  async Task<string> BuildMatrix(string source, Action<string> print, CancellationToken cancel) {
    Directory.CreateDirectory(App.Data);
    string text = Path.Combine(App.Data, "imatrix-text.txt");
    File.WriteAllText(
      text,
      Quantizer.ChatText(Store.Load<List<Chat>>(Path.Combine(App.Data, "chats.json")))
    );
    string made = Path.Combine(
      App.Data,
      $"imatrix-{Path.GetFileNameWithoutExtension(source)}.gguf"
    );
    await Quantizer.Imatrix(
      Quantizer.Tool("llama-imatrix", _engineDir),
      source,
      text,
      made,
      print,
      cancel
    );
    return made;
  }

  void AddTimelineTab() {
    var trace = PrimaryButton("Record a reply");
    var zoom = new Slider {
      Minimum = 1,
      Maximum = 200,
      Value = 20,
      Width = 200,
      VerticalAlignment = VerticalAlignment.Center,
      ToolTip = "Zoom",
    };
    var strip = new ScrollViewer {
      HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
      VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
      Width = 700,
      Height = 76,
    };
    var legend = Legend();
    var times = AddPage(
      "Timeline",
      "Records every GPU kernel while the model writes one short reply, "
        + "using a separate timing build of the engine. Kernels run one at a "
        + "time while recording, so compare parts with each other, not with "
        + "normal speed.",
      "Time per kind of work appears here",
      trace,
      zoom,
      legend,
      strip
    );
    void Redraw() => strip.Content = Timeline.Draw(_recorded, zoom.Value);
    zoom.ValueChanged += (_, _) => Redraw();
    trace.Click += async (_, _) =>
      await Busy(
        trace,
        null,
        t => Append(times, t),
        async cancel => {
          if (await RecordTimeline(times, cancel)) {
            Redraw();
            times.Text = Timeline.Summary(_recorded);
          }
        }
      );
  }

  static WrapPanel Legend() {
    var legend = new WrapPanel { Width = 700 };
    for (int i = 0; i < Timeline.Groups.Length; i++) {
      legend.Children.Add(
        new System.Windows.Shapes.Rectangle {
          Width = 10,
          Height = 10,
          Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Timeline.Colors[i])),
          Margin = new Thickness(0, 0, 4, 0),
        }
      );
      legend.Children.Add(
        new TextBlock {
          Text = Timeline.Groups[i],
          FontSize = 12,
          Margin = new Thickness(0, 0, 14, 0),
        }
      );
    }
    return legend;
  }

  async Task<bool> RecordTimeline(TextBox times, CancellationToken cancel) {
    if (
      !Ask(
        "Record a reply? This loads the model into the graphics card with the "
          + "timing build of the engine."
      )
    ) {
      return false;
    }
    times.Text = "Loading the model and recording…\n";
    var steps = await Timeline.Record(
      _engine,
      Path.Combine(App.Root, "engine-timeline"),
      _values,
      Path.Combine(App.Data, "timeline.jsonl"),
      "Describe a lighthouse in two sentences.",
      cancel
    );
    _recorded = steps.Skip(steps.Count / 2).ToList();
    return true;
  }

  void GreyOutUnavailableTabs() {
    var family = Engines.Of(_values);
    foreach (TabItem t in _tabs.Items) {
      string why = (string)t.Header switch {
        "Experts" or "Timeline" when family != Family.Crux =>
          "This tool needs the CruxVK engine: it changes or reads settings that "
            + "other engines do not have.",
        "Quantize" when family == Family.External =>
          "Quantizing needs llama-quantize from a llama.cpp build. Choose the "
            + "engine \"llama.cpp\" and its folder under Settings.",
        _ => null,
      };
      if (why == null || t.Content is not DockPanel panel) {
        continue;
      }
      var note = new TextBlock {
        Text = why,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 12),
        FontWeight = FontWeights.SemiBold,
      };
      DockPanel.SetDock(note, Dock.Top);
      t.Content = new StackPanel {
        Margin = new Thickness(16),
        Children = {
          note,
          new Border {
            Child = panel,
            IsEnabled = false,
            Opacity = 0.5,
            Height = 400,
          },
        },
      };
    }
  }
}
