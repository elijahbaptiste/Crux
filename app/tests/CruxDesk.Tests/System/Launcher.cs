using System.Diagnostics;

namespace CruxDesk.Tests;

public static class Launcher {
  public static string Exe =>
    Path.Combine(Make.AppFolder, "bin", "Release", "net10.0-windows", "CruxDesk.exe");

  public static void Screenshot(string data, string picture) {
    var info = new ProcessStartInfo(Exe) { UseShellExecute = false };
    info.ArgumentList.Add("--screenshot");
    info.ArgumentList.Add(picture);
    info.Environment["CRUXDESK_DATA"] = data;
    using var p = Process.Start(info);
    if (!p.WaitForExit(120_000)) {
      p.Kill(true);
      Assert.Fail("CruxDesk did not finish");
    }
    Assert.True(File.Exists(picture), "no picture was saved");
  }
}
