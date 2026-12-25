using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using CruxDesk;

namespace CruxDesk.Tests;

// A scratch data folder, a copy of the stand-in engine's location and settings that let it load on a CI machine.
public sealed class Rig : IDisposable
{
    public readonly TempDir Tmp = new();
    public readonly Engine Engine = new();
    public readonly string EngineDir = Path.Combine(Make.AppFolder, "tests", "FakeEngine", "bin", "Release", "net10.0");
    public readonly Dictionary<string, string> V;
    public readonly string Slots;
    public string Started => Path.Combine(Tmp.Path, "started.json");
    public string Requests => Path.Combine(Tmp.Path, "requests.jsonl");

    public Rig()
    {
        Environment.SetEnvironmentVariable("CRUXDESK_DATA", Tmp.Dir("data"));
        Assert.True(File.Exists(Path.Combine(EngineDir, "llama-server.exe")), "build tests\\FakeEngine first: " + EngineDir);
        Slots = Tmp.Dir("slots");
        V = Make.Values(("model", Tmp.File("model.gguf")), ("port", "" + Make.FreePort()), ("minFreeStart", "1"), ("maxVramIdle", "999"), ("maxVram", "999"),
            ("extraEnv", $"FAKE_STARTED={Started};FAKE_REQUESTS={Requests}"));
        Kill(); // nothing left over from an earlier test
    }

    public void Env(string more) => V["extraEnv"] += ";" + more;
    public Task<List<string>> Start() => Engine.Start(EngineDir, V, Slots, CancellationToken.None);
    public async Task Ready() { var why = await Start(); Assert.True(why.Count == 0, string.Join(" ", why)); Assert.Equal(Engine.State.Ready, Engine.Status); }
    public static Process[] Engines_() => Process.GetProcessesByName("llama-server");
    public static void Kill() { foreach (var p in Engines_()) { try { p.Kill(true); p.WaitForExit(5000); } catch { } } }
    public static JsonObject Chat(string text) => new() { ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text }), ["stream"] = true };

    public async Task<string> Reply(string text, CancellationToken cancel = default)
    {
        var got = "";
        await Engine.Stream(Chat(text), j => got += (string)j["choices"]?[0]?["delta"]?["content"], cancel);
        return got;
    }

    public void Dispose()
    {
        Engine.Stop(); Kill();
        Environment.SetEnvironmentVariable("CRUXDESK_DATA", null);
        CruxDesk.Engines.Flags = null;
        Tmp.Dispose();
    }
}

[Trait("Category", "System")]
public class EngineLifecycleTests : IDisposable
{
    readonly Rig rig = new();
    public void Dispose() => rig.Dispose();

    [Fact]
    public async Task Loads_streams_a_reply_and_unloads()
    {
        var states = new List<Engine.State>(); rig.Engine.Changed += () => states.Add(rig.Engine.Status);
        await rig.Ready();
        Assert.Equal(string.Concat(Enumerable.Repeat("ab", 40)), await rig.Reply("hi"));
        Assert.Equal(30, rig.Engine.Hits); Assert.Equal(10, rig.Engine.Misses);
        rig.Engine.Stop();
        Assert.Equal(Engine.State.Off, rig.Engine.Status);
        Assert.Empty(Rig.Engines_());
        Assert.Equal(new[] { Engine.State.Loading, Engine.State.Ready, Engine.State.Off }, states.Where((s, i) => i == 0 || s != states[i - 1])); // Off may be announced twice
    }

    [Fact]
    public async Task The_engine_is_started_with_exactly_the_settings_and_none_of_the_inherited_engine_variables()
    {
        Environment.SetEnvironmentVariable("GGML_VK_LEFTOVER", "1"); Environment.SetEnvironmentVariable("LLAMA_ARG_CTX_SIZE", "999999");
        try
        {
            rig.V["ctx"] = "4096";
            await rig.Ready();
            var started = JsonNode.Parse(File.ReadAllText(rig.Started));
            var args = started["args"].AsArray().Select(a => (string)a).ToList();
            Assert.Equal(Settings.Command(rig.V, rig.Slots).Args, args);
            Assert.Equal("4096", args[args.IndexOf("-c") + 1]);
            Assert.Null(started["env"]["GGML_VK_LEFTOVER"]); Assert.Null(started["env"]["LLAMA_ARG_CTX_SIZE"]);
            Assert.Equal("2", (string)started["env"]["GGML_VK_RM_KQ"]);
        }
        finally { Environment.SetEnvironmentVariable("GGML_VK_LEFTOVER", null); Environment.SetEnvironmentVariable("LLAMA_ARG_CTX_SIZE", null); }
    }

