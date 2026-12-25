namespace CruxDesk.Tests;

[Trait("Category", "System")]
public class BenchmarkTests : IDisposable {
  readonly Rig _rig = new();
  readonly List<string> _said = new();

  public void Dispose() {
    Environment.SetEnvironmentVariable("FAKE_VERSION", null);
    _rig.Dispose();
  }

  [Fact]
  public async Task A_complete_run_makes_a_valid_result_and_unloads() {
    Environment.SetEnvironmentVariable("FAKE_VERSION", "13171 (88405c1af)");
    var r = await Measure();
    Assert.Empty(r.Problems());
    Assert.Equal("model.gguf", r.Measured.Model);
    Assert.Equal(100, r.Measured.PromptPerSecond);
    Assert.Equal(10, r.Measured.ReplyPerSecond);
    Assert.Equal((5, 5), (r.Measured.ChecksPassed, r.Measured.ChecksTotal));
    Assert.DoesNotContain(_rig.Tmp.Path, r.ToJson());
    Assert.Equal(r.Measured, SharedResult.Parse(r.ToJson()).Measured);
    Assert.Equal(Engine.State.Off, _rig.Engine.Status);
    Assert.Empty(Rig.Engines_());
  }

  [Fact]
  public async Task The_stand_in_engine_never_gives_a_valid_result() {
    var r = await Measure();
    Assert.Contains(r.Problems(), p => p.Contains("stand-in"));
  }

  [Fact]
  public async Task Wrong_answers_make_the_result_invalid() {
    Environment.SetEnvironmentVariable("FAKE_VERSION", "13171 (88405c1af)");
    _rig.V["faVega"] = "true";
    var r = await Measure();
    Assert.Contains(r.Problems(), p => p.Contains("answer check"));
  }

  [Fact]
  public async Task A_stopped_run_makes_no_result() {
    using var stop = new CancellationTokenSource();
    stop.Cancel();
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Measure(stop.Token));
    Assert.Empty(Rig.Engines_());
  }

  [Fact]
  public async Task A_server_that_is_already_running_cannot_be_benchmarked() {
    _rig.V["engineKind"] = "external";
    await Assert.ThrowsAsync<Exception>(() => Measure());
  }

  [Fact]
  public void The_card_is_saved_as_a_picture() {
    string path = Path.Combine(_rig.Tmp.Path, "card.png");
    Exception failed = null;
    var drawing = new Thread(() => {
      try {
        BenchmarkCard.Save(
          BenchmarkCard.Draw(CommunityTests.Good(), new List<string> { "Power mode" }),
          path
        );
      } catch (Exception e) {
        failed = e;
      }
    });
    drawing.SetApartmentState(ApartmentState.STA);
    drawing.Start();
    drawing.Join();
    Assert.Null(failed);
    Assert.True(new FileInfo(path).Length > 5000);
  }

  Task<SharedResult> Measure(CancellationToken cancel = default) =>
    Benchmark.Run(
      _rig.Engine,
      _rig.EngineDir,
      _rig.V,
      new("Radeon RX Vega", 8, "x16", "cpu", 8, 16, "31.0.1"),
      _rig.Slots,
      _said.Add,
      cancel
    );
}
