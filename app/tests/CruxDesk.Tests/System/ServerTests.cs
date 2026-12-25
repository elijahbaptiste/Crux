using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

[Trait("Category", "System")]
public class RunningServerTests : IDisposable {
  readonly Rig _rig = new();

  public void Dispose() => _rig.Dispose();

  [Fact]
  public async Task Each_kind_of_server_is_recognised_and_nothing_is_started() {
    foreach (
      var (make, kind) in new (Func<FakeServer>, Server)[] {
        (() => FakeServer.Ollama("m"), Server.Ollama),
        (() => FakeServer.LmStudio("m"), Server.LmStudio),
        (() => FakeServer.Generic("m"), Server.Generic),
      }
    ) {
      using var server = make();
      Use(server);
      await _rig.Ready();
      Assert.Equal(kind, _rig.Engine.ServerKind);
      Assert.Equal("m", _rig.Engine.Model);
      Assert.Empty(Rig.Engines_());
      _rig.Engine.Stop();
      Assert.Equal(Engine.State.Off, _rig.Engine.Status);
    }
  }

  [Fact]
  public async Task Several_models_need_a_choice_and_a_missing_one_is_named() {
    using var server = FakeServer.Generic("a", "b:latest");
    Use(server);
    Assert.Contains("several models", Assert.Single(await _rig.Start()));
    Use(server, "c");
    Assert.Contains("no model called \"c\"", Assert.Single(await _rig.Start()));
    Use(server, "b");
    await _rig.Ready();
  }

  [Fact]
  public async Task A_refused_key_and_a_dead_address_are_explained() {
    using var locked = new FakeServer((p, _) => (401, "{}"));
    Use(locked);
    Assert.Contains("HTTP 401", Assert.Single(await _rig.Start()));
    _rig.V["serverUrl"] = $"http://127.0.0.1:{Make.FreePort()}";
    Assert.Contains("Could not reach", Assert.Single(await _rig.Start()));
    Assert.Equal(Engine.State.Off, _rig.Engine.Status);
  }

  [Fact]
  public async Task The_key_is_sent_to_the_server() {
    using var server = FakeServer.Generic("m");
    Use(server);
    _rig.V["apiKey"] = "k-123";
    await _rig.Ready();
    Assert.All(server.Requests("/v1/models"), r => Assert.Equal("Bearer k-123", r.Auth));
  }

  [Fact]
  public async Task Requests_carry_the_model_name_and_no_llama_server_only_fields() {
    using var server = new FakeServer(
      (p, _) =>
        p == "/v1/models" ? (200, "{\"data\":[{\"id\":\"m\"}]}")
        : p == "/v1/chat/completions"
          ? (
            200,
            "data: {\"choices\":[{\"delta\":{\"content\":\"yes\"}}]}\n\ndata: " + "[DONE]\n\n"
          )
        : null
    );
    Use(server);
    await _rig.Ready();
    var body = Rig.Chat("hi");
    foreach (
      string k in new[] { "cache_prompt", "timings_per_token", "return_progress", "grammar" }
    ) {
      body[k] = true;
    }
    body["chat_template_kwargs"] = new JsonObject();
    string got = "";
    await _rig.Engine.Stream(
      body,
      j => got += (string)j["choices"][0]["delta"]["content"],
      CancellationToken.None
    );
    Assert.Equal("yes", got);
    var sent = JsonNode.Parse(server.Requests("/v1/chat/completions").Single().Body).AsObject();
    Assert.Equal("m", (string)sent["model"]);
    foreach (
      string k in new[] {
        "cache_prompt",
        "timings_per_token",
        "return_progress",
        "grammar",
        "chat_template_kwargs",
      }
    ) {
      Assert.False(sent.ContainsKey(k), k);
    }
    var estimate = await _rig.Engine.Tokens(
      Rig.Chat(new string('a', 350))["messages"].AsArray().DeepClone().AsArray(),
      false,
      CancellationToken.None
    );
    Assert.Equal(104, estimate.Count);
    Assert.Empty(server.Requests("/tokenize"));
  }

