namespace CruxDesk;

public record HotPlan(
  bool Active,
  Dictionary<string, string> Values,
  List<string> Ignored,
  List<string> Problems
);

public static class HotSwitch {
  public static readonly string[] RequiredFlags = {
    "--prefill-ubatch",
    "--prefill-threads",
    "--prefill-lend-cache",
    "--lend-margin-mib",
    "--switch-refill",
    "--refill-tail",
    "--prefill-fa-tune",
    "--decode-fa-tune",
    "--gpu-budget-mib",
  };
  public const double MinMarginMiB = 512;
  static readonly HashSet<string> _phaseKeys = new(
    "ubatch threads threadsBatch noHotSwitch faTune".Split(' ')
  );
  static readonly HashSet<string> _ownGroups = new() {
    "Safety",
    "Server and extras",
    "Documents, images and tools",
    "Hot switch",
  };
  static readonly HashSet<string> _ownKeys = new(
    "model engineDir engineKind serverUrl remoteModel".Split(' ')
  );

  public static bool Supported =>
    Engines.Flags != null && RequiredFlags.All(Engines.Flags.Contains);

  public static HotPlan Resolve(
    Dictionary<string, string> current,
    Func<string, Dictionary<string, string>> find,
    bool engineSupports,
    Limits limits
  ) {
    if (Value(current, "hsOn") != "true" || Engines.Of(current) != Family.Crux) {
      return new HotPlan(false, current, new(), new());
    }
    var problems = new List<string>();
    if (!engineSupports) {
      problems.Add(
        Engines.Flags == null
          ? "Hot switch is on, but the engine's option list could not be read, so "
            + "it cannot be checked. Turn hot switch off, or check the engine folder."
          : "Hot switch is on, but this CruxVK build is too old for it. Turn it "
            + "off, or use a newer engine."
      );
    }
    var (pre, dec) = PickProfiles(current, find, problems);
    double margin = Margin(current, problems);
    if (problems.Count > 0) {
      return new(true, current, new(), problems);
    }
    var merged = Merge(current, dec);
    var ignored = IgnoredSettings(pre, merged);
    problems.AddRange(PreloadProblems(pre, merged));
    if (problems.Count > 0) {
      return new(true, current, new(), problems);
    }
    AddPhaseOptions(merged, current, pre, limits, margin);
    return new(true, merged, ignored, new());
  }

  static string Value(Dictionary<string, string> current, string key) {
    return current.GetValueOrDefault(key, "").Trim();
  }

  static string PreloadValue(Dictionary<string, string> pre, string key) {
    return pre.GetValueOrDefault(key, Settings.All.First(s => s.Key == key).Default).Trim();
  }

  static (Dictionary<string, string> Preload, Dictionary<string, string> Decode) PickProfiles(
    Dictionary<string, string> current,
    Func<string, Dictionary<string, string>> find,
    List<string> problems
  ) {
    Dictionary<string, string> pre = null;
    Dictionary<string, string> dec = current;
    if (Value(current, "hsPreload") == "") {
      problems.Add("Hot switch is on: pick a Preload profile.");
    } else if ((pre = find(Value(current, "hsPreload"))) == null) {
      problems.Add(
        $"The Preload profile \"{Value(current, "hsPreload")}"
          + $"\" no longer exists. Pick another."
      );
    }
    if (Value(current, "hsDecode") != "") {
      dec = find(Value(current, "hsDecode"));
      if (dec == null) {
        problems.Add(
          $"The Decode profile \"{Value(current, "hsDecode")}"
            + $"\" no longer exists. Pick another."
        );
      }
    }
    if (dec != null && dec.GetValueOrDefault("parallel", "1").Trim() is not ("" or "0" or "1")) {
      problems.Add("Hot switch needs \"Requests at once\" set to 1 in the Decode profile.");
    }
    if (
      !double.TryParse(
        Value(current, "hsMargin"),
        System.Globalization.CultureInfo.InvariantCulture,
        out double margin
      )
      || margin < MinMarginMiB
    ) {
      problems.Add(
        $"The memory kept free while lending must be at least {MinMarginMiB:0}" + $" MiB."
      );
    }
    return (pre, dec);
  }

  static double Margin(Dictionary<string, string> current, List<string> problems) {
    if (
      !double.TryParse(
        Value(current, "hsMargin"),
        System.Globalization.CultureInfo.InvariantCulture,
        out double margin
      )
      || margin < MinMarginMiB
    ) {
      problems.Add(
        $"The memory kept free while lending must be at least {MinMarginMiB:0}" + $" MiB."
      );
    }
    return margin;
  }

  static Dictionary<string, string> Merge(
    Dictionary<string, string> current,
    Dictionary<string, string> dec
  ) {
    var merged = Settings.Defaults();
    foreach (var p in dec) {
      if (merged.ContainsKey(p.Key) && p.Value != null) {
        merged[p.Key] = p.Value;
      }
    }
    foreach (var s in Settings.All.Where(Own)) {
      merged[s.Key] = current.GetValueOrDefault(s.Key, s.Default);
    }
    return merged;
  }

