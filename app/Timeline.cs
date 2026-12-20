using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CruxDesk;

public record Kernel(string Kind, string Tensor, double Start, double Length); // microseconds inside its step
public record Step(double Wait, List<Kernel> Kernels) // Wait: GPU idle before this step
{
    public double Busy => Kernels.Count == 0 ? 0 : Kernels[^1].Start + Kernels[^1].Length;
}

// Reads what the timing build of the engine writes (CRUXVK_TIMELINE): one line per computed graph.
public static class Timeline
{
    public static readonly string[] Groups = { "Attention", "Expert matrix maths", "Matrix maths", "Copies", "Other", "GPU waiting" };
    // each set is checked against its own background; the last two are the greys for Other and waiting
    static readonly string[] Dark = { "#338CED", "#E76624", "#00A888", "#9887EF", "#B4B4BA", "#6B6B73" };
    static readonly string[] Light = { "#257DE0", "#E06420", "#00987C", "#6A4CE2", "#62626A", "#8E8E96" };
    public static string[] Colors => System.Windows.Application.Current?.Resources["Bg"] is SolidColorBrush { Color.R: > 128 } ? Light : Dark;

    public static int Group(string kind) =>
        kind.Contains("FLASH_ATTN") ? 0 : kind.Contains("MUL_MAT_ID") ? 1 : kind.Contains("MUL_MAT") ? 2 : kind.Contains("CPY") || kind.Contains("SET_ROWS") ? 3 : 4;

    public static List<Step> Parse(IEnumerable<string> lines)
    {
        var steps = new List<Step>(); double previousEnd = 0;
        foreach (var line in lines)
        {
            JsonNode j;
            try { j = JsonNode.Parse(line); } catch (JsonException) { continue; } // the last line is cut off when the engine stops
            var kernels = j["ops"].AsArray().Select(o => new Kernel((string)o[0], (string)o[1], (double)o[2], (double)o[3])).ToList();
            var end = (double)j["end"];
            var step = new Step(0, kernels);
            steps.Add(step with { Wait = previousEnd == 0 ? 0 : Math.Max(0, end - step.Busy - previousEnd) });
            previousEnd = end;
        }
        return steps;
    }

    // Time per group, the last entry being the waits, in microseconds.
    public static double[] Totals(IReadOnlyList<Step> steps)
    {
        var t = new double[Groups.Length];
        foreach (var s in steps) { t[^1] += s.Wait; foreach (var k in s.Kernels) t[Group(k.Kind)] += k.Length; }
        return t;
    }

    public static string Summary(IReadOnlyList<Step> steps)
    {
        if (steps.Count == 0) return "Nothing was recorded.";
        var totals = Totals(steps); var all = Math.Max(1e-9, totals.Sum());
        var lines = new List<string> { $"{steps.Count} steps, {all / 1000:0.0} ms" };
        lines.AddRange(Groups.Select((g, i) => $"{g,-20} {totals[i] / 1000,10:0.0} ms  {totals[i] / all,6:P0}"));
        lines.Add(""); lines.Add("Slowest kernels, all runs added up:");
        lines.AddRange(steps.SelectMany(s => s.Kernels).GroupBy(k => k.Kind).Select(g => (Name: g.Key, Time: g.Sum(k => k.Length), Count: g.Count()))
            .OrderByDescending(g => g.Time).Take(12).Select(g => $"{g.Time / 1000,9:0.0} ms  {g.Count,6} x  {g.Name}"));
        return string.Join("\n", lines);
    }

    // Records one short reply with the timing build. Kernels run one at a time while recording, so it is slower than normal.
    public static async Task<List<Step>> Record(Engine engine, string engineDir, Dictionary<string, string> values, string file, string prompt, CancellationToken cancel)
    {
        if (!File.Exists(System.IO.Path.Combine(engineDir, "llama-server.exe"))) throw new Exception("The timing build of the engine is not installed (engine-timeline folder).");
        if (file.Contains(';')) throw new Exception("The data folder path cannot contain a semicolon.");
        var v = new Dictionary<string, string>(values);
        v["extraEnv"] = string.Join(";", new[] { v.GetValueOrDefault("extraEnv", ""), "CRUXVK_TIMELINE=" + file }.Where(x => x != ""));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
        File.Delete(file);
        try
        {
            var problems = await engine.Start(engineDir, v, System.IO.Path.Combine(App.Data, "slots"), cancel);
            if (problems.Count > 0) throw new Exception(string.Join("\n", problems));
            await Quality.Ask(engine, prompt, null, 48, cancel);
        }
        finally { engine.Stop(); }
        return File.Exists(file) ? Parse(File.ReadLines(file)) : throw new Exception("The engine wrote no timings.");
    }

    // The newest steps drawn left to right. Width is time.
    public static Canvas Draw(IReadOnlyList<Step> steps, double pixelsPerMillisecond)
    {
        var canvas = new Canvas { Height = 56 };
        var brushes = Colors.Select(c => new SolidColorBrush((Color)ColorConverter.ConvertFromString(c))).ToArray();
        double x = 0, scale = pixelsPerMillisecond / 1000;
        void Bar(double left, double width, int group, string tip)
        {
            var r = new Rectangle { Width = Math.Max(.5, width), Height = 40, Fill = brushes[group], ToolTip = tip };
            Canvas.SetLeft(r, left); Canvas.SetTop(r, 8); canvas.Children.Add(r);
        }
        foreach (var s in steps)
        {
            if (s.Wait > 0) { Bar(x, s.Wait * scale, 5, $"GPU waiting {s.Wait / 1000:0.00} ms"); x += s.Wait * scale; }
            foreach (var k in s.Kernels) Bar(x + k.Start * scale, k.Length * scale, Group(k.Kind), $"{k.Kind}\n{k.Tensor}\n{k.Length / 1000:0.000} ms");
            x += s.Busy * scale;
            if (canvas.Children.Count > 4000) break;
        }
        canvas.Width = x;
        return canvas;
    }
}
