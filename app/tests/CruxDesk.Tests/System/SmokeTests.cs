namespace CruxDesk.Tests;

[Trait("Category", "Smoke")]
public class SmokeTests : IDisposable {
  readonly Rig _rig = new();

  public void Dispose() => _rig.Dispose();

  [Fact]
  public void The_app_starts_and_draws_its_first_screen() {
    string picture = Path.Combine(_rig.Tmp.Path, "chat.png");
    Launcher.Screenshot(_rig.Tmp.Dir("smoke"), picture);
  }

  [Fact]
  public async Task An_engine_loads_answers_and_stops() {
    await _rig.Ready();
    Assert.StartsWith("abab", await _rig.Reply("hi"));
    _rig.Engine.Stop();
    Assert.Empty(Rig.Engines_());
  }
}
