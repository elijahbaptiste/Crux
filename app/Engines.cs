using System.IO;
using Microsoft.Win32;

namespace CruxDesk;

// Which kind of engine the app talks to. It decides which settings apply and which features exist.
public enum Family
{
    Crux,     // the CruxVK build of llama.cpp: every setting
    LlamaCpp, // stock llama.cpp or a compatible fork (ik_llama.cpp, a CUDA or HIP build): the app starts llama-server and passes the common options
    External, // a server that is already running (Ollama, LM Studio, KoboldCpp, vLLM, ...): the app only chats with it through the OpenAI API
}

public static class Engines
{
    public static readonly (string Id, string Name)[] All =
    {
        ("cruxvk", "CruxVK (included)"),
        ("llamacpp", "llama.cpp or a fork (you choose the llama-server folder)"),
        ("external", "A server that is already running (Ollama, LM Studio, KoboldCpp, vLLM, ...)"),
    };

    public static Family Of(Dictionary<string, string> v) => v.GetValueOrDefault("engineKind") switch { "llamacpp" => Family.LlamaCpp, "external" => Family.External, _ => Family.Crux };

    // The app starts and watches the engine process.
    public static bool Launches(Family f) => f != Family.External;
    // llama-server's own endpoints: /tokenize, /apply-template and slot save/restore. Other servers have none of them.
    public static bool HasSlots(Family f) => f != Family.External;
    // The Optimize tools that change CruxVK-only settings or read CruxVK-only output.
    public static bool CruxTools(Family f) => f == Family.Crux;

    static readonly HashSet<string> CruxGroups = new() { "Expert cache", "Vulkan and kernels", "Workgroup overrides" };
    // Settings of the CruxVK build that stock llama.cpp does not know. Everything else is a llama.cpp option; "Extra engine options" is there for the rest.
    static readonly HashSet<string> CruxKeys = new(("loadMode followTarget specAdaptive breakeven decay growHold offSteps probeEvery cacheReuse " +
        "prefillExperts prefillExpertsOver prefillWindowOver prefillWindow prefillGlobal prefillStride chunk cacheStats").Split(' '));
    // Settings a remote server cannot use: they start or watch a process, or need llama-server's slots.
    static readonly HashSet<string> LocalOnly = new(("engineDir model ctx batch ubatch ngl ncmoe overrideTensor fit cacheRam ctk ctv flashAttn threads threadsBatch parallel powerMode contextShift " +
        "draftModel mmproj chatSnapshot snapshotDir snapshotGiB chunk compress apiLan port apiCors extraArgs extraEnv timeout httpThreads metrics logLevel unloadMinutes " +
        "minFreeStart killLoad killRun maxVramIdle maxVram allowBigCtx").Split(' '));
    // Per-message options that a general OpenAI-compatible server ignores or rejects.
    static readonly HashSet<string> LlamaOnlyRequest = new(("dry xtcProbability xtcThreshold mirostat typicalP topNSigma dryBase dryAllowed dryLastN mirostatTau mirostatEta dynatempRange dynatempExp " +
        "adaptiveTarget adaptiveDecay samplers ignoreEos keep").Split(' '));

    // "ctx" is kept for External too: it is the length the app plans for, since it cannot read it from the server.
    public static bool Supports(Setting s, Family f)
    {
        if (s.Key is "engineKind") return true;
        if (s.Group == "Hot switch") return true; // shown for every engine, greyed out unless CruxVK has it
        if (s.Key is "serverUrl" or "remoteModel" or "remoteBatch" or "remoteFlash" or "remoteKvGpu" or "remoteGpuLayers") return f == Family.External;
        switch (f)
        {
            case Family.Crux: return true;
            case Family.LlamaCpp: return !CruxGroups.Contains(s.Group) && !CruxKeys.Contains(s.Key);
            default:
                if (s.Key is "ctx" or "apiKey") return true;
                if (CruxGroups.Contains(s.Group) || CruxKeys.Contains(s.Key) || LocalOnly.Contains(s.Key) || LlamaOnlyRequest.Contains(s.Key)) return false;
                return s.Flag == null && s.Env == null; // flags and variables belong to a process this app does not start
        }
    }

