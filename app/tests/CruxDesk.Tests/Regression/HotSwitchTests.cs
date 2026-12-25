namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class HotSwitchTests : IDisposable {
  readonly Dictionary<string, Dictionary<string, string>> _profiles = new() {
    ["fast read"] = Make.Values(
      ("ctx", "65536"),
      ("ubatch", "2048"),
      ("threadsBatch", "12"),
      ("ctk", "f16"),
      ("temperature", "1.5")
    ),
    ["fast write"] = Make.Values(("ctx", "32768"), ("threads", "8")),
  };
  readonly Dictionary<string, string> _on = Make.Values(
    ("hsOn", "true"),
    ("hsPreload", "fast read"),
    ("hsDecode", "fast write"),
    ("ctx", "999"),
    ("temperature", "0.3")
  );

  public HotSwitchTests() =>
    Engines.Flags = new HashSet<string>(
      HotSwitch.RequiredFlags.Concat(Enumerable.Range(0, 40).Select(i => "--x" + i))
    );

  public void Dispose() => Engines.Flags = null;

  [Fact]
  public void Off_by_default_and_passes_no_phase_option() {
    Assert.Equal("false", Settings.Defaults()["hsOn"]);
    Assert.False(Resolve(Settings.Defaults()).Active);
    Assert.DoesNotContain("--prefill", Make.Line(Settings.Defaults()));
  }

  [Fact]
  public void Decode_profile_fixes_load_settings_and_screen_keeps_reply_settings() {
    var plan = Resolve(_on);
    Assert.True(plan.Active);
    Assert.Empty(plan.Problems);
    Assert.Equal("32768", plan.Values["ctx"]);
    Assert.Equal("0.3", plan.Values["temperature"]);
    Assert.Contains(plan.Ignored, i => i.StartsWith("Context size"));
    Assert.DoesNotContain(plan.Ignored, i => i.Contains("Physical batch"));
  }

  [Fact]
  public void Resolved_plan_gives_the_engine_both_phases() {
    string line = Make.Line(Resolve(_on).Values);
    foreach (
      string want in new[] {
        "--prefill-ubatch 2048",
        "--prefill-threads 12",
        "--prefill-lend-cache on",
        "--lend-margin-mib 512",
        "--switch-refill tail",
        "--refill-tail 32",
        "--gpu-budget-mib 7782",
      }
    ) {
      Assert.Contains(" " + want + " ", line);
    }
  }

  [Fact]
  public void Quiet_mode_halves_prefill_threads_too() {
    var quiet = new Dictionary<string, string>(_on) { ["powerMode"] = "quiet" };
    Assert.Contains(" --prefill-threads 6 ", Make.Line(Resolve(quiet).Values));
  }

  [Theory]
  [InlineData("hsMargin", "256")]
  [InlineData("hsMargin", "")]
  [InlineData("hsMargin", "lots")]
  [InlineData("hsPreload", "")]
  [InlineData("hsPreload", "gone")]
  [InlineData("hsDecode", "gone")]
  public void Unsafe_or_incomplete_choices_are_refused(string key, string value) =>
    Assert.Single(Resolve(new(_on) { [key] = value }).Problems);

  [Theory]
  [InlineData("ubatch", "999999")]
  [InlineData("ubatch", "0")]
  [InlineData("threads", "500")]
  [InlineData("threadsBatch", "0")]
  [InlineData("faTune", "1,2")]
  public void Unsound_Preload_values_are_refused(string key, string value) {
    var wild = new Dictionary<string, Dictionary<string, string>>(_profiles) {
      ["fast read"] = new(_profiles["fast read"]) { [key] = value },
    };
    Assert.NotEmpty(Resolve(_on, from: wild).Problems);
  }

  [Fact]
  public void Needs_one_request_at_a_time() {
    var two = new Dictionary<string, Dictionary<string, string>>(_profiles) {
      ["fast write"] = new(_profiles["fast write"]) { ["parallel"] = "2" },
    };
    Assert.NotEmpty(Resolve(_on, from: two).Problems);
  }

  [Fact]
  public void A_saved_hot_switch_profile_loads_normally_on_an_engine_without_the_options() {
    Engines.Flags = null;
    var plan = Resolve(_on, supported: false);
    Assert.False(plan.Active);
    Assert.Empty(plan.Problems);
    Assert.Empty(Settings.Validate(new(_on) { ["hsMargin"] = "256" }));
    Assert.DoesNotContain("--prefill", Make.Line(plan.Values));
  }

  [Fact]
  public void Support_needs_every_option() {
    Assert.True(HotSwitch.Supported);
    foreach (string missing in HotSwitch.RequiredFlags) {
      Engines.Flags = HotSwitch.RequiredFlags.Where(f => f != missing).ToHashSet();
      Assert.False(HotSwitch.Supported, missing);
    }
    Engines.Flags = null;
    Assert.False(HotSwitch.Supported);
  }

  [Theory, InlineData("llamacpp"), InlineData("external")]
  public void Never_active_on_other_engines(string kind) {
    var v = new Dictionary<string, string>(_on) { ["engineKind"] = kind };
    Assert.False(Resolve(v).Active);
    Assert.Empty(Settings.Validate(v));
    Assert.DoesNotContain("--prefill", Make.Line(v));
  }

  [Theory, InlineData("7"), InlineData("257"), InlineData("x")]
  public void Refill_length_is_bounded(string tail) =>
    Assert.NotEmpty(Settings.Validate(new(_on) { ["ctx"] = "32768", ["hsRefillTail"] = tail }));

  HotPlan Resolve(
    Dictionary<string, string> v,
    bool supported = true,
    Dictionary<string, Dictionary<string, string>> from = null
  ) =>
    HotSwitch.Resolve(
      v,
      n => (from ?? _profiles).GetValueOrDefault(n),
      supported,
      Limits.From(v, 32, 8)
    );
}
