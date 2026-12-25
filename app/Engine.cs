using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Mem(double FreeGiB, double TotalGiB, double Commit, double VramGiB); // VramGiB < 0: unreadable

public static class Memory
{
    const double GiB = 1024d * 1024 * 1024;

    [StructLayout(LayoutKind.Sequential)]
    struct Status { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Status s);

    [StructLayout(LayoutKind.Sequential)] struct Value { public uint CStatus; public long Large; }
    [StructLayout(LayoutKind.Sequential)] struct Item { public IntPtr Name; public Value Value; }
    [DllImport("pdh.dll")] static extern uint PdhOpenQuery(IntPtr source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
    static extern uint PdhGetArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    static readonly object Gate = new();
    static IntPtr query, counter;

    // Highest dedicated memory in use on any GPU adapter.
    static double Vram()
    {
        lock (Gate)
        {
            if (query == IntPtr.Zero)
            {
                if (PdhOpenQuery(IntPtr.Zero, IntPtr.Zero, out query) != 0) return -1;
                if (PdhAddEnglishCounter(query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out counter) != 0) return -1;
            }
            if (PdhCollectQueryData(query) != 0) return -1;
            const uint Large = 0x400;
            uint size = 0;
            PdhGetArray(counter, Large, ref size, out uint count, IntPtr.Zero);
            if (size == 0) return -1;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetArray(counter, Large, ref size, out count, buf) != 0) return -1;
                long max = 0;
                for (int i = 0; i < count; i++)
                    max = Math.Max(max, Marshal.PtrToStructure<Item>(buf + i * Marshal.SizeOf<Item>()).Value.Large);
                return max / GiB;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    public static Mem Read()
    {
        var s = new Status { Length = (uint)Marshal.SizeOf<Status>() };
        if (!GlobalMemoryStatusEx(ref s)) return new Mem(0, 0, 1, -1); // unreadable memory counts as unsafe
        return new Mem(s.AvailPhys / GiB, s.TotalPhys / GiB, 1 - (double)s.AvailPage / s.TotalPage, Vram());
    }
}

public record Limits(double MinFreeStart, double KillLoad, double KillRun, double MaxVramIdle, double MaxVram, bool AllowBigCtx)
{
    // Empty limits scale from this PC: a quarter of the RAM (at most 6 GB) to start, a fifth of the card (at least 1 GB) may already be in use, and 95% of the card is the ceiling.
    public static Limits From(Dictionary<string, string> v) => From(v, Memory.Read().TotalGiB, Specs.VramGiB);
    public static Limits From(Dictionary<string, string> v, double ramGiB, double vramGiB)
    {
        double N(string k, double d) => double.TryParse(v.GetValueOrDefault(k), System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : d;
        double ram = ramGiB > 0 ? ramGiB : 24;
        double card = vramGiB > 0 ? vramGiB : double.PositiveInfinity; // unknown card size: no ceiling, the free-RAM rules still apply
        return new Limits(N("minFreeStart", Math.Min(6, ram * 0.25)), Math.Max(1, N("killLoad", 1)), Math.Max(2, N("killRun", 2)),
            N("maxVramIdle", Math.Max(1, card * 0.2)), N("maxVram", card * 0.95), v.GetValueOrDefault("allowBigCtx") == "true");
    }
}

// The rules of runtime\scripts\Safe-Run.ps1, in plain language.
public static class Safety
{
    public static List<string> Preflight(Mem m, Limits l, Dictionary<string, string> v, IEnumerable<string> otherEngines)
    {
        var why = new List<string>();
        bool pinned = v.GetValueOrDefault("vkPinned") == "true" || (v.GetValueOrDefault("extraArgs") ?? "").Contains("--moe-cache-vk-pinned");
        if (m.FreeGiB < l.MinFreeStart) why.Add($"Not enough free memory: {m.FreeGiB:0.0} GB free, {l.MinFreeStart:0.#} GB needed. Close some programs (browsers use a lot) and try again.");
        if (Engines.Of(v) == Family.Crux && pinned && m.FreeGiB < 11) why.Add($"Pinned expert memory needs 11 GB free and only {m.FreeGiB:0.0} GB is. Turn it off in Settings.");
        if (m.Commit >= 0.85) why.Add($"Windows has promised out {m.Commit:P0} of its memory and page file. Close some programs.");
        if (m.VramGiB >= 0 && m.VramGiB >= l.MaxVramIdle) why.Add($"The graphics card already holds {m.VramGiB:0.0} GB. Close games, video editors or other AI apps.");
        var others = otherEngines.ToList();
        if (others.Count > 0) why.Add("Another model program is already running: " + string.Join(", ", others) + ". Two will not fit.");
        if (int.TryParse(v.GetValueOrDefault("ctx"), out var ctx) && ctx > 98304 && !l.AllowBigCtx) why.Add($"Context {ctx} is above the 96K safety cap. Lower it, or allow it under Safety.");
        return why;
    }

    public static string Breach(Mem m, Limits l, bool loading)
    {
        double floor = loading ? l.KillLoad : l.KillRun;
        if (m.FreeGiB < floor) return $"Free memory fell to {m.FreeGiB:0.00} GB (limit {floor:0.#} GB{(loading ? " while loading" : "")}), so the model was stopped to keep the PC responsive.";
        if (m.Commit > 0.92) return $"Windows was about to run out of memory ({m.Commit:P0} promised), so the model was stopped.";
        if (m.VramGiB > l.MaxVram) return $"Graphics memory reached {m.VramGiB:0.00} GB (limit {l.MaxVram:0.0} GB), so the model was stopped. Try a smaller context or expert cache.";
        return null;
    }
}

// Windows kills everything in the job when its handle closes, so a crashed app cannot leave the engine running.
static class Job
{
    [StructLayout(LayoutKind.Sequential)] struct Basic { public long A, B; public uint Flags; public UIntPtr C, D; public uint E; public UIntPtr F; public uint G, H; }
    [StructLayout(LayoutKind.Sequential)] struct Io { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)] struct Extended { public Basic Basic; public Io Io; public UIntPtr P, J, Pp, Pj; }
    [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref Extended info, int length);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    static readonly IntPtr Handle = Create();
    static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        var info = new Extended { Basic = new Basic { Flags = 0x2000 /* kill on job close */ } };
        return SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<Extended>()) ? job : IntPtr.Zero;
    }
    public static bool Add(Process p) => Handle != IntPtr.Zero && AssignProcessToJobObject(Handle, p.Handle);
}

