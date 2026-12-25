namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class SafetyTests {
  static readonly Limits _lim = Limits.From(
    Settings.BuiltIn.Single(b => b.Name.Contains("RX Vega 56")).Values,
    32,
    8
  );
  static readonly Mem _fine = new(8, 16, .4, .3);

  [Fact]
  public void A_healthy_PC_may_load() => Assert.Empty(Check(_fine));

  [Fact]
  public void Low_RAM_refuses() => Assert.Single(Check(_fine with { FreeGiB = 4 }));

  [Fact]
  public void A_full_page_file_refuses() => Assert.Single(Check(_fine with { Commit = .9 }));

  [Fact]
  public void A_busy_graphics_card_refuses() => Assert.Single(Check(_fine with { VramGiB = 3 }));

  [Fact]
  public void A_second_engine_refuses() => Assert.Single(Check(_fine, null, "llama-server (1)"));

  [Fact]
  public void Unreadable_graphics_memory_does_not_block() =>
    Assert.Empty(Check(_fine with { VramGiB = -1 }));

  [Fact]
  public void Pinned_memory_needs_11_GB() =>
    Assert.Single(Check(_fine, Make.Values(("vkPinned", "true"))));

  [Fact]
  public void Very_large_context_needs_permission() {
    Assert.Single(Check(_fine, Make.Values(("ctx", "131072"))));
    var allowed = _lim with { AllowBigCtx = true };
    Assert.Empty(
      Safety.Preflight(_fine, allowed, Make.Values(("ctx", "131072")), Array.Empty<string>())
    );
  }

  [Theory]
  [InlineData(1.5, .4, .3, true, false)]
  [InlineData(0.9, .4, .3, true, true)]
  [InlineData(1.5, .4, .3, false, true)]
  [InlineData(8, .93, .3, false, true)]
  [InlineData(8, .4, 7.7, false, true)]
  [InlineData(8, .4, 7.5, false, false)]
  public void The_watchdog_rules(
    double free,
    double commit,
    double vram,
    bool loading,
    bool stops
  ) => Assert.Equal(stops, Safety.Breach(new Mem(free, 16, commit, vram), _lim, loading) != null);

  [Fact]
  public void Kill_floors_cannot_be_lowered() {
    var low = Limits.From(Make.Values(("killLoad", "0"), ("killRun", "0.5")), 32, 8);
    Assert.Equal(1, low.KillLoad);
    Assert.Equal(2, low.KillRun);
  }

  [Theory]
  [InlineData(16, 24, 22.8, 4.8, 4)]
  [InlineData(64, 8, 7.6, 1.6, 6)]
  [InlineData(8, 4, 3.8, 1, 2)]
  public void Empty_limits_scale_with_the_PC(
    double ram,
    double card,
    double ceiling,
    double idle,
    double start
  ) {
    var l = Limits.From(Settings.Defaults(), ram, card);
    Assert.Equal(ceiling, l.MaxVram, 2);
    Assert.Equal(idle, l.MaxVramIdle, 2);
    Assert.Equal(start, l.MinFreeStart, 2);
  }

  [Fact]
  public void An_unknown_card_size_sets_no_ceiling() =>
    Assert.True(Limits.From(Settings.Defaults(), 64, 0).MaxVram > 1e6);

  static List<string> Check(Mem m, Dictionary<string, string> v = null, params string[] others) =>
    Safety.Preflight(m, _lim, v ?? Settings.Defaults(), others);
}
