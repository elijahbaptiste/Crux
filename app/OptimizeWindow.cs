using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CruxDesk;

public class OptimizeWindow : Window {
  readonly TabControl _tabs = new();

  CancellationTokenSource _work;

  public OptimizeWindow(
    Engine engine,
    Dictionary<string, string> values,
    string engineDir,
    List<string> modelFolders,
    Action<string, Dictionary<string, string>> saveProfile
  ) {
    Title = "Optimize";
    Width = 760;
    Height = 600;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    var tabs = this._tabs;
    string ModelKey() =>
      Engines.Of(values) == Family.External
        ? "remote:" + values.GetValueOrDefault("remoteModel", "")
        : values["model"];
    TextBox Page(string header, string intro, string empty, params UIElement[] controls) {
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
      tabs.Items.Add(new TabItem { Header = header, Content = panel });
      return output;
    }
    Button Button(string text) => new() { Content = text, Margin = new Thickness(0, 0, 8, 0) };
    Button Main(string text) =>
      new() {
        Content = text,
        Margin = new Thickness(0, 0, 8, 0),
        Style = (Style)Application.Current.FindResource("Primary"),
      };

    var thorough = new CheckBox {
      Content =
        "Thorough (adds untested settings, measures each 3 times; leave it " + "overnight)",
      VerticalAlignment = VerticalAlignment.Center,
    };
    var start = Main("Start tuning");
    var stop = Button("Stop");
    stop.IsEnabled = false;
    var tuneLog = Page(
      "Auto-tuner",
      Engines.Describe(Engines.Of(values), engine.ServerKind)
        + "\n\nLoads the model again and again with one setting changed, "
        + "measures it, and keeps what is faster and still answers correctly. "
        + "The result is saved as a new profile. Close other programs first. "
        + "This uses the graphics card the whole time.",
      "Each try and its result appears here",
      start,
      stop,
      thorough
    );
    void Say(string line) =>
      Dispatcher.Invoke(() => {
        tuneLog.AppendText(line + "\n");
        tuneLog.ScrollToEnd();
      });
    stop.Click += (_, _) => _work?.Cancel();
    start.Click += async (_, _) => {
      var bad = Settings.Validate(values);
      if (bad.Count > 0) {
        Say(string.Join("\n", bad));
        return;
      }
      if (
        MessageBox.Show(
          this,
          "Start tuning? The model is loaded many times and the graphics card is "
            + "busy until it finishes."
            + (
              thorough.IsChecked == true
                ? $"\n\nThorough also tries settings never run with a real model here: "
                  + $"{string.Join(", ", Tuner.UntestedNames)}"
                  + $". The safety monitor stops runaway memory use, but it cannot recover "
                  + $"a frozen graphics card."
                : ""
            ),
          "CruxDesk",
          MessageBoxButton.OKCancel,
          MessageBoxImage.Question,
          MessageBoxResult.Cancel
        ) != MessageBoxResult.OK
      ) {
        return;
      }
      await Busy(start, stop, Say, async cancel => {
        var best = await new Tuner(engine, engineDir, App.Data, Say).Run(
          values,
          thorough.IsChecked == true,
          cancel
        );
        if (best.All(p => values.GetValueOrDefault(p.Key) == p.Value)) {
          Say("Done. Nothing beat your current settings.");
          return;
        }
        string name = $"Tuned {DateTime.Now:yyyy-MM-dd HH.mm}";
        saveProfile(name, best);
        values = new(best);
        Say($"Done. Saved and selected the profile \"{name}\".");
      });
    };

    var look = Main("Check this PC");
    var report = Page(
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
        report.Text = await Task.Run(() =>
          Hardware.Report(machine, Models.Local(modelFolders), Tuner.History(App.Data))
        );
      } catch (Exception e) {
        report.Text = "Could not read the hardware: " + e.Message;
      }
      look.IsEnabled = true;
    };

