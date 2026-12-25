using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Measurement(
  DateTime At,
  string Model,
  long ModelBytes,
  string Gpu,
  string Settings,
  double PromptPerSecond,
  double ReplyPerSecond,
  double GpuReadGiB,
  double RamReadGiB
);

public record Speed(double Low, double High, double Prompt, string Source, string Detail) {
  public bool Measured => Source == SpeedBook.OnThisPc;

  public string Text =>
    (Measured ? $"Writes {Low:0.0} tok/s" : $"Writes about {Round(Low)} to {Round(High)} tok/s")
    + (Prompt > 0 ? $", reads {Prompt:0} tok/s" : "")
    + $" ({Source}). {Detail}";

  static string Round(double x) => x < 10 ? $"{x:0.#}" : $"{x:0}";
}

public static class SpeedBook {
  public const string OnThisPc = "measured on this PC";
  public const string FromYourRuns = "estimated from your runs";
  public const string FromCommunity = "community";
  public const string Estimated = "estimated";
  const int _kept = 500;
  const double _gpuLowShare = 0.1;
  const double _gpuHighShare = 0.4;
  const double _ramLowGiBs = 2.5;
  const double _ramHighGiBs = 25;

  static readonly string[] _settingKeys = (
    "engineKind ctx batch ubatch ngl ncmoe cpuMoe ffnCpu noKvOffload "
    + "overrideTensor "
    + "moeCache ctk ctv flashAttn threads threadsBatch specType draftModel "
    + "swaFull"
  ).Split(' ');

  static readonly (string Card, double GiBs)[] _cards = {
    (@"RX 580|RX 570|RX 480|RX 470", 220),
    (@"Vega 56|RX Vega(?! *\d)", 380),
    (@"Vega 64", 450),
    (@"RX 6600", 210),
    (@"RX 6700", 355),
    (@"RX 6800|RX 6900|RX 6950", 475),
    (@"RX 7600", 265),
    (@"RX 7700", 400),
    (@"RX 7800", 580),
    (@"RX 7900", 750),
    (@"RX 9060", 300),
    (@"RX 9070", 595),
    (@"RTX 3060", 335),
    (@"RTX 3070", 415),
    (@"RTX 3080", 705),
    (@"RTX 3090", 870),
    (@"RTX 4060", 255),
    (@"RTX 4070", 470),
    (@"RTX 4080", 665),
    (@"RTX 4090", 940),
    (@"RTX 5060", 415),
    (@"RTX 5070", 625),
    (@"RTX 5080", 890),
    (@"RTX 5090", 1670),
    (@"Arc.*A7[57]0", 520),
    (@"Arc.*B5[78]0", 420),
  };

  static string PathOf(string data) => Path.Combine(data, "measurements.json");

  public static List<Measurement> Load(string data) =>
    Store.Load<List<Measurement>>(PathOf(data));

