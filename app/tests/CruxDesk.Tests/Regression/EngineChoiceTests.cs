namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class EngineChoiceTests : IDisposable {
  public void Dispose() {
    Engines.Flags = null;
    Engines.Skipped.Clear();
  }

  [Theory]
  [InlineData("cruxvk", Family.Crux)]
  [InlineData("llamacpp", Family.LlamaCpp)]
  [InlineData("external", Family.External)]
  [InlineData("", Family.Crux)]
  [InlineData("nonsense", Family.Crux)]
  public void Engine_kind_is_read(string kind, Family family) =>
    Assert.Equal(family, Engines.Of(Make.Values(("engineKind", kind))));

  [Theory]
  [InlineData("http://127.0.0.1:11434/v1/", "http://127.0.0.1:11434")]
  [InlineData(" http://a:1/ ", "http://a:1")]
  [InlineData("http://a:1/v1", "http://a:1")]
  public void Server_address_is_trimmed(string typed, string used) =>
    Assert.Equal(used, Engines.ServerUrl(Make.Values(("serverUrl", typed))));

  [Fact]
  public void Each_engine_says_what_protection_it_has() {
    Assert.Contains("full", Engines.Describe(Family.Crux, Server.Generic));
    Assert.Contains("full", Engines.Describe(Family.LlamaCpp, Server.Generic));
    Assert.Contains("unload", Engines.Describe(Family.External, Server.Ollama));
    Assert.Contains("unload", Engines.Describe(Family.External, Server.LmStudio));
    Assert.Contains("cannot unload", Engines.Describe(Family.External, Server.Generic));
  }

  [Fact]
  public void Settings_shown_match_the_engine() {
    bool Has(string key, Family f) => Engines.Supports(Settings.All.Single(s => s.Key == key), f);
    Assert.True(Has("moeCache", Family.Crux));
    Assert.False(Has("moeCache", Family.LlamaCpp));
    Assert.False(Has("moeCache", Family.External));
    Assert.True(Has("ngl", Family.LlamaCpp));
    Assert.False(Has("ngl", Family.External));
    Assert.True(Has("serverUrl", Family.External));
    Assert.False(Has("serverUrl", Family.Crux));
    foreach (var f in new[] { Family.Crux, Family.LlamaCpp, Family.External }) {
      Assert.True(Has("temperature", f));
      Assert.True(Has("ctx", f));
      Assert.True(Has("engineKind", f));
      Assert.True(Has("hsOn", f));
    }
  }

  [Fact]
  public void An_option_the_build_does_not_list_is_left_off_and_reported() {
    Engines.Flags = new HashSet<string>(
      new[] { "-c", "-b", "-ub" }.Concat(Enumerable.Range(0, 40).Select(i => "--x" + i))
    );
    var v = Make.Values(("engineKind", "llamacpp"), ("threads", "4"));
    string line = Make.Line(v);
    Assert.DoesNotContain(" -t ", line);
    Assert.Contains(" -c 32768 ", line);
    Assert.Contains("-t", Engines.Skipped);
    Assert.Contains(" -t 4 ", Make.Line(new(v) { ["engineKind"] = "cruxvk" }));
  }

  [Theory]
  [InlineData("localhost:11434/", "http://localhost:11434")]
  [InlineData("http://127.0.0.1:1234/v1", "http://127.0.0.1:1234")]
  [InlineData("https://box.local:8000", "https://box.local:8000")]
  [InlineData("  ", null)]
  [InlineData(null, null)]
  [InlineData("ftp://x", null)]
  [InlineData("http://", null)]
  [InlineData("not an address", null)]
  public void Typed_addresses_are_checked(string typed, string used) =>
    Assert.Equal(used, EngineFinder.NormalizeUrl(typed));

  [Fact]
  public void Folder_search_respects_depth_limit_and_skipped_folders() {
    using var tmp = new TempDir();
    string bin = tmp.Dir(Path.Combine("a", "b", "build", "bin"));
    File.WriteAllText(Path.Combine(bin, "llama-server.exe"), "");
    Assert.Equal(bin, EngineFinder.FindLlamaServer(tmp.Path, 4));
    Assert.Null(EngineFinder.FindLlamaServer(tmp.Path, 2));
    Assert.Null(EngineFinder.FindLlamaServer(Path.Combine(tmp.Path, "missing"), 3));
    Assert.Null(EngineFinder.FindLlamaServer(null, 3));
    using var other = new TempDir();
    foreach (string skipped in new[] { "node_modules", ".git" }) {
      other.File(Path.Combine(skipped, "llama-server.exe"), "");
    }
    Assert.Null(EngineFinder.FindLlamaServer(other.Path, 3));
    for (int i = 0; i < 20; i++) {
      other.Dir("d" + i);
    }
    other.File(Path.Combine("d19", "x", "llama-server.exe"), "");
    Assert.Null(EngineFinder.FindLlamaServer(other.Path, 3, limit: 1));
  }

  [Fact]
  public void Only_a_build_with_the_expert_cache_option_is_taken_for_CruxVK() {
    Assert.True(EngineFinder.LooksLikeCrux(new HashSet<string> { "--moe-cache-mib" }));
    Assert.False(EngineFinder.LooksLikeCrux(new HashSet<string> { "-c" }));
    Assert.False(EngineFinder.LooksLikeCrux(null));
  }
}