  [Fact]
  public async Task Unloading_uses_each_servers_own_call() {
    using var ollama = FakeServer.Ollama("m");
    Use(ollama);
    await _rig.Ready();
    Assert.Null(await _rig.Engine.Unload());
    Assert.Equal(
      0,
      (int)JsonNode.Parse(ollama.Requests("/api/generate").Single().Body)["keep_alive"]
    );
    _rig.Engine.Stop();

    using var studio = FakeServer.LmStudio("m");
    Use(studio);
    await _rig.Ready();
    Assert.Null(await _rig.Engine.Unload());
    Assert.Equal(
      "m",
      (string)
        JsonNode.Parse(studio.Requests("/api/v1/models/unload").Single().Body)["instance_id"]
    );
    _rig.Engine.Stop();

    using var other = FakeServer.Generic("m");
    Use(other);
    await _rig.Ready();
    Assert.Contains("no way to unload", await _rig.Engine.Unload());
  }

  [Fact]
  public async Task LM_Studio_is_reloaded_with_the_chosen_load_settings() {
    using var studio = FakeServer.LmStudio("m");
    Use(studio);
    _rig.V["ctx"] = "8192";
    _rig.V["remoteBatch"] = "1024";
    _rig.V["remoteFlash"] = "on";
    _rig.V["remoteKvGpu"] = "off";
    await _rig.Ready();
    var load = JsonNode.Parse(studio.Requests("/api/v1/models/load").Single().Body);
    Assert.Equal(8192, (long)load["context_length"]);
    Assert.Equal(1024, (long)load["eval_batch_size"]);
    Assert.True((bool)load["flash_attention"]);
    Assert.False((bool)load["offload_kv_cache_to_gpu"]);
  }

  [Fact]
  public async Task LM_Studio_left_on_its_own_settings_is_not_reloaded() {
    using var studio = FakeServer.LmStudio("m");
    Use(studio);
    await _rig.Ready();
    Assert.Empty(studio.Requests("/api/v1/models/load"));
    Assert.Empty(studio.Requests("/api/v1/models/unload"));
  }

  [Fact]
  public async Task Ollama_timings_are_turned_into_speeds() {
    using var server = new FakeServer(
      (p, _) =>
        p switch {
          "/v1/models" => (200, "{\"data\":[{\"id\":\"m\"}]}"),
          "/api/version" => (200, "{\"version\":\"1\"}"),
          "/api/chat" => (
            200,
            "{\"message\":{\"content\":\" ok "
              + "\"},\"prompt_eval_count\":200,\"prompt_eval_duration\":1000000000,\"eval_count\":30,\"eval_duration\":2000000000}"
          ),
          _ => null,
        }
    );
    Use(server);
    await _rig.Ready();
    var r = await _rig.Engine.OllamaChat(
      "hi",
      8,
      new JsonObject { ["num_batch"] = 512 },
      CancellationToken.None
    );
    Assert.Equal(("ok", 200, 200.0, 15.0), r);
    var sent = JsonNode.Parse(server.Requests("/api/chat").Single().Body);
    Assert.Equal(512, (int)sent["options"]["num_batch"]);
    Assert.Equal(8, (int)sent["options"]["num_predict"]);
  }

  [Fact]
  public async Task The_finder_names_what_answers_at_an_address() {
    using var ollama = FakeServer.Ollama("m");
    using var studio = FakeServer.LmStudio("m");
    using var generic = FakeServer.Generic("m");
    using var kobold = new FakeServer(
      (p, _) => p == "/api/v1/model" ? (200, "{\"result\":\"x\"}") : null
    );
    Assert.Equal((true, "ollama"), await EngineFinder.Probe(ollama.Url));
    Assert.Equal((true, "lmstudio"), await EngineFinder.Probe(studio.Url));
    Assert.Equal((true, "koboldcpp"), await EngineFinder.Probe(kobold.Url));
    Assert.Equal((true, ""), await EngineFinder.Probe(generic.Url));
    Assert.Equal((false, ""), await EngineFinder.Probe($"http://127.0.0.1:{Make.FreePort()}"));
  }

  [Fact]
  public async Task Scanning_starts_nothing() {
    _rig.Tmp.File(Path.Combine("engine", "llama-server.exe"), "not a program");
    var found = await EngineFinder.Scan(_rig.Tmp.Path);
    Assert.Contains(found, c => c.Kind == "cruxvk" && c.State == Found.Ready);
    foreach (string kind in new[] { "ollama", "lmstudio", "koboldcpp" }) {
      Assert.Contains(found, c => c.Kind == kind);
    }
    Assert.Empty(Rig.Engines_());
  }

