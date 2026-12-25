using System.Security.Cryptography;

namespace CruxDesk.Tests;

[Trait("Category", "Network")]
public class NetworkTests : IDisposable {
  readonly Rig _rig = new();

  public void Dispose() => _rig.Dispose();

  [Theory]
  [InlineData(401)]
  [InlineData(500)]
  [InlineData(503)]
  public async Task A_server_that_refuses_a_chat_is_reported(int code) {
    using var server = FakeServer.Generic("m");
    await Use(server);
    server.Answer = (p, _) => (code, "{\"error\":{\"message\":\"refused\"}}");
    var e = await Assert.ThrowsAnyAsync<Exception>(() => _rig.Reply("hi"));
    Assert.Contains("refused", e.Message);
  }

  [Theory]
  [InlineData("data: not json\n\n")]
  [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"a\"")]
  public async Task A_broken_stream_is_an_error_and_not_a_hang(string answer) {
    using var server = FakeServer.Generic("m");
    await Use(server);
    server.Answer = (_, _) => (200, answer);
    await Assert.ThrowsAnyAsync<Exception>(() => _rig.Reply("hi").WaitAsync(Limit));
  }

  [Fact]
  public async Task A_server_that_goes_away_is_reported() {
    var server = FakeServer.Generic("m");
    await Use(server);
    server.Dispose();
    await Assert.ThrowsAnyAsync<Exception>(() => _rig.Reply("hi").WaitAsync(Limit));
  }

  [Fact]
  public async Task A_download_cut_short_resumes_next_time() {
    byte[] blob = Enumerable.Range(0, 4000).Select(i => (byte)'a').ToArray();
    using var server = new FakeServer((_, _) => (200, new string('a', 1000)));
    string target = Path.Combine(_rig.Tmp.Path, "m.gguf");
    string hash = Convert.ToHexString(SHA256.HashData(blob));
    Task Get() =>
      Models.Download(server.Url + "/m", target, blob.Length, hash, _ => { }, default);
    var e = await Assert.ThrowsAnyAsync<Exception>(Get);
    Assert.Contains("ended early", e.Message);
    Assert.Equal(1000, new FileInfo(target + ".part").Length);
    server.Answer = (_, _) => (200, new string('a', blob.Length));
    await Get();
    Assert.Equal(blob, File.ReadAllBytes(target));
  }

  static TimeSpan Limit => TimeSpan.FromSeconds(30);

  async Task Use(FakeServer server) {
    var v = Make.Values(
      ("engineKind", "external"),
      ("serverUrl", server.Url),
      ("serverModel", "m")
    );
    Assert.Empty(await _rig.Engine.Start(_rig.EngineDir, v, _rig.Slots, default));
  }
}