  static List<string> IgnoredSettings(
    Dictionary<string, string> pre,
    Dictionary<string, string> merged
  ) {
    var ignored = new List<string>();
    foreach (
      var s in Settings.All.Where(s =>
        !Own(s)
        && !_phaseKeys.Contains(s.Key)
        && (s.Flag != null || s.Env != null)
        && Engines.Supports(s, Family.Crux)
      )
    ) {
      string a = pre.GetValueOrDefault(s.Key, s.Default).Trim();
      string b = merged.GetValueOrDefault(s.Key, s.Default).Trim();
      if (a != b) {
        ignored.Add(
          $"{s.Label}: the Preload profile has {(a == "" ? "(default)" : a)}"
            + $"; the Decode profile's {(b == "" ? "(default)" : b)}"
            + $" is used for both phases."
        );
      }
    }
    return ignored;
  }

  static List<string> PreloadProblems(
    Dictionary<string, string> pre,
    Dictionary<string, string> merged
  ) {
    var check = new Dictionary<string, string>(merged);
    foreach (string k in _phaseKeys) {
      check[k] = pre.GetValueOrDefault(k, Settings.All.First(s => s.Key == k).Default);
    }
    var problems = Settings
      .Validate(check)
      .Except(Settings.Validate(merged))
      .Select(m => "Preload profile: " + m)
      .ToList();
    if (long.TryParse(PreloadValue(pre, "ubatch"), out long ub) && (ub < 1 || ub > 16384)) {
      problems.Add("Preload profile: the physical batch size must be 1 to 16384.");
    }
    if (
      long.TryParse(PreloadValue(pre, "threads"), out long th) && (th < 1 || th > 256)
      || long.TryParse(PreloadValue(pre, "threadsBatch"), out long tb) && (tb < 1 || tb > 256)
    ) {
      problems.Add("Preload profile: CPU threads must be 1 to 256.");
    }
    return problems;
  }

  static void AddPhaseOptions(
    Dictionary<string, string> merged,
    Dictionary<string, string> current,
    Dictionary<string, string> pre,
    Limits limits,
    double margin
  ) {
    merged["hs.active"] = "true";
    merged["hs.prefillUbatch"] = PreloadValue(pre, "ubatch");
    merged["hs.prefillThreads"] =
      PreloadValue(pre, "threadsBatch") != ""
        ? PreloadValue(pre, "threadsBatch")
        : PreloadValue(pre, "threads");
    merged["hs.lend"] = PreloadValue(pre, "noHotSwitch") == "true" ? "off" : "on";
    merged["hs.prefillFa"] = PreloadValue(pre, "faTune");
    merged["hs.decodeFa"] = merged.GetValueOrDefault("faTune", "").Trim();
    merged["hs.margin"] = "" + (long)Math.Ceiling(margin);
    merged["hs.refill"] = Value(current, "hsRefill") is "tail" or "profile"
      ? Value(current, "hsRefill")
      : "none";
    merged["hs.tail"] = Value(current, "hsRefillTail");
    merged["hs.budget"] =
      limits.MaxVram < 1e6 ? "" + (long)Math.Floor(limits.MaxVram * 1024) : "";
  }

  public static IEnumerable<string> Validate(Dictionary<string, string> v) {
    if (v.GetValueOrDefault("hsOn") != "true") {
      yield break;
    }
    if (Engines.Of(v) != Family.Crux) {
      yield return "Hot switch is only available on the CruxVK engine.";
    }
    if (
      double.TryParse(
        v.GetValueOrDefault("hsMargin", ""),
        System.Globalization.CultureInfo.InvariantCulture,
        out double m
      )
        ? m < MinMarginMiB
        : v.GetValueOrDefault("hsMargin", "").Trim() != ""
    ) {
      yield return $"Memory kept free while lending: at least {MinMarginMiB:0} MiB.";
    }
    if (
      v.GetValueOrDefault("hsRefill") == "tail"
      && !(int.TryParse(v.GetValueOrDefault("hsRefillTail"), out int t) && t is >= 8 and <= 256)
    ) {
      yield return "Refill from the last N prompt tokens: N must be 8 to 256.";
    }
  }

  public static IEnumerable<string> Args(Dictionary<string, string> v) {
    if (v.GetValueOrDefault("hs.active") != "true") {
      yield break;
    }
    string G(string k) => v.GetValueOrDefault(k, "");
    if (G("hs.prefillUbatch") != "") {
      yield return "--prefill-ubatch";
      yield return G("hs.prefillUbatch");
    }
    if (int.TryParse(G("hs.prefillThreads"), out int threads)) {
      if (G("powerMode") == "quiet") {
        threads = Math.Max(1, threads / 2);
      }
      yield return "--prefill-threads";
      yield return "" + threads;
    }
    yield return "--prefill-lend-cache";
    yield return G("hs.lend");
    yield return "--lend-margin-mib";
    yield return G("hs.margin");
    yield return "--switch-refill";
    yield return G("hs.refill");
    if (G("hs.refill") == "tail" && G("hs.tail") != "") {
      yield return "--refill-tail";
      yield return G("hs.tail");
    }
    if (G("hs.prefillFa") != "") {
      yield return "--prefill-fa-tune";
      yield return G("hs.prefillFa");
    }
    if (G("hs.decodeFa") != "") {
      yield return "--decode-fa-tune";
      yield return G("hs.decodeFa");
    }
    if (G("hs.budget") != "") {
      yield return "--gpu-budget-mib";
      yield return G("hs.budget");
    }
  }

  static bool Own(Setting s) =>
    _ownGroups.Contains(s.Group) || _ownKeys.Contains(s.Key) || (s.Flag == null && s.Env == null);
}