// Watches one process and kills it (and only it and its children) when a limit is crossed.
public sealed class Watchdog
{
    public volatile bool Loading = true;
    public Watchdog(Process target, Limits limits, Func<Mem> read, Action<string> onKill, int intervalMs = 500)
    {
        new Thread(() =>
        {
            try
            {
                while (!target.HasExited)
                {
                    var why = Safety.Breach(read(), limits, Loading);
                    if (why != null) { onKill(why); target.Kill(true); return; } // reason first, so the exit handler sees it
                    Thread.Sleep(intervalMs);
                }
            }
            catch (Exception e)
            {
                try { if (!target.HasExited) { target.Kill(true); onKill("The safety monitor failed, so the model was stopped: " + e.Message); } } catch { }
            }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }
}

// Which program an external server is. Ollama and LM Studio can be told to unload the model and, for LM Studio, to reload it with new settings.
public enum Server { Generic, Ollama, LmStudio }

public sealed class Engine
{
    public Server ServerKind { get; private set; }
    CancellationTokenSource abort = new(); // cancelled when the memory guard stops an external server, so replies in flight end
    int guardGeneration;

    public enum State { Off, Loading, Ready }
    public State Status { get; private set; } = State.Off;
    public string Signature { get; private set; } // what the running engine was started with
    public string StopReason { get; private set; }
    public long Hits, Misses; // expert cache, only when hit tracking is on
    public event Action Changed;
    public event Action<string> Log;

    Process process; Watchdog watchdog; readonly Queue<string> tail = new(); 
    int port;
    string baseUrl; bool external; // external: a server this app did not start
    public Family Family { get; private set; } = Family.Crux;
    public string Model { get; private set; } = ""; // model name sent with each request; empty for llama-server, which has one model loaded
    // data\gpu-lock.txt may name a lock file that other GPU jobs hold while they run; it is only read here
    static string GpuLock => Path.Combine(App.Data, "gpu-lock.txt") is var f && File.Exists(f) ? File.ReadAllText(f).Trim() : "";
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromHours(2) };
    AuthenticationHeaderValue auth; // set when the engine was started with an API key
    HttpRequestMessage Request(string path, JsonNode body)
    {
        if (body is JsonObject o)
        {
            if (Model != "" && o["model"] == null) o["model"] = Model;
            // Fields only llama-server understands. Other servers may reject a request that carries them.
            if (!Engines.HasSlots(Family)) foreach (var k in new[] { "cache_prompt", "timings_per_token", "return_progress", "chat_template_kwargs", "grammar" }) o.Remove(k);
        }
        return Create(path, body);
    }
    HttpRequestMessage Create(string path, JsonNode body) =>
        new(HttpMethod.Post, $"{baseUrl}{path}") { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), Headers = { Authorization = auth } };
    static readonly Regex HitLine = new(@"llama_moe_cache: .*hits = (\d+), misses = (\d+) ", RegexOptions.Compiled);

