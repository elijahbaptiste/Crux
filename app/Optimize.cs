using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Answer(string Text, bool Passed, int PromptTokens, double PromptPerSecond, double ReplyPerSecond);
public record Trial(DateTime At, string Model, string Change, double PromptPerSecond, double ReplyPerSecond, string Outcome);

// A fixed set of questions with known answers. Temperature 0, so two runs of the same setup should read the same.
public static class Quality
{
    static string Document(string code, double where)
    {
        var lines = Enumerable.Range(1, 220).Select(i => $"Log entry {i}: shelf {i * 7 % 31} was checked and nothing needed changing.").ToList();
        lines.Insert((int)(lines.Count * where), $"Important: the vault code is {code}.");
        return string.Join("\n", lines) + "\n\nWhat is the vault code? Reply with only the code.";
    }

    public static readonly (string Name, string Prompt, string Expect)[] Cases =
    {
        ("needle near the start", Document("AB-7319", .1), "AB-7319"),
        ("needle near the end", Document("QX-4082", .8), "QX-4082"),
        ("arithmetic", "What is 17*23? Reply with only the number.", "391"),
        ("fact", "What is the capital of Australia? Reply with one word.", "Canberra"),
        ("code reading", "What does this Python print: print(sum(range(5))) ? Reply with only the number.", "10"),
    };

    public static async Task<Answer> Ask(Engine e, string prompt, string expect, int max, CancellationToken cancel, JsonObject ollamaOptions = null)
    {
        if (!Engines.HasSlots(e.Family))
        {
            // Not llama-server: no timings in the reply. Ollama reports them on its own endpoint; others are timed from the outside.
            var (said, n, pps, rps) = e.ServerKind == Server.Ollama
                ? await e.OllamaChat(prompt, max, ollamaOptions, cancel)
                : await e.Timed(new JsonObject { ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }), ["temperature"] = 0, ["seed"] = 1, ["max_tokens"] = max }, cancel);
            var reply = said.Trim();
            return new(reply, expect == null || Regex.IsMatch(reply, $@"(?<![\w-]){Regex.Escape(expect)}(?![\w-])", RegexOptions.IgnoreCase), n, pps, rps);
        }
        var j = await e.Post("/v1/chat/completions", new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
            ["temperature"] = 0, ["seed"] = 1, ["max_tokens"] = max, ["stream"] = false, ["cache_prompt"] = false,
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
        }, cancel);
        var text = ((string)j["choices"][0]["message"]["content"] ?? "").Trim();
        var t = j["timings"];
        return new(text, expect == null || Regex.IsMatch(text, $@"(?<![\w-]){Regex.Escape(expect)}(?![\w-])", RegexOptions.IgnoreCase),
            (int?)t?["prompt_n"] ?? 0, (double?)t?["prompt_per_second"] ?? 0, (double?)t?["predicted_per_second"] ?? 0);
    }

    public static async Task<List<Answer>> Run(Engine e, CancellationToken cancel, JsonObject ollamaOptions = null)
    {
        var answers = new List<Answer>();
        foreach (var c in Cases) answers.Add(await Ask(e, c.Prompt, c.Expect, 24, cancel, ollamaOptions));
        return answers;
    }

    // Worse means: fails a question the reference answered. Different wording alone is only reported.
    public static (bool Ok, string Summary) Compare(IReadOnlyList<Answer> now, IReadOnlyList<Answer> reference)
    {
        var lost = Cases.Select((c, i) => (c.Name, i)).Where(x => !now[x.i].Passed && (reference == null || reference[x.i].Passed)).Select(x => x.Name).ToList();
        var summary = $"{now.Count(a => a.Passed)} of {now.Count} questions right";
        if (reference != null) summary += $", {now.Where((a, i) => a.Text == reference[i].Text).Count()} of {now.Count} replies identical to the reference";
        if (lost.Count > 0) summary += $". Failed: {string.Join(", ", lost)}";
        return (lost.Count == 0, summary);
    }
}

