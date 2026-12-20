using System.IO;
using System.Text;

namespace CruxDesk;

// Reads the engine's expert trace (llama-trace-hooks.cpp): which experts each MoE layer picked.
// Records: u16 layer, u16 n_used, u32 n_tokens, i32 pos0, u32 serial, i32 ids[tokens*used], f32 weights[tokens*used].
public static class Experts
{
    public static SortedDictionary<int, Dictionary<int, long>> Read(string path)
    {
        var layers = new SortedDictionary<int, Dictionary<int, long>>();
        using var r = new BinaryReader(File.OpenRead(path));
        long length = r.BaseStream.Length;
        while (length - r.BaseStream.Position >= 16)
        {
            int layer = r.ReadUInt16(), used = r.ReadUInt16(); long tokens = r.ReadUInt32(); r.ReadInt64();
            long n = tokens * used;
            if (n <= 0 || n > (length - r.BaseStream.Position) / 8) break; // the engine was stopped mid-record
            if (!layers.TryGetValue(layer, out var counts)) layers[layer] = counts = new();
            for (long i = 0; i < n; i++) { var id = r.ReadInt32(); counts[id] = counts.GetValueOrDefault(id) + 1; }
            r.BaseStream.Seek(n * 4, SeekOrigin.Current);
        }
        return layers;
    }

    // Share of all picks that go to the busiest `fraction` of the experts in each layer.
    public static double Coverage(SortedDictionary<int, Dictionary<int, long>> layers, int experts, double fraction)
    {
        int top = Math.Max(1, (int)Math.Round(experts * fraction));
        double hit = layers.Values.Sum(c => c.Values.OrderDescending().Take(top).Sum()), all = layers.Values.Sum(c => c.Values.Sum());
        return all == 0 ? 0 : hit / all;
    }

    // The engine writes the model's expert count next to the trace; 0 if that file is missing or unreadable.
    public static int Count(string trace)
    {
        try { return (int?)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(trace + ".json"))["n_expert"] ?? 0; }
        catch { return 0; }
    }

    public static string Report(SortedDictionary<int, Dictionary<int, long>> layers, int total = 0)
    {
        if (layers.Count == 0) return "The trace holds no expert picks. Only mixture-of-experts models have them.";
        int experts = Math.Max(total, layers.Values.Max(c => c.Keys.Max()) + 1);
        var s = new StringBuilder($"{layers.Count} layers, experts 0 to {experts - 1}.\n\n");
        foreach (var f in new[] { .1, .25, .5 }) s.Append($"The busiest {f:P0} of experts in each layer take {Coverage(layers, experts, f):P0} of picks.\n");
        s.Append("\nThe higher these are, the more a given expert cache size can hit.\n\nHeat map: one row per layer, one column per expert, darker is busier.\n");
        foreach (var (layer, counts) in layers)
        {
            double max = counts.Values.Max();
            s.Append($"{layer,3} ").Append(string.Concat(Enumerable.Range(0, experts).Select(e => counts.TryGetValue(e, out var n) ? "░▒▓█"[(int)Math.Min(3, 4 * n / max)] : '·')));
            s.Append("   busiest: ").AppendLine(string.Join(" ", counts.OrderByDescending(p => p.Value).Take(5).Select(p => p.Key)));
        }
        return s.ToString();
    }
}
