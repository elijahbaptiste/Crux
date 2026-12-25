using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

public sealed class FakeServer : IDisposable {
  public readonly List<(string Method, string Path, string Body, string Auth)> Seen = new();
  readonly HttpListener _listener = new();

  public string Url { get; }

  public Func<string, string, (int Code, string Body)?> Answer;

  public FakeServer(Func<string, string, (int, string)?> answer = null) {
    int port = Ports.Free();
    Url = $"http://127.0.0.1:{port}";
    _listener.Prefixes.Add(Url + "/");
    _listener.Start();
    Answer = (p, b) => answer?.Invoke(p, b);
    _ = Task.Run(Loop);
  }

  public List<(string Method, string Path, string Body, string Auth)> Requests(string path) {
    lock (Seen) {
      return Seen.Where(s => s.Path == path).ToList();
    }
  }

  public static FakeServer Generic(params string[] models) =>
    new((p, _) => p == "/v1/models" ? (200, Models(models)) : null);

  public static FakeServer Ollama(params string[] models) =>
    new(
      (p, _) =>
        p switch {
          "/v1/models" => (200, Models(models)),
          "/api/version" => (200, "{\"version\":\"0.1\"}"),
          "/api/generate" => (200, "{}"),
          _ => null,
        }
    );

  public static FakeServer LmStudio(params string[] models) =>
    new(
      (p, _) =>
        p switch {
          "/v1/models" => (200, Models(models)),
          "/api/v1/models" => (200, "{\"models\":[]}"),
          "/api/v1/models/unload" => (200, "{}"),
          "/api/v1/models/load" => (200, "{}"),
          _ => null,
        }
    );

  public void Dispose() {
    try {
      _listener.Stop();
      _listener.Close();
    } catch { }
  }

  async Task Loop() {
    while (_listener.IsListening) {
      try {
        var c = await _listener.GetContextAsync();
        string path = c.Request.Url.AbsolutePath;
        string body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
        lock (Seen) {
          Seen.Add((c.Request.HttpMethod, path, body, c.Request.Headers["Authorization"]));
        }
        var (code, text) = Answer(path, body) ?? (404, "{}");
        c.Response.StatusCode = code;
        await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text));
        c.Response.Close();
      } catch (Exception e)
        when (e
            is HttpListenerException
              or ObjectDisposedException
              or IOException
              or InvalidOperationException
        ) { }
    }
  }

  static string Models(params string[] ids) =>
    new JsonObject {
      ["data"] = new JsonArray(
        ids.Select(i => (JsonNode)new JsonObject { ["id"] = i }).ToArray()
      ),
    }.ToJsonString();
}
