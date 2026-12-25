using CruxDesk;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class EngineChoiceTests : IDisposable
{
    public void Dispose() { Engines.Flags = null; Engines.Skipped.Clear(); }

    [Theory]
    [InlineData("cruxvk", Family.Crux)] [InlineData("llamacpp", Family.LlamaCpp)] [InlineData("external", Family.External)] [InlineData("", Family.Crux)] [InlineData("nonsense", Family.Crux)]
    public void Engine_kind_is_read(string kind, Family family) => Assert.Equal(family, Engines.Of(Make.Values(("engineKind", kind))));

    [Theory]
    [InlineData("http://127.0.0.1:11434/v1/", "http://127.0.0.1:11434")] [InlineData(" http://a:1/ ", "http://a:1")] [InlineData("http://a:1/v1", "http://a:1")]
    public void Server_address_is_trimmed(string typed, string used) => Assert.Equal(used, Engines.ServerUrl(Make.Values(("serverUrl", typed))));

    [Fact]
    public void Each_engine_says_what_protection_it_has()
    {
        Assert.Contains("full", Engines.Describe(Family.Crux, Server.Generic));
        Assert.Contains("full", Engines.Describe(Family.LlamaCpp, Server.Generic));
        Assert.Contains("unload", Engines.Describe(Family.External, Server.Ollama));
        Assert.Contains("unload", Engines.Describe(Family.External, Server.LmStudio));
        Assert.Contains("cannot unload", Engines.Describe(Family.External, Server.Generic));
    }

    [Fact]
    public void Settings_shown_match_the_engine()
    {
        bool Has(string key, Family f) => Engines.Supports(Settings.All.Single(s => s.Key == key), f);
        Assert.True(Has("moeCache", Family.Crux)); Assert.False(Has("moeCache", Family.LlamaCpp)); Assert.False(Has("moeCache", Family.External));
        Assert.True(Has("ngl", Family.LlamaCpp)); Assert.False(Has("ngl", Family.External));
        Assert.True(Has("serverUrl", Family.External)); Assert.False(Has("serverUrl", Family.Crux));
        foreach (var f in new[] { Family.Crux, Family.LlamaCpp, Family.External })
        {
            Assert.True(Has("temperature", f)); Assert.True(Has("ctx", f)); Assert.True(Has("engineKind", f)); Assert.True(Has("hsOn", f));
        }
    }

    [Fact]
    public void An_option_the_build_does_not_list_is_left_off_and_reported()
    {
        Engines.Flags = new HashSet<string>(new[] { "-c", "-b", "-ub" }.Concat(Enumerable.Range(0, 40).Select(i => "--x" + i)));
        var v = Make.Values(("engineKind", "llamacpp"), ("threads", "4"));
        var line = Make.Line(v);
        Assert.DoesNotContain(" -t ", line); Assert.Contains(" -c 32768 ", line); Assert.Contains("-t", Engines.Skipped);
        Assert.Contains(" -t 4 ", Make.Line(new(v) { ["engineKind"] = "cruxvk" })); // the CruxVK build is given everything
    }

    [Theory]
    [InlineData("localhost:11434/", "http://localhost:11434")] [InlineData("http://127.0.0.1:1234/v1", "http://127.0.0.1:1234")]
    [InlineData("https://box.local:8000", "https://box.local:8000")] [InlineData("  ", null)] [InlineData(null, null)]
    [InlineData("ftp://x", null)] [InlineData("http://", null)] [InlineData("not an address", null)]
    public void Typed_addresses_are_checked(string typed, string used) => Assert.Equal(used, EngineFinder.NormalizeUrl(typed));

    [Fact]
    public void Folder_search_respects_depth_limit_and_skipped_folders()
    {
        using var tmp = new TempDir();
        var bin = tmp.Dir(Path.Combine("a", "b", "build", "bin")); File.WriteAllText(Path.Combine(bin, "llama-server.exe"), "");
        Assert.Equal(bin, EngineFinder.FindLlamaServer(tmp.Path, 4));
        Assert.Null(EngineFinder.FindLlamaServer(tmp.Path, 2));
        Assert.Null(EngineFinder.FindLlamaServer(Path.Combine(tmp.Path, "missing"), 3));
        Assert.Null(EngineFinder.FindLlamaServer(null, 3));
        using var other = new TempDir();
        foreach (var skipped in new[] { "node_modules", ".git" }) other.File(Path.Combine(skipped, "llama-server.exe"), "");
        Assert.Null(EngineFinder.FindLlamaServer(other.Path, 3));
        for (int i = 0; i < 20; i++) other.Dir("d" + i);
        other.File(Path.Combine("d19", "x", "llama-server.exe"), "");
        Assert.Null(EngineFinder.FindLlamaServer(other.Path, 3, limit: 1));
    }

    [Fact]
    public void Only_a_build_with_the_expert_cache_option_is_taken_for_CruxVK()
    {
        Assert.True(EngineFinder.LooksLikeCrux(new HashSet<string> { "--moe-cache-mib" }));
        Assert.False(EngineFinder.LooksLikeCrux(new HashSet<string> { "-c" }));
        Assert.False(EngineFinder.LooksLikeCrux(null));
    }
}

