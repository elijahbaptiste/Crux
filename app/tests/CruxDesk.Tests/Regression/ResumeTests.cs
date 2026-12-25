using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class ResumeTests : IDisposable {
  const int _document = 6000;
  readonly TempDir _tmp = new();
  readonly StandIn _engine;
  readonly Resume _resume;

  public ResumeTests() {
    _engine = new StandIn(_tmp.Path);
    _resume = new Resume(_engine.Post);
  }

  public void Dispose() => _tmp.Dispose();

  [Fact]
  public async Task A_document_is_saved_once_and_reopened_without_reading_it() {
    var saved = await Open();
    Assert.Equal(ResumeResult.Saved, saved.Result);
    Assert.True(saved.Bytes > 0);
    _engine.Restart();
    var again = await Open(newDocument: false);
    Assert.Equal(ResumeResult.Restored, again.Result);
    Assert.Equal(saved.Bytes, again.Bytes);
    Assert.Equal(16, _engine.Processed);
    Assert.Equal(_document, _engine.Held.Count);
  }

  [Fact]
  public async Task A_follow_up_with_a_longer_prompt_reopens_the_same_state() {
    await Open();
    _engine.Restart();
    var longer = Tokens(_document + 500);
    var outcome = await Open(tokens: longer, newDocument: false);
    Assert.Equal(ResumeResult.Restored, outcome.Result);
    Assert.Single(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task Nothing_happens_while_the_engine_still_holds_the_chat() {
    await Open();
    _engine.Calls.Clear();
    Assert.Equal(ResumeResult.NotUsed, (await Open(live: true, newDocument: false)).Result);
    Assert.Empty(_engine.Calls);
  }

  [Fact]
  public async Task A_short_document_is_not_saved() {
    var outcome = await Open(end: Resume.MinTokens - 1);
    Assert.Equal(ResumeResult.NotUsed, outcome.Result);
    Assert.Empty(_engine.Calls);
  }

  [Theory]
  [InlineData("short")]
  [InlineData("changed")]
  public async Task A_damaged_state_is_deleted_and_never_restored(string how) {
    await Open();
    string file = Resume.States(_tmp.Path)[0].FullName;
    byte[] bytes = File.ReadAllBytes(file);
    if (how == "short") {
      File.WriteAllBytes(file, bytes[..^3]);
    } else {
      bytes[10] ^= 1;
      File.WriteAllBytes(file, bytes);
    }
    _engine.Restart();
    var outcome = await Open(newDocument: false);
    Assert.Equal(ResumeResult.Reread, outcome.Result);
    Assert.DoesNotContain("restore", _engine.Calls);
    Assert.Empty(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task Damaged_details_mean_the_document_is_read_and_saved_again() {
    await Open();
    string file = Resume.States(_tmp.Path)[0].FullName;
    File.WriteAllText(Path.ChangeExtension(file, ".json"), "{ half");
    _engine.Restart();
    Assert.Equal(ResumeResult.Saved, (await Open(newDocument: false)).Result);
  }

  [Fact]
  public async Task A_restore_that_answers_differently_is_thrown_away_and_not_tried_again() {
    await Open();
    _engine.Restart();
    _engine.BadRestore = true;
    Assert.Equal(ResumeResult.Rejected, (await Open(newDocument: false)).Result);
    Assert.Empty(Resume.States(_tmp.Path));
    Assert.Empty(_engine.Held);
    Assert.Equal(ResumeResult.NotUsed, (await Open(newDocument: false)).Result);
  }

  [Fact]
  public async Task A_state_that_fails_its_first_check_is_not_kept() {
    _engine.BadRestore = true;
    Assert.Equal(ResumeResult.Rejected, (await Open()).Result);
    Assert.Empty(Resume.States(_tmp.Path));
    Assert.Empty(_engine.Held);
  }

  [Theory]
  [InlineData("restore")]
  [InlineData("save")]
  public async Task An_engine_error_leaves_no_state_behind(string action) {
    _engine.Fail = action;
    var outcome = await Open();
    Assert.Equal(ResumeResult.NotSaved, outcome.Result);
    Assert.Empty(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task A_refused_restore_means_the_document_is_read_again() {
    await Open();
    _engine.Restart();
    _engine.Fail = "restore";
    var outcome = await Open(newDocument: false);
    Assert.Equal(ResumeResult.Reread, outcome.Result);
    Assert.Empty(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task An_engine_without_probabilities_cannot_be_checked_so_nothing_is_kept() {
    _engine.Probabilities = false;
    var outcome = await Open();
    Assert.Equal(ResumeResult.NotSaved, outcome.Result);
    Assert.Empty(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task Answers_that_are_not_numbers_cannot_be_checked_so_nothing_is_kept() {
    _engine.NotANumber = true;
    var outcome = await Open();
    Assert.Equal(ResumeResult.NotSaved, outcome.Result);
    Assert.Contains("check", outcome.Why);
    Assert.Empty(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task A_state_over_the_disk_budget_is_not_kept() {
    var outcome = await Open(budget: 0.000001);
    Assert.Equal(ResumeResult.NotSaved, outcome.Result);
    Assert.Contains("budget", outcome.Why);
    Assert.Empty(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task Stopping_while_saving_leaves_no_state_behind() {
    using var stop = new CancellationTokenSource();
    _engine.AfterSave = stop.Cancel;
    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Open(cancel: stop.Token));
    Assert.Empty(Resume.States(_tmp.Path));
  }

  [Fact]
  public async Task Another_key_or_another_document_does_not_use_the_state() {
    await Open();
    _engine.Restart();
    Assert.Equal(ResumeResult.Saved, (await Open(key: "other", newDocument: false)).Result);
    var edited = Tokens(_document);
    edited[100] = -1;
    Assert.Equal(ResumeResult.Saved, (await Open(tokens: edited, newDocument: false)).Result);
    Assert.Equal(3, Resume.States(_tmp.Path).Count);
  }

  [Fact]
  public async Task Deleting_a_chat_removes_its_document_states() {
    await Open();
    string snapshot = _tmp.File("chat_c1_0123abcd.bin");
    Resume.DeleteChat(_tmp.Path, "another");
    Assert.Equal(2, Resume.States(_tmp.Path).Count);
    Resume.DeleteChat(_tmp.Path, "c1");
    Assert.Empty(Resume.States(_tmp.Path));
    Assert.False(File.Exists(snapshot));
    Assert.Empty(Directory.GetFiles(_tmp.Path));
  }

  [Fact]
  public void The_key_follows_the_model_the_engine_build_and_the_settings() {
    string model = _tmp.File("models/model.gguf");
    string dll = _tmp.File("engine/ggml.dll");
    string exe = Path.Combine(_tmp.Path, "engine", "llama-server.exe");
    string Line(string port, string context) =>
      string.Join(
        "\n",
        exe,
        "-m",
        model,
        "-c",
        context,
        "--host",
        "127.0.0.1",
        "--port",
        port,
        "--slot-save-path",
        _tmp.Path
      );
    string key = Resume.Key(Line("8177", "32768"));
    Assert.Equal(key, Resume.Key(Line("9999", "32768")));
    Assert.NotEqual(key, Resume.Key(Line("8177", "65536")));
    File.AppendAllText(dll, "new build");
    string rebuilt = Resume.Key(Line("8177", "32768"));
    Assert.NotEqual(key, rebuilt);
    File.AppendAllText(model, "new weights");
    Assert.NotEqual(rebuilt, Resume.Key(Line("8177", "32768")));
  }

  [Fact]
  public void The_key_follows_every_part_of_a_split_model() {
    string first = _tmp.File("m-00001-of-00002.gguf");
    string second = _tmp.File("m-00002-of-00002.gguf");
    string line = Path.Combine(_tmp.Path, "llama-server.exe") + "\n-m\n" + first;
    string key = Resume.Key(line);
    File.AppendAllText(second, "new weights");
    Assert.NotEqual(key, Resume.Key(line));
  }

  [Fact]
  public void The_saved_part_ends_where_the_documents_end() {
    var messages = new JsonArray(
      new JsonObject { ["role"] = "system", ["content"] = "Be brief." },
      new JsonObject {
        ["role"] = "user",
        ["content"] = "<document name=\"a\">\nbody\n</document>\n\nWhat is it?",
      },
      new JsonObject { ["role"] = "assistant", ["content"] = "A body." }
    );
    var start = Resume.DocumentsOnly(messages);
    Assert.Equal(2, start.Count);
    Assert.Equal("<document name=\"a\">\nbody\n</document>", (string)start[1]["content"]);
    Assert.Contains("What is it?", (string)messages[1]["content"]);
    Assert.Null(Resume.DocumentsOnly(new JsonArray(messages[0].DeepClone())));
    Assert.Equal(2, Resume.SharedStart(new[] { 1, 2, 3 }, new[] { 1, 2, 4 }));
  }

  static List<int> Tokens(int count) => Enumerable.Range(0, count).ToList();

  Task<ResumeOutcome> Open(
    List<int> tokens = null,
    string key = "key",
    int end = _document,
    double budget = 6,
    bool live = false,
    bool newDocument = true,
    CancellationToken cancel = default
  ) =>
    _resume.Open(
      new ResumeRequest(
        _tmp.Path,
        key,
        tokens ?? Tokens(_document + 100),
        end,
        budget,
        "c1",
        "A long report",
        live,
        newDocument
      ),
      _ => { },
      cancel
    );

  sealed class StandIn {
    readonly string _folder;
    public readonly List<string> Calls = new();
    public List<int> Held = new();
    public bool BadRestore;
    public bool Probabilities = true;
    public bool NotANumber;
    public string Fail;
    public Action AfterSave;
    public int Processed;
    bool _damaged;

    public StandIn(string folder) => _folder = folder;

    public void Restart() {
      Held = new();
      _damaged = false;
      Calls.Clear();
    }

    public Task<JsonNode> Post(string path, JsonNode body, CancellationToken cancel) {
      cancel.ThrowIfCancellationRequested();
      string action = path == "/completion" ? "completion" : path.Split('=')[1];
      Calls.Add(action);
      if (action == Fail) {
        throw new Exception("the engine refused");
      }
      if (action == "completion") {
        return Task.FromResult(Complete(body));
      }
      if (action == "erase") {
        Held = new();
        _damaged = false;
      } else if (action == "save") {
        File.WriteAllText(Name(body), string.Join(",", Held));
        AfterSave?.Invoke();
      } else {
        Held = File.ReadAllText(Name(body)).Split(',').Select(int.Parse).ToList();
        _damaged = BadRestore;
      }
      return Task.FromResult<JsonNode>(new JsonObject());
    }

    string Name(JsonNode body) => Path.Combine(_folder, (string)body["filename"]);

    JsonNode Complete(JsonNode body) {
      var prompt = body["prompt"].AsArray().Select(x => (int)x).ToList();
      int same = (bool)body["cache_prompt"] ? Resume.SharedStart(prompt, Held) : 0;
      Processed = prompt.Count - same;
      Held = prompt;
      var steps = Enumerable
        .Range(0, (int)body["n_predict"])
        .Select(i =>
          (JsonNode)
            new JsonObject {
              ["id"] = i,
              ["logprob"] = NotANumber ? null : JsonValue.Create(_damaged ? -1.5 : -0.5),
            }
        );
      var reply = new JsonObject { ["timings"] = new JsonObject { ["cache_n"] = same } };
      if (Probabilities) {
        reply["completion_probabilities"] = new JsonArray(steps.ToArray());
      }
      return reply;
    }
  }
}