// Tries one setting at a time on top of the best set so far, and keeps a change only if it is faster and no less accurate.
public sealed class Tuner
{
    // Settings the safety rules and the notes mark as not worth trying are left out.
    static readonly (string Name, string[] Keys, string[][] Options, bool ThoroughOnly)[] Knobs =
    {
        ("Batch size", new[] { "batch", "ubatch" }, new[] { new[] { "512", "512" }, new[] { "1024", "1024" }, new[] { "2048", "2048" } }, false),
        ("Matvec rows", new[] { "rmKq" }, new[] { new[] { "2" }, new[] { "" } }, false),
        ("Vega attention kernel", new[] { "faVega" }, new[] { new[] { "false" }, new[] { "true" } }, false),
        ("Batched uploads", new[] { "uploadBatch" }, new[] { new[] { "false" }, new[] { "true" } }, false),
        ("Transfer queue", new[] { "transferQueue" }, new[] { new[] { "false" }, new[] { "true" } }, false),
        ("Expert cache size", new[] { "moeCache" }, new[] { new[] { "1024" }, new[] { "1536" }, new[] { "1792" } }, false),
        ("Speculation", new[] { "specType", "draftMax", "ctkd", "ctvd", "draftUbatch" }, new[] { new[] { "none", "", "", "", "" }, new[] { "draft-mtp", "1", "q8_0", "q8_0", "8" } }, true),
        ("CPU threads", new[] { "threads" }, new[] { new[] { "6" }, new[] { "8" }, new[] { "12" } }, true),
        ("Prefill threads", new[] { "threadsBatch" }, new[] { new[] { "8" }, new[] { "12" }, new[] { "16" } }, true),
        ("GPU sampling", new[] { "backendSampling" }, new[] { new[] { "false" }, new[] { "true" } }, true),
        ("Direct I/O for experts", new[] { "directIo" }, new[] { new[] { "" }, new[] { "1" } }, true),
        ("In-graph lookup", new[] { "inGraph" }, new[] { new[] { "" }, new[] { "0" } }, true),
    };

    // What can be changed on a running server, per server. The app reloads (LM Studio) or passes options with each test request (Ollama).
    static readonly (string Name, string[] Keys, string[][] Options, bool ThoroughOnly)[] LmStudioKnobs =
    {
        ("Batch size", new[] { "remoteBatch" }, new[] { new[] { "256" }, new[] { "512" }, new[] { "1024" }, new[] { "2048" } }, false),
        ("Flash attention", new[] { "remoteFlash" }, new[] { new[] { "on" }, new[] { "off" } }, false),
        ("KV cache on the graphics card", new[] { "remoteKvGpu" }, new[] { new[] { "on" }, new[] { "off" } }, false),
    };
    static readonly (string Name, string[] Keys, string[][] Options, bool ThoroughOnly)[] OllamaKnobs =
    {
        ("Batch size", new[] { "remoteBatch" }, new[] { new[] { "256" }, new[] { "512" }, new[] { "1024" } }, false),
        ("All layers on the graphics card", new[] { "remoteGpuLayers" }, new[] { new[] { "" }, new[] { "99" } }, true),
    };

    // The options Ollama gets with each test request.
    static JsonObject OllamaOptions(Dictionary<string, string> v)
    {
        var o = new JsonObject();
        if (long.TryParse(v.GetValueOrDefault("ctx"), out var c) && c > 0) o["num_ctx"] = c;
        if (long.TryParse(v.GetValueOrDefault("remoteBatch"), out var b) && b > 0) o["num_batch"] = b;
        if (long.TryParse(v.GetValueOrDefault("remoteGpuLayers"), out var g) && g >= 0) o["num_gpu"] = g;
        return o;
    }
    static string ModelName(Dictionary<string, string> v) => Engines.Of(v) == Family.External ? v.GetValueOrDefault("remoteModel", "") : v["model"];

    // Settings never measured on a real model run only when asked for, so a quick run cannot be the first to try one.
    static bool Untried(string[] keys) => keys.Any(k => Settings.All.First(s => s.Key == k).Status == "Untested");
    public static IEnumerable<string> UntestedNames => Knobs.Where(k => Untried(k.Keys)).Select(k => k.Name);

    readonly Engine engine; readonly string engineDir, data; readonly Action<string> say;
    public Tuner(Engine engine, string engineDir, string data, Action<string> say) { (this.engine, this.engineDir, this.data, this.say) = (engine, engineDir, data, say); }

