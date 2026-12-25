using System.IO;

namespace CruxDesk;

public enum Family {
  Crux,
  LlamaCpp,
  External,
}

public static class Engines {
  public static readonly (string Id, string Name)[] All = {
    ("cruxvk", "CruxVK (included)"),
    ("llamacpp", "llama.cpp or a fork (you choose the llama-server folder)"),
    (
      "external",
      "A server that is already running (Ollama, LM Studio, KoboldCpp, vLLM, " + "...)"
    ),
  };
  static readonly HashSet<string> _cruxGroups = new() {
    "Expert cache",
    "Vulkan and kernels",
    "Workgroup overrides",
  };

  static readonly HashSet<string> _cruxKeys = new(
    (
      "loadMode followTarget specAdaptive breakeven decay growHold offSteps "
      + "probeEvery cacheReuse "
      + "prefillExperts prefillExpertsOver prefillWindowOver prefillWindow "
      + "prefillGlobal prefillStride chunk cacheStats"
    ).Split(' ')
  );

  static readonly HashSet<string> _localOnly = new(
    (
      "engineDir model ctx batch ubatch ngl ncmoe overrideTensor fit "
      + "cacheRam ctk ctv flashAttn threads threadsBatch parallel powerMode "
      + "contextShift "
      + "draftModel mmproj chatSnapshot resumeDocs snapshotDir snapshotGiB "
      + "chunk compress "
      + "apiLan port apiCors extraArgs extraEnv timeout httpThreads metrics "
      + "logLevel unloadMinutes "
      + "minFreeStart killLoad killRun maxVramIdle maxVram allowBigCtx"
    ).Split(' ')
  );

  static readonly HashSet<string> _llamaOnlyRequest = new(
    (
      "dry xtcProbability xtcThreshold mirostat typicalP topNSigma dryBase "
      + "dryAllowed dryLastN mirostatTau mirostatEta dynatempRange dynatempExp "
      + "adaptiveTarget adaptiveDecay samplers ignoreEos keep"
    ).Split(' ')
  );
  static string _probed;
  static readonly object _probeLock = new();

  public static HashSet<string> Flags { get; set; }

  public static List<string> Skipped { get; } = new();

  public static Family Of(Dictionary<string, string> v) =>
    v.GetValueOrDefault("engineKind") switch {
      "llamacpp" => Family.LlamaCpp,
      "external" => Family.External,
      _ => Family.Crux,
    };

  public static bool Launches(Family f) => f != Family.External;

  public static bool HasSlots(Family f) => f != Family.External;

  public static bool CruxTools(Family f) => f == Family.Crux;

  public static bool Supports(Setting s, Family f) {
    if (s.Key is "engineKind") {
      return true;
    }
    if (s.Group == "Hot switch") {
      return true;
    }
    if (
      s.Key
      is "serverUrl"
        or "remoteModel"
        or "remoteBatch"
        or "remoteFlash"
        or "remoteKvGpu"
        or "remoteGpuLayers"
    ) {
      return f == Family.External;
    }
    switch (f) {
      case Family.Crux:
        return true;
      case Family.LlamaCpp:
        return !_cruxGroups.Contains(s.Group) && !_cruxKeys.Contains(s.Key);
      default:
        if (s.Key is "ctx" or "apiKey") {
          return true;
        }
        if (
          _cruxGroups.Contains(s.Group)
          || _cruxKeys.Contains(s.Key)
          || _localOnly.Contains(s.Key)
          || _llamaOnlyRequest.Contains(s.Key)
        ) {
          return false;
        }
        return s.Flag == null && s.Env == null;
    }
  }

  public static string ServerUrl(Dictionary<string, string> v) {
    string u = v.GetValueOrDefault("serverUrl", "").Trim().TrimEnd('/');
    if (u.EndsWith("/v1")) {
      u = u[..^3];
    }
    return u;
  }

  public static string Describe(Family f, Server k) =>
    f switch {
      Family.Crux => "Memory protection: full. The app starts the engine, watches RAM and "
        + "graphics memory, and stops it. Tuner: all settings.",
      Family.LlamaCpp => "Memory protection: full, because the app starts the engine and can "
        + "stop it. Tuner: batch sizes and threads (options this build accepts); "
        + "the CruxVK-only settings are skipped.",
      _ => k switch {
        Server.LmStudio => "Memory protection: when memory runs low the app ends its reply and "
          + "asks LM Studio to unload the model. That can take seconds, so a "
          + "sudden spike may still get through. Tuner: batch size, flash "
          + "attention and KV cache placement, by reloading the model. Context "
          + "size is yours to set.",
        Server.Ollama => "Memory protection: when memory runs low the app ends its reply and "
          + "asks Ollama to unload the model. That can take seconds. Tuner: batch "
          + "size and GPU layers, as test requests; the result is a "
          + "recommendation. Flash attention and KV cache type are set when Ollama "
          + "starts.",
        _ => "Memory protection: when memory runs low the app ends its reply and "
          + "warns you. It cannot unload this server's model. Tuner: speed "
          + "measurement only.",
      },
    };

  public static void Probe(string exe) {
    lock (_probeLock) {
      ProbeOnce(exe);
    }
  }

  public static HashSet<string> ReadFlags(string exe) {
    try {
      var info = new System.Diagnostics.ProcessStartInfo(exe, "--help") {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        WorkingDirectory = Path.GetDirectoryName(exe),
      };
      using var p = System.Diagnostics.Process.Start(info);
      var text = new System.Text.StringBuilder();
      p.OutputDataReceived += (_, e) => {
        lock (text) {
          text.AppendLine(e.Data);
        }
      };
      p.ErrorDataReceived += (_, e) => {
        lock (text) {
          text.AppendLine(e.Data);
        }
      };
      p.BeginOutputReadLine();
      p.BeginErrorReadLine();
      if (!p.WaitForExit(15000)) {
        try {
          p.Kill(true);
        } catch { }
        return null;
      }
      p.WaitForExit();
      string all;
      lock (text) {
        all = text.ToString();
      }
      var found = System
        .Text.RegularExpressions.Regex.Matches(all, @"(?<![\w-])(--?[A-Za-z][\w-]*)")
        .Select(m => m.Groups[1].Value)
        .ToHashSet();
      return found.Count >= 30 ? found : null;
    } catch {
      return null;
    }
  }

  public static bool Accepts(string flag) => Flags == null || Flags.Contains(flag);

  public static string Exe(Family f) => Launches(f) ? "llama-server.exe" : null;

  static void ProbeOnce(string exe) {
    string stamp = exe + "|" + File.GetLastWriteTimeUtc(exe).Ticks;
    if (stamp == _probed) {
      return;
    }
    Flags = null;
    _probed = stamp;
    Flags = ReadFlags(exe);
  }
}
