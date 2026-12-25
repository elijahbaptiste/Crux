using CruxDesk;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class SafetyTests
{
    static readonly Limits Lim = Limits.From(Settings.BuiltIn.Single(b => b.Name.Contains("RX Vega 56")).Values, 32, 8);
    static readonly Mem Fine = new(8, 16, .4, .3);
    static List<string> Check(Mem m, Dictionary<string, string> v = null, params string[] others) => Safety.Preflight(m, Lim, v ?? Settings.Defaults(), others);

    [Fact] public void A_healthy_PC_may_load() => Assert.Empty(Check(Fine));
    [Fact] public void Low_RAM_refuses() => Assert.Single(Check(Fine with { FreeGiB = 4 }));
    [Fact] public void A_full_page_file_refuses() => Assert.Single(Check(Fine with { Commit = .9 }));
    [Fact] public void A_busy_graphics_card_refuses() => Assert.Single(Check(Fine with { VramGiB = 3 }));
    [Fact] public void A_second_engine_refuses() => Assert.Single(Check(Fine, null, "llama-server (1)"));
    [Fact] public void Unreadable_graphics_memory_does_not_block() => Assert.Empty(Check(Fine with { VramGiB = -1 }));
    [Fact] public void Pinned_memory_needs_11_GB() => Assert.Single(Check(Fine, Make.Values(("vkPinned", "true"))));

    [Fact]
    public void Very_large_context_needs_permission()
    {
        Assert.Single(Check(Fine, Make.Values(("ctx", "131072"))));
        var allowed = Lim with { AllowBigCtx = true };
        Assert.Empty(Safety.Preflight(Fine, allowed, Make.Values(("ctx", "131072")), Array.Empty<string>()));
    }

    [Theory]
    [InlineData(1.5, .4, .3, true, false)]   // 1.5 GB free is allowed while loading
    [InlineData(0.9, .4, .3, true, true)]
    [InlineData(1.5, .4, .3, false, true)]   // but not once loaded
    [InlineData(8, .93, .3, false, true)]    // Windows nearly out of memory
    [InlineData(8, .4, 7.7, false, true)]    // graphics memory over the ceiling
    [InlineData(8, .4, 7.5, false, false)]
    public void The_watchdog_rules(double free, double commit, double vram, bool loading, bool stops) =>
        Assert.Equal(stops, Safety.Breach(new Mem(free, 16, commit, vram), Lim, loading) != null);

    [Fact]
    public void Kill_floors_cannot_be_lowered()
    {
        var low = Limits.From(Make.Values(("killLoad", "0"), ("killRun", "0.5")), 32, 8);
        Assert.Equal(1, low.KillLoad); Assert.Equal(2, low.KillRun);
    }

    [Theory]
    [InlineData(16, 24, 22.8, 4.8, 4)] [InlineData(64, 8, 7.6, 1.6, 6)] [InlineData(8, 4, 3.8, 1, 2)]
    public void Empty_limits_scale_with_the_PC(double ram, double card, double ceiling, double idle, double start)
    {
        var l = Limits.From(Settings.Defaults(), ram, card);
        Assert.Equal(ceiling, l.MaxVram, 2); Assert.Equal(idle, l.MaxVramIdle, 2); Assert.Equal(start, l.MinFreeStart, 2);
    }

    [Fact] public void An_unknown_card_size_sets_no_ceiling() => Assert.True(Limits.From(Settings.Defaults(), 64, 0).MaxVram > 1e6);
}
