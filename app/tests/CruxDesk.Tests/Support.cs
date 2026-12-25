global using Xunit;
global using System.IO;
global using System.Net.Http;
using System.Net.NetworkInformation;
using CruxDesk;

// The engine uses one set of static option flags and the tests start real processes, so they run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CruxDesk.Tests;

// A scratch folder that is removed afterwards.
public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("cruxdesk-test-").FullName;
    public string File(string name, string text = "x")
    {
        var p = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
        System.IO.File.WriteAllText(p, text);
        return p;
    }
    public string Dir(string name) => Directory.CreateDirectory(System.IO.Path.Combine(Path, name)).FullName;
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public static class Make
{
    public static Dictionary<string, string> Values(params (string Key, string Value)[] set)
    {
        var v = Settings.Defaults();
        foreach (var (k, x) in set) v[k] = x;
        return v;
    }

    public static string Line(Dictionary<string, string> v, string slots = "slots") => " " + string.Join(" ", Settings.Command(v, slots).Args) + " ";

    public static int FreePort() => Ports.Free();

    public static bool Listening(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    // The app folder of the source tree, found from the test's output folder.
    public static string AppFolder
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (System.IO.File.Exists(Path.Combine(d.FullName, "CruxDesk.csproj"))) return d.FullName;
            throw new Exception("CruxDesk.csproj not found above " + AppContext.BaseDirectory);
        }
    }
}

