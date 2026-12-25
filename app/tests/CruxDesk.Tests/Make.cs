using System.Net.NetworkInformation;

namespace CruxDesk.Tests;

public static class Make {
  public static string AppFolder {
    get {
      for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
        if (System.IO.File.Exists(Path.Combine(d.FullName, "CruxDesk.csproj"))) {
          return d.FullName;
        }
      }
      throw new Exception("CruxDesk.csproj not found above " + AppContext.BaseDirectory);
    }
  }

  public static Dictionary<string, string> Values(params (string Key, string Value)[] set) {
    var v = Settings.Defaults();
    foreach (var (k, x) in set) {
      v[k] = x;
    }
    return v;
  }

  public static string Line(Dictionary<string, string> v, string slots = "slots") =>
    " " + string.Join(" ", Settings.Command(v, slots).Args) + " ";

  public static int FreePort() => Ports.Free();

  public static bool Listening(int port) =>
    IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);
}