    [Fact]
    public async Task A_changed_setting_changes_the_signature()
    {
        await rig.Ready();
        Assert.Equal(rig.Engine.Signature, Engine.SignatureFor(rig.V, rig.EngineDir, rig.Slots));
        Assert.Equal(rig.Engine.Signature, Engine.SignatureFor(new(rig.V) { ["temperature"] = "1.9" }, rig.EngineDir, rig.Slots)); // travels with each message
        Assert.NotEqual(rig.Engine.Signature, Engine.SignatureFor(new(rig.V) { ["ctx"] = "8192" }, rig.EngineDir, rig.Slots));
    }

    [Fact]
    public async Task An_API_key_protects_the_engine()
    {
        rig.V["apiKey"] = "test-key-123";
        await rig.Ready();
        Assert.StartsWith("abab", await rig.Reply("hi")); // the app sends the key
        using var http = new HttpClient();
        var other = await http.PostAsync($"http://127.0.0.1:{rig.V["port"]}/v1/chat/completions", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }

    [Fact]
    public async Task Stop_cuts_a_reply_off()
    {
        await rig.Ready();
        using var stop = new CancellationTokenSource(); var got = "";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Engine.Stream(Rig.Chat("take your time"), j => { got += (string)j["choices"][0]["delta"]["content"]; if (got.Length >= 6) stop.Cancel(); }, stop.Token));
        Assert.InRange(got.Length, 6, 100);
        Assert.StartsWith("abab", await rig.Reply("hi")); // and the engine still answers
    }

    [Fact]
    public async Task An_engine_error_reaches_the_user_in_its_own_words()
    {
        await rig.Ready();
        var e = await Assert.ThrowsAsync<Exception>(() => rig.Reply("please fail"));
        Assert.Equal("the stand-in engine was asked to fail", e.Message);
    }

    [Fact]
    public async Task An_engine_that_dies_mid_reply_is_noticed()
    {
        await rig.Ready();
        await Assert.ThrowsAnyAsync<Exception>(async () => { if ((await rig.Reply("please crash")).Length < 80) throw new IOException("reply cut short"); });
        Assert.True(SpinWait.SpinUntil(() => rig.Engine.Status == Engine.State.Off, 5000));
        Assert.StartsWith("The engine stopped by itself", rig.Engine.StopReason);
        await rig.Ready(); // and it can be loaded again
    }

    [Fact]
    public async Task A_crash_while_loading_reports_the_engine_error_line()
    {
        rig.Env("FAKE_EXIT_ON_LOAD=1");
        var why = await rig.Start();
        Assert.Contains("failed to allocate", Assert.Single(why));
        Assert.Equal(Engine.State.Off, rig.Engine.Status);
    }

    [Fact]
    public async Task Loading_can_be_cancelled_and_leaves_no_process()
    {
        rig.Env("FAKE_NEVER_READY=1");
        using var cancel = new CancellationTokenSource(2500);
        var why = await rig.Engine.Start(rig.EngineDir, rig.V, rig.Slots, cancel.Token);
        Assert.Equal("Loading was cancelled.", Assert.Single(why));
        Assert.Empty(Rig.Engines_());
    }

    public static IEnumerable<object[]> Refusals => new[]
    {
        new object[] { "model", "", "No model chosen" }, new object[] { "model", @"C:\no\such.gguf", "not found" },
        new object[] { "ctx", "0", "at least 512" }, new object[] { "minFreeStart", "100000", "Not enough free memory" },
    };

    [Theory, MemberData(nameof(Refusals))]
    public async Task Refuses_to_load_and_says_why(string key, string value, string says)
    {
        rig.V[key] = value;
        Assert.Contains(await rig.Start(), m => m.Contains(says));
        Assert.Equal(Engine.State.Off, rig.Engine.Status);
        Assert.Empty(Rig.Engines_());
    }

    [Fact]
    public async Task Refuses_a_folder_with_no_engine()
    {
        var why = await rig.Engine.Start(rig.Tmp.Dir("empty"), rig.V, rig.Slots, CancellationToken.None);
        Assert.Contains(why, m => m.StartsWith("No llama-server.exe"));
    }

    [Fact]
    public async Task Refuses_a_port_in_use()
    {
        var taken = new TcpListener(IPAddress.Loopback, int.Parse(rig.V["port"])); taken.Start();
        try { Assert.Contains(await rig.Start(), m => m.Contains("already in use")); }
        finally { taken.Stop(); }
    }

