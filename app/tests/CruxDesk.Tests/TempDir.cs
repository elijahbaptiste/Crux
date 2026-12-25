global using System.IO;
global using System.Net.Http;
global using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CruxDesk.Tests;

public sealed class TempDir : IDisposable {
  public string Path { get; } = Directory.CreateTempSubdirectory("cruxdesk-test-").FullName;

  public string File(string name, string text = "x") {
    string p = System.IO.Path.Combine(Path, name);
    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
    System.IO.File.WriteAllText(p, text);
    return p;
  }

  public string Dir(string name) =>
    Directory.CreateDirectory(System.IO.Path.Combine(Path, name)).FullName;

  public void Dispose() {
    try {
      Directory.Delete(Path, true);
    } catch { }
  }
}
