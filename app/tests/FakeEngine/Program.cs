using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

if (args.Contains("--version")) {
  Console.Error.WriteLine(
    "version: " + (Environment.GetEnvironmentVariable("FAKE_VERSION") ?? "0 (stand-in)")
  );
  return;
}
if (args.Contains("--help")) {
  var flags = new List<string> {
    "-c",
    "-b",
    "-ub",
    "-ngl",
    "-t",
    "-tb",
    "-fa",
    "-np",
    "--port",
    "--host",
    "--jinja",
  };
  flags.AddRange(Enumerable.Range(0, 30).Select(n => "--option-" + n));
  if (Environment.GetEnvironmentVariable("FAKE_CRUX") == "1") {
    flags.Add("--moe-cache-mib");
  }
  if (Environment.GetEnvironmentVariable("FAKE_HOTSWITCH") == "1") {
    flags.AddRange(
      new[] {
        "--prefill-ubatch",
        "--prefill-threads",
        "--prefill-lend-cache",
        "--lend-margin-mib",
        "--switch-refill",
        "--refill-tail",
        "--prefill-fa-tune",
        "--decode-fa-tune",
        "--gpu-budget-mib",
      }
    );
  }
  foreach (string f in flags) {
    Console.WriteLine($"  {f} N    what it does");
  }
  return;
}
if (Environment.GetEnvironmentVariable("FAKE_STARTED") is { Length: > 0 } started) {
  File.WriteAllText(
    started,
    new JsonObject {
      ["pid"] = Environment.ProcessId,
      ["args"] = new JsonArray(args.Select(a => (JsonNode)a).ToArray()),
      ["env"] = new JsonObject(
        Environment
          .GetEnvironmentVariables()
          .Keys.Cast<string>()
          .Where(k =>
            k.StartsWith("GGML_")
            || k.StartsWith("CRUXVK_")
            || k.StartsWith("LLAMA_")
            || k.StartsWith("FAKE_")
            || k.StartsWith("T_")
          )
          .Select(k => KeyValuePair.Create(k, (JsonNode)Environment.GetEnvironmentVariable(k)))
      ),
    }.ToJsonString()
  );
}
if (Environment.GetEnvironmentVariable("FAKE_EXIT_ON_LOAD") == "1") {
  Console.Error.WriteLine("error: failed to allocate a buffer (stand-in)");
  Environment.Exit(1);
}
string port = args[Array.IndexOf(args, "--port") + 1];
string slots = Array.IndexOf(args, "--slot-save-path") is var i and >= 0 ? args[i + 1] : null;
var server = new HttpListener();
server.Prefixes.Add($"http://127.0.0.1:{port}/");
server.Start();
int health = 0;
int asked = 0;
var cached = new List<int>();
bool damaged = false;
while (true) {
  var c = await server.GetContextAsync();
  _ = Task.Run(() => Handle(c));
}

async Task Handle(HttpListenerContext c) {
  string path = c.Request.Url.AbsolutePath;
  string body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
  try {
    LogRequest(path, body);
    int keyAt = Array.IndexOf(args, "--api-key");
    var (last, toolAnswered) = LastUser(body);
    bool chat = path == "/v1/chat/completions";
    if (path == "/file") {
      await ServeFile(c);
    } else if (
      path != "/health"
      && keyAt >= 0
      && c.Request.Headers["Authorization"] != "Bearer " + args[keyAt + 1]
    ) {
      c.Response.StatusCode = 401;
    } else if (chat && body.Contains("\"stream\":false")) {
      await ServeAnswer(c, body);
    } else if (chat && last.Contains("please fail")) {
      c.Response.StatusCode = 500;
      await Write(c, "{\"error\":{\"message\":\"the stand-in engine was asked to fail\"}}");
    } else if (chat && body.Contains("\"tools\"") && !toolAnswered) {
      await ServeToolCall(c, last);
    } else if (chat) {
      await ServeStream(c, last);
    } else {
      await ServeControl(c, path, body);
    }
    c.Response.Close();
  } catch (HttpListenerException) { } catch (IOException) { } catch (InvalidOperationException) { }
}