    [Fact]
    public async Task Refuses_while_a_test_job_holds_the_graphics_card()
    {
        var held = rig.Tmp.File("held.lock");
        File.WriteAllText(Path.Combine(App.Data, "gpu-lock.txt"), held);
        Assert.Contains(await rig.Start(), m => m.Contains("test job holds"));
        File.Delete(held);
        await rig.Ready();
    }

    [Fact]
    public async Task Refuses_a_second_engine()
    {
        await rig.Ready();
        var second = new Engine();
        var v = new Dictionary<string, string>(rig.V) { ["port"] = "" + Make.FreePort() };
        Assert.Contains(await second.Start(rig.EngineDir, v, rig.Slots, CancellationToken.None), m => m.Contains("already running"));
        Assert.Equal(Engine.State.Ready, rig.Engine.Status);
    }

    [Fact]
    public async Task Document_checkpoints_are_saved_and_found_again()
    {
        rig.V["chatSnapshot"] = "true";
        await rig.Ready();
        var tokens = await rig.Engine.Tokens(Rig.Chat("hi")["messages"].AsArray().DeepClone().AsArray(), false, CancellationToken.None);
        Assert.Equal(20000, tokens.Count);
        await Snapshots.Prefill(rig.Engine, rig.Slots, "id", tokens, 8192, _ => { }, CancellationToken.None);
        Assert.Equal(16384, Snapshots.Best(rig.Slots, "id", tokens));
        Assert.Equal(16384, await Snapshots.Prefill(rig.Engine, rig.Slots, "id", tokens, 8192, _ => { }, CancellationToken.None));
    }

    [Fact]
    public async Task Older_turns_are_summarized_by_the_model()
    {
        await rig.Ready();
        var talk = Enumerable.Range(0, 6).Select(i => new Msg { Role = i % 2 == 0 ? "user" : "assistant", Content = "turn " + i }).ToList();
        Assert.Equal("10", await SmartContext.Summarize(rig.Engine, talk, null, 4096, CancellationToken.None));
    }

    [Fact]
    public void The_engines_option_list_is_read_from_help()
    {
        var exe = Path.Combine(rig.EngineDir, "llama-server.exe");
        var plain = Engines.ReadFlags(exe);
        Assert.Contains("-ub", plain); Assert.DoesNotContain("--moe-cache-mib", plain);
        Assert.Equal("llamacpp", EngineFinder.ClassifyFolder(rig.EngineDir));
        Environment.SetEnvironmentVariable("FAKE_CRUX", "1"); Environment.SetEnvironmentVariable("FAKE_HOTSWITCH", "1");
        try
        {
            Assert.Equal("cruxvk", EngineFinder.ClassifyFolder(rig.EngineDir));
            Engines.Flags = Engines.ReadFlags(exe);
            Assert.True(HotSwitch.Supported);
        }
        finally { Environment.SetEnvironmentVariable("FAKE_CRUX", null); Environment.SetEnvironmentVariable("FAKE_HOTSWITCH", null); }
        Assert.Null(EngineFinder.ClassifyFolder(rig.Tmp.Dir("nothing")));
        Assert.Null(Engines.ReadFlags(Path.Combine(rig.Tmp.Path, "missing.exe")));
    }

    [Fact]
    public void The_watchdog_stops_only_its_own_process()
    {
        Process Sleeper() => Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        var target = Sleeper(); var bystander = Sleeper();
        try
        {
            var limits = Limits.From(Settings.Defaults(), 16, 8);
            var reading = new Mem(1.5, 16, .4, .3); string why = null;
            var dog = new Watchdog(target, limits, () => reading, w => why = w, 50);
            Thread.Sleep(300); Assert.False(target.HasExited); // 1.5 GB is allowed while loading
            dog.Loading = false;
            Assert.True(target.WaitForExit(3000)); Assert.True(SpinWait.SpinUntil(() => why != null, 1000));
            Assert.False(bystander.HasExited);
        }
        finally { if (!target.HasExited) target.Kill(); bystander.Kill(); }
    }

    [Fact]
    public void A_broken_memory_reader_stops_the_engine_rather_than_running_unwatched()
    {
        using var target = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        string why = null;
        _ = new Watchdog(target, Limits.From(Settings.Defaults(), 16, 8), () => throw new Exception("counter gone"), w => why = w, 50);
        Assert.True(target.WaitForExit(3000)); Assert.True(SpinWait.SpinUntil(() => why != null, 1000));
        Assert.Contains("counter gone", why);
    }

    [Fact]
    public void Memory_counters_read_on_this_machine()
    {
        var m = Memory.Read();
        Assert.True(m.FreeGiB > 0 && m.TotalGiB > m.FreeGiB, m.ToString());
        Assert.InRange(m.Commit, 0, 1);
    }
}
