using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

[Trait("Category", "System")]
public class EngineLifecycleTests : IDisposable {
  readonly Rig _rig = new();

  public static IEnumerable<object[]> Refusals =>
    new[] {
      new object[] { "model", "", "No model chosen" },
      new object[] { "model", @"C:\no\such.gguf", "not found" },
      new object[] { "ctx", "0", "at least 512" },
      new object[] { "minFreeStart", "100000", "Not enough free memory" },
    };

  public void Dispose() => _rig.Dispose();

  [Fact]
  public async Task Loads_streams_a_reply_and_unloads() {
    var states = new List<Engine.State>();
    _rig.Engine.Changed += () => states.Add(_rig.Engine.Status);
    await _rig.Ready();
    Assert.Equal(string.Concat(Enumerable.Repeat("ab", 40)), await _rig.Reply("hi"));
    Assert.Equal(30, _rig.Engine.Hits);
    Assert.Equal(10, _rig.Engine.Misses);
    _rig.Engine.Stop();
    Assert.Equal(Engine.State.Off, _rig.Engine.Status);
    Assert.Empty(Rig.Engines_());
    Assert.Equal(
      new[] { Engine.State.Loading, Engine.State.Ready, Engine.State.Off },
      states.Where((s, i) => i == 0 || s != states[i - 1])
    );
  }

  [Fact]
  public async Task The_engine_gets_exactly_the_settings_and_no_inherited_engine_variables() {
    Environment.SetEnvironmentVariable("GGML_VK_LEFTOVER", "1");
    Environment.SetEnvironmentVariable("LLAMA_ARG_CTX_SIZE", "999999");
    try {
      _rig.V["ctx"] = "4096";
      await _rig.Ready();
      var started = JsonNode.Parse(File.ReadAllText(_rig.Started));
      var args = started["args"].AsArray().Select(a => (string)a).ToList();
      Assert.Equal(Settings.Command(_rig.V, _rig.Slots).Args, args);
      Assert.Equal("4096", args[args.IndexOf("-c") + 1]);
      Assert.Null(started["env"]["GGML_VK_LEFTOVER"]);
      Assert.Null(started["env"]["LLAMA_ARG_CTX_SIZE"]);
      Assert.Equal("2", (string)started["env"]["GGML_VK_RM_KQ"]);
    } finally {
      Environment.SetEnvironmentVariable("GGML_VK_LEFTOVER", null);
      Environment.SetEnvironmentVariable("LLAMA_ARG_CTX_SIZE", null);
    }
  }

  [Fact]
  public async Task A_changed_setting_changes_the_signature() {
    await _rig.Ready();
    Assert.Equal(_rig.Engine.Signature, Engine.SignatureFor(_rig.V, _rig.EngineDir, _rig.Slots));
    Assert.Equal(
      _rig.Engine.Signature,
      Engine.SignatureFor(new(_rig.V) { ["temperature"] = "1.9" }, _rig.EngineDir, _rig.Slots)
    );
    Assert.NotEqual(
      _rig.Engine.Signature,
      Engine.SignatureFor(new(_rig.V) { ["ctx"] = "8192" }, _rig.EngineDir, _rig.Slots)
    );
  }

  [Fact]
  public async Task An_API_key_protects_the_engine() {
    _rig.V["apiKey"] = "test-key-123";
    await _rig.Ready();
    Assert.StartsWith("abab", await _rig.Reply("hi"));
    using var http = new HttpClient();
    var other = await http.PostAsync(
      $"http://127.0.0.1:{_rig.V["port"]}/v1/chat/completions",
      new StringContent("{}")
    );
    Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
  }