    // What a running engine was started with, so a settings change can be told from no change.
    public static string SignatureFor(Dictionary<string, string> v, string engineDir, string slotDir)
    {
        if (Engines.Of(v) == Family.External) return "external\n" + Engines.ServerUrl(v) + "\n" + v.GetValueOrDefault("remoteModel", "").Trim();
        var (args, env) = Settings.Command(v, slotDir);
        return SignatureOf(Path.Combine(engineDir, "llama-server.exe"), args, env);
    }
    public static string SignatureOf(string exe, List<string> args, Dictionary<string, string> env) =>
        exe + "\n" + string.Join("\n", args) + "\n" + string.Join("\n", env.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value));

    public static IEnumerable<string> OtherEngines() =>
        new[] { "llama-server", "llama-bench", "llama-cli", "llama-quantize", "llama-imatrix", "test-backend-ops" }.SelectMany(n => Process.GetProcessesByName(n)).Select(p => $"{p.ProcessName} ({p.Id})");

    static bool LockHeldByOthers()
    {
        return File.Exists(GpuLock);
    }

    // Returns the reasons it refused, or an empty list once the model is ready.
    public async Task<List<string>> Start(string engineDir, Dictionary<string, string> v, string snapshotDir, CancellationToken cancel)
    {
        Stop();
        StopReason = null;
        Family = Engines.Of(v);
        if (Family == Family.External) return await Connect(v, cancel);
        Model = "";
        var exe = Path.Combine(engineDir, "llama-server.exe");
        var bad = Settings.Validate(v);
        if (!File.Exists(exe)) bad.Add($"No llama-server.exe in {engineDir}. Choose the folder of your llama.cpp build under Settings > Engine folder.");
        if (v.GetValueOrDefault("model", "").Trim() == "") bad.Add("No model chosen yet. Click Models in the sidebar to pick one you have or download one.");
        else if (!File.Exists(v.GetValueOrDefault("model"))) bad.Add($"The model file was not found: {v.GetValueOrDefault("model")}. Click Models in the sidebar to pick it again.");
        if (bad.Count > 0) return bad;
        port = int.Parse(v.GetValueOrDefault("port", "8177"));
        baseUrl = $"http://127.0.0.1:{port}";
        auth = v.GetValueOrDefault("apiKey", "").Trim() is { Length: > 0 } key ? new AuthenticationHeaderValue("Bearer", key) : null;
        var limits = Limits.From(v);
        bad = Safety.Preflight(Memory.Read(), limits, v, OtherEngines());
        if (LockHeldByOthers()) bad.Add($"A test job holds the graphics card (lock file {GpuLock}). Wait for it to finish.");
        if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port)) bad.Add($"Port {port} is already in use. Change it in Settings.");
        if (bad.Count > 0) return bad;

        if (Family != Family.External) await Task.Run(() => Engines.Probe(exe));
        var (args, env) = Settings.Command(v, snapshotDir);
        if (Engines.Skipped.Count > 0 && Family == Family.LlamaCpp) Log?.Invoke("CruxDesk left out options this build does not accept: " + string.Join(", ", Engines.Skipped));
        if (args.Contains("--slot-save-path")) Directory.CreateDirectory(snapshotDir);
        var info = new ProcessStartInfo(exe) { WorkingDirectory = engineDir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        // Drop inherited engine variables so only what the settings page shows is in effect.
        foreach (var k in info.Environment.Keys.Where(k => Regex.IsMatch(k, "^(GGML_VK_|CRUXVK_|LLAMA_)", RegexOptions.IgnoreCase)).ToList()) info.Environment.Remove(k);
        foreach (var p in env) info.Environment[p.Key] = p.Value;

        var proc = new Process { StartInfo = info, EnableRaisingEvents = true };
        DataReceivedEventHandler read = (_, e) =>
        {
            if (e.Data == null) return;
            var hit = HitLine.Match(e.Data);
            if (hit.Success) { Interlocked.Add(ref Hits, long.Parse(hit.Groups[1].Value)); Interlocked.Add(ref Misses, long.Parse(hit.Groups[2].Value)); return; }
            lock (tail) { tail.Enqueue(e.Data); if (tail.Count > 40) tail.Dequeue(); }
            Log?.Invoke(e.Data);
        };
        proc.ErrorDataReceived += read; proc.OutputDataReceived += read; // both must be drained or the engine blocks
        proc.Exited += (_, _) => { if (process == proc) { if (StopReason == null) StopReason = "The engine stopped by itself. " + LastError(); Cleanup(); } };
        try { proc.Start(); }
        catch (Exception e) { Cleanup(); return new() { "Could not start the engine: " + e.Message }; }
        process = proc;
        if (!Job.Add(proc)) { Stop(); return new() { "Could not tie the engine to this app, so it was not left running." }; }
        try { proc.PriorityClass = v.GetValueOrDefault("powerMode") switch { "quiet" => ProcessPriorityClass.Idle, "max" => ProcessPriorityClass.Normal, _ => ProcessPriorityClass.BelowNormal }; } catch { }
        proc.BeginErrorReadLine(); proc.BeginOutputReadLine();
        watchdog = new Watchdog(proc, limits, Memory.Read, why => { StopReason = why; });
        Signature = SignatureOf(exe, args, env); Hits = Misses = 0;
        Set(State.Loading);

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalMinutes < 10)
        {
            if (cancel.IsCancellationRequested) { Stop(); return new() { "Loading was cancelled." }; }
            if (process != proc || proc.HasExited) return new() { StopReason ?? "The engine stopped while loading. " + LastError() };
            try
            {
                using var quick = new CancellationTokenSource(1500);
                using var r = await Http.GetAsync($"{baseUrl}/health", quick.Token);
                if (r.IsSuccessStatusCode && process == proc) { watchdog.Loading = false; Set(State.Ready); return new(); }
            }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) { }
            await Task.Delay(1000, CancellationToken.None);
        }
        Stop();
        return new() { "The model did not finish loading in 10 minutes. That usually means the engine folder needs an antivirus exclusion (see Engine folder in Settings)." };
    }

    // A server that is already running: nothing is started or watched, only checked and talked to.
    async Task<List<string>> Connect(Dictionary<string, string> v, CancellationToken cancel)
    {
        var bad = Settings.Validate(v);
        if (bad.Count > 0) return bad;
        baseUrl = Engines.ServerUrl(v);
        Model = v.GetValueOrDefault("remoteModel", "").Trim();
        auth = v.GetValueOrDefault("apiKey", "").Trim() is { Length: > 0 } key ? new AuthenticationHeaderValue("Bearer", key) : null;
        // the same limits that stop a local engine apply: do not connect while memory is already past them
        if (Safety.Breach(Memory.Read(), Limits.From(v), false) is { } low) return new() { low.Replace("so the model was stopped", "so the app will not use the server's model") + " Free some memory first." };
        Set(State.Loading);
        try
        {
            using var quick = new CancellationTokenSource(8000);
            using var link = CancellationTokenSource.CreateLinkedTokenSource(quick.Token, cancel);
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/v1/models") { Headers = { Authorization = auth } };
            using var r = await Http.SendAsync(request, link.Token);
            if (!r.IsSuccessStatusCode) { Set(State.Off); return new() { $"The server at {baseUrl} answered HTTP {(int)r.StatusCode}." + (r.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden ? " It may need an API key (Settings > Server and extras)." : "") }; }
            var ids = new List<string>();
            try { ids = JsonNode.Parse(await r.Content.ReadAsStringAsync(cancel))?["data"]?.AsArray().Select(m => (string)m["id"]).Where(x => x != null).ToList() ?? ids; } catch { }
            if (Model != "" && ids.Count > 0 && !ids.Any(i => i == Model || i == Model + ":latest"))
            { Set(State.Off); return new() { $"The server has no model called \"{Model}\". It lists: {string.Join(", ", ids.Take(8))}{(ids.Count > 8 ? ", ..." : "")}." }; }
            if (Model == "" && ids.Count == 1) Model = ids[0];
            if (Model == "" && ids.Count > 1) { Set(State.Off); return new() { $"The server has several models ({string.Join(", ", ids.Take(8))}). Enter the one to use under Settings > Model name on the server." }; }
        }
        catch (OperationCanceledException) { Set(State.Off); return new() { cancel.IsCancellationRequested ? "Connecting was cancelled." : $"No answer from {baseUrl} within 8 seconds. Is the server running?" }; }
        catch (HttpRequestException e) { Set(State.Off); return new() { $"Could not reach {baseUrl}: {e.Message}. Start the server first." }; }
        ServerKind = await Detect(cancel);
        if (ServerKind == Server.LmStudio && Remote.Any(k => v.GetValueOrDefault(k, "").Trim() != ""))
            if (await ApplyRemote(v, cancel) is { } failed) { Set(State.Off); return new() { failed }; }
        external = true;
        abort = new CancellationTokenSource();
        Guard(Limits.From(v));
        Signature = "external\n" + baseUrl + "\n" + v.GetValueOrDefault("remoteModel", "").Trim();
        Set(State.Ready);
        return new();
    }

    public static readonly string[] Remote = { "remoteBatch", "remoteFlash", "remoteKvGpu", "remoteGpuLayers" };

    async Task<Server> Detect(CancellationToken cancel)
    {
        async Task<bool> Get(string path, string must)
        {
            try
            {
                using var quick = new CancellationTokenSource(3000);
                using var link = CancellationTokenSource.CreateLinkedTokenSource(quick.Token, cancel);
                using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + path) { Headers = { Authorization = auth } };
                using var r = await Http.SendAsync(request, link.Token);
                return r.IsSuccessStatusCode && (must == null || (await r.Content.ReadAsStringAsync(link.Token)).Contains(must));
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return false; }
        }
        if (await Get("/api/version", "\"version\"")) return Server.Ollama;
        if (await Get("/api/v1/models", "\"models\"")) return Server.LmStudio;
        return Server.Generic;
    }

    // Asks Ollama or LM Studio to drop the model from memory. Returns null when it did, otherwise why not.
    public async Task<string> Unload()
    {
        try
        {
            using var quick = new CancellationTokenSource(15000);
            (string path, JsonObject body) = ServerKind switch
            {
                Server.Ollama => ("/api/generate", new JsonObject { ["model"] = Model, ["keep_alive"] = 0 }),
                Server.LmStudio => ("/api/v1/models/unload", new JsonObject { ["instance_id"] = Model }),
                _ => (null, null),
            };
            if (path == null) return "This server has no way to unload a model from outside.";
            using var request = Create(path, body);
            using var r = await Http.SendAsync(request, quick.Token);
            return r.IsSuccessStatusCode ? null : $"HTTP {(int)r.StatusCode}";
        }
        catch (Exception e) { return e.Message; }
    }

    // LM Studio only: reload the model with the load settings from the profile. Returns null on success, otherwise the reason.
    public async Task<string> ApplyRemote(Dictionary<string, string> v, CancellationToken cancel)
    {
        if (ServerKind != Server.LmStudio) return null;
        if (Model == "") return "Enter the model name under Settings so it can be loaded with your settings.";
        string T(string k) => v.GetValueOrDefault(k, "").Trim();
        var body = new JsonObject { ["model"] = Model, ["echo_load_config"] = true };
        if (long.TryParse(T("ctx"), out var ctx) && ctx > 0) body["context_length"] = ctx;
        if (long.TryParse(T("remoteBatch"), out var batch) && batch > 0) body["eval_batch_size"] = batch;
        if (T("remoteFlash") is "on" or "off") body["flash_attention"] = T("remoteFlash") == "on";
        if (T("remoteKvGpu") is "on" or "off") body["offload_kv_cache_to_gpu"] = T("remoteKvGpu") == "on";
        await Unload(); // a model that is not loaded gives an error, which is fine
        try
        {
            using var request = Create("/api/v1/models/load", body);
            using var r = await Http.SendAsync(request, cancel);
            return r.IsSuccessStatusCode ? null : "LM Studio would not load the model: " + ErrorText(await r.Content.ReadAsStringAsync(cancel), (int)r.StatusCode);
        }
        catch (HttpRequestException e) { return "LM Studio would not load the model: " + e.Message; }
    }

    // The protection that stands in for the process watchdog: watch memory, and on a breach end replies, ask the server to unload, and report.
    void Guard(Limits limits)
    {
        int mine = Interlocked.Increment(ref guardGeneration);
        new Thread(() =>
        {
            try
            {
                while (external && guardGeneration == mine)
                {
                    var why = Safety.Breach(Memory.Read(), limits, false);
                    if (why != null)
                    {
                        why = why.Replace("so the model was stopped", "so the app stopped using it");
                        abort.Cancel();
                        var failed = ServerKind == Server.Generic ? "This server cannot be told to unload the model, so it may still hold the memory. Close it or unload the model there." : null;
                        failed ??= Unload().GetAwaiter().GetResult() is { } err ? $"Asking {ServerKind} to unload the model failed ({err}). Unload it there." : $"{ServerKind} was asked to unload the model; this can take a few seconds.";
                        StopReason = why + " " + failed;
                        external = false; Signature = null; Set(State.Off);
                        return;
                    }
                    Thread.Sleep(500);
                }
            }
            catch { }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
    }

    string LastError() { lock (tail) return string.Join("\n", tail.Where(l => Regex.IsMatch(l, "error|fail|OutOfDevice|alloc", RegexOptions.IgnoreCase)).TakeLast(3)); }
    public string LogTail() { lock (tail) return string.Join("\n", tail); }

    public void Stop()
    {
        if (external) { external = false; Interlocked.Increment(ref guardGeneration); Signature = null; Set(State.Off); return; }
        var p = process;
        if (p == null) return;
        StopReason ??= "";
        try { if (!p.HasExited) { p.Kill(true); p.WaitForExit(10000); } } catch { }
        Cleanup();
    }

    void Cleanup()
    {
        process = null; Signature = null;
        Set(State.Off);
    }

    void Set(State s) { Status = s; Changed?.Invoke(); }

    // ---- HTTP ----
    public async Task<JsonNode> Post(string path, JsonNode body, CancellationToken cancel)
    {
        using var link = CancellationTokenSource.CreateLinkedTokenSource(cancel, abort.Token);
        cancel = link.Token;
        using var request = Request(path, body);
        using var r = await Http.SendAsync(request, cancel);
        var text = await r.Content.ReadAsStringAsync(cancel);
        if (!r.IsSuccessStatusCode) throw new Exception(ErrorText(text, (int)r.StatusCode));
        return JsonNode.Parse(text);
    }

    static string ErrorText(string body, int code)
    {
        try { return (string)JsonNode.Parse(body)["error"]["message"]; } catch { return $"HTTP {code}"; }
    }

    // Streams one reply. Cancelling closes the connection, which makes the server stop generating.
    public async Task Stream(JsonObject body, Action<JsonNode> onChunk, CancellationToken cancel)
    {
        using var link = CancellationTokenSource.CreateLinkedTokenSource(cancel, abort.Token);
        cancel = link.Token;
        using var request = Request("/v1/chat/completions", body);
        using var r = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!r.IsSuccessStatusCode) throw new Exception(ErrorText(await r.Content.ReadAsStringAsync(cancel), (int)r.StatusCode));
        using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(cancel));
        while (await reader.ReadLineAsync(cancel) is { } line)
        {
            if (!line.StartsWith("data:")) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            var j = JsonNode.Parse(data);
            if (j["error"] != null) throw new Exception((string)j["error"]["message"] ?? "engine error");
            onChunk(j);
        }
    }

    // One reply with its speed measured from the outside, for servers that report no timings: prompt speed from the wait for the first
    // token, reply speed from the rest. Token counts come from the server's usage report when it sends one.
    public async Task<(string Text, int PromptTokens, double PromptPerSecond, double ReplyPerSecond)> Timed(JsonObject body, CancellationToken cancel)
    {
        body["stream"] = true; body["stream_options"] = new JsonObject { ["include_usage"] = true };
        var text = new StringBuilder(); int pieces = 0, promptTokens = 0, outTokens = 0;
        var clock = Stopwatch.StartNew(); double first = -1;
        await Stream(body, j =>
        {
            var d = j["choices"]?.AsArray().FirstOrDefault()?["delta"];
            var piece = (string)d?["content"]; var thought = (string)d?["reasoning_content"];
            if (piece != null || thought != null) { if (first < 0) first = clock.Elapsed.TotalSeconds; pieces++; text.Append(piece); }
            if (j["usage"] is { } u) { promptTokens = (int?)u["prompt_tokens"] ?? 0; outTokens = (int?)u["completion_tokens"] ?? 0; }
        }, cancel);
        double total = clock.Elapsed.TotalSeconds;
        if (promptTokens == 0) promptTokens = (int)Math.Ceiling(body["messages"].ToJsonString().Length / 3.5);
        int made = outTokens > 0 ? outTokens : pieces;
        return (text.ToString(), promptTokens, first > 0 ? promptTokens / first : 0, made > 1 && total > first && first > 0 ? (made - 1) / (total - first) : 0);
    }

    // Ollama's own chat endpoint, which accepts load options (num_ctx, num_batch, num_gpu) with each request and reports exact timings.
    public async Task<(string Text, int PromptTokens, double PromptPerSecond, double ReplyPerSecond)> OllamaChat(string prompt, int max, JsonObject options, CancellationToken cancel)
    {
        var opts = options == null ? new JsonObject() : (JsonObject)options.DeepClone();
        opts["temperature"] = 0; opts["seed"] = 1; opts["num_predict"] = max;
        var j = await Post("/api/chat", new JsonObject
        {
            ["model"] = Model, ["stream"] = false, ["think"] = false, ["options"] = opts,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
        }, cancel);
        double Rate(string count, string ns) => (double?)j[ns] is > 0 and var d ? (double?)j[count] / (d / 1e9) ?? 0 : 0;
        return (((string)j["message"]?["content"] ?? "").Trim(), (int?)j["prompt_eval_count"] ?? 0, Rate("prompt_eval_count", "prompt_eval_duration"), Rate("eval_count", "eval_duration"));
    }

    // The token ids the server will see for these messages (template included).
    public async Task<List<int>> Tokens(JsonArray messages, bool think, CancellationToken cancel)
    {
        if (!Engines.HasSlots(Family))
        {
            // Other servers cannot count tokens. About 3.5 characters per token, rounded up so the context check errs on the safe side.
            int chars = messages.Sum(m => (m["content"] as JsonValue)?.ToString().Length ?? m["content"]?.ToJsonString().Length ?? 0);
            return new List<int>(new int[(int)Math.Ceiling(chars / 3.5) + 4 * messages.Count]);
        }
        var t = await Post("/apply-template", new JsonObject { ["messages"] = messages.DeepClone(), ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = think } }, cancel);
        var k = await Post("/tokenize", new JsonObject { ["content"] = (string)t["prompt"], ["add_special"] = true, ["parse_special"] = true }, cancel);
        return k["tokens"].AsArray().Select(x => (int)x).ToList();
    }
}

