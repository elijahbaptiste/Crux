namespace CruxDesk;

public static class Safety {
  public static List<string> Preflight(
    Mem m,
    Limits l,
    Dictionary<string, string> v,
    IEnumerable<string> otherEngines
  ) {
    var why = new List<string>();
    bool pinned =
      v.GetValueOrDefault("vkPinned") == "true"
      || (v.GetValueOrDefault("extraArgs") ?? "").Contains("--moe-cache-vk-pinned");
    if (m.FreeGiB < l.MinFreeStart) {
      why.Add(
        $"Not enough free memory: {m.FreeGiB:0.0} GB free, {l.MinFreeStart:0.#}"
          + $" GB needed. Close some programs (browsers use a lot) and try again."
      );
    }
    if (Engines.Of(v) == Family.Crux && pinned && m.FreeGiB < 11) {
      why.Add(
        $"Pinned expert memory needs 11 GB free and only {m.FreeGiB:0.0}"
          + $" GB is. Turn it off in Settings."
      );
    }
    if (m.Commit >= 0.85) {
      why.Add(
        $"Windows has promised out {m.Commit:P0}"
          + $" of its memory and page file. Close some programs."
      );
    }
    if (m.VramGiB >= 0 && m.VramGiB >= l.MaxVramIdle) {
      why.Add(
        $"The graphics card already holds {m.VramGiB:0.0}"
          + $" GB. Close games, video editors or other AI apps."
      );
    }
    var others = otherEngines.ToList();
    if (others.Count > 0) {
      why.Add(
        "Another model program is already running: "
          + string.Join(", ", others)
          + ". Two will not fit."
      );
    }
    if (int.TryParse(v.GetValueOrDefault("ctx"), out int ctx) && ctx > 98304 && !l.AllowBigCtx) {
      why.Add(
        $"Context {ctx}" + $" is above the 96K safety cap. Lower it, or allow it under Safety."
      );
    }
    return why;
  }

  public static string Breach(Mem m, Limits l, bool loading) {
    double floor = loading ? l.KillLoad : l.KillRun;
    if (m.FreeGiB < floor) {
      return $"Free memory fell to {m.FreeGiB:0.00} GB (limit {floor:0.#} GB"
        + $"{(loading ? " while loading" : "")}"
        + $"), so the model was stopped to keep the PC responsive.";
    }
    if (m.Commit > 0.92) {
      return $"Windows was about to run out of memory ({m.Commit:P0}"
        + $" promised), so the model was stopped.";
    }
    if (m.VramGiB > l.MaxVram) {
      return $"Graphics memory reached {m.VramGiB:0.00} GB (limit {l.MaxVram:0.0}"
        + $" GB), so the model was stopped. Try a smaller context or expert cache.";
    }
    return null;
  }
}
