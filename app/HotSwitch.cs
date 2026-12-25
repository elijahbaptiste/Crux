namespace CruxDesk;

// Hot switch: the engine reads the prompt with one set of settings (Preload), then switches once and writes the reply with another (Decode).
// The user picks two saved profiles. Everything the engine fixes when it starts comes from the Decode profile; the Preload profile may only
// change the per-phase settings below. Anything else that differs is listed to the user before loading and is not used.
public record HotPlan(bool Active, Dictionary<string, string> Values, List<string> Ignored, List<string> Problems);

public static class HotSwitch
{
    // The engine options the switch needs. The switch is only offered when the build lists all of them in --help.
    public static readonly string[] RequiredFlags =
    {
        "--prefill-ubatch", "--prefill-threads", "--prefill-lend-cache", "--lend-margin-mib", "--switch-refill", "--refill-tail",
        "--prefill-fa-tune", "--decode-fa-tune", "--gpu-budget-mib",
    };
    public const double MinMarginMiB = 512; // the engine rejects anything lower, so the app does too
    // The Preload profile's values for these are used for the first phase; they are not "ignored" when they differ.
    static readonly HashSet<string> PhaseKeys = new("ubatch threads threadsBatch noHotSwitch faTune".Split(' '));
    // Settings that belong to the app or this PC rather than to the engine's start-up tuning (reply settings, safety, server, tools, snapshots
    // and anything with no engine flag or variable) always come from the profile in use, so what is on screen is what is used.
    static readonly HashSet<string> OwnGroups = new() { "Safety", "Server and extras", "Documents, images and tools", "Hot switch" };
    static readonly HashSet<string> OwnKeys = new("model engineDir engineKind serverUrl remoteModel".Split(' '));
    static bool Own(Setting s) => OwnGroups.Contains(s.Group) || OwnKeys.Contains(s.Key) || (s.Flag == null && s.Env == null);

    public static bool Supported => Engines.Flags != null && RequiredFlags.All(Engines.Flags.Contains);

    public static HotPlan Resolve(Dictionary<string, string> current, Func<string, Dictionary<string, string>> find, bool engineSupports, Limits limits)
    {
        var off = new HotPlan(false, current, new(), new());
        string C(string k) => current.GetValueOrDefault(k, "").Trim();
        if (C("hsOn") != "true" || Engines.Of(current) != Family.Crux) return off;

        var problems = new List<string>();
        if (!engineSupports) problems.Add(Engines.Flags == null ? "Hot switch is on, but the engine's option list could not be read, so it cannot be checked. Turn hot switch off, or check the engine folder."
            : "Hot switch is on, but this CruxVK build is too old for it. Turn it off, or use a newer engine.");
        Dictionary<string, string> pre = null, dec = current;
        if (C("hsPreload") == "") problems.Add("Hot switch is on: pick a Preload profile.");
        else if ((pre = find(C("hsPreload"))) == null) problems.Add($"The Preload profile \"{C("hsPreload")}\" no longer exists. Pick another.");
        if (C("hsDecode") != "")
        {
            dec = find(C("hsDecode"));
            if (dec == null) problems.Add($"The Decode profile \"{C("hsDecode")}\" no longer exists. Pick another.");
        }
        if (dec != null && dec.GetValueOrDefault("parallel", "1").Trim() is not ("" or "0" or "1")) problems.Add("Hot switch needs \"Requests at once\" set to 1 in the Decode profile.");
        if (!double.TryParse(C("hsMargin"), System.Globalization.CultureInfo.InvariantCulture, out var margin) || margin < MinMarginMiB)
            problems.Add($"The memory kept free while lending must be at least {MinMarginMiB:0} MiB.");
        if (problems.Count > 0) return new(true, current, new(), problems);

        // the Decode profile is the base; the app's own settings stay as they are
        var merged = Settings.Defaults();
        foreach (var p in dec) if (merged.ContainsKey(p.Key) && p.Value != null) merged[p.Key] = p.Value;
        foreach (var s in Settings.All.Where(Own)) merged[s.Key] = current.GetValueOrDefault(s.Key, s.Default);
        var ignored = new List<string>();
        foreach (var s in Settings.All.Where(s => !Own(s) && !PhaseKeys.Contains(s.Key) && (s.Flag != null || s.Env != null) && Engines.Supports(s, Family.Crux)))
        {
            var a = pre.GetValueOrDefault(s.Key, s.Default).Trim(); var b = merged.GetValueOrDefault(s.Key, s.Default).Trim();
            if (a != b) ignored.Add($"{s.Label}: the Preload profile has {(a == "" ? "(default)" : a)}; the Decode profile's {(b == "" ? "(default)" : b)} is used for both phases.");
        }
        string P(string k) => pre.GetValueOrDefault(k, Settings.All.First(s => s.Key == k).Default).Trim();
        // the Preload profile's own values must be sound too: same checks as any profile, plus a sane range
        var check = new Dictionary<string, string>(merged);
        foreach (var k in PhaseKeys) check[k] = pre.GetValueOrDefault(k, Settings.All.First(s => s.Key == k).Default);
        problems.AddRange(Settings.Validate(check).Except(Settings.Validate(merged)).Select(m => "Preload profile: " + m));
        if (long.TryParse(P("ubatch"), out var ub) && (ub < 1 || ub > 16384)) problems.Add("Preload profile: the physical batch size must be 1 to 16384.");
        if (long.TryParse(P("threads"), out var th) && (th < 1 || th > 256) || long.TryParse(P("threadsBatch"), out var tb) && (tb < 1 || tb > 256)) problems.Add("Preload profile: CPU threads must be 1 to 256.");
        if (problems.Count > 0) return new(true, current, new(), problems);
        merged["hs.active"] = "true";
        merged["hs.prefillUbatch"] = P("ubatch");
        merged["hs.prefillThreads"] = P("threadsBatch") != "" ? P("threadsBatch") : P("threads");
        merged["hs.lend"] = P("noHotSwitch") == "true" ? "off" : "on";
        merged["hs.prefillFa"] = P("faTune");
        merged["hs.decodeFa"] = merged.GetValueOrDefault("faTune", "").Trim();
        merged["hs.margin"] = "" + (long)Math.Ceiling(margin);
        merged["hs.refill"] = C("hsRefill") is "tail" or "profile" ? C("hsRefill") : "none";
        merged["hs.tail"] = C("hsRefillTail");
        // the app's own graphics limit, so the engine and the app agree on any card; left out when the card size is unknown
        merged["hs.budget"] = limits.MaxVram < 1e6 ? "" + (long)Math.Floor(limits.MaxVram * 1024) : "";
        return new(true, merged, ignored, new());
    }