// Slot snapshots: whole-state saves (the model is hybrid, so a checkpoint is the full slot). Port of chunked.py.
public static class Snapshots
{
    public static string Name(string identity, IReadOnlyList<int> tokens, int b) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity + "|" + string.Join(",", tokens.Take(b)))))[..16].ToLowerInvariant() + $"_{b}.bin";

    // Longest saved checkpoint that matches the start of this prompt, or 0.
    public static int Best(string dir, string identity, IReadOnlyList<int> tokens) =>
        !Directory.Exists(dir) ? 0 : Directory.GetFiles(dir, "*_*.bin")
            .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f).Split('_')[^1], out var b) && b <= tokens.Count && Path.GetFileName(f) == Name(identity, tokens, b) ? b : 0)
            .DefaultIfEmpty(0).Max();

    public static async Task Slot(Engine e, string action, string file, CancellationToken cancel) =>
        await e.Post($"/slots/0?action={action}", new JsonObject { ["filename"] = file }, cancel);

    public static string Identity(Dictionary<string, string> v) => string.Join("|", v["model"], v["ctk"], v["ctv"], v["ctx"]);
    public static string ChatFile(string identity, string chatId) =>
        $"chat_{chatId}_{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..8].ToLowerInvariant()}.bin";

    // Restore the best checkpoint, then read the rest in steps, saving after each one.
    public static async Task<int> Prefill(Engine e, string dir, string identity, List<int> tokens, int chunk, Action<string> say, CancellationToken cancel)
    {
        int start = Best(dir, identity, tokens);
        if (start > 0) { say($"Restoring a saved checkpoint at {start:N0} tokens"); await Slot(e, "restore", Name(identity, tokens, start), cancel); }
        for (int b = chunk; b < tokens.Count; b += chunk)
        {
            if (b <= start) continue;
            say($"Reading the document: {b:N0} of {tokens.Count:N0} tokens");
            var ids = new JsonArray(tokens.Take(b).Select(t => (JsonNode)t).ToArray());
            await e.Post("/completion", new JsonObject { ["prompt"] = ids, ["n_predict"] = 1, ["temperature"] = 0, ["cache_prompt"] = true }, cancel);
            await Slot(e, "save", Name(identity, tokens, b), cancel);
        }
        return start;
    }

    // Deletes the oldest snapshot files beyond the budget. Only touches files this app names.
    public static void Prune(string dir, double budgetGiB)
    {
        if (!Directory.Exists(dir)) return;
        var files = new DirectoryInfo(dir).GetFiles("*.bin").Where(f => Regex.IsMatch(f.Name, @"^([0-9a-f]{16}_\d+|chat_[0-9a-f]+_[0-9a-f]{8})\.bin$")).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        double total = 0;
        foreach (var f in files) { total += f.Length; if (total > budgetGiB * (1L << 30)) f.Delete(); }
    }
}