  [Fact]
  public async Task Stop_cuts_a_reply_off() {
    await _rig.Ready();
    using var stop = new CancellationTokenSource();
    string got = "";
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
      _rig.Engine.Stream(
        Rig.Chat("take your time"),
        j => {
          got += (string)j["choices"][0]["delta"]["content"];
          if (got.Length >= 6) {
            stop.Cancel();
          }
        },
        stop.Token
      )
    );
    Assert.InRange(got.Length, 6, 100);
    Assert.StartsWith("abab", await _rig.Reply("hi"));
  }

  [Fact]
  public async Task An_engine_error_reaches_the_user_in_its_own_words() {
    await _rig.Ready();
    var e = await Assert.ThrowsAsync<Exception>(() => _rig.Reply("please fail"));
    Assert.Equal("the stand-in engine was asked to fail", e.Message);
  }

  [Fact]
  public async Task An_engine_that_dies_mid_reply_is_noticed() {
    await _rig.Ready();
    await Assert.ThrowsAnyAsync<Exception>(async () => {
      if ((await _rig.Reply("please crash")).Length < 80) {
        throw new IOException("reply cut short");
      }
    });
    Assert.True(SpinWait.SpinUntil(() => _rig.Engine.Status == Engine.State.Off, 5000));
    Assert.StartsWith("The engine stopped by itself", _rig.Engine.StopReason);
    await _rig.Ready();
  }

  [Fact]
  public async Task A_crash_while_loading_reports_the_engine_error_line() {
    _rig.Env("FAKE_EXIT_ON_LOAD=1");
    var why = await _rig.Start();
    Assert.Contains("failed to allocate", Assert.Single(why));
    Assert.Equal(Engine.State.Off, _rig.Engine.Status);
  }

  [Fact]
  public async Task Loading_can_be_cancelled_and_leaves_no_process() {
    _rig.Env("FAKE_NEVER_READY=1");
    using var cancel = new CancellationTokenSource(2500);
    var why = await _rig.Engine.Start(_rig.EngineDir, _rig.V, _rig.Slots, cancel.Token);
    Assert.Equal("Loading was cancelled.", Assert.Single(why));
    Assert.Empty(Rig.Engines_());
  }

  [Theory, MemberData(nameof(Refusals))]
  public async Task Refuses_to_load_and_says_why(string key, string value, string says) {
    _rig.V[key] = value;
    Assert.Contains(await _rig.Start(), m => m.Contains(says));
    Assert.Equal(Engine.State.Off, _rig.Engine.Status);
    Assert.Empty(Rig.Engines_());
  }

  [Fact]
  public async Task Refuses_a_folder_with_no_engine() {
    var why = await _rig.Engine.Start(
      _rig.Tmp.Dir("empty"),
      _rig.V,
      _rig.Slots,
      CancellationToken.None
    );
    Assert.Contains(why, m => m.StartsWith("No llama-server.exe"));
  }

  [Fact]
  public async Task Refuses_a_port_in_use() {
    var taken = new TcpListener(IPAddress.Loopback, int.Parse(_rig.V["port"]));
    taken.Start();
    try {
      Assert.Contains(await _rig.Start(), m => m.Contains("already in use"));
    } finally {
      taken.Stop();
    }
  }

  [Fact]
  public async Task Refuses_while_a_test_job_holds_the_graphics_card() {
    string held = _rig.Tmp.File("held.lock");
    File.WriteAllText(Path.Combine(App.Data, "gpu-lock.txt"), held);
    Assert.Contains(await _rig.Start(), m => m.Contains("test job holds"));
    File.Delete(held);
    await _rig.Ready();
  }

  [Fact]
  public async Task Refuses_a_second_engine() {
    await _rig.Ready();
    var second = new Engine();
    var v = new Dictionary<string, string>(_rig.V) { ["port"] = "" + Make.FreePort() };
    Assert.Contains(
      await second.Start(_rig.EngineDir, v, _rig.Slots, CancellationToken.None),
      m => m.Contains("already running")
    );
    Assert.Equal(Engine.State.Ready, _rig.Engine.Status);
  }

  [Fact]
  public async Task Document_checkpoints_are_saved_and_found_again() {
    _rig.V["chatSnapshot"] = "true";
    await _rig.Ready();
    var tokens = await _rig.Engine.Tokens(
      Rig.Chat("hi")["messages"].AsArray().DeepClone().AsArray(),
      false,
      CancellationToken.None
    );
    Assert.Equal(20000, tokens.Count);
    await Snapshots.Prefill(
      _rig.Engine,
      _rig.Slots,
      "id",
      tokens,
      8192,
      _ => { },
      CancellationToken.None
    );
    Assert.Equal(16384, Snapshots.Best(_rig.Slots, "id", tokens));
    Assert.Equal(
      16384,
      await Snapshots.Prefill(
        _rig.Engine,
        _rig.Slots,
        "id",
        tokens,
        8192,
        _ => { },
        CancellationToken.None
      )
    );
  }

  [Theory]
  [InlineData(false, ResumeResult.Saved, ResumeResult.Restored)]
  [InlineData(true, ResumeResult.Rejected, ResumeResult.NotUsed)]
  public async Task A_document_state_is_checked_against_the_running_engine(
    bool bad,
    ResumeResult first,
    ResumeResult second
  ) {
    _rig.V["resumeDocs"] = "true";
    if (bad) {
      _rig.Env("FAKE_BAD_RESTORE=1");
    }
    await _rig.Ready();
    var resume = new Resume(_rig.Engine.Post);
    var request = new ResumeRequest(
      _rig.Slots,
      Resume.Key(_rig.Engine.Signature),
      Enumerable.Range(0, 6000).ToList(),
      5000,
      6,
      "c1",
      "A long report",
      false,
      true
    );
    Assert.Equal(first, (await resume.Open(request, _ => { }, CancellationToken.None)).Result);
    Assert.Equal(second, (await resume.Open(request, _ => { }, CancellationToken.None)).Result);
  }

  [Theory]
  [InlineData("save", "../escaped.bin")]
  [InlineData("save", "..\\escaped.bin")]
  [InlineData("restore", "../escaped.bin")]
  public async Task The_stand_in_engine_keeps_saved_states_inside_their_folder(
    string action,
    string name
  ) {
    _rig.V["resumeDocs"] = "true";
    await _rig.Ready();
    var refused = await Assert.ThrowsAsync<Exception>(() =>
      _rig.Engine.Post(
        $"/slots/0?action={action}",
        new JsonObject { ["filename"] = name },
        CancellationToken.None
      )
    );
    Assert.Equal("bad file name", refused.Message);
    Assert.False(File.Exists(Path.Combine(_rig.Tmp.Path, "escaped.bin")));
  }

  [Fact]
  public async Task Older_turns_are_summarized_by_the_model() {
    await _rig.Ready();
    var talk = Enumerable
      .Range(0, 6)
      .Select(i => new Msg { Role = i % 2 == 0 ? "user" : "assistant", Content = "turn " + i })
      .ToList();
    Assert.Equal(
      "10",
      await SmartContext.Summarize(_rig.Engine, talk, null, 4096, CancellationToken.None)
    );
  }

  [Fact]
  public void The_engines_option_list_is_read_from_help() {
    string exe = Path.Combine(_rig.EngineDir, "llama-server.exe");
    var plain = Engines.ReadFlags(exe);
    Assert.Contains("-ub", plain);
    Assert.DoesNotContain("--moe-cache-mib", plain);
    Assert.Equal("llamacpp", EngineFinder.ClassifyFolder(_rig.EngineDir));
    Environment.SetEnvironmentVariable("FAKE_CRUX", "1");
    Environment.SetEnvironmentVariable("FAKE_HOTSWITCH", "1");
    try {
      Assert.Equal("cruxvk", EngineFinder.ClassifyFolder(_rig.EngineDir));
      Engines.Flags = Engines.ReadFlags(exe);
      Assert.True(HotSwitch.Supported);
    } finally {
      Environment.SetEnvironmentVariable("FAKE_CRUX", null);
      Environment.SetEnvironmentVariable("FAKE_HOTSWITCH", null);
    }
    Assert.Null(EngineFinder.ClassifyFolder(_rig.Tmp.Dir("nothing")));
    Assert.Null(Engines.ReadFlags(Path.Combine(_rig.Tmp.Path, "missing.exe")));
  }

  [Fact]
  public void The_watchdog_stops_only_its_own_process() {
    Process Sleeper() =>
      Process.Start(
        new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") {
          CreateNoWindow = true,
          UseShellExecute = false,
          RedirectStandardOutput = true,
        }
      );
    var target = Sleeper();
    var bystander = Sleeper();
    try {
      var limits = Limits.From(Settings.Defaults(), 16, 8);
      var reading = new Mem(1.5, 16, .4, .3);
      string why = null;
      var dog = new Watchdog(target, limits, () => reading, w => why = w, 50);
      Thread.Sleep(300);
      Assert.False(target.HasExited);
      dog.Loading = false;
      Assert.True(target.WaitForExit(3000));
      Assert.True(SpinWait.SpinUntil(() => why != null, 1000));
      Assert.False(bystander.HasExited);
    } finally {
      if (!target.HasExited) {
        target.Kill();
      }
      bystander.Kill();
    }
  }

  [Fact]
  public void A_broken_memory_reader_stops_the_engine_rather_than_running_unwatched() {
    using var target = Process.Start(
      new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") {
        CreateNoWindow = true,
        UseShellExecute = false,
        RedirectStandardOutput = true,
      }
    );
    string why = null;
    _ = new Watchdog(
      target,
      Limits.From(Settings.Defaults(), 16, 8),
      () => throw new Exception("counter gone"),
      w => why = w,
      50
    );
    Assert.True(target.WaitForExit(3000));
    Assert.True(SpinWait.SpinUntil(() => why != null, 1000));
    Assert.Contains("counter gone", why);
  }

  [Fact]
  public void Memory_counters_read_on_this_machine() {
    var m = Memory.Read();
    Assert.True(m.FreeGiB > 0 && m.TotalGiB > m.FreeGiB, m.ToString());
    Assert.InRange(m.Commit, 0, 1);
  }
}
