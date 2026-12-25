using System.Diagnostics;

namespace CruxDesk.Tests;

[Trait("Category", "System")]
public class ProgramTests : IDisposable {
  readonly Rig _rig = new();

  public static IEnumerable<object[]> Screens =>
    new[] {
      "chat",
      "settings",
      "chat-light",
      "settings-light",
      "models",
      "models-1",
      "optimize",
      "optimize-1",
      "optimize-2",
      "optimize-3",
      "performance",
      "api",
      "log",
      "command",
    }
      .Concat(Enumerable.Range(0, Settings.Groups.Length).Select(i => "drawer-" + i))
      .Select(n => new object[] { n });

  static string _exe =>
    Path.Combine(Make.AppFolder, "bin", "Release", "net10.0-windows", "CruxDesk.exe");

  public void Dispose() => _rig.Dispose();

  [Theory, MemberData(nameof(Screens))]
  public void Every_screen_draws(string name) {
    string data = _rig.Tmp.Dir("shot");
    string shots = Directory
      .CreateDirectory(Path.Combine(Make.AppFolder, "screenshots"))
      .FullName;
    string picture = Path.Combine(shots, name + ".png");
    using var p = Launch(data, "--screenshot", picture);
    Finishes(p);
    string log = Path.Combine(data, "crash.log");
    Assert.False(File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "");
    Assert.True(
      File.Exists(picture) && new FileInfo(picture).Length > 2000,
      "no picture of " + name
    );
  }

  [Theory]
  [InlineData("chats.json")]
  [InlineData("profiles.json")]
  [InlineData("prefs.json")]
  public void Starts_with_a_damaged_data_file_and_keeps_a_copy(string file) {
    string data = _rig.Tmp.Dir("damaged");
    File.WriteAllText(Path.Combine(data, file), "{ this is not json");
    using var p = Launch(data, "--screenshot", Path.Combine(data, "chat.png"));
    Finishes(p);
    Assert.False(File.Exists(Path.Combine(data, "crash.log")));
    Assert.Equal("{ this is not json", File.ReadAllText(Path.Combine(data, file + ".broken")));
  }

  [Fact]
  public void The_engine_ends_when_the_app_crashes() {
    using var p = Launch(_rig.Tmp.Dir("orphan"), "--selftest-orphan", _rig.EngineDir);
    Finishes(p);
    Assert.NotEqual(3, p.ExitCode);
    Assert.True(
      SpinWait.SpinUntil(() => Rig.Engines_().Length == 0, 10_000),
      "the engine outlived the app"
    );
  }

  Process Launch(string data, params string[] args) {
    var info = new ProcessStartInfo(_exe) { UseShellExecute = false };
    foreach (string a in args) {
      info.ArgumentList.Add(a);
    }
    info.Environment["CRUXDESK_DATA"] = data;
    return Process.Start(info);
  }

  void Finishes(Process p) {
    if (p.WaitForExit(120_000)) {
      return;
    }
    p.Kill(true);
    Assert.Fail("CruxDesk did not finish");
  }
}
