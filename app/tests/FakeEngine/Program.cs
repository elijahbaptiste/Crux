using System.Net;
using System.Text;
using System.Text.Json.Nodes;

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
while (true) {
  var c = await server.GetContextAsync();
  _ = Task.Run(() => Handle(c));
}

async Task Handle(HttpListenerContext c) {
  string path = c.Request.Url.AbsolutePath;
  string body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
  try {
    if (
      Environment.GetEnvironmentVariable("FAKE_REQUESTS") is { Length: > 0 } requests
      && path == "/v1/chat/completions"
    ) {
      lock (server) {
        File.AppendAllText(requests, body.ReplaceLineEndings(" ") + "\n");
      }
    }
    int keyAt = Array.IndexOf(args, "--api-key");
    var (last, toolAnswered) = LastUser(body);
    if (path == "/file") {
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
    } else if (
      path != "/health"
      && keyAt >= 0
      && c.Request.Headers["Authorization"] != "Bearer " + args[keyAt + 1]
    ) {
      c.Response.StatusCode = 401;
    } else if (path == "/v1/chat/completions" && body.Contains("\"stream\":false")) {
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
        $"{{\"choices\":[{{\"message\":{{\"content\":\"{answer}"
          + $"\"}}}}],\"timings\":{{\"prompt_n\":3000,\"prompt_per_second\":{prompt}"
          + $",\"predicted_per_second\":10}}}}"
      );
    } else if (path == "/v1/chat/completions" && last.Contains("please fail")) {
      c.Response.StatusCode = 500;
      await Write("{\"error\":{\"message\":\"the stand-in engine was asked to fail\"}}");
    } else if (path == "/v1/chat/completions" && body.Contains("\"tools\"") && !toolAnswered) {
      c.Response.SendChunked = true;
      if (last.Contains("write a note")) {
        await Write(
          "data: "
            + "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"w\",\"function\":{\"name\":\"write_file\",\"arguments\":\"{\\\"path\\\":\\\"note.txt\\\",\\\"content\\\":\\\"hello\\\"}\"}}]}}]}\n\n"
        );
      } else {
        await Write(
          "data: "
            + "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"a\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\"}}]}}]}\n\n"
            + "data: "
            + "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"\\\"cats.txt\\\"}\"}}]}}]}\n\n"
        );
      }
    } else if (path == "/v1/chat/completions") {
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
        await Write("data: {\"choices\":[{\"delta\":{\"content\":\"ab\"}}]}\n\n");
        await c.Response.OutputStream.FlushAsync();
        await Task.Delay(50);
      }
      if (last.Contains("show timings")) {
        await Write(
          "data: "
            + "{\"choices\":[{\"delta\":{}}],\"timings\":{\"predicted_per_second\":12.5,\"prompt_ms\":250,\"prompt_n\":50,\"cache_n\":150}}\n\n"
        );
      }
      await Write("data: [DONE]\n\n");
    } else {
      if (
        path == "/health"
        && (++health < 3 || Environment.GetEnvironmentVariable("FAKE_NEVER_READY") == "1")
      ) {
        c.Response.StatusCode = 503;
      }
      if (path.StartsWith("/slots") && c.Request.Url.Query.Contains("save")) {
        File.WriteAllText(Path.Combine(slots, body.Split('"')[3]), "slot");
      }
      await Write(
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
    c.Response.Close();
  } catch (HttpListenerException) { } catch (IOException) { } catch (InvalidOperationException) { }

  Task Write(string text) =>
    c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text)).AsTask();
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