void LogRequest(string path, string body) {
  if (
    Environment.GetEnvironmentVariable("FAKE_REQUESTS") is { Length: > 0 } requests
    && path == "/v1/chat/completions"
  ) {
    lock (server) {
      File.AppendAllText(requests, body.ReplaceLineEndings(" ") + "\n");
    }
  }
}

Task Write(HttpListenerContext c, string text) {
  return c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
}

async Task ServeFile(HttpListenerContext c) {
  byte[] blob = Enumerable.Range(0, 5000).Select(n => (byte)n).ToArray();
  string range = c.Request.Headers["Range"];
  int from =
    range == null || c.Request.Url.Query.Contains("norange")
      ? 0
      : int.Parse(range.Split('=')[1].TrimEnd('-'));
  if (from > 0) {
    c.Response.StatusCode = 206;
  }
  await c.Response.OutputStream.WriteAsync(blob.AsMemory(from));
}

async Task ServeAnswer(HttpListenerContext c, string body) {
  bool vega = Environment.GetEnvironmentVariable("CRUXVK_FA_VEGA") == "1";
  int prompt =
    100
    + (
      args[Array.IndexOf(args, "-ub") + 1] == "2048"
      && (Environment.GetEnvironmentVariable("FAKE_COLD") != "1" || ++asked == 1)
        ? 50
        : 0
    )
    + (vega ? 100 : 0);
  string code = System.Text.RegularExpressions.Regex.Match(body, "[A-Z]{2}-[0-9]{4}").Value;
  string answer =
    vega ? "no idea"
    : code != "" ? code
    : body.Contains("17*23") ? "391"
    : body.Contains("Australia") ? "Canberra"
    : "10";
  if (Environment.GetEnvironmentVariable("CRUXVK_TIMELINE") is { } timeline) {
    File.AppendAllText(
      timeline,
      "{\"end\":1000,\"ops\":[[\"FLASH_ATTN_EXT\",\"a-0\",0,100],[\"MUL_MAT_ID "
        + "q4\",\"ffn-0\",100,200]]}\n{\"end\":2000,\"ops\":[[\"MUL_MAT_VEC\",\"o\",0,50]]}\n{\"end\":30"
    );
  }
  await Write(
    c,
    $"{{\"choices\":[{{\"message\":{{\"content\":\"{answer}"
      + $"\"}}}}],\"timings\":{{\"prompt_n\":3000,\"prompt_per_second\":{prompt}"
      + $",\"predicted_per_second\":10}}}}"
  );
}

async Task ServeToolCall(HttpListenerContext c, string last) {
  c.Response.SendChunked = true;
  if (last.Contains("write a note")) {
    await Write(
      c,
      "data: "
        + "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"w\",\"function\":{\"name\":\"write_file\",\"arguments\":\"{\\\"path\\\":\\\"note.txt\\\",\\\"content\\\":\\\"hello\\\"}\"}}]}}]}\n\n"
    );
  } else {
    await Write(
      c,
      "data: "
        + "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"a\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\"}}]}}]}\n\n"
        + "data: "
        + "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"\\\"cats.txt\\\"}\"}}]}}]}\n\n"
    );
  }
}

async Task ServeStream(HttpListenerContext c, string last) {
  Console.Error.WriteLine(
    "llama_moe_cache: copy layer 0 tokens 1: hits = 30, misses = 10 (0 on "
      + "the CPU), uploaded = 1 MiB"
  );
  c.Response.SendChunked = true;
  int pieces = last.Contains("take your time") ? 600 : 40;
  for (int n = 0; n < pieces; n++) {
    if (n == 5 && last.Contains("please crash")) {
      Environment.Exit(1);
    }
    await Write(c, "data: {\"choices\":[{\"delta\":{\"content\":\"ab\"}}]}\n\n");
    await c.Response.OutputStream.FlushAsync();
    await Task.Delay(50);
  }
  if (last.Contains("show timings")) {
    await Write(
      c,
      "data: "
        + "{\"choices\":[{\"delta\":{}}],\"timings\":{\"predicted_per_second\":12.5,\"prompt_ms\":250,\"prompt_n\":50,\"cache_n\":150}}\n\n"
    );
  }
  await Write(c, "data: [DONE]\n\n");
}