    string Results => Path.Combine(data, "tuning.json");
    string Running => Path.Combine(data, "tuning-running.txt");
    string Unsafe => Path.Combine(data, "tuning-unsafe.json");
    public static List<Trial> History(string data) => Store.Load<List<Trial>>(Path.Combine(data, "tuning.json"));

    // Seconds for a typical turn: read 3000 tokens, write 256. Lower is better.
    static double Seconds(double prompt, double reply) => prompt > 0 && reply > 0 ? 3000 / prompt + 256 / reply : double.MaxValue;

    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

    // Returns the best values found (the start values if nothing beat them).
    public async Task<Dictionary<string, string>> Run(Dictionary<string, string> start, bool thorough, CancellationToken cancel)
    {
        var unsafeList = Store.Load<List<string>>(Unsafe);
        if (File.Exists(Running)) // the app or PC went down during that trial
        {
            var last = File.ReadAllText(Running);
            unsafeList.Add(last); Store.Save(Unsafe, unsafeList); File.Delete(Running);
            say($"Skipping from now on, because the last run did not finish it: {last.Split('|')[^1]}");
        }
        int runs = thorough ? 3 : 2, failures = 0;
        var best = new Dictionary<string, string>(start);
        SetThreadExecutionState(0x80000001); // keep the PC awake; released below
        try
        {
            say("Measuring the current settings first.");
            var (prompt, reply, reference, why) = await Measure(best, runs, null, double.MaxValue, cancel);
            if (why != null) throw new Exception("The current settings could not be measured: " + why);
            Record(best, "current settings", prompt, reply, "start");
            double bestTime = Seconds(prompt, reply);
            if (bestTime == double.MaxValue) throw new Exception("The engine reported no speed, so there is nothing to compare.");

            var family = Engines.Of(start);
            if (family == Family.External)
            {
                await engine.Start(engineDir, start, Path.Combine(data, "slots"), cancel); // connects; Measure reports a failure
                if (engine.ServerKind == Server.Generic) say("This server cannot be reconfigured from outside, so only the speed is measured. Nothing is tuned.");
                else if (engine.ServerKind == Server.Ollama) say("Ollama: each test request carries the options. Ollama only keeps them for requests that carry them, so use the result to write a Modelfile (PARAMETER lines) rather than expecting chats to change. Flash attention and KV cache type are set when Ollama starts; set OLLAMA_FLASH_ATTENTION and OLLAMA_KV_CACHE_TYPE yourself and rerun.");
                else say("LM Studio: the model is unloaded and loaded again with each setting.");
            }
            var knobs = (family == Family.External ? (engine.ServerKind switch { Server.LmStudio => LmStudioKnobs, Server.Ollama => OllamaKnobs, _ => Array.Empty<(string Name, string[] Keys, string[][] Options, bool ThoroughOnly)>() }) : Knobs)
                .Where(k => k.Keys.All(key => Engines.Supports(Settings.All.First(s => s.Key == key), family)));
            foreach (var knob in knobs.Where(k => thorough || (!k.ThoroughOnly && !Untried(k.Keys))))
                foreach (var option in knob.Options)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (knob.Keys.Select((k, i) => best.GetValueOrDefault(k, "") == option[i]).All(same => same)) continue;
                    var next = new Dictionary<string, string>(best);
                    for (int i = 0; i < knob.Keys.Length; i++) next[knob.Keys[i]] = option[i];
                    var change = $"{knob.Name} = {(option[0] == "" ? "default" : option[0])}";
                    if (Settings.Validate(next).Count > 0) continue;
                    var mark = $"{ModelName(next)}|{next["ctx"]}|{change}";
                    if (unsafeList.Contains(mark)) { say($"{change}: skipped, it did not finish last time."); continue; }

                    Directory.CreateDirectory(data); File.WriteAllText(Running, mark);
                    var trial = await Measure(next, runs, reference, bestTime * .97, cancel);
                    File.Delete(Running);
                    if (trial.Why != null)
                    {
                        Record(next, change, 0, 0, "failed: " + trial.Why);
                        if (++failures == 3) throw new Exception("Three setups in a row failed, so tuning stopped. Last reason: " + trial.Why);
                        continue;
                    }
                    failures = 0;
                    var time = Seconds(trial.Prompt, trial.Reply);
                    var outcome = trial.Answers == null ? "not faster" : Quality.Compare(trial.Answers, reference) is { Ok: false } q ? "faster but less accurate: " + q.Summary : "kept";
                    Record(next, change, trial.Prompt, trial.Reply, outcome);
                    if (outcome == "kept") { best = next; bestTime = time; }
                }
        }
        finally
        {
            if (Engines.Of(start) == Family.External && engine.ServerKind == Server.LmStudio && engine.Status == Engine.State.Ready)
                try { if (await engine.ApplyRemote(best, CancellationToken.None) is { } err) say("Could not load the best settings back: " + err); else say("The model is loaded with the best settings."); } catch { }
            engine.Stop();
            if (File.Exists(Running)) File.Delete(Running); // cancelled, not crashed
            SetThreadExecutionState(0x80000000);
        }
        return best;
    }

    void Record(Dictionary<string, string> v, string change, double prompt, double reply, string outcome)
    {
        var all = History(data);
        all.Add(new(DateTime.Now, ModelName(v), change, Math.Round(prompt, 1), Math.Round(reply, 2), outcome));
        Store.Save(Results, all.TakeLast(500).ToList());
        say($"{change}: {(prompt > 0 ? $"reads {prompt:0} tok/s, writes {reply:0.0} tok/s, " : "")}{outcome}");
    }

    // Answers are only collected when there is no reference yet, or the setup beat `toBeat` seconds.
    async Task<(double Prompt, double Reply, List<Answer> Answers, string Why)> Measure(Dictionary<string, string> values, int runs, List<Answer> reference, double toBeat, CancellationToken cancel)
    {
        var v = new Dictionary<string, string>(values) { ["chatSnapshot"] = "false", ["chunk"] = "0", ["parallel"] = "1", ["hsOn"] = "false" }; // the tuner compares single-profile settings
        var remote = Engines.Of(v) == Family.External;
        JsonObject options = remote && engine.ServerKind == Server.Ollama ? OllamaOptions(v) : null;
        try
        {
            if (remote)
            {
                // the server stays running; LM Studio is reloaded with the settings under test, Ollama gets them with each request
                if (engine.Status != Engine.State.Ready) { var gone = await engine.Start(engineDir, v, Path.Combine(data, "slots"), cancel); if (gone.Count > 0) return (0, 0, null, string.Join(" ", gone)); }
                if (await engine.ApplyRemote(v, cancel) is { } refused) return (0, 0, null, refused);
            }
            else
            {
            engine.Stop();
            // the previous engine's memory takes a moment to come back
            for (int i = 0; i < 30 && Safety.Preflight(Memory.Read(), Limits.From(v), v, Engine.OtherEngines()).Count > 0; i++) await Task.Delay(1000, cancel);
            var problems = await engine.Start(engineDir, v, Path.Combine(data, "slots"), cancel);
            cancel.ThrowIfCancellationRequested();
            if (problems.Count > 0) return (0, 0, null, string.Join(" ", problems));
            }
            var prompt = new List<double>(); var reply = new List<double>();
            // the first request after a load builds shaders and fills the expert cache, so it is not counted
            await Quality.Ask(engine, "Warm-up.\n" + Quality.Cases[0].Prompt, null, 8, cancel, options);
            for (int i = 0; i < runs; i++)
            {
                // a different first line each time, so nothing is reused from the run before
                var read = await Quality.Ask(engine, $"Run {i}.\n" + Quality.Cases[0].Prompt, null, 8, cancel, options);
                var write = await Quality.Ask(engine, $"Run {i}. Describe a lighthouse in about 200 words.", null, 128, cancel, options);
                prompt.Add(read.PromptPerSecond); reply.Add(write.ReplyPerSecond);
            }
            double Middle(List<double> x) => x.Order().ElementAt((x.Count - 1) / 2); // of two, the slower
            var (p, r) = (Middle(prompt), Middle(reply));
            var answers = reference == null || Seconds(p, r) < toBeat ? await Quality.Run(engine, cancel, options) : null;
            return (p, r, answers, null);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested) { return (0, 0, null, engine.StopReason is { Length: > 0 } why ? why : e.Message); }
    }
}

