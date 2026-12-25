using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Mem(double FreeGiB, double TotalGiB, double Commit, double VramGiB);

public record Limits(
  double MinFreeStart,
  double KillLoad,
  double KillRun,
  double MaxVramIdle,
  double MaxVram,
  bool AllowBigCtx
) {
  public static Limits From(Dictionary<string, string> v) =>
    From(v, Memory.Read().TotalGiB, Specs.VramGiB);

  public static Limits From(Dictionary<string, string> v, double ramGiB, double vramGiB) {
    double N(string k, double d) =>
      double.TryParse(
        v.GetValueOrDefault(k),
        System.Globalization.CultureInfo.InvariantCulture,
        out double x
      )
        ? x
        : d;
    double ram = ramGiB > 0 ? ramGiB : 24;
    double card = vramGiB > 0 ? vramGiB : double.PositiveInfinity;
    return new Limits(
      N("minFreeStart", Math.Min(6, ram * 0.25)),
      Math.Max(1, N("killLoad", 1)),
      Math.Max(2, N("killRun", 2)),
      N("maxVramIdle", Math.Max(1, card * 0.2)),
      N("maxVram", card * 0.95),
      v.GetValueOrDefault("allowBigCtx") == "true"
    );
  }
}

public enum Server {
  Generic,
  Ollama,
  LmStudio,
}

public sealed class Engine {
  public enum State {
    Off,
    Loading,
    Ready,
  }

  public event Action Changed;
  public event Action<string> Log;

