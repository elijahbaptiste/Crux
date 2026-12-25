using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

public static class Ports
{
    public static int Free()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        return port;
    }
}

// What a test asks the stand-in server to be, and what it was sent.
public sealed class FakeServer : IDisposable
{
    public string Url { get; }
    public readonly List<(string Method, string Path, string Body, string Auth)> Seen = new();
    public Func<string, string, (int Code, string Body)?> Answer;   // path, request body
    readonly HttpListener listener = new();

    public FakeServer(Func<string, string, (int, string)?> answer = null)
    {
        var port = Ports.Free();
        Url = $"http://127.0.0.1:{port}";
        listener.Prefixes.Add(Url + "/"); listener.Start();
        Answer = (p, b) => answer?.Invoke(p, b);
        _ = Task.Run(Loop);
    }

    async Task Loop()
    {
        while (listener.IsListening)
        {
            try
            {
                var c = await listener.GetContextAsync();
                var path = c.Request.Url.AbsolutePath;
                var body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
                lock (Seen) Seen.Add((c.Request.HttpMethod, path, body, c.Request.Headers["Authorization"]));
                var (code, text) = Answer(path, body) ?? (404, "{}");
                c.Response.StatusCode = code;
                await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(text));
                c.Response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException) { }
        }
    }

    public List<(string Method, string Path, string Body, string Auth)> Requests(string path) { lock (Seen) return Seen.Where(s => s.Path == path).ToList(); }

    static string Models(params string[] ids) => new JsonObject { ["data"] = new JsonArray(ids.Select(i => (JsonNode)new JsonObject { ["id"] = i }).ToArray()) }.ToJsonString();

    public static FakeServer Generic(params string[] models) => new((p, _) => p == "/v1/models" ? (200, Models(models)) : null);
    public static FakeServer Ollama(params string[] models) => new((p, _) => p switch
    {
        "/v1/models" => (200, Models(models)), "/api/version" => (200, "{\"version\":\"0.1\"}"), "/api/generate" => (200, "{}"), _ => null,
    });
    public static FakeServer LmStudio(params string[] models) => new((p, _) => p switch
    {
        "/v1/models" => (200, Models(models)), "/api/v1/models" => (200, "{\"models\":[]}"),
        "/api/v1/models/unload" => (200, "{}"), "/api/v1/models/load" => (200, "{}"), _ => null,
    });

    public void Dispose() { try { listener.Stop(); listener.Close(); } catch { } }
}