public record Machine(string Gpu, double VramGiB, string Link, string Cpu, int Cores, double RamGiB);

public static class Hardware
{
    const string Probe = """
        $g = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0*' -ErrorAction SilentlyContinue |
            Where-Object { $_.'HardwareInformation.qwMemorySize' } | Sort-Object 'HardwareInformation.qwMemorySize' -Descending | Select-Object -First 1
        $d = Get-PnpDevice -Class Display -Status OK | Where-Object FriendlyName -eq $g.DriverDesc | Select-Object -First 1
        $speed = ($d | Get-PnpDeviceProperty DEVPKEY_PciDevice_CurrentLinkSpeed).Data
        $width = ($d | Get-PnpDeviceProperty DEVPKEY_PciDevice_CurrentLinkWidth).Data
        $c = Get-CimInstance Win32_Processor | Select-Object -First 1
        @{ gpu = $g.DriverDesc; vram = $g.'HardwareInformation.qwMemorySize'; speed = $speed; width = $width; cpu = $c.Name; cores = $c.NumberOfCores } | ConvertTo-Json -Compress
        """;

    public static async Task<Machine> Read()
    {
        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-NoProfile", "-EncodedCommand", Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue'\n" + Probe)) }) info.ArgumentList.Add(a);
        using var p = Process.Start(info);
        var text = await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(60));
        var j = JsonNode.Parse(text);
        var link = (int?)j["speed"] is int s && (int?)j["width"] is int w ? $"PCIe {s}.0 x{w}" : "not reported";
        return new((string)j["gpu"] ?? "unknown", ((long?)j["vram"] ?? 0) / (double)(1L << 30), link, ((string)j["cpu"])?.Trim() ?? "unknown", (int?)j["cores"] ?? 0, Memory.Read().TotalGiB);
    }

    // Fit is judged from file size. Speed is only ever a number measured on this PC.
    public static string Report(Machine m, IReadOnlyList<Model> models, IReadOnlyList<Trial> history)
    {
        var lines = new List<string>
        {
            $"Graphics card: {m.Gpu}, {m.VramGiB:0} GB, link {m.Link} (as Windows reports it)",
            $"Processor: {m.Cpu}, {m.Cores} cores",
            $"Memory: {m.RamGiB:0} GB",
            "", "Your models:",
        };
        foreach (var model in models.Where(x => !x.Name.Contains("mmproj", StringComparison.OrdinalIgnoreCase)))
        {
            var best = history.Where(t => t.ReplyPerSecond > 0 && t.Outcome is "kept" or "start" && string.Equals(t.Model, model.Files[0].Path, StringComparison.OrdinalIgnoreCase)).LastOrDefault();
            lines.Add($"  {Path.GetFileName(model.Files[0].Path)} ({model.Size / 1e9:0.0} GB): {Models.Fit(model.Size, m.RamGiB, m.VramGiB)}. " +
                (best == null ? "Speed not measured, run the auto-tuner." : $"Measured: reads {best.PromptPerSecond:0} tok/s, writes {best.ReplyPerSecond:0.0} tok/s."));
        }
        if (models.Count == 0) lines.Add("  None found. Add a folder under Models.");
        lines.Add(""); lines.Add("What more memory would change (fit only, not speed):");
        foreach (var (what, ram, vram) in new[] { ("32 GB of memory", 32d, m.VramGiB), ("64 GB of memory", 64d, m.VramGiB), ("a 16 GB graphics card", m.RamGiB, 16d), ("a 24 GB graphics card", m.RamGiB, 24d) })
        {
            if (ram < m.RamGiB || vram < m.VramGiB || (ram == m.RamGiB && vram == m.VramGiB)) continue;
            var moved = models.Where(x => Models.Fit(x.Size, ram, vram) != Models.Fit(x.Size, m.RamGiB, m.VramGiB))
                .Select(x => $"{Path.GetFileName(x.Files[0].Path)} becomes \"{Models.Fit(x.Size, ram, vram)}\"").ToList();
            lines.Add($"  With {what}: " + (moved.Count == 0 ? "no change for the models you have." : string.Join("; ", moved) + "."));
        }
        return string.Join("\n", lines);
    }
}