[Trait("Category", "Regression")]
public class HotSwitchTests : IDisposable
{
    readonly Dictionary<string, Dictionary<string, string>> profiles = new()
    {
        ["fast read"] = Make.Values(("ctx", "65536"), ("ubatch", "2048"), ("threadsBatch", "12"), ("ctk", "f16"), ("temperature", "1.5")),
        ["fast write"] = Make.Values(("ctx", "32768"), ("threads", "8")),
    };
    readonly Dictionary<string, string> on = Make.Values(("hsOn", "true"), ("hsPreload", "fast read"), ("hsDecode", "fast write"), ("ctx", "999"), ("temperature", "0.3"));

    public HotSwitchTests() => Engines.Flags = new HashSet<string>(HotSwitch.RequiredFlags.Concat(Enumerable.Range(0, 40).Select(i => "--x" + i)));
    public void Dispose() => Engines.Flags = null;

    HotPlan Resolve(Dictionary<string, string> v, bool supported = true, Dictionary<string, Dictionary<string, string>> from = null) =>
        HotSwitch.Resolve(v, n => (from ?? profiles).GetValueOrDefault(n), supported, Limits.From(v, 32, 8));

    [Fact]
    public void Off_by_default_and_passes_no_phase_option()
    {
        Assert.Equal("false", Settings.Defaults()["hsOn"]);
        Assert.False(Resolve(Settings.Defaults()).Active);
        Assert.DoesNotContain("--prefill", Make.Line(Settings.Defaults()));
    }

    [Fact]
    public void Decode_profile_fixes_load_settings_and_screen_keeps_reply_settings()
    {
        var plan = Resolve(on);
        Assert.True(plan.Active); Assert.Empty(plan.Problems);
        Assert.Equal("32768", plan.Values["ctx"]); Assert.Equal("0.3", plan.Values["temperature"]);
        Assert.Contains(plan.Ignored, i => i.StartsWith("Context size"));
        Assert.DoesNotContain(plan.Ignored, i => i.Contains("Physical batch"));
    }

    [Fact]
    public void Resolved_plan_gives_the_engine_both_phases()
    {
        var line = Make.Line(Resolve(on).Values);
        foreach (var want in new[] { "--prefill-ubatch 2048", "--prefill-threads 12", "--prefill-lend-cache on", "--lend-margin-mib 512", "--switch-refill tail", "--refill-tail 32", "--gpu-budget-mib 7782" })
            Assert.Contains(" " + want + " ", line);
    }

    [Fact]
    public void Quiet_mode_halves_prefill_threads_too()
    {
        var quiet = new Dictionary<string, string>(on) { ["powerMode"] = "quiet" };
        Assert.Contains(" --prefill-threads 6 ", Make.Line(Resolve(quiet).Values));
    }

    [Theory]
    [InlineData("hsMargin", "256")] [InlineData("hsMargin", "")] [InlineData("hsMargin", "lots")]
    [InlineData("hsPreload", "")] [InlineData("hsPreload", "gone")] [InlineData("hsDecode", "gone")]
    public void Unsafe_or_incomplete_choices_are_refused(string key, string value) => Assert.NotEmpty(Resolve(new(on) { [key] = value }).Problems);

    [Theory]
    [InlineData("ubatch", "999999")] [InlineData("ubatch", "0")] [InlineData("threads", "500")] [InlineData("threadsBatch", "0")] [InlineData("faTune", "1,2")]
    public void Unsound_Preload_values_are_refused(string key, string value)
    {
        var wild = new Dictionary<string, Dictionary<string, string>>(profiles) { ["fast read"] = new(profiles["fast read"]) { [key] = value } };
        Assert.NotEmpty(Resolve(on, from: wild).Problems);
    }

    [Fact]
    public void Needs_one_request_at_a_time()
    {
        var two = new Dictionary<string, Dictionary<string, string>>(profiles) { ["fast write"] = new(profiles["fast write"]) { ["parallel"] = "2" } };
        Assert.NotEmpty(Resolve(on, from: two).Problems);
    }

    [Fact]
    public void An_engine_without_the_options_refuses() => Assert.Single(Resolve(on, supported: false).Problems);

    [Fact]
    public void Support_needs_every_option()
    {
        Assert.True(HotSwitch.Supported);
        foreach (var missing in HotSwitch.RequiredFlags)
        {
            Engines.Flags = HotSwitch.RequiredFlags.Where(f => f != missing).ToHashSet();
            Assert.False(HotSwitch.Supported, missing);
        }
        Engines.Flags = null;
        Assert.False(HotSwitch.Supported);
    }

    [Theory, InlineData("llamacpp"), InlineData("external")]
    public void Never_active_on_other_engines(string kind)
    {
        var v = new Dictionary<string, string>(on) { ["engineKind"] = kind };
        Assert.False(Resolve(v).Active);
        Assert.Contains(Settings.Validate(v), m => m.Contains("only available on the CruxVK"));
        Assert.DoesNotContain("--prefill", Make.Line(v));
    }

    [Theory, InlineData("7"), InlineData("257"), InlineData("x")]
    public void Refill_length_is_bounded(string tail) => Assert.NotEmpty(Settings.Validate(new(on) { ["ctx"] = "32768", ["hsRefillTail"] = tail }));
}
