using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CruxDesk;

public record CardLine(string Text, double Size, string Color, bool Bold = false);

public static class BenchmarkCard {
  public const int Width = 1200;
  public const int Height = 675;
  public const string Invalid = "NOT A VALID RESULT";
  const string _white = "#F4F4F5";
  const string _grey = "#A1A1AA";
  const string _green = "#4ADE80";
  const string _red = "#F87171";
  const int _margin = 56;

  public static List<CardLine> Lines(SharedResult r, IReadOnlyList<string> unshared) {
    var m = r.Measured;
    var bad = r.Problems();
    bool ok = bad.Count == 0;
    var lines = new List<CardLine> { new("CruxDesk benchmark", 22, _grey) };
    if (!ok) {
      lines.Add(new($"{Invalid}: {bad[0]}", 24, _red, true));
    }
    lines.Add(new($"{m.Gpu}, {Number(m.VramGiB, "0.#")} GB", 40, _white, true));
    lines.Add(new(m.Model, 24, _white));
    lines.Add(
      new(
        $"Reads {Number(m.PromptPerSecond, "0")} tok/s   "
          + $"Writes {Number(m.ReplyPerSecond, "0.0")} tok/s",
        48,
        ok ? _green : _grey,
        true
      )
    );
    lines.Add(
      new(
        $"Median of {m.Runs} runs. {m.PromptTokens} tokens read, {m.ReplyTokens}" + $" written.",
        20,
        _grey
      )
    );
    lines.Add(
      new(
        $"Answer check: {m.ChecksPassed} of {m.ChecksTotal} right",
        24,
        m.ChecksPassed == m.ChecksTotal && m.ChecksTotal > 0 ? _white : _red
      )
    );
    AddSystem(lines, r, unshared);
    return lines;
  }

  public static BitmapSource Draw(SharedResult r, IReadOnlyList<string> unshared) {
    var visual = new DrawingVisual();
    using (var draw = visual.RenderOpen()) {
      draw.DrawRectangle(Brush("#18181B"), null, new(0, 0, Width, Height));
      bool ok = r.Problems().Count == 0;
      draw.DrawRectangle(Brush(ok ? _green : _red), null, new(0, 0, Width, 10));
      double y = 36;
      foreach (var line in Lines(r, unshared)) {
        var text = Format(line);
        draw.DrawText(text, new(_margin, y));
        y += text.Height + 8;
      }
      if (!ok) {
        var stamp = Format(new("NOT VALID", 170, _red, true));
        draw.PushOpacity(0.28);
        draw.PushTransform(new RotateTransform(-18, Width / 2, Height / 2));
        draw.DrawText(stamp, new((Width - stamp.Width) / 2, (Height - stamp.Height) / 2));
        draw.Pop();
        draw.Pop();
      }
    }
    var picture = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
    picture.Render(visual);
    picture.Freeze();
    return picture;
  }

  public static void Save(BitmapSource picture, string path) {
    var png = new PngBitmapEncoder();
    png.Frames.Add(BitmapFrame.Create(picture));
    using var file = File.Create(path);
    png.Save(file);
  }

  static void AddSystem(List<CardLine> lines, SharedResult r, IReadOnlyList<string> unshared) {
    var m = r.Measured;
    var changed = r
      .Values.Where(p => p.Value != Settings.All.First(s => s.Key == p.Key).Default)
      .Select(p => $"{p.Key} {(p.Value == "" ? "auto" : p.Value)}")
      .ToList();
    lines.Add(
      new(
        "Settings: " + (changed.Count == 0 ? "all defaults" : string.Join(", ", changed)),
        18,
        _grey
      )
    );
    if (unshared.Count > 0) {
      lines.Add(new("Also changed: " + string.Join(", ", unshared), 18, _red));
    }
    lines.Add(
      new($"{m.Cpu}, {Number(m.RamGiB, "0")} GB memory. Driver {m.Driver}. {m.Os}", 18, _grey)
    );
    lines.Add(
      new($"Engine {m.EngineKind} {m.EngineVersion}. CruxDesk {m.App}. {m.Date}", 18, _grey)
    );
  }

  static string Number(double value, string format) =>
    value.ToString(format, CultureInfo.InvariantCulture);

  static SolidColorBrush Brush(string color) =>
    new((Color)ColorConverter.ConvertFromString(color));

  static FormattedText Format(CardLine line) =>
    new(
      line.Text,
      CultureInfo.InvariantCulture,
      FlowDirection.LeftToRight,
      new Typeface(
        new FontFamily("Segoe UI"),
        FontStyles.Normal,
        line.Bold ? FontWeights.SemiBold : FontWeights.Normal,
        FontStretches.Normal
      ),
      line.Size,
      Brush(line.Color),
      1
    ) {
      MaxTextWidth = Width - 2 * _margin,
      MaxLineCount = 2,
      Trimming = TextTrimming.CharacterEllipsis,
    };
}
