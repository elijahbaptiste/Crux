using System.Diagnostics;
using CruxDesk;

namespace CruxDesk.Tests;

// The built CruxDesk.exe, run from its command line.
[Trait("Category", "System")]
public class ProgramTests : IDisposable
{
    readonly Rig rig = new();
    public void Dispose() => rig.Dispose();
    static string Exe => Path.Combine(Make.AppFolder, "bin", "Release", "net10.0-windows", "CruxDesk.exe");

    Process Launch(string data, params string[] args)
    {
        var info = new ProcessStartInfo(Exe) { UseShellExecute = false };
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["CRUXDESK_DATA"] = data;
        return Process.Start(info);
    }

    void Finishes(Process p)
    {
        if (p.WaitForExit(120_000)) return;
        p.Kill(true); Assert.Fail("CruxDesk did not finish");
    }

    public static IEnumerable<object[]> Screens =>
        new[] { "chat", "settings", "chat-light", "settings-light", "models", "models-1", "optimize", "optimize-1", "optimize-2", "optimize-3", "performance", "api", "log", "command" }
        .Concat(Enumerable.Range(0, Settings.Groups.Length).Select(i => "drawer-" + i)).Select(n => new object[] { n });

    // Every screen opens and draws without an error. The pictures are kept with the test results.
    [Theory, MemberData(nameof(Screens))]
    public void Every_screen_draws(string name)
    {
        var data = rig.Tmp.Dir("shot");
        var shots = Directory.CreateDirectory(Path.Combine(Make.AppFolder, "screenshots")).FullName;
        var picture = Path.Combine(shots, name + ".png");
        using var p = Launch(data, "--screenshot", picture);
        Finishes(p);
        var log = Path.Combine(data, "crash.log");
        Assert.False(File.Exists(log), File.Exists(log) ? File.ReadAllText(log) : "");
        Assert.True(File.Exists(picture) && new FileInfo(picture).Length > 2000, "no picture of " + name);
    }

    [Theory]
    [InlineData("chats.json")] [InlineData("profiles.json")] [InlineData("prefs.json")]
    public void Starts_with_a_damaged_data_file_and_keeps_a_copy(string file)
    {
        var data = rig.Tmp.Dir("damaged");
        File.WriteAllText(Path.Combine(data, file), "{ this is not json");
        using var p = Launch(data, "--screenshot", Path.Combine(data, "chat.png"));
        Finishes(p);
        Assert.False(File.Exists(Path.Combine(data, "crash.log")));
        Assert.Equal("{ this is not json", File.ReadAllText(Path.Combine(data, file + ".broken")));
    }

    [Fact]
    public void The_engine_ends_when_the_app_crashes()
    {
        using var p = Launch(rig.Tmp.Dir("orphan"), "--selftest-orphan", rig.EngineDir);
        Finishes(p);
        Assert.NotEqual(3, p.ExitCode); // 3: the engine did not load, so nothing was proved
        Assert.True(SpinWait.SpinUntil(() => Rig.Engines_().Length == 0, 10_000), "the engine outlived the app");
    }
}