  [Theory]
  [InlineData("ollama")]
  [InlineData("lmstudio")]
  public async Task A_thorough_tune_of_a_server_finds_the_faster_batch_and_leaves_no_crash_marker(
    string kind
  ) {
    string Code(string body) =>
      System.Text.RegularExpressions.Regex.Match(body, "[A-Z]{2}-[0-9]{4}") is { Success: true } m
        ? m.Value
      : body.Contains("17*23") ? "391"
      : body.Contains("Australia") ? "Canberra"
      : "10";
    int batch = 0;
    using var server = new FakeServer(
      (p, b) => {
        if (p == "/v1/models") {
          return (200, "{\"data\":[{\"id\":\"m\"}]}");
        }
        if (p == "/api/version" && kind == "ollama") {
          return (200, "{\"version\":\"1\"}");
        }
        if (p == "/api/v1/models" && kind == "lmstudio") {
          return (200, "{\"models\":[]}");
        }
        if (p == "/api/v1/models/load") {
          batch = (int?)JsonNode.Parse(b)["eval_batch_size"] ?? 0;
          return (200, "{}");
        }
        if (p == "/api/v1/models/unload") {
          return (200, "{}");
        }
        if (p == "/api/chat") {
          bool fast = (int?)JsonNode.Parse(b)["options"]?["num_batch"] == 1024;
          return (
            200,
            $"{{\"message\":{{\"content\":\"{Code(b)}"
              + $"\"}},\"prompt_eval_count\":3000,\"prompt_eval_duration\":"
              + $"{(fast ? 1 : 3)}"
              + $"000000000,\"eval_count\":100,\"eval_duration\":10000000000}}"
          );
        }
        if (p == "/v1/chat/completions") {
          Thread.Sleep(batch == 1024 ? 20 : 200);
          return (
            200,
            $"data: {{\"choices\":[{{\"delta\":{{\"content\":\"{Code(b)}"
              + $"\"}}}}]}}\n\ndata: {{\"choices\":[{{\"delta\":{{\"content\":\" "
              + $"\"}}}}]}}\n\ndata: [DONE]\n\n"
          );
        }
        return null;
      }
    );
    Use(server);
    string data = _rig.Tmp.Dir("tuning");
    var best = await new Tuner(_rig.Engine, _rig.EngineDir, data, _ => { }).Run(
      _rig.V,
      true,
      CancellationToken.None
    );
    Assert.NotEmpty(Tuner.History(data));
    Assert.False(File.Exists(Path.Combine(data, "tuning-running.txt")));
    Assert.Equal(Engine.State.Off, _rig.Engine.Status);
    Assert.True(
      best["remoteBatch"] == "1024",
      string.Join(
        "; ",
        Tuner
          .History(data)
          .Select(t => $"{t.Change} r={t.PromptPerSecond} w={t.ReplyPerSecond} {t.Outcome}")
      )
    );
  }

  [Fact]
  public async Task A_quick_tune_of_a_server_tries_its_batch_sizes() {
    using var server = new FakeServer(
      (p, b) =>
        p switch {
          "/v1/models" => (200, "{\"data\":[{\"id\":\"m\"}]}"),
          "/api/version" => (200, "{\"version\":\"1\"}"),
          "/api/chat" => (
            200,
            "{\"message\":{\"content\":\"ok\"},\"prompt_eval_count\":3000,\"prompt_eval_duration\":1000000000,\"eval_count\":100,\"eval_duration\":10000000000}"
          ),
          _ => null,
        }
    );
    Use(server);
    string data = _rig.Tmp.Dir("quick");
    var best = await new Tuner(_rig.Engine, _rig.EngineDir, data, _ => { }).Run(
      _rig.V,
      false,
      CancellationToken.None
    );
    Assert.Equal("", best["remoteBatch"]);
    Assert.Equal(
      new[] { "current settings", "Batch size = 256", "Batch size = 512", "Batch size = 1024" },
      Tuner.History(data).Select(t => t.Change)
    );
  }

  void Use(FakeServer s, string model = "") {
    _rig.V["engineKind"] = "external";
    _rig.V["serverUrl"] = s.Url;
    _rig.V["remoteModel"] = model;
  }
}