  public static string SettingsKey(Dictionary<string, string> values) {
    var v = Footprint.Used(values);
    string joined = string.Join("\n", _settingKeys.Select(k => v.GetValueOrDefault(k, "")));
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..16];
  }

  public static void Record(
    string data,
    Dictionary<string, string> values,
    double prompt,
    double reply,
    string gpu
  ) {
    string model = values.GetValueOrDefault("model", "");
    if (reply <= 0 || Engines.Of(values) == Family.External || !File.Exists(model)) {
      return;
    }
    var shape = ModelReader.LocalModel(model);
    var use = shape == null ? null : Footprint.Of(shape, values);
    var all = Load(data);
    all.Add(
      new(
        DateTime.UtcNow,
        Path.GetFileName(model),
        ModelReader.Bytes(model),
        gpu,
        SettingsKey(values),
        prompt,
        reply,
        use?.GpuReadGiB ?? 0,
        use?.RamReadGiB ?? 0
      )
    );
    Store.Save(PathOf(data), all.TakeLast(_kept).ToList());
  }

  public static Speed For(FitTarget candidate, Footprint use, Pc pc) {
    var mine = pc
      .Measurements.Where(m => SharedResult.GpuKey(m.Gpu) == SharedResult.GpuKey(pc.Gpu))
      .ToList();
    string model = SharedResult.ModelKey(candidate.Name);
    var same = mine.Where(m =>
        SharedResult.ModelKey(m.Model) == model
        && Math.Abs(m.ModelBytes - candidate.Bytes) < 1 << 20
      )
      .ToList();
    string key = SettingsKey(candidate.Values);
    if (same.LastOrDefault(m => m.Settings == key) is { } exact) {
      return new(
        exact.ReplyPerSecond,
        exact.ReplyPerSecond,
        exact.PromptPerSecond,
        OnThisPc,
        $"Run on {exact.At.ToLocalTime():yyyy-MM-dd} with these settings."
      );
    }
    if (same.LastOrDefault() is { } other) {
      return Around(
        other.ReplyPerSecond * Ratio(use, other),
        0.3,
        FromYourRuns,
        "You measured this model with other settings."
      );
    }
    return Calibrated(mine, use, pc) ?? Community(candidate, pc) ?? Rough(use, pc);
  }

  static double Ratio(Footprint now, Measurement then) {
    double before = Seconds(then.GpuReadGiB, then.RamReadGiB, 250, 5);
    double after = Seconds(now.GpuReadGiB, now.RamReadGiB, 250, 5);
    return before > 0 && after > 0 ? before / after : 1;
  }

  static double Seconds(double gpuRead, double ramRead, double gpuRate, double ramRate) =>
    gpuRead / gpuRate + ramRead / ramRate;

  static Speed Around(double middle, double spread, string source, string detail) =>
    new(middle * (1 - spread), middle * (1 + spread), 0, source, detail);

  static Speed Calibrated(List<Measurement> mine, Footprint use, Pc pc) {
    var near = mine.LastOrDefault(m =>
      m.GpuReadGiB + m.RamReadGiB > 0 && m.RamReadGiB > 0 == use.RamReadGiB > 0
    );
    return near == null
      ? null
      : Around(
        near.ReplyPerSecond * Ratio(use, near),
        0.45,
        FromYourRuns,
        $"Scaled from your run of {near.Model}."
      );
  }

  static Speed Community(FitTarget candidate, Pc pc) {
    bool SameCard(Measured m) =>
      SharedResult.GpuKey(m.Gpu) == SharedResult.GpuKey(pc.Gpu)
      && Math.Abs(m.VramGiB - pc.VramGiB) <= 0.6;
    var near = pc
      .Community.Where(r =>
        SameCard(r.Measured)
        && Math.Abs(r.Measured.ModelBytes - candidate.Bytes) <= candidate.Bytes * 0.15
      )
      .OrderByDescending(r =>
        SharedResult.ModelKey(r.Measured.Model) == SharedResult.ModelKey(candidate.Name)
      )
      .ToList();
    if (near.Count == 0) {
      return null;
    }
    var m = near[0].Measured;
    bool same = SharedResult.ModelKey(m.Model) == SharedResult.ModelKey(candidate.Name);
    return Around(
      m.ReplyPerSecond,
      same ? 0.3 : 0.5,
      FromCommunity,
      $"Reported for {(same ? "this model" : "a model of similar size")}"
        + $" on the same card, "
        + "with that person's settings. Not verified."
    );
  }

  static Speed Rough(Footprint use, Pc pc) {
    double card = _cards
      .FirstOrDefault(c => Regex.IsMatch(pc.Gpu, c.Card, RegexOptions.IgnoreCase))
      .GiBs;
    if (use.GpuReadGiB > 0 && card == 0) {
      return null;
    }
    double slow = Seconds(use.GpuReadGiB, use.RamReadGiB, Rate(card, _gpuLowShare), _ramLowGiBs);
    double fast = Seconds(
      use.GpuReadGiB,
      use.RamReadGiB,
      Rate(card, _gpuHighShare),
      _ramHighGiBs
    );
    return slow > 0 && fast > 0
      ? new(
        1 / slow,
        1 / fast,
        0,
        Estimated,
        "A rough range from the card and the model's design. Benchmark it for " + "a real number."
      )
      : null;
  }

  static double Rate(double card, double share) => card > 0 ? card * share : 1;
}