  public static readonly string[] Remote = {
    "remoteBatch",
    "remoteFlash",
    "remoteKvGpu",
    "remoteGpuLayers",
  };
  readonly Queue<string> _tail = new();
  static readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) {
    Timeout = TimeSpan.FromHours(2),
  };
  static readonly Regex _hitLine = new(
    @"llama_moe_cache: .*hits = (\d+), misses = (\d+) ",
    RegexOptions.Compiled
  );

  public Server ServerKind { get; private set; }

  public State Status { get; private set; } = State.Off;

  public string Signature { get; private set; }
  public string StopReason { get; private set; }

  public long Hits;
  public long Misses;
  public Family Family { get; private set; } = Family.Crux;

  public string Model { get; private set; } = "";
  CancellationTokenSource _abort = new();
  int _guardGeneration;
  Process _process;
  Watchdog _watchdog;
  int _port;
  string _baseUrl;
  bool _external;
  static string _gpuLock =>
    Path.Combine(App.Data, "gpu-lock.txt") is var f && File.Exists(f)
      ? File.ReadAllText(f).Trim()
      : "";

  AuthenticationHeaderValue _auth;

  public static string SignatureFor(
    Dictionary<string, string> v,
    string engineDir,
    string slotDir
  ) {
    if (Engines.Of(v) == Family.External) {
      return "external\n"
        + Engines.ServerUrl(v)
        + "\n"
        + v.GetValueOrDefault("remoteModel", "").Trim();
    }
    var (args, env) = Settings.Command(v, slotDir);
    return SignatureOf(Path.Combine(engineDir, "llama-server.exe"), args, env);
  }

  public static string SignatureOf(
    string exe,
    List<string> args,
    Dictionary<string, string> env
  ) =>
    exe
    + "\n"
    + string.Join("\n", args)
    + "\n"
    + string.Join("\n", env.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value));

  public static IEnumerable<string> OtherEngines() =>
    new[] {
      "llama-server",
      "llama-bench",
      "llama-cli",
      "llama-quantize",
      "llama-imatrix",
      "test-backend-ops",
    }
      .SelectMany(n => Process.GetProcessesByName(n))
      .Select(p => $"{p.ProcessName} ({p.Id})");

  public async Task<List<string>> Start(
    string engineDir,
    Dictionary<string, string> v,
    string snapshotDir,
    CancellationToken cancel
  ) {
    Stop();
    StopReason = null;
    Family = Engines.Of(v);
    if (Family == Family.External) {
      return await Connect(v, cancel);
    }
    Model = "";
    string exe = Path.Combine(engineDir, "llama-server.exe");
    List<string> bad = FileProblems(engineDir, v, exe);
    if (bad.Count > 0) {
      return bad;
    }
    _port = int.Parse(v.GetValueOrDefault("port", "8177"));
    _baseUrl = $"http://127.0.0.1:{_port}";
    _auth = v.GetValueOrDefault("apiKey", "").Trim() is { Length: > 0 } key
      ? new AuthenticationHeaderValue("Bearer", key)
      : null;
    var limits = Limits.From(v);
    bad = PreflightProblems(v, bad, limits);
    if (bad.Count > 0) {
      return bad;
    }
    if (Family != Family.External) {
      await Task.Run(() => Engines.Probe(exe));
    }
    (List<string> args, Dictionary<string, string> env, ProcessStartInfo info) = LaunchInfo(
      engineDir,
      v,
      snapshotDir,
      exe
    );
    Process proc = WatchedProcess(info);
    try {
      proc.Start();
    } catch (Exception e) {
      Cleanup();
      return new() { "Could not start the engine: " + e.Message };
    }
    _process = proc;
    if (!Job.Add(proc)) {
      Stop();
      return new() { "Could not tie the engine to this app, so it was not left running." };
    }
    try {
      proc.PriorityClass = v.GetValueOrDefault("powerMode") switch {
        "quiet" => ProcessPriorityClass.Idle,
        "max" => ProcessPriorityClass.Normal,
        _ => ProcessPriorityClass.BelowNormal,
      };
    } catch { }
    BeginWatching(exe, limits, args, env, proc);

    return await WaitUntilReady(proc, cancel);
  }

  List<string> FileProblems(string engineDir, Dictionary<string, string> v, string exe) {
    var bad = Settings.Validate(v);
    if (!File.Exists(exe)) {
      bad.Add(
        $"No llama-server.exe in {engineDir}"
          + $". Choose the folder of your llama.cpp build under Settings > Engine "
          + $"folder."
      );
    }
    if (v.GetValueOrDefault("model", "").Trim() == "") {
      bad.Add(
        "No model chosen yet. Click Models in the sidebar to pick one you have "
          + "or download one."
      );
    } else if (!File.Exists(v.GetValueOrDefault("model"))) {
      bad.Add(
        $"The model file was not found: {v.GetValueOrDefault("model")}"
          + $". Click Models in the sidebar to pick it again."
      );
    }
    return bad;
  }

  List<string> PreflightProblems(Dictionary<string, string> v, List<string> bad, Limits limits) {
    bad = Safety.Preflight(Memory.Read(), limits, v, OtherEngines());
    if (LockHeldByOthers()) {
      bad.Add(
        $"A test job holds the graphics card (lock file {_gpuLock}" + $"). Wait for it to finish."
      );
    }
    if (
      IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == _port)
    ) {
      bad.Add($"Port {_port} is already in use. Change it in Settings.");
    }
    return bad;
  }

  (List<string> args, Dictionary<string, string> env, ProcessStartInfo info) LaunchInfo(
    string engineDir,
    Dictionary<string, string> v,
    string snapshotDir,
    string exe
  ) {
    var (args, env) = Settings.Command(v, snapshotDir);
    if (Engines.Skipped.Count > 0 && Family == Family.LlamaCpp) {
      Log?.Invoke(
        "CruxDesk left out options this build does not accept: "
          + string.Join(", ", Engines.Skipped)
      );
    }
    if (args.Contains("--slot-save-path")) {
      Directory.CreateDirectory(snapshotDir);
    }
    var info = new ProcessStartInfo(exe) {
      WorkingDirectory = engineDir,
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardError = true,
      RedirectStandardOutput = true,
    };
    foreach (string a in args) {
      info.ArgumentList.Add(a);
    }
    foreach (
      string k in info
        .Environment.Keys.Where(k =>
          Regex.IsMatch(k, "^(GGML_VK_|CRUXVK_|LLAMA_)", RegexOptions.IgnoreCase)
        )
        .ToList()
    ) {
      info.Environment.Remove(k);
    }
    foreach (var p in env) {
      info.Environment[p.Key] = p.Value;
    }
    return (args, env, info);
  }

  Process WatchedProcess(ProcessStartInfo info) {
    var proc = new Process { StartInfo = info, EnableRaisingEvents = true };
    DataReceivedEventHandler read = (_, e) => {
      if (e.Data == null) {
        return;
      }
      var hit = _hitLine.Match(e.Data);
      if (hit.Success) {
        Interlocked.Add(ref Hits, long.Parse(hit.Groups[1].Value));
        Interlocked.Add(ref Misses, long.Parse(hit.Groups[2].Value));
        return;
      }
      lock (_tail) {
        _tail.Enqueue(e.Data);
        if (_tail.Count > 40) {
          _tail.Dequeue();
        }
      }
      Log?.Invoke(e.Data);
    };
    proc.ErrorDataReceived += read;
    proc.OutputDataReceived += read;
    proc.Exited += (_, _) => {
      if (_process == proc) {
        if (StopReason == null) {
          StopReason = "The engine stopped by itself. " + LastError();
        }
        Cleanup();
      }
    };
    return proc;
  }

  void BeginWatching(
    string exe,
    Limits limits,
    List<string> args,
    Dictionary<string, string> env,
    Process proc
  ) {
    proc.BeginErrorReadLine();
    proc.BeginOutputReadLine();
    _watchdog = new Watchdog(proc, limits, Memory.Read, why => {
      StopReason = why;
    });
    Signature = SignatureOf(exe, args, env);
    Misses = 0;
    Hits = Misses;
    Set(State.Loading);
  }

  async Task<List<string>> WaitUntilReady(Process proc, CancellationToken cancel) {
    var clock = Stopwatch.StartNew();
    while (clock.Elapsed.TotalMinutes < 10) {
      if (cancel.IsCancellationRequested) {
        Stop();
        return new() { "Loading was cancelled." };
      }
      if (_process != proc || proc.HasExited) {
        return new() { StopReason ?? "The engine stopped while loading. " + LastError() };
      }
      try {
        using var quick = new CancellationTokenSource(1500);
        using var r = await _http.GetAsync($"{_baseUrl}/health", quick.Token);
        if (r.IsSuccessStatusCode && _process == proc) {
          _watchdog.Loading = false;
          Set(State.Ready);
          return new();
        }
      } catch (HttpRequestException) { } catch (OperationCanceledException) { }
      await Task.Delay(1000, CancellationToken.None);
    }
    Stop();
    return new() {
      "The model did not finish loading in 10 minutes. That usually means "
        + "the engine folder needs an antivirus exclusion (see Engine folder in "
        + "Settings).",
    };
  }

  public async Task<string> Unload() {
    try {
      using var quick = new CancellationTokenSource(15000);
      (string path, JsonObject body) = ServerKind switch {
        Server.Ollama => (
          "/api/generate",
          new JsonObject { ["model"] = Model, ["keep_alive"] = 0 }
        ),
        Server.LmStudio => ("/api/v1/models/unload", new JsonObject { ["instance_id"] = Model }),
        _ => (null, null),
      };
      if (path == null) {
        return "This server has no way to unload a model from outside.";
      }
      using var request = Create(path, body);
      using var r = await _http.SendAsync(request, quick.Token);
      return r.IsSuccessStatusCode ? null : $"HTTP {(int)r.StatusCode}";
    } catch (Exception e) {
      return e.Message;
    }
  }

  public async Task<string> ApplyRemote(Dictionary<string, string> v, CancellationToken cancel) {
    if (ServerKind != Server.LmStudio) {
      return null;
    }
    if (Model == "") {
      return "Enter the model name under Settings so it can be loaded with your " + "settings.";
    }
    string T(string k) => v.GetValueOrDefault(k, "").Trim();
    var body = new JsonObject { ["model"] = Model, ["echo_load_config"] = true };
    if (long.TryParse(T("ctx"), out long ctx) && ctx > 0) {
      body["context_length"] = ctx;
    }
    if (long.TryParse(T("remoteBatch"), out long batch) && batch > 0) {
      body["eval_batch_size"] = batch;
    }
    if (T("remoteFlash") is "on" or "off") {
      body["flash_attention"] = T("remoteFlash") == "on";
    }
    if (T("remoteKvGpu") is "on" or "off") {
      body["offload_kv_cache_to_gpu"] = T("remoteKvGpu") == "on";
    }
    await Unload();
    try {
      using var request = Create("/api/v1/models/load", body);
      using var r = await _http.SendAsync(request, cancel);
      return r.IsSuccessStatusCode
        ? null
        : "LM Studio would not load the model: "
          + ErrorText(await r.Content.ReadAsStringAsync(cancel), (int)r.StatusCode);
    } catch (HttpRequestException e) {
      return "LM Studio would not load the model: " + e.Message;
    }
  }

  public string LogTail() {
    lock (_tail) {
      return string.Join("\n", _tail);
    }
  }

  public void Stop() {
    if (_external) {
      _external = false;
      Interlocked.Increment(ref _guardGeneration);
      Signature = null;
      Set(State.Off);
      return;
    }
    var p = _process;
    if (p == null) {
      return;
    }
    StopReason ??= "";
    try {
      if (!p.HasExited) {
        p.Kill(true);
        p.WaitForExit(10000);
      }
    } catch { }
    Cleanup();
  }

  public async Task<JsonNode> Post(string path, JsonNode body, CancellationToken cancel) {
    using var link = CancellationTokenSource.CreateLinkedTokenSource(cancel, _abort.Token);
    cancel = link.Token;
    using var request = Request(path, body);
    using var r = await _http.SendAsync(request, cancel);
    string text = await r.Content.ReadAsStringAsync(cancel);
    if (!r.IsSuccessStatusCode) {
      throw new Exception(ErrorText(text, (int)r.StatusCode));
    }
    return JsonNode.Parse(text);
  }

  public async Task Stream(JsonObject body, Action<JsonNode> onChunk, CancellationToken cancel) {
    using var link = CancellationTokenSource.CreateLinkedTokenSource(cancel, _abort.Token);
    cancel = link.Token;
    using var request = Request("/v1/chat/completions", body);
    using var r = await _http.SendAsync(
      request,
      HttpCompletionOption.ResponseHeadersRead,
      cancel
    );
    if (!r.IsSuccessStatusCode) {
      throw new Exception(
        ErrorText(await r.Content.ReadAsStringAsync(cancel), (int)r.StatusCode)
      );
    }
    using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(cancel));
    while (await reader.ReadLineAsync(cancel) is { } line) {
      if (!line.StartsWith("data:")) {
        continue;
      }
      string data = line[5..].Trim();
      if (data == "[DONE]") {
        break;
      }
      var j = JsonNode.Parse(data);
      if (j["error"] != null) {
        throw new Exception((string)j["error"]["message"] ?? "engine error");
      }
      onChunk(j);
    }
  }

  public async Task<(
    string Text,
    int PromptTokens,
    double PromptPerSecond,
    double ReplyPerSecond
  )> Timed(JsonObject body, CancellationToken cancel) {
    body["stream"] = true;
    body["stream_options"] = new JsonObject { ["include_usage"] = true };
    var text = new StringBuilder();
    int pieces = 0;
    int promptTokens = 0;
    int outTokens = 0;
    var clock = Stopwatch.StartNew();
    double first = -1;
    await Stream(
      body,
      j => {
        var d = j["choices"]?.AsArray().FirstOrDefault()?["delta"];
        string piece = (string)d?["content"];
        string thought = (string)d?["reasoning_content"];
        if (piece != null || thought != null) {
          if (first < 0) {
            first = clock.Elapsed.TotalSeconds;
          }
          pieces++;
          text.Append(piece);
        }
        if (j["usage"] is { } u) {
          promptTokens = (int?)u["prompt_tokens"] ?? 0;
          outTokens = (int?)u["completion_tokens"] ?? 0;
        }
      },
      cancel
    );
    double total = clock.Elapsed.TotalSeconds;
    if (promptTokens == 0) {
      promptTokens = (int)Math.Ceiling(body["messages"].ToJsonString().Length / 3.5);
    }
    int made = outTokens > 0 ? outTokens : pieces;
    return (
      text.ToString(),
      promptTokens,
      first > 0 ? promptTokens / first : 0,
      made > 1 && total > first && first > 0 ? (made - 1) / (total - first) : 0
    );
  }

  public async Task<(
    string Text,
    int PromptTokens,
    double PromptPerSecond,
    double ReplyPerSecond
  )> OllamaChat(string prompt, int max, JsonObject options, CancellationToken cancel) {
    var opts = options == null ? new JsonObject() : (JsonObject)options.DeepClone();
    opts["temperature"] = 0;
    opts["seed"] = 1;
    opts["num_predict"] = max;
    var j = await Post(
      "/api/chat",
      new JsonObject {
        ["model"] = Model,
        ["stream"] = false,
        ["think"] = false,
        ["options"] = opts,
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
      },
      cancel
    );
    double Rate(string count, string ns) =>
      (double?)j[ns] is > 0 and var d ? (double?)j[count] / (d / 1e9) ?? 0 : 0;
    return (
      ((string)j["message"]?["content"] ?? "").Trim(),
      (int?)j["prompt_eval_count"] ?? 0,
      Rate("prompt_eval_count", "prompt_eval_duration"),
      Rate("eval_count", "eval_duration")
    );
  }

  public async Task<List<int>> Tokens(JsonArray messages, bool think, CancellationToken cancel) {
    if (!Engines.HasSlots(Family)) {
      int chars = messages.Sum(m =>
        (m["content"] as JsonValue)?.ToString().Length ?? m["content"]?.ToJsonString().Length ?? 0
      );
      return new List<int>(new int[(int)Math.Ceiling(chars / 3.5) + 4 * messages.Count]);
    }
    var t = await Post(
      "/apply-template",
      new JsonObject {
        ["messages"] = messages.DeepClone(),
        ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = think },
      },
      cancel
    );
    var k = await Post(
      "/tokenize",
      new JsonObject {
        ["content"] = (string)t["prompt"],
        ["add_special"] = true,
        ["parse_special"] = true,
      },
      cancel
    );
    return k["tokens"].AsArray().Select(x => (int)x).ToList();
  }

  HttpRequestMessage Request(string path, JsonNode body) {
    if (body is JsonObject o) {
      if (Model != "" && o["model"] == null) {
        o["model"] = Model;
      }
      if (!Engines.HasSlots(Family)) {
        foreach (
          string k in new[] {
            "cache_prompt",
            "timings_per_token",
            "return_progress",
            "chat_template_kwargs",
            "grammar",
          }
        ) {
          o.Remove(k);
        }
      }
    }
    return Create(path, body);
  }

  HttpRequestMessage Create(string path, JsonNode body) =>
    new(HttpMethod.Post, $"{_baseUrl}{path}") {
      Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
      Headers = { Authorization = _auth },
    };

  static bool LockHeldByOthers() {
    return File.Exists(_gpuLock);
  }

  async Task<List<string>> Connect(Dictionary<string, string> v, CancellationToken cancel) {
    var bad = Settings.Validate(v);
    if (bad.Count > 0) {
      return bad;
    }
    _baseUrl = Engines.ServerUrl(v);
    Model = v.GetValueOrDefault("remoteModel", "").Trim();
    _auth = v.GetValueOrDefault("apiKey", "").Trim() is { Length: > 0 } key
      ? new AuthenticationHeaderValue("Bearer", key)
      : null;
    if (Safety.Breach(Memory.Read(), Limits.From(v), false) is { } low) {
      return new() {
        low.Replace("so the model was stopped", "so the app will not use the server's model")
          + " Free some memory first.",
      };
    }
    Set(State.Loading);
    if (await ServerProblem(cancel) is { } problem) {
      Set(State.Off);
      return new() { problem };
    }
    ServerKind = await Detect(cancel);
    if (ServerKind == Server.LmStudio && Remote.Any(k => v.GetValueOrDefault(k, "").Trim() != "")) {
      if (await ApplyRemote(v, cancel) is { } failed) {
        Set(State.Off);
        return new() { failed };
      }
    }
    _external = true;
    _abort = new CancellationTokenSource();
    Guard(Limits.From(v));
    Signature = "external\n" + _baseUrl + "\n" + v.GetValueOrDefault("remoteModel", "").Trim();
    Set(State.Ready);
    return new();
  }

  async Task<string> ServerProblem(CancellationToken cancel) {
    try {
      using var quick = new CancellationTokenSource(8000);
      using var link = CancellationTokenSource.CreateLinkedTokenSource(quick.Token, cancel);
      using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/v1/models") {
        Headers = { Authorization = _auth },
      };
      using var r = await _http.SendAsync(request, link.Token);
      if (!r.IsSuccessStatusCode) {
        return $"The server at {_baseUrl} answered HTTP {(int)r.StatusCode}."
          + (
            r.StatusCode
              is System.Net.HttpStatusCode.Unauthorized
                or System.Net.HttpStatusCode.Forbidden
              ? " It may need an API key (Settings > Server and extras)."
              : ""
          );
      }
      var ids = await ModelNames(r, cancel);
      if (Model != "" && ids.Count > 0 && !ids.Any(i => i == Model || i == Model + ":latest")) {
        return $"The server has no model called \"{Model}\". It lists: "
          + $"{string.Join(", ", ids.Take(8))}{(ids.Count > 8 ? ", ..." : "")}.";
      }
      if (Model == "" && ids.Count == 1) {
        Model = ids[0];
      }
      if (Model == "" && ids.Count > 1) {
        return $"The server has several models ({string.Join(", ", ids.Take(8))}"
          + $"). Enter the one to use under Settings > Model name on the server.";
      }
      return null;
    } catch (OperationCanceledException) {
      return cancel.IsCancellationRequested
        ? "Connecting was cancelled."
        : $"No answer from {_baseUrl} within 8 seconds. Is the server running?";
    } catch (HttpRequestException e) {
      return $"Could not reach {_baseUrl}: {e.Message}. Start the server first.";
    }
  }

  static async Task<List<string>> ModelNames(HttpResponseMessage r, CancellationToken cancel) {
    try {
      var listed = JsonNode.Parse(await r.Content.ReadAsStringAsync(cancel));
      return listed
        ?["data"]?.AsArray()
        .Select(m => (string)m["id"])
        .Where(x => x != null)
        .ToList()
        ?? new();
    } catch {
      return new();
    }
  }

  async Task<Server> Detect(CancellationToken cancel) {
    async Task<bool> Get(string path, string must) {
      try {
        using var quick = new CancellationTokenSource(3000);
        using var link = CancellationTokenSource.CreateLinkedTokenSource(quick.Token, cancel);
        using var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + path) {
          Headers = { Authorization = _auth },
        };
        using var r = await _http.SendAsync(request, link.Token);
        return r.IsSuccessStatusCode
          && (must == null || (await r.Content.ReadAsStringAsync(link.Token)).Contains(must));
      } catch (Exception e) when (e is HttpRequestException or OperationCanceledException) {
        return false;
      }
    }
    if (await Get("/api/version", "\"version\"")) {
      return Server.Ollama;
    }
    if (await Get("/api/v1/models", "\"models\"")) {
      return Server.LmStudio;
    }
    return Server.Generic;
  }

  void Guard(Limits limits) {
    int mine = Interlocked.Increment(ref _guardGeneration);
    new Thread(() => {
      try {
        while (_external && _guardGeneration == mine) {
          string why = Safety.Breach(Memory.Read(), limits, false);
          if (why != null) {
            why = why.Replace("so the model was stopped", "so the app stopped using it");
            _abort.Cancel();
            string failed =
              ServerKind == Server.Generic
                ? "This server cannot be told to unload the model, so it may still hold "
                  + "the memory. Close it or unload the model there."
                : null;
            failed ??= Unload().GetAwaiter().GetResult() is { } err
              ? $"Asking {ServerKind} to unload the model failed ({err}" + $"). Unload it there."
              : $"{ServerKind}" + $" was asked to unload the model; this can take a few seconds.";
            StopReason = why + " " + failed;
            _external = false;
            Signature = null;
            Set(State.Off);
            return;
          }
          Thread.Sleep(500);
        }
      } catch { }
    }) {
      IsBackground = true,
      Priority = ThreadPriority.AboveNormal,
    }.Start();
  }

  string LastError() {
    lock (_tail) {
      return string.Join(
        "\n",
        _tail
          .Where(l => Regex.IsMatch(l, "error|fail|OutOfDevice|alloc", RegexOptions.IgnoreCase))
          .TakeLast(3)
      );
    }
  }

  void Cleanup() {
    _process = null;
    Signature = null;
    Set(State.Off);
  }

  void Set(State s) {
    Status = s;
    Changed?.Invoke();
  }

  static string ErrorText(string body, int code) {
    try {
      return (string)JsonNode.Parse(body)["error"]["message"];
    } catch {
      return $"HTTP {code}";
    }
  }
}
