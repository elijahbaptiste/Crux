using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace CruxDesk;

public class DashboardWindow : Window {
  record Plot(
    Border Card,
    Canvas Canvas,
    Polyline Line,
    TextBlock Now,
    TextBlock Peak,
    string Unit
  );

  static readonly FontFamily _mono = new("Cascadia Mono, Consolas");

  public DashboardWindow(Meter meter) {
    Title = "Performance";
    Width = 720;
    Height = 640;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    var speed = Chart("Writing speed, last 5 minutes", "tok/s", "Accent", 120);
    var vram = Chart("Graphics memory", "GB", "T2", 56);
    var ram = Chart("Free memory", "GB", "T2", 56);
    var pair = new Grid {
      Margin = new Thickness(0, 12, 0, 24),
      ColumnDefinitions = {
        new(),
        new() { Width = new GridLength(12) },
        new(),
      },
    };
    Grid.SetColumn(ram.Card, 2);
    pair.Children.Add(vram.Card);
    pair.Children.Add(ram.Card);
    var table = ReplyTable();
    var page = new StackPanel {
      Margin = new Thickness(24),
      Children = { speed.Card, pair, Label("Replies", "T2", 12), table },
    };
    var scroll = new ScrollViewer { Content = page };
    var root = new Grid { Children = { scroll } };
    root.SetResourceReference(Panel.BackgroundProperty, "Bg");
    Content = root;

    var plots = new (Plot Plot, Func<Sample, double> Value)[] {
      (speed, s => s.TokensPerSecond),
      (vram, s => s.Vram),
      (ram, s => s.FreeRam),
    };
    foreach (var (plot, value) in plots) {
      ShowValueOnHover(meter, plot, value);
    }
    void Refresh() {
      foreach (var (plot, value) in plots) {
        Draw(meter, plot, value);
      }
      string text = ReplyReport(meter);
      if (table.Text != text) {
        table.Text = text;
      }
    }
    var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
    timer.Tick += (_, _) => Refresh();
    timer.Start();
    Closed += (_, _) => timer.Stop();
    Loaded += (_, _) => Refresh();
  }

  static TextBlock Label(string text, string brush, double size) {
    var t = new TextBlock { Text = text, FontSize = size };
    t.SetResourceReference(TextBlock.ForegroundProperty, brush);
    return t;
  }

  static Plot Chart(string name, string unit, string stroke, double height) {
    var now = Label("–", "T1", 24);
    now.FontFamily = _mono;
    var peak = Label("", "T3", 12);
    peak.VerticalAlignment = VerticalAlignment.Bottom;
    peak.Margin = new Thickness(12, 0, 0, 4);
    var head = new StackPanel { Orientation = Orientation.Horizontal, Children = { now, peak } };
    var line = new Polyline { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
    line.SetResourceReference(Shape.StrokeProperty, stroke);
    var canvas = new Canvas {
      Height = height,
      Background = Brushes.Transparent,
      Children = { line },
    };
    var floor = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = canvas };
    floor.SetResourceReference(Border.BorderBrushProperty, "Line");
    var card = new Border {
      CornerRadius = new CornerRadius(12),
      Padding = new Thickness(16, 12, 16, 16),
      Child = new StackPanel { Children = { Label(name, "T2", 12), head, floor } },
    };
    card.SetResourceReference(Border.BackgroundProperty, "Card");
    return new(card, canvas, line, now, peak, unit);
  }

  static TextBox ReplyTable() {
    var table = new TextBox {
      IsReadOnly = true,
      Height = 144,
      VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
      FontFamily = _mono,
      FontSize = 12,
      ToolTip =
        "A pause is a gap of more than half a second while the model was "
        + "writing. Long or frequent pauses mean memory is running short or "
        + "another program is using the graphics card.",
    };
    AutomationProperties.SetName(table, "Recent replies");
    return table;
  }

  static void ShowValueOnHover(Meter meter, Plot plot, Func<Sample, double> value) {
    plot.Canvas.MouseMove += (_, e) => {
      int i = (int)
        Math.Round(e.GetPosition(plot.Canvas).X / Math.Max(1, plot.Canvas.ActualWidth) * 299);
      plot.Canvas.ToolTip =
        i < meter.Samples.Count
          ? $"{value(meter.Samples.ElementAt(i)):0.0} {plot.Unit}, "
            + $"{meter.Samples.Count - 1 - i} s ago"
          : null;
    };
  }

  static void Draw(Meter meter, Plot c, Func<Sample, double> value) {
    var values = meter.Samples.Select(value).ToList();
    double top = Math.Max(1e-9, values.DefaultIfEmpty(0).Max());
    double width = Math.Max(100, c.Canvas.ActualWidth);
    double height = c.Canvas.Height;
    c.Line.Points = new PointCollection(
      values.Select(
        (v, i) => new Point(i * width / 299, height - 1 - (height - 4) * Math.Max(0, v) / top)
      )
    );
    if (values.Count == 0) {
      return;
    }
    c.Now.Text = $"{values[^1]:0.0} {c.Unit}";
    c.Peak.Text = $"highest {top:0.0}";
  }

  static string ReplyReport(Meter meter) {
    string text =
      meter.Replies.Count == 0
        ? "Timing for each reply appears here"
        : "Time      Reading  Writing     Pauses (over 0.5 s)  Total\n"
          + string.Join(
            "\n",
            meter
              .Replies.AsEnumerable()
              .Reverse()
              .Select(r =>
                $"{r.At:HH:mm:ss}  {r.ReadSeconds, 6:0.0}s  "
                + $"{r.WriteTokensPerSecond, 6:0.0} tok/s  {r.Stalls, 3}, longest "
                + $"{r.LongestStall:0.0}s  {r.Seconds, 6:0.0}s"
              )
          );
    return text;
  }
}