    public static string ServerUrl(Dictionary<string, string> v)
    {
        var u = v.GetValueOrDefault("serverUrl", "").Trim().TrimEnd('/');
        if (u.EndsWith("/v1")) u = u[..^3];
        return u;
    }

    // What the app can do for each engine, in plain words.
    public static string Describe(Family f, Server k) => f switch
    {
        Family.Crux => "Memory protection: full. The app starts the engine, watches RAM and graphics memory, and stops it. Tuner: all settings.",
        Family.LlamaCpp => "Memory protection: full, because the app starts the engine and can stop it. Tuner: batch sizes and threads (options this build accepts); the CruxVK-only settings are skipped.",
        _ => k switch
        {
            Server.LmStudio => "Memory protection: when memory runs low the app ends its reply and asks LM Studio to unload the model. That can take seconds, so a sudden spike may still get through. Tuner: batch size, flash attention and KV cache placement, by reloading the model. Context size is yours to set.",
            Server.Ollama => "Memory protection: when memory runs low the app ends its reply and asks Ollama to unload the model. That can take seconds. Tuner: batch size and GPU layers, as test requests; the result is a recommendation. Flash attention and KV cache type are set when Ollama starts.",
            _ => "Memory protection: when memory runs low the app ends its reply and warns you. It cannot unload this server's model. Tuner: speed measurement only.",
        },
    };

    // ---- which options this llama-server build accepts
    // Read from its --help, so an option a build does not have is left off the command line instead of stopping it from starting.
    public static HashSet<string> Flags { get; set; }
    public static List<string> Skipped { get; } = new();
    static string probed;

    static readonly object ProbeLock = new();
    public static void Probe(string exe)
    {
        lock (ProbeLock) ProbeOnce(exe);
    }

    static void ProbeOnce(string exe)
    {
        var stamp = exe + "|" + File.GetLastWriteTimeUtc(exe).Ticks;
        if (stamp == probed) return;
        Flags = null; probed = stamp;
        Flags = ReadFlags(exe);
    }

    // Runs `exe --help` and returns the options it lists, or null if that could not be read. Starts a program: only call it on an engine the user chose.
    public static HashSet<string> ReadFlags(string exe)
    {
        try
        {
            var info = new System.Diagnostics.ProcessStartInfo(exe, "--help") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(exe) };
            using var p = System.Diagnostics.Process.Start(info);
            var text = new System.Text.StringBuilder();
            p.OutputDataReceived += (_, e) => { lock (text) text.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { lock (text) text.AppendLine(e.Data); };
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (!p.WaitForExit(15000)) { try { p.Kill(true); } catch { } return null; }
            p.WaitForExit();
            string all; lock (text) all = text.ToString();
            var found = System.Text.RegularExpressions.Regex.Matches(all, @"(?<![\w-])(--?[A-Za-z][\w-]*)").Select(m => m.Groups[1].Value).ToHashSet();
            return found.Count >= 30 ? found : null; // a help text with fewer options is not one this can rely on
        }
        catch { return null; }
    }

    public static bool Accepts(string flag) => Flags == null || Flags.Contains(flag);

    // The executable the app starts, or null when it starts none.
    public static string Exe(Family f) => Launches(f) ? "llama-server.exe" : null;
}

// What this PC has, read once. Safety limits that are left empty scale from these, so they fit any machine.
public static class Specs
{
    static double? vram;
    // Dedicated memory of the largest graphics adapter in GiB, or 0 when Windows does not say. The registry value is 64-bit, so cards above 4 GB read correctly.
    public static double Manual; // set when Windows could not say and the person typed it in
    public static double VramGiB => Manual > 0 ? Manual : (vram ??= ReadVram());

    static double ReadVram()
    {
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            long best = 0;
            foreach (var name in cls?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var key = cls.OpenSubKey(name);
                if (key?.GetValue("HardwareInformation.qwMemorySize") is { } x) best = Math.Max(best, x is long l ? l : x is byte[] b && b.Length >= 8 ? BitConverter.ToInt64(b, 0) : 0);
            }
            return best / (double)(1L << 30);
        }
        catch { return 0; }
    }
}