    var check = Main("Check quality now");
    var keep = Button("Use as reference");
    keep.IsEnabled = false;
    var result = Page(
      "Quality guard",
      "Asks a few questions with known answers, including a detail hidden in "
        + "a long text. Save a reference from settings you trust, then check "
        + "again after changing anything. It is a smoke test, not a full "
        + "benchmark.",
      "Answers appear here",
      check,
      keep
    );
    string file = Path.Combine(App.Data, "quality.json");
    List<Answer> last = null;
    check.Click += async (_, _) => {
      keep.IsEnabled = false;
      await Busy(
        check,
        null,
        t => result.AppendText(t + "\n"),
        async cancel => {
          result.Text = "Loading the model and asking…\n";
          try {
            var problems = await engine.Start(
              engineDir,
              new(values),
              Path.Combine(App.Data, "slots"),
              cancel
            );
            if (problems.Count > 0) {
              result.AppendText(string.Join("\n", problems));
              return;
            }
            last = await Quality.Run(engine, cancel);
          } finally {
            engine.Stop();
          }
          var reference = Store
            .Load<Dictionary<string, List<Answer>>>(file)
            .GetValueOrDefault(ModelKey());
          var (ok, summary) = Quality.Compare(
            last,
            reference?.Count == last.Count ? reference : null
          );
          result.Text =
            (ok ? "PASSED: " : "WORSE: ")
            + summary
            + "\n\n"
            + string.Join(
              "\n",
              Quality.Cases.Select(
                (c, i) => $"{(last[i].Passed ? "ok  " : "no  ")} {c.Name}: {last[i].Text}"
              )
            )
            + (reference == null ? "\n\nNo reference saved for this model yet." : "");
          keep.IsEnabled = true;
        }
      );
    };
    keep.Click += (_, _) => {
      var all = Store.Load<Dictionary<string, List<Answer>>>(file);
      all[ModelKey()] = last;
      Store.Save(file, all);
      keep.IsEnabled = false;
      result.AppendText("\n\nSaved as the reference for this model.");
    };

