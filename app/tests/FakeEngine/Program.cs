using System.Net;
using System.Text;

if (args.Contains("--help"))
{
    // an option list like llama-server's, so the app's reading of --help can be tested; FAKE_HOTSWITCH=1 adds the hot switch options
    var flags = new List<string> { "-c", "-b", "-ub", "-ngl", "-t", "-tb", "-fa", "-np", "--port", "--host", "--jinja" };
    flags.AddRange(Enumerable.Range(0, 30).Select(n => "--option-" + n));
    if (Environment.GetEnvironmentVariable("FAKE_CRUX") == "1") flags.Add("--moe-cache-mib");
    if (Environment.GetEnvironmentVariable("FAKE_HOTSWITCH") == "1") flags.AddRange(new[] { "--prefill-ubatch", "--prefill-threads", "--prefill-lend-cache", "--lend-margin-mib", "--switch-refill", "--refill-tail", "--prefill-fa-tune", "--decode-fa-tune", "--gpu-budget-mib" });
    foreach (var f in flags) Console.WriteLine($"  {f} N    what it does");
    return;
}
var port = args[Array.IndexOf(args, "--port") + 1];
var slots = Array.IndexOf(args, "--slot-save-path") is var i and >= 0 ? args[i + 1] : null;
var server = new HttpListener(); server.Prefixes.Add($"http://127.0.0.1:{port}/"); server.Start();
int health = 0, asked = 0;
while (true)
{
    var c = await server.GetContextAsync();
    var path = c.Request.Url.AbsolutePath;
    var body = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
    try
    {
        var keyAt = Array.IndexOf(args, "--api-key");
        if (path == "/file")
        {
            var blob = Enumerable.Range(0, 5000).Select(n => (byte)n).ToArray();
            var range = c.Request.Headers["Range"];
            int from = range == null ? 0 : int.Parse(range.Split('=')[1].TrimEnd('-'));
            if (range != null) c.Response.StatusCode = 206;
            await c.Response.OutputStream.WriteAsync(blob.AsMemory(from));
        }
        else if (path != "/health" && keyAt >= 0 && c.Request.Headers["Authorization"] != "Bearer " + args[keyAt + 1]) c.Response.StatusCode = 401;
        else if (path == "/v1/chat/completions" && body.Contains("\"stream\":false"))
        {
            // the tuner and quality guard: a bigger batch reads faster; the Vega kernel is faster still but answers wrong
            bool vega = Environment.GetEnvironmentVariable("CRUXVK_FA_VEGA") == "1";
            var prompt = 100 + (args[Array.IndexOf(args, "-ub") + 1] == "2048" && (Environment.GetEnvironmentVariable("FAKE_COLD") != "1" || ++asked == 1) ? 50 : 0) + (vega ? 100 : 0);
            var code = System.Text.RegularExpressions.Regex.Match(body, "[A-Z]{2}-[0-9]{4}").Value;
            var answer = vega ? "no idea" : code != "" ? code : body.Contains("17*23") ? "391" : body.Contains("Australia") ? "Canberra" : "10";
            if (Environment.GetEnvironmentVariable("CRUXVK_TIMELINE") is { } timeline)
                File.AppendAllText(timeline, "{\"end\":1000,\"ops\":[[\"FLASH_ATTN_EXT\",\"a-0\",0,100],[\"MUL_MAT_ID q4\",\"ffn-0\",100,200]]}\n{\"end\":2000,\"ops\":[[\"MUL_MAT_VEC\",\"o\",0,50]]}\n{\"end\":30");
            var reply = $"{{\"choices\":[{{\"message\":{{\"content\":\"{answer}\"}}}}],\"timings\":{{\"prompt_n\":3000,\"prompt_per_second\":{prompt},\"predicted_per_second\":10}}}}";
            await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(reply));
        }
        else if (path == "/v1/chat/completions" && body.Contains("\"tools\"") && !body.Contains("\"role\":\"tool\""))
        {
            c.Response.SendChunked = true;
            var call = "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"a\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\"}}]}}]}\n\n"
                     + "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"\\\"cats.txt\\\"}\"}}]}}]}\n\n";
            await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(call));
        }
        else if (path == "/v1/chat/completions")
        {
            Console.Error.WriteLine("llama_moe_cache: copy layer 0 tokens 1: hits = 30, misses = 10 (0 on the CPU), uploaded = 1 MiB");
            c.Response.SendChunked = true;
            for (int n = 0; n < 40; n++)
            {
                var chunk = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"ab\"}}]}\n\n");
                await c.Response.OutputStream.WriteAsync(chunk); await c.Response.OutputStream.FlushAsync(); await Task.Delay(50);
            }
        }
        else
        {
            if (path == "/health" && ++health < 3) c.Response.StatusCode = 503;
            if (path.StartsWith("/slots") && c.Request.Url.Query.Contains("save"))
                File.WriteAllText(Path.Combine(slots, body.Split('"')[3]), "slot");
            var json = path == "/apply-template" ? "{\"prompt\":\"x\"}" : path == "/tokenize" ? "{\"tokens\":[" + string.Join(",", Enumerable.Range(0, 20000)) + "]}" : "{}";
            await c.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(json));
        }
        c.Response.Close();
    }
    catch (HttpListenerException) { } // the client stopped the reply
    catch (IOException) { }
}
