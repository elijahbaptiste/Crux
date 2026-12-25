using System.IO;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Footprint(
  double GpuWeightsGiB,
  double GpuChatGiB,
  double GpuWorkGiB,
  double GpuCacheGiB,
  double GpuExtraGiB,
  double RamWeightsGiB,
  double RamChatGiB,
  double RamOtherGiB,
  double GpuReadGiB,
  double RamReadGiB
) {
  const double _giB = 1L << 30;
  const double _gpuOverheadGiB = 0.3;
  const double _ramOverheadGiB = 0.8;
  const double _workBytesPerValue = 256;
  static readonly Regex _layer = new(@"^blk\.(\d+)\.");

  public double GpuGiB => GpuWeightsGiB + GpuChatGiB + GpuWorkGiB + GpuCacheGiB + GpuExtraGiB;

  public double RamGiB => RamWeightsGiB + RamChatGiB + RamOtherGiB;

  public static Footprint Of(ModelShape shape, Dictionary<string, string> values) {
    var v = Used(values);
    var weights = Place(shape, v);
    double chat = ChatBytes(shape, v) / _giB;
    bool chatInRam = v.GetValueOrDefault("noKvOffload") == "true" || Number(v, "ngl", 999) == 0;
    bool onCard = weights.Gpu > 0 || !chatInRam;
    double cache =
      weights.ExpertsInRam > 0
        ? Math.Min(Number(v, "moeCache", 0) / 1024.0, weights.ExpertsInRam / _giB)
        : 0;
    return new Footprint(
      weights.Gpu / _giB,
      chatInRam ? 0 : chat,
      onCard ? WorkBytes(shape, v) / _giB + _gpuOverheadGiB : 0,
      cache,
      (FileBytes(v, "mmproj") + (Drafting(v) ? FileBytes(v, "draftModel") : 0)) / _giB,
      weights.Ram / _giB,
      chatInRam ? chat : 0,
      Number(v, "cacheRam", 0) / 1024.0 + _ramOverheadGiB,
      weights.GpuRead / _giB,
      weights.RamRead / _giB
    );
  }

  public static Dictionary<string, string> Used(Dictionary<string, string> values) {
    var family = Engines.Of(values);
    var used = new Dictionary<string, string> {
      ["engineKind"] = values.GetValueOrDefault("engineKind"),
    };
    foreach (var s in Settings.All.Where(s => Engines.Supports(s, family))) {
      bool refused = family == Family.LlamaCpp && s.Flag != null && !Engines.Accepts(s.Flag);
      used[s.Key] = refused ? "" : values.GetValueOrDefault(s.Key, s.Default).Trim();
    }
    return used;
  }

  static int Number(Dictionary<string, string> v, string key, int fallback) =>
    int.TryParse(v.GetValueOrDefault(key), out int n) ? Math.Max(0, n) : fallback;

  static bool Drafting(Dictionary<string, string> v) =>
    v.GetValueOrDefault("specType", "") is not ("" or "none");

  static double FileBytes(Dictionary<string, string> v, string key) {
    string path = v.GetValueOrDefault(key, "");
    return path != "" && File.Exists(path) ? new FileInfo(path).Length : 0;
  }

  static (double Gpu, double Ram, double ExpertsInRam, double GpuRead, double RamRead) Place(
    ModelShape shape,
    Dictionary<string, string> v
  ) {
    int firstOnCard = Math.Max(shape.Layers + 1 - Number(v, "ngl", 999), 0);
    int expertsInRam =
      v.GetValueOrDefault("cpuMoe") == "true" ? shape.Layers : Number(v, "ncmoe", 0);
    int denseInRam = Number(v, "ffnCpu", 0);
    var overrides = Overrides(v.GetValueOrDefault("overrideTensor", ""));
    double share =
      shape.Experts > 0 && shape.ExpertsUsed > 0
        ? Math.Min(1, (double)shape.ExpertsUsed / shape.Experts)
        : 1;
    double gpu = 0,
      ram = 0,
      moved = 0,
      gpuRead = 0,
      ramRead = 0;
    bool tied = !shape.Tensors.Any(t => t.Name.StartsWith("output."));
    foreach (var t in shape.Tensors) {
      var found = _layer.Match(t.Name);
      int layer = found.Success && int.TryParse(found.Groups[1].Value, out int n) ? n : -1;
      bool experts = t.Name.Contains("_exps");
      bool lookup = t.Name.Contains("token_embd");
      bool card = !lookup && (layer < 0 ? firstOnCard <= shape.Layers : layer >= firstOnCard);
      if (experts && layer >= 0 && layer < expertsInRam) {
        card = false;
        moved += t.Bytes;
      }
      if (t.Name.Contains(".ffn_") && layer >= 0 && layer < denseInRam) {
        card = false;
      }
      if (overrides.FirstOrDefault(o => o.Pattern.IsMatch(t.Name)) is { Pattern: not null } o) {
        card = o.Card;
      }
      double read = lookup ? 0 : t.Bytes * (experts ? share : 1);
      (gpu, gpuRead) = card ? (gpu + t.Bytes, gpuRead + read) : (gpu, gpuRead);
      (ram, ramRead) = card ? (ram, ramRead) : (ram + t.Bytes, ramRead + read);
      if (tied && t.Name == "token_embd.weight" && firstOnCard <= shape.Layers) {
        gpu += t.Bytes;
      }
    }
    return (gpu, ram, moved, gpuRead, ramRead);
  }

  static List<(Regex Pattern, bool Card)> Overrides(string text) {
    var list = new List<(Regex, bool)>();
    foreach (string pair in text.Split(',', StringSplitOptions.RemoveEmptyEntries)) {
      int at = pair.LastIndexOf('=');
      if (at <= 0) {
        continue;
      }
      try {
        var pattern = new Regex(
          pair[..at].Trim(),
          RegexOptions.NonBacktracking,
          TimeSpan.FromSeconds(1)
        );
        list.Add((pattern, !pair[(at + 1)..].Trim().StartsWith("CPU")));
      } catch (Exception e) when (e is ArgumentException or NotSupportedException) { }
    }
    return list;
  }

  static double ChatBytes(ModelShape shape, Dictionary<string, string> v) {
    double context = Number(v, "ctx", 0);
    bool full = v.GetValueOrDefault("swaFull") == "true";
    double k = ValueBytes(v.GetValueOrDefault("ctk", ""));
    double value = ValueBytes(v.GetValueOrDefault("ctv", ""));
    double total = 0;
    for (int i = 0; i < shape.Layers; i++) {
      int heads = At(shape.Heads, i);
      int shared = At(shape.HeadsKv, i) is var kv and > 0 ? kv : heads;
      int width = heads > 0 ? shape.Embedding / heads : 0;
      double keys = (double)shared * (shape.KeyLength > 0 ? shape.KeyLength : width);
      double values = (double)shared * (shape.ValueLength > 0 ? shape.ValueLength : width);
      bool slides = !full && shape.SlidingWindow > 0 && At(shape.SlidingLayers, i) != 0;
      double cells = slides
        ? Math.Min(context, shape.SlidingWindow + Number(v, "ubatch", 512))
        : context;
      total += cells * (keys * k + values * value);
    }
    return total;
  }

  static int At(int[] list, int i) =>
    list.Length == 0 ? 0 : list[list.Length == 1 ? 0 : Math.Min(i, list.Length - 1)];

  static double ValueBytes(string type) =>
    type switch {
      "f32" => 4,
      "q8_0" => 34.0 / 32,
      "q5_1" => 24.0 / 32,
      "q5_0" => 22.0 / 32,
      "q4_1" => 20.0 / 32,
      "q4_0" => 18.0 / 32,
      _ => 2,
    };

  static double WorkBytes(ModelShape shape, Dictionary<string, string> v) {
    double context = Number(v, "ctx", 0);
    double batch = Math.Min(Number(v, "batch", 2048), context);
    double pass = Math.Min(Number(v, "ubatch", 512), batch);
    double work = pass * shape.Embedding * _workBytesPerValue;
    if (v.GetValueOrDefault("flashAttn") == "off") {
      work += context * pass * At(shape.Heads, 0) * 4;
    }
    return work;
  }
}
