using System.Diagnostics;
using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

public sealed class Rig : IDisposable {
  public readonly TempDir Tmp = new();
  public readonly Engine Engine = new();
  public readonly string EngineDir = Path.Combine(
    Make.AppFolder,
    "tests",
    "FakeEngine",
    "bin",
    "Release",
    "net10.0"
  );
  public readonly Dictionary<string, string> V;
  public readonly string Slots;

  public string Started => Path.Combine(Tmp.Path, "started.json");

  public string Requests => Path.Combine(Tmp.Path, "requests.jsonl");

  public Rig() {
    Environment.SetEnvironmentVariable("CRUXDESK_DATA", Tmp.Dir("data"));
    Assert.True(
      File.Exists(Path.Combine(EngineDir, "llama-server.exe")),
      "build tests\\FakeEngine first: " + EngineDir
    );
    Slots = Tmp.Dir("slots");
    V = Make.Values(
      ("model", Tmp.File("model.gguf")),
      ("port", "" + Make.FreePort()),
      ("minFreeStart", "1"),
      ("maxVramIdle", "999"),
      ("maxVram", "999"),
      ("extraEnv", $"FAKE_STARTED={Started};FAKE_REQUESTS={Requests}")
    );
    Kill();
  }

  public void Env(string more) => V["extraEnv"] += ";" + more;

  public Task<List<string>> Start() => Engine.Start(EngineDir, V, Slots, CancellationToken.None);

  public async Task Ready() {
    var why = await Start();
    Assert.True(why.Count == 0, string.Join(" ", why));
    Assert.Equal(Engine.State.Ready, Engine.Status);
  }

  public static Process[] Engines_() => Process.GetProcessesByName("llama-server");

  public static void Kill() {
    foreach (var p in Engines_()) {
      try {
        p.Kill(true);
        p.WaitForExit(5000);
      } catch { }
    }
  }

  public static JsonObject Chat(string text) =>
    new() {
      ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = text }),
      ["stream"] = true,
    };

  public async Task<string> Reply(string text, CancellationToken cancel = default) {
    string got = "";
    await Engine.Stream(
      Chat(text),
      j => got += (string)j["choices"]?[0]?["delta"]?["content"],
      cancel
    );
    return got;
  }

  public void Dispose() {
    Engine.Stop();
    Kill();
    Environment.SetEnvironmentVariable("CRUXDESK_DATA", null);
    CruxDesk.Engines.Flags = null;
    Tmp.Dispose();
  }
}
