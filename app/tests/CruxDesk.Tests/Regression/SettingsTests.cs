using System.Text.Json.Nodes;
using CruxDesk;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class SettingsTests
{
    public static IEnumerable<object[]> Kinds => new[] { "cruxvk", "llamacpp", "external" }.Select(k => new object[] { k });
    public static IEnumerable<object[]> ProfilesByKind => from p in Settings.BuiltIn from k in new[] { "cruxvk", "llamacpp", "external" } select new object[] { p.Name, k };
    static IEnumerable<object[]> Keys(Func<Setting, bool> pick) => Settings.All.Where(pick).Select(s => new object[] { s.Key });
    public static IEnumerable<object[]> IntKeys => Keys(s => s.Kind == Kind.Int);
    public static IEnumerable<object[]> NumberKeys => Keys(s => s.Kind == Kind.Number);
    public static IEnumerable<object[]> PatternKeys => Keys(s => s.Pattern != null);
    public static IEnumerable<object[]> FlagOrEnvKeys => Keys(s => (s.Flag != null || s.Env != null) && s.Group != "Hot switch");
    static Setting Of(string key) => Settings.All.Single(s => s.Key == key);

    static string Sample(Setting s) => s.Kind switch
    {
        Kind.Bool => "true", Kind.Choice => s.Choices.Last(c => c != ""), Kind.Int => "7", Kind.Number => "1.5",
        _ => s.Pattern != null ? Numbers(Wanted(s.Key)) : "value",
    };

    [Fact]
    public void Every_setting_is_complete_and_unique()
    {
        Assert.Equal(Settings.All.Length, Settings.All.Select(s => s.Key).Distinct().Count());
        foreach (var s in Settings.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Label), s.Key);
            Assert.False(string.IsNullOrWhiteSpace(s.Help), s.Key);
            Assert.Contains(s.Group, Settings.Groups);
            if (s.Kind == Kind.Choice) { Assert.NotEmpty(s.Choices); Assert.Contains(s.Default, s.Choices); }
            if (s.Kind == Kind.Bool) Assert.True(s.Default is "true" or "false", s.Key);
        }
        foreach (var key in Settings.Typical) Assert.Contains(Settings.All, s => s.Key == key);
    }

    [Fact]
    public void No_two_settings_share_a_flag_or_a_variable()
    {
        Assert.Empty(Settings.All.Where(s => s.Flag != null).GroupBy(s => s.Flag).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Empty(Settings.All.Where(s => s.Env != null).GroupBy(s => s.Env).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Theory, MemberData(nameof(ProfilesByKind))]
    public void Built_in_profiles_are_valid_for_every_engine(string profile, string kind)
    {
        var v = new Dictionary<string, string>(Settings.BuiltIn.Single(b => b.Name == profile).Values) { ["engineKind"] = kind };
        Assert.Empty(Settings.Validate(v));
    }

    [Theory]
    [InlineData("ctx", "")] [InlineData("ctx", "0")] [InlineData("ctx", "511")] [InlineData("batch", "")] [InlineData("ubatch", "")]
    [InlineData("cacheRam", "")] [InlineData("port", "")] [InlineData("extraArgs", "-c 200000")]
    public void Dangerous_or_empty_values_are_refused(string key, string value) => Assert.NotEmpty(Settings.Validate(Make.Values((key, value))));

    [Theory]
    [InlineData("-c")] [InlineData("--ctx-size")] [InlineData("-m")] [InlineData("--model")] [InlineData("--host")] [InlineData("--port")]
    [InlineData("-np")] [InlineData("--parallel")] [InlineData("-cram")] [InlineData("--cache-ram")] [InlineData("--api-key")] [InlineData("--cors-origins")]
    public void Extra_options_cannot_override_what_the_safety_checks_read(string flag)
    {
        Assert.NotEmpty(Settings.Validate(Make.Values(("extraArgs", flag + " 1"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("extraArgs", flag + "=1"))));
    }

    [Theory, MemberData(nameof(IntKeys))]
    public void Whole_number_settings_refuse_words(string key)
    {
        var s = Of(key);
        var v = Make.Values((key, "abc"), ("engineKind", s.Key.StartsWith("remote") ? "external" : "cruxvk"));
        Assert.Contains(Settings.Validate(v), m => m.StartsWith(s.Label));
    }

    [Theory, MemberData(nameof(NumberKeys))]
    public void Number_settings_refuse_a_decimal_comma(string key) => Assert.Contains(Settings.Validate(Make.Values((key, "1,5"))), m => m.StartsWith(Of(key).Label));

    static string Numbers(int count) => string.Join(",", Enumerable.Range(1, count));
    static int Wanted(string key) => key == "faTune" ? 7 : 11;

    [Theory, MemberData(nameof(PatternKeys))]
    public void Tile_lists_need_the_right_count_of_numbers(string key)
    {
        Assert.NotEmpty(Settings.Validate(Make.Values((key, Numbers(Wanted(key) - 1)))));
        Assert.NotEmpty(Settings.Validate(Make.Values((key, Numbers(Wanted(key) + 1)))));
        Assert.Empty(Settings.Validate(Make.Values((key, Numbers(Wanted(key))))));
    }

    [Theory, MemberData(nameof(FlagOrEnvKeys))]
    public void Every_engine_option_reaches_the_CruxVK_engine_when_set(string key)
    {
        Engines.Flags = null;
        var s = Of(key);
        var (args, env) = Settings.Command(Make.Values((key, Sample(s))), "slots");
        if (s.Flag != null)
        {
            var at = args.IndexOf(s.Flag);
            Assert.True(at >= 0, $"{s.Flag} missing");
            if (s.Kind != Kind.Bool) Assert.Equal(Sample(s), args[at + 1]);
        }
        if (s.Env != null) Assert.Equal(s.Kind == Kind.Bool ? "1" : Sample(s), env[s.Env]);
    }

    [Fact]
    public void Switched_off_options_are_left_out_completely()
    {
        var (args, env) = Settings.Command(Settings.Defaults(), "slots");
        foreach (var s in Settings.All.Where(s => s.Kind == Kind.Bool && s.Default == "false"))
        {
            if (s.Flag != null) Assert.DoesNotContain(s.Flag, args);
            if (s.Env != null) Assert.False(env.ContainsKey(s.Env), s.Env); // several engine variables are read by presence
        }
    }

    [Theory, InlineData("llamacpp"), InlineData("external")]
    public void Nothing_an_engine_does_not_support_reaches_it(string kind)
    {
        Engines.Flags = null;
        var v = Make.Values(("engineKind", kind));
        var family = Engines.Of(v);
        var unsupported = Settings.All.Where(s => !Engines.Supports(s, family)).ToList();
        foreach (var s in unsupported.Where(s => s.Flag != null || s.Env != null)) v[s.Key] = Sample(s);
        var (args, env) = Settings.Command(v, "slots");
        Assert.Empty(unsupported.Where(s => (s.Flag != null && args.Contains(s.Flag)) || (s.Env != null && env.ContainsKey(s.Env))).Select(s => s.Key));
    }

    [Fact]
    public void A_server_that_is_already_running_gets_no_command_line()
    {
        var (args, env) = Settings.Command(Make.Values(("engineKind", "external")), "slots");
        Assert.Empty(args); Assert.Empty(env);
    }

    [Fact]
    public void The_engine_listens_on_this_PC_only_unless_network_access_is_on_with_a_key()
    {
        Assert.Contains(" --host 127.0.0.1 ", Make.Line(Settings.Defaults()));
        Assert.Contains(" --cors-origins localhost ", Make.Line(Settings.Defaults()));
        Assert.NotEmpty(Settings.Validate(Make.Values(("apiLan", "true"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("apiLan", "true"), ("apiKey", "short"))));
        var open = Make.Values(("apiLan", "true"), ("apiKey", "long-enough-key"));
        Assert.Empty(Settings.Validate(open));
        Assert.Contains(" --host 0.0.0.0 ", Make.Line(open));
        Assert.Contains(" --api-key long-enough-key ", Make.Line(open));
    }

    [Fact]
    public void Quiet_mode_halves_set_thread_counts()
    {
        var line = Make.Line(Make.Values(("powerMode", "quiet"), ("threads", "8"), ("threadsBatch", "12")));
        Assert.Contains(" -t 4 ", line); Assert.Contains(" -tb 6 ", line);
        Assert.Contains(" -t 1 ", Make.Line(Make.Values(("powerMode", "quiet"), ("threads", "1"))));
    }

    [Fact]
    public void Quiet_mode_limits_threads_even_when_left_to_the_engine() =>
        Assert.Contains($" -t {Math.Max(1, Environment.ProcessorCount / 4)} ", Make.Line(Make.Values(("powerMode", "quiet"))));

    [Fact]
    public void Extra_options_and_variables_are_split_as_typed()
    {
        var (args, env) = Settings.Command(Make.Values(("extraArgs", "--poll 0 --alias \"two words\""), ("extraEnv", "X=1; Y = two ;broken")), "slots");
        Assert.Contains("two words", args);
        Assert.Equal("1", env["X"]); Assert.Equal("two", env["Y"]); Assert.Equal(2, env.Count(p => p.Key is "X" or "Y"));
        Assert.False(env.ContainsKey("broken"));
    }

    [Fact]
    public void A_variable_with_no_name_is_dropped() => Assert.False(Settings.Command(Make.Values(("extraEnv", "X=1; =no")), "slots").Env.ContainsKey(""));

    [Fact]
    public void Snapshot_folder_is_passed_only_when_snapshots_are_on()
    {
        Assert.DoesNotContain("--slot-save-path", Make.Line(Settings.Defaults()));
        Assert.Contains("--slot-save-path", Make.Line(Make.Values(("chatSnapshot", "true"))));
        Assert.Contains("--slot-save-path", Make.Line(Make.Values(("chunk", "8192"))));
    }

    [Fact]
    public void Parallel_requests_share_the_context_and_exclude_snapshots()
    {
        Assert.Contains("--kv-unified", Make.Line(Make.Values(("parallel", "2"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("parallel", "2"), ("chatSnapshot", "true"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("parallel", "9"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("parallel", "x"))));
    }

    [Fact]
    public void Reply_format_rules()
    {
        Assert.NotEmpty(Settings.Validate(Make.Values(("jsonSchema", "{oops"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("jsonSchema", "[1]"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("jsonSchema", "{}"), ("grammar", "root ::= \"a\""))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("tools", "true"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("vkPinned", "true"))));
        Assert.NotEmpty(Settings.Validate(Make.Values(("logitBias", "12=5"))));
    }

    [Fact]
    public void Reply_settings_travel_with_each_message()
    {
        var body = new JsonObject();
        Settings.Request(Make.Values(("temperature", "0.2"), ("topK", "11"), ("seed", "5"), ("stop", "END|###"), ("logitBias", "12:-5, 7:1.5"),
            ("samplers", "top_k; temperature"), ("ignoreEos", "true"), ("keep", "-1"), ("typicalP", "0.9")), body);
        Assert.Equal(0.2, (double)body["temperature"]); Assert.Equal(11, (long)body["top_k"]); Assert.Equal(5, (long)body["seed"]);
        Assert.Equal(2, body["stop"].AsArray().Count); Assert.Equal("[[12,-5],[7,1.5]]", body["logit_bias"].ToJsonString());
        Assert.Equal(2, body["samplers"].AsArray().Count); Assert.True((bool)body["ignore_eos"]); Assert.Equal(-1, (long)body["n_keep"]);
    }

    [Fact]
    public void Options_only_llama_server_understands_are_not_sent_to_other_servers()
    {
        var body = new JsonObject();
        Settings.Request(Make.Values(("engineKind", "external"), ("mirostat", "2"), ("typicalP", "0.9"), ("ignoreEos", "true"), ("samplers", "top_k")), body);
        Assert.NotNull(body["temperature"]);
        Assert.Null(body["mirostat"]); Assert.Null(body["typical_p"]); Assert.Null(body["ignore_eos"]);
    }

    [Fact]
    public void Generic_defaults_carry_no_PC_specific_tuning()
    {
        var d = Settings.Defaults();
        foreach (var key in new[] { "ncmoe", "overrideTensor", "threads", "threadsBatch", "minFreeStart", "maxVramIdle", "maxVram" }) Assert.Equal("", d[key]);
        Assert.Equal("1024", d["cacheRam"]);
    }

    [Fact]
    public void The_original_RX_Vega_56_tuning_is_still_available()
    {
        var vega = Settings.BuiltIn.Single(b => b.Name.Contains("RX Vega 56")).Values;
        var line = Make.Line(vega);
        foreach (var want in new[] { "-c 32768", "-ncmoe 34", "-ot per_layer_token_embd=CPU", "--fit off", "--cache-ram 0", "-t 8", "-tb 12", "--moe-cache-mib 1536" })
            Assert.Contains(" " + want + " ", line);
    }

    // A change to a default or to a built-in profile's command line must be deliberate: update Golden\ along with it.
    [Fact]
    public void Defaults_match_the_recorded_copy() =>
        Golden.Check("defaults.txt", Settings.All.Select(s => $"{s.Key}={s.Default}"));

    [Fact]
    public void Built_in_command_lines_match_the_recorded_copy()
    {
        Engines.Flags = null;
        Golden.Check("commands.txt", from p in Settings.BuiltIn from kind in new[] { "cruxvk", "llamacpp" }
            let c = Settings.Command(new Dictionary<string, string>(p.Values) { ["engineKind"] = kind }, "slots")
            select $"{p.Name} | {kind} | {string.Join(" ", c.Args)} | {string.Join(";", c.Env.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Key + "=" + e.Value))}");
    }
}

static class Golden
{
    public static void Check(string name, IEnumerable<string> now)
    {
        var lines = now.ToArray();
        // CRUXDESK_WRITE_GOLDEN=<the source Golden folder> records a new copy
        if (Environment.GetEnvironmentVariable("CRUXDESK_WRITE_GOLDEN") is { Length: > 0 } to) { File.WriteAllLines(Path.Combine(to, name), lines); return; }
        Assert.Equal(File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Golden", name)), lines);
    }
}
