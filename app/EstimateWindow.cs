using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace CruxDesk;

public record EstimateHost(
  Func<Dictionary<string, string>> Values,
  Func<Pc> Pc,
  Action<Fix> Apply
);

public class EstimateWindow : Window {
  const string _noSpeed =
    "Speed: not enough to go on. Load the model and run the benchmark " + "under Optimize.";
  readonly StackPanel _body = new() { Margin = new Thickness(20, 16, 20, 20) };
  readonly EstimateHost _host;
  readonly string _name;
  readonly long _bytes;
  readonly ModelShape _shape;

  public EstimateWindow(EstimateHost host, string name, long bytes, ModelShape shape) {
    (_host, _name, _bytes, _shape) = (host, name, bytes, shape);
    Title = "Will it run?";
    Width = 560;
    Height = 520;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    SetResourceReference(BackgroundProperty, "Bg");
    SetResourceReference(ForegroundProperty, "T1");
    var scroll = new ScrollViewer { Content = _body };
    scroll.SetResourceReference(BackgroundProperty, "Bg");
    Content = scroll;
    Refresh();
    Activated += (_, _) => Refresh();
  }

  public void Refresh() {
    var values = _host.Values();
    var pc = _host.Pc();
    var estimate = Estimate.Of(new(_name, _bytes, _shape, values), pc);
    _body.Children.Clear();
    Add(Path.GetFileName(_name), "T3", 12);
    Add(estimate.Headline, "T1", 18);
    if (estimate.Use is { } use) {
      AddMemory(use, pc);
      Add(estimate.Speed?.Text ?? (estimate.Verdict == Verdict.TooBig ? "" : _noSpeed), "T2");
      AddFixes(estimate.Fixes);
    }
    foreach (string note in estimate.Notes) {
      Add(note, "T3", 12);
    }
  }

  public static string CardLine(Footprint use, Pc pc) =>
    $"Graphics card: about {use.GpuGiB:0.0} GB needed, "
    + (
      pc.VramGiB > 0
        ? $"{Estimate.CardBudgetGiB(pc):0.0} GB free to use (estimated)"
        : "size not known (estimated)"
    );

  public static string MemoryLine(Footprint use, Pc pc) =>
    $"System memory: about {use.RamGiB:0.0} GB needed, "
    + $"{Estimate.MemoryBudgetGiB(pc):0.0} of {pc.RamGiB:0}"
    + $" GB free to use (estimated)";

  void AddMemory(Footprint use, Pc pc) {
    Add(CardLine(use, pc), "T1");
    Add(
      $"Model {use.GpuWeightsGiB:0.0} GB, chat memory {use.GpuChatGiB:0.0}"
        + $" GB, working space "
        + $"{use.GpuWorkGiB:0.0} GB, expert cache {use.GpuCacheGiB:0.0} GB, other "
        + $"{use.GpuExtraGiB:0.0} GB",
      "T3",
      12
    );
    Add(MemoryLine(use, pc), "T1");
    Add(
      $"Model {use.RamWeightsGiB:0.0} GB, chat memory {use.RamChatGiB:0.0}"
        + $" GB, engine and "
        + $"prompt cache {use.RamOtherGiB:0.0} GB",
      "T3",
      12
    );
  }

  void AddFixes(List<Fix> fixes) {
    if (fixes.Count > 0) {
      Add("Changes that would help (estimated):", "T1");
    }
    foreach (var fix in fixes) {
      var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
      var apply = new Button {
        Content = "Apply",
        Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
      };
      AutomationProperties.SetName(apply, "Apply " + fix.Text);
      apply.Click += (_, _) => {
        _host.Apply(fix);
        Refresh();
      };
      DockPanel.SetDock(apply, Dock.Right);
      row.Children.Add(apply);
      row.Children.Add(Line(fix.Text, "T2"));
      _body.Children.Add(row);
    }
  }

  void Add(string text, string brush, double size = 14) {
    if (text != "") {
      _body.Children.Add(Line(text, brush, size));
    }
  }

  static TextBlock Line(string text, string brush, double size = 14) {
    var t = new TextBlock {
      Text = text,
      FontSize = size,
      TextWrapping = TextWrapping.Wrap,
      Margin = new Thickness(0, 4, 0, 4),
    };
    t.SetResourceReference(TextBlock.ForegroundProperty, brush);
    return t;
  }
}