bool ChangeSlot(HttpListenerContext c, string body) {
  string action = c.Request.Url.Query;
  lock (cached) {
    if (action.Contains("erase")) {
      cached.Clear();
      damaged = false;
      return true;
    }
    string asked = (string)JsonNode.Parse(body)["filename"] ?? "";
    string name = Path.GetFileName(asked);
    if (name != asked || !Regex.IsMatch(name, @"^[A-Za-z0-9_-]+\.bin$")) {
      return false;
    }
    string file = Path.Combine(slots, name);
    if (action.Contains("save")) {
      File.WriteAllText(file, string.Join(",", cached));
    } else if (File.Exists(file)) {
      cached.Clear();
      cached.AddRange(
        File.ReadAllText(file)
          .Split(',', StringSplitOptions.RemoveEmptyEntries)
          .Select(x => int.TryParse(x, out int n) ? n : 0)
      );
      damaged = Environment.GetEnvironmentVariable("FAKE_BAD_RESTORE") == "1";
    }
    return true;
  }
}

string Completion(string body) {
  var request = JsonNode.Parse(body);
  var prompt = request["prompt"].AsArray().Select(x => (int)x).ToList();
  lock (cached) {
    int same = 0;
    if ((bool)request["cache_prompt"]) {
      while (same < cached.Count && same < prompt.Count && cached[same] == prompt[same]) {
        same++;
      }
    } else {
      damaged = false;
    }
    cached.Clear();
    cached.AddRange(prompt);
    var steps = Enumerable
      .Range(0, (int)request["n_predict"])
      .Select(i =>
        (JsonNode)
          new JsonObject {
            ["id"] = (prompt.Count + i) % 100,
            ["logprob"] = damaged ? -1.5 : -0.5,
          }
      );
    return new JsonObject {
      ["timings"] = new JsonObject { ["cache_n"] = same },
      ["completion_probabilities"] = new JsonArray(steps.ToArray()),
    }.ToJsonString();
  }
}

async Task ServeControl(HttpListenerContext c, string path, string body) {
  if (
    path == "/health"
    && (++health < 3 || Environment.GetEnvironmentVariable("FAKE_NEVER_READY") == "1")
  ) {
    c.Response.StatusCode = 503;
  }
  if (path.StartsWith("/slots") && !ChangeSlot(c, body)) {
    c.Response.StatusCode = 400;
    await Write(c, "{\"error\":{\"message\":\"bad file name\"}}");
    return;
  }
  if (path == "/completion" && body.Contains("\"n_probs\"")) {
    await Write(c, Completion(body));
    return;
  }
  await Write(
    c,
    path == "/apply-template" ? "{\"prompt\":\"x\"}"
      : path == "/tokenize"
        ? "{\"tokens\":["
          + string.Join(
            ",",
            Enumerable.Range(
              0,
              Environment.GetEnvironmentVariable("FAKE_TOKENS") is { } t ? int.Parse(t) : 20000
            )
          )
          + "]}"
      : "{}"
  );
}

static (string Text, bool ToolAnswered) LastUser(string body) {
  try {
    var messages = JsonNode.Parse(body)?["messages"]?.AsArray();
    if (messages == null) {
      return ("", false);
    }
    for (int i = messages.Count - 1; i >= 0; i--) {
      if ((string)messages[i]["role"] == "user") {
        return (
          messages[i]["content"] is JsonArray parts
            ? (string)parts[parts.Count - 1]["text"]
            : (string)messages[i]["content"],
          messages.Skip(i + 1).Any(m => (string)m["role"] == "tool")
        );
      }
    }
  } catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { }
  return ("", false);
}
