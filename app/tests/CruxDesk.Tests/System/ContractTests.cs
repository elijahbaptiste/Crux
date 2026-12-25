using System.Net;
using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

[Trait("Category", "Contract")]
public class ContractTests : IDisposable {
  readonly Rig _rig = new();

  public void Dispose() => _rig.Dispose();

  [Fact]
  public async Task A_chat_request_has_the_shape_the_OpenAI_interface_asks_for() {
    await _rig.Ready();
    await _rig.Reply("hello");
    var body = JsonNode.Parse(File.ReadAllLines(_rig.Requests).Last()).AsObject();
    Assert.Equal("user", (string)body["messages"][0]["role"]);
    Assert.Equal("hello", (string)body["messages"][0]["content"]);
    Assert.True((bool)body["stream"]);
  }

  [Fact]
  public async Task LM_Studio_is_sent_only_the_fields_its_load_call_takes() {
    using var server = FakeServer.LmStudio("m");
    var v = Make.Values(
      ("engineKind", "external"),
      ("serverUrl", server.Url),
      ("serverModel", "m"),
      ("ctx", "4096"),
      ("remoteBatch", "512"),
      ("remoteFlash", "on"),
      ("remoteKvGpu", "off")
    );
    Assert.Empty(await _rig.Engine.Start(_rig.EngineDir, v, _rig.Slots, default));
    var load = JsonNode.Parse(server.Requests("/api/v1/models/load").Last().Body).AsObject();
    Assert.Equal(
      new[] {
        "context_length",
        "echo_load_config",
        "eval_batch_size",
        "flash_attention",
        "model",
        "offload_kv_cache_to_gpu",
      },
      load.Select(f => f.Key).OrderBy(k => k)
    );
    Assert.False((bool)load["offload_kv_cache_to_gpu"]);
  }

  [Fact]
  public async Task Hugging_Face_still_answers_in_the_shape_the_app_reads() {
    var found = await Live.Call(() => Models.Search("qwen gguf", default));
    Assert.NotEmpty(found);
    Assert.All(found, f => Assert.Contains("/", f.Id));
    var files = await Live.Call(() => Models.Files(found[0].Id, default));
    Assert.NotEmpty(files);
  }

  [Fact]
  public async Task GitHub_still_answers_in_the_shape_the_updater_reads() {
    var release = await Live.Call(() => Updater.Check(default));
    Assert.True(release == null || release.Version > Updater.Current);
  }
}
