using System.IO;

namespace CruxDesk;

public enum Verdict {
  Fits,
  FitsAfterClosing,
  TooBig,
  Unknown,
}

public record FitTarget(
  string Name,
  long Bytes,
  ModelShape Shape,
  Dictionary<string, string> Values
);

public record Pc(
  string Gpu,
  double VramGiB,
  double RamGiB,
  double FreeRamGiB,
  double UsedVramGiB,
  Limits Limits,
  List<Measurement> Measurements,
  List<SharedResult> Community,
  bool ModelLoaded = false
);

public record Change(string Key, string Label, string From, string To);

public record Fix(List<Change> Changes) {
  public string Text =>
    string.Join(
      " and ",
      Changes.Select(c => $"{c.Label}: {(c.From == "" ? "default" : c.From)} to {c.To}")
    );
}

public record Estimate(
  Verdict Verdict,
  string Headline,
  Footprint Use,
  Speed Speed,
  List<Fix> Fixes,
  List<string> Notes
) {
  public const string ServerNote =
    "Your server decides how the model is loaded and CruxDesk cannot see "
    + "its settings, "
    + "so this only compares the file size with your memory.";
  const double _systemGiB = 3;
  const int _mostFixes = 3;
  static readonly int[] _contexts = { 98304, 65536, 49152, 32768, 24576, 16384, 8192, 4096 };

  public static Estimate Of(FitTarget candidate, Pc pc) {
    candidate = candidate with { Values = OwnValues(candidate) };
    if (Engines.Of(candidate.Values) == Family.External) {
      return Simple(candidate, pc, ServerNote);
    }
    if (candidate.Shape is not { Layers: > 0 } shape) {
      return Simple(
        candidate,
        pc,
        "The model's details could not be read, so this only compares the file "
          + "size "
          + "with your memory."
      );
    }
    var use = Footprint.Of(shape, candidate.Values);
    var verdict = Judge(use, pc);
    return new Estimate(
      verdict,
      Describe(verdict, use),
      use,
      verdict is Verdict.TooBig or Verdict.Unknown ? null : SpeedBook.For(candidate, use, pc),
      verdict is Verdict.Fits or Verdict.Unknown ? new() : Suggest(candidate, shape, pc),
      NotesFor(candidate, shape, pc)
    );
  }

  public static double CardBudgetGiB(Pc pc) =>
    Math.Max(0, Math.Min(pc.Limits.MaxVram, pc.VramGiB) - pc.UsedVramGiB);

  public static double MemoryBudgetGiB(Pc pc) => Math.Max(0, pc.FreeRamGiB - pc.Limits.KillRun);

  static Dictionary<string, string> OwnValues(FitTarget candidate) {
    var values = candidate.Values;
    string loaded = values.GetValueOrDefault("model", "");
    if (loaded == "" || Path.GetFileName(loaded) == Path.GetFileName(candidate.Name)) {
      return values;
    }
    return new(values) { ["mmproj"] = "", ["draftModel"] = "" };
  }

  static Estimate Simple(FitTarget candidate, Pc pc, string why) {
    string fit = Models.Fit(candidate.Bytes, pc.RamGiB, pc.VramGiB > 0 ? pc.VramGiB : 8);
    return new Estimate(
      Verdict.Unknown,
      fit + " (estimated from file size)",
      null,
      null,
      new(),
      new() { why }
    );
  }

  static Verdict Judge(Footprint use, Pc pc) {
    if (pc.VramGiB <= 0 && use.GpuGiB > 0) {
      return Verdict.Unknown;
    }
    double card = Math.Min(pc.Limits.MaxVram, pc.VramGiB);
    if (use.GpuGiB > card || use.RamGiB > pc.RamGiB - pc.Limits.KillRun - _systemGiB) {
      return Verdict.TooBig;
    }
    return
      use.GpuGiB <= CardBudgetGiB(pc)
      && use.RamGiB <= MemoryBudgetGiB(pc)
      && pc.FreeRamGiB >= pc.Limits.MinFreeStart
      && (pc.UsedVramGiB <= 0 || pc.UsedVramGiB < pc.Limits.MaxVramIdle)
      ? Verdict.Fits
      : Verdict.FitsAfterClosing;
  }

  static string Describe(Verdict verdict, Footprint use) =>
    verdict switch {
      Verdict.Fits => use.RamWeightsGiB < 0.5
        ? "Should run entirely on the graphics card"
        : "Should run, with part of the model in system memory",
      Verdict.FitsAfterClosing => "Should run after you close other programs",
      Verdict.TooBig => "Too big for this PC with these settings",
      _ => "Cannot tell: the graphics memory size is not known",
    };

  static List<string> NotesFor(FitTarget candidate, ModelShape shape, Pc pc) {
    var v = Footprint.Used(candidate.Values);
    var notes = new List<string>();
    if (pc.ModelLoaded) {
      notes.Add("A model is loaded now, so free memory is assumed rather than read.");
    }
    if (int.TryParse(v.GetValueOrDefault("ctx"), out int context)) {
      if (shape.TrainedContext > 0 && context > shape.TrainedContext) {
        notes.Add(
          $"This model was trained with a context of {shape.TrainedContext}" + $" tokens."
        );
      }
      if (context > 98304 && !pc.Limits.AllowBigCtx) {
        notes.Add("The safety check will refuse a context above 96K unless you allow it.");
      }
    }
    if (v.GetValueOrDefault("extraArgs", "") != "" || v.GetValueOrDefault("extraEnv", "") != "") {
      notes.Add("Extra engine options are not counted.");
    }
    if (v.GetValueOrDefault("hsOn") == "true") {
      notes.Add("Hot switch profiles are not counted.");
    }
    if (v.GetValueOrDefault("specType", "") is not ("" or "none")) {
      notes.Add(
        "Speculation also needs some memory for its own chat cache, which is " + "not counted."
      );
    }
    return notes;
  }

  static List<Fix> Suggest(FitTarget candidate, ModelShape shape, Pc pc) {
    var now = Judge(Footprint.Of(shape, candidate.Values), pc);
    foreach (var goal in new[] { Verdict.Fits, Verdict.FitsAfterClosing }.Where(g => g < now)) {
      var found = SingleFixes(candidate, shape, pc, goal);
      if (found.Count == 0) {
        found = CombinedFix(candidate, shape, pc, goal);
      }
      if (found.Count > 0) {
        return found;
      }
    }
    return new();
  }

  static List<Fix> SingleFixes(FitTarget candidate, ModelShape shape, Pc pc, Verdict goal) =>
    Steps(candidate.Values, shape)
      .Select(options => options.FirstOrDefault(o => Works(candidate, shape, pc, o, goal)))
      .Where(o => o != null)
      .Take(_mostFixes)
      .Select(o => new Fix(Changes(candidate.Values, o)))
      .ToList();

  static List<Fix> CombinedFix(FitTarget candidate, ModelShape shape, Pc pc, Verdict goal) {
    var next = new Dictionary<string, string>(candidate.Values);
    foreach (var options in Steps(candidate.Values, shape)) {
      foreach (var option in options) {
        foreach (var (key, value) in option) {
          next[key] = value;
        }
        if (Works(candidate, shape, pc, next, goal)) {
          return new() { new(Changes(candidate.Values, next)) };
        }
      }
    }
    return new();
  }

  static bool Works(
    FitTarget candidate,
    ModelShape shape,
    Pc pc,
    Dictionary<string, string> change,
    Verdict goal
  ) {
    var next = new Dictionary<string, string>(candidate.Values);
    foreach (var (key, value) in change) {
      next[key] = value;
    }
    return Judge(Footprint.Of(shape, next), pc) <= goal
      && Settings.Validate(next).Count <= Settings.Validate(candidate.Values).Count;
  }

  static List<Change> Changes(Dictionary<string, string> from, Dictionary<string, string> to) =>
    to.Where(p => from.GetValueOrDefault(p.Key, "") != p.Value)
      .Select(p => new Change(
        p.Key,
        Settings.All.First(s => s.Key == p.Key).Label,
        from.GetValueOrDefault(p.Key, ""),
        p.Value
      ))
      .ToList();

  static IEnumerable<List<Dictionary<string, string>>> Steps(
    Dictionary<string, string> values,
    ModelShape shape
  ) {
    var v = Footprint.Used(values);
    int Number(string key, int fallback) =>
      int.TryParse(v.GetValueOrDefault(key), out int n) ? n : fallback;
    bool Can(string key) =>
      v.ContainsKey(key)
      && Engines.Supports(Settings.All.First(s => s.Key == key), Engines.Of(values));
    Dictionary<string, string> One(string key, int value) => new() { [key] = "" + value };

    if (Can("ctk") && v["ctk"] is "" or "f16" or "f32" or "bf16") {
      yield return new() {
        new() { ["ctk"] = "q8_0", ["ctv"] = "q8_0" },
      };
    }
    if (Can("ncmoe") && shape.Experts > 0) {
      int now = Number("ncmoe", 0);
      yield return Enumerable
        .Range(now + 1, Math.Max(0, shape.Layers - now))
        .Select(n => One("ncmoe", n))
        .ToList();
    }
    yield return _contexts.Where(c => c < Number("ctx", 0)).Select(c => One("ctx", c)).ToList();
    if (Can("ubatch")) {
      yield return new[] { 512, 256 }
        .Where(u => u < Number("ubatch", 512))
        .Select(u => One("ubatch", u))
        .ToList();
    }
    if (Can("moeCache") && shape.Experts > 0) {
      yield return new[] { 1024, 512, 0 }
        .Where(m => m < Number("moeCache", 0))
        .Select(m => One("moeCache", m))
        .ToList();
    }
    if (Can("ngl")) {
      int top = Math.Min(Number("ngl", shape.Layers + 1), shape.Layers + 1);
      yield return Enumerable.Range(0, top).Reverse().Select(n => One("ngl", n)).ToList();
    }
  }
}