    public static IEnumerable<string> Validate(Dictionary<string, string> v)
    {
        if (v.GetValueOrDefault("hsOn") != "true") yield break;
        if (Engines.Of(v) != Family.Crux) yield return "Hot switch is only available on the CruxVK engine.";
        if (double.TryParse(v.GetValueOrDefault("hsMargin", ""), System.Globalization.CultureInfo.InvariantCulture, out var m) ? m < MinMarginMiB : v.GetValueOrDefault("hsMargin", "").Trim() != "")
            yield return $"Memory kept free while lending: at least {MinMarginMiB:0} MiB.";
        if (v.GetValueOrDefault("hsRefill") == "tail" && !(int.TryParse(v.GetValueOrDefault("hsRefillTail"), out var t) && t is >= 8 and <= 256))
            yield return "Refill from the last N prompt tokens: N must be 8 to 256.";
    }

    // The command-line options for a resolved plan.
    public static IEnumerable<string> Args(Dictionary<string, string> v)
    {
        if (v.GetValueOrDefault("hs.active") != "true") yield break;
        string G(string k) => v.GetValueOrDefault(k, "");
        if (G("hs.prefillUbatch") != "") { yield return "--prefill-ubatch"; yield return G("hs.prefillUbatch"); }
        if (int.TryParse(G("hs.prefillThreads"), out var threads))
        {
            if (G("powerMode") == "quiet") threads = Math.Max(1, threads / 2); // quiet mode halves every thread count
            yield return "--prefill-threads"; yield return "" + threads;
        }
        yield return "--prefill-lend-cache"; yield return G("hs.lend");
        yield return "--lend-margin-mib"; yield return G("hs.margin");
        yield return "--switch-refill"; yield return G("hs.refill");
        if (G("hs.refill") == "tail" && G("hs.tail") != "") { yield return "--refill-tail"; yield return G("hs.tail"); }
        if (G("hs.prefillFa") != "") { yield return "--prefill-fa-tune"; yield return G("hs.prefillFa"); }
        if (G("hs.decodeFa") != "") { yield return "--decode-fa-tune"; yield return G("hs.decodeFa"); }
        if (G("hs.budget") != "") { yield return "--gpu-budget-mib"; yield return G("hs.budget"); }
    }
}