    var record = Main("Record a profile");
    var map = Page(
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
      await Busy(
        record,
        null,
        t => map.AppendText(t + "\n"),
        async cancel => {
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
          var v = new Dictionary<string, string>(values) { ["expertTrace"] = trace };
          var problems = Settings.Validate(v);
          if (problems.Count > 0) {
            map.Text = string.Join("\n", problems);
            return;
          }
          map.Text = "Loading the model and recording…\n";
          try {
            Directory.CreateDirectory(App.Data);
            problems = await engine.Start(engineDir, v, Path.Combine(App.Data, "slots"), cancel);
            if (problems.Count > 0) {
              map.AppendText(string.Join("\n", problems));
              return;
            }
            foreach (string p in prompts) {
              await Quality.Ask(engine, p, null, 128, cancel);
            }
          } finally {
            engine.Stop();
          }
          map.Text = File.Exists(trace)
            ? await Task.Run(() => Experts.Report(Experts.Read(trace), Experts.Count(trace)))
            : "The engine wrote no trace.";
        }
      );

    TextBox Field(string value, double width = 460) =>
      new() {
        Text = value,
        Width = width,
        Margin = new Thickness(0, 0, 6, 6),
      };
    FrameworkElement Line(string label, params UIElement[] parts) {
      var line = new WrapPanel { Width = 700 };
      line.Children.Add(
        new TextBlock {
          Text = label,
          Width = 130,
          VerticalAlignment = VerticalAlignment.Center,
        }
      );
      foreach (var part in parts) {
        line.Children.Add(part);
      }
      return line;
    }
    Button Pick(TextBox into, string filter, bool save = false) {
      var b = Button("Browse");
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
    const string Gguf = "GGUF model|*.gguf";
    const string Matrix = "Importance matrix|*.gguf;*.dat|All files|*.*";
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
    var estimate = Button("Estimate size");
    var make = Main("Quantize");
    var build = Button("Build matrix from my chats");
    var halt = Button("Stop");
    halt.IsEnabled = false;
    var log = Page(
      "Quantize",
      "Makes a smaller copy of a model. The source should be the full F16 or "
        + "BF16 version: shrinking an already quantized model loses quality. The "
        + "source file is not changed.",
      "Progress appears here",
      Line("Source model", source, Pick(source, Gguf)),
      Line("Save as", target, Pick(target, Gguf, save: true)),
      Line("Type", type),
      Line("Importance matrix", matrix, Pick(matrix, Matrix)),
      Line("Layer rules", rules),
      Line("", again),
      Line("", estimate, make, build, halt)
    );
    var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
    void Print(string line) => lines.Enqueue(line);
    var pump = new System.Windows.Threading.DispatcherTimer {
      Interval = TimeSpan.FromMilliseconds(300),
    };
    pump.Tick += (_, _) => {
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
    };
    pump.Start();
    Closed += (_, _) => pump.Stop();
    halt.Click += (_, _) => _work?.Cancel();
    Task Job(Button go, bool dry) => Busy(go, halt, Print, async cancel => {
        log.Clear();
        await Quantizer.Make(
          Quantizer.Tool("llama-quantize", engineDir),
          source.Text.Trim(),
          target.Text.Trim(),
          (string)type.SelectedItem,
          matrix.Text.Trim(),
          rules.Text,
          dry,
          Print,
          cancel,
          again.IsChecked == true
        );
        Print(
          dry ? "Estimate only. Nothing was written." : "Done. Add it under Models to use it."
        );
      });
    estimate.Click += async (_, _) => await Job(estimate, true);
    make.Click += async (_, _) => await Job(make, false);
    build.Click += async (_, _) => {
      if (
        MessageBox.Show(
          this,
          "Build the importance matrix? This runs the full source model on the "
            + "processor. For a large model it can take many hours.",
          "CruxDesk",
          MessageBoxButton.OKCancel,
          MessageBoxImage.Question,
          MessageBoxResult.Cancel
        ) != MessageBoxResult.OK
      ) {
        return;
      }
      await Busy(build, halt, Print, async cancel => {
        log.Clear();
        Directory.CreateDirectory(App.Data);
        string text = Path.Combine(App.Data, "imatrix-text.txt");
        File.WriteAllText(
          text,
          Quantizer.ChatText(Store.Load<List<Chat>>(Path.Combine(App.Data, "chats.json")))
        );
        string made = Path.Combine(
          App.Data,
          $"imatrix-{Path.GetFileNameWithoutExtension(source.Text.Trim())}.gguf"
        );
        await Quantizer.Imatrix(
          Quantizer.Tool("llama-imatrix", engineDir),
          source.Text.Trim(),
          text,
          made,
          Print,
          cancel
        );
        matrix.Text = made;
        Print("Done. The matrix is filled in above.");
      });
    };

    var trace = Main("Record a reply");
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
    var times = Page(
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
    List<Step> recorded = new();
    void Redraw() => strip.Content = Timeline.Draw(recorded, zoom.Value);
    zoom.ValueChanged += (_, _) => Redraw();
    trace.Click += async (_, _) =>
      await Busy(
        trace,
        null,
        t => times.AppendText(t + "\n"),
        async cancel => {
          if (
            MessageBox.Show(
              this,
              "Record a reply? This loads the model into the graphics card with the "
                + "timing build of the engine.",
              "CruxDesk",
              MessageBoxButton.OKCancel,
              MessageBoxImage.Question,
              MessageBoxResult.Cancel
            ) != MessageBoxResult.OK
          ) {
            return;
          }
          times.Text = "Loading the model and recording…\n";
          recorded = await Timeline.Record(
            engine,
            Path.Combine(App.Root, "engine-timeline"),
            values,
            Path.Combine(App.Data, "timeline.jsonl"),
            "Describe a lighthouse in two sentences.",
            cancel
          );
          recorded = recorded.Skip(recorded.Count / 2).ToList();
          Redraw();
          times.Text = Timeline.Summary(recorded);
        }
      );

    var family = Engines.Of(values);
    foreach (TabItem t in tabs.Items) {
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

    var root = new Grid();
    root.SetResourceReference(Panel.BackgroundProperty, "Bg");
    root.Children.Add(tabs);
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
}
