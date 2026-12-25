using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace CruxDesk;

public sealed class Tuner {
  static readonly (string Name, string[] Keys, string[][] Options, bool ThoroughOnly)[] _knobs = {
    (
      "Batch size",
      new[] { "batch", "ubatch" },
      new[] { new[] { "512", "512" }, new[] { "1024", "1024" }, new[] { "2048", "2048" } },
      false
    ),
    ("Matvec rows", new[] { "rmKq" }, new[] { new[] { "2" }, new[] { "" } }, false),
    (
      "Vega attention kernel",
      new[] { "faVega" },
      new[] { new[] { "false" }, new[] { "true" } },
      false
    ),
    (
      "Batched uploads",
      new[] { "uploadBatch" },
      new[] { new[] { "false" }, new[] { "true" } },
      false
    ),
    (
      "Transfer queue",
      new[] { "transferQueue" },
      new[] { new[] { "false" }, new[] { "true" } },
      false
    ),
    (
      "Expert cache size",
      new[] { "moeCache" },
      new[] { new[] { "1024" }, new[] { "1536" }, new[] { "1792" } },
      false
    ),
    (
      "Speculation",
      new[] { "specType", "draftMax", "ctkd", "ctvd", "draftUbatch" },
      new[] { new[] { "none", "", "", "", "" }, new[] { "draft-mtp", "1", "q8_0", "q8_0", "8" } },
      true
    ),
    (
      "CPU threads",
      new[] { "threads" },
      new[] { new[] { "6" }, new[] { "8" }, new[] { "12" } },
      true
    ),
    (
      "Prefill threads",
      new[] { "threadsBatch" },
      new[] { new[] { "8" }, new[] { "12" }, new[] { "16" } },
      true
    ),
    (
      "GPU sampling",
      new[] { "backendSampling" },
      new[] { new[] { "false" }, new[] { "true" } },
      true
    ),
    ("Direct I/O for experts", new[] { "directIo" }, new[] { new[] { "" }, new[] { "1" } }, true),
    ("In-graph lookup", new[] { "inGraph" }, new[] { new[] { "" }, new[] { "0" } }, true),
  };

  static readonly (
    string Name,
    string[] Keys,
    string[][] Options,
    bool ThoroughOnly
  )[] _lmStudioKnobs = {
    (
      "Batch size",
      new[] { "remoteBatch" },
      new[] { new[] { "256" }, new[] { "512" }, new[] { "1024" }, new[] { "2048" } },
      false
    ),
    (
      "Flash attention",
      new[] { "remoteFlash" },
      new[] { new[] { "on" }, new[] { "off" } },
      false
    ),
    (
      "KV cache on the graphics card",
      new[] { "remoteKvGpu" },
      new[] { new[] { "on" }, new[] { "off" } },
      false
    ),
  };

  static readonly (
    string Name,
    string[] Keys,
    string[][] Options,
    bool ThoroughOnly
  )[] _ollamaKnobs = {
    (
      "Batch size",
      new[] { "remoteBatch" },
      new[] { new[] { "256" }, new[] { "512" }, new[] { "1024" } },
      false
    ),
    (
      "All layers on the graphics card",
      new[] { "remoteGpuLayers" },
      new[] { new[] { "" }, new[] { "99" } },
      true
    ),
  };
  readonly Engine _engine;
  readonly string _engineDir;
  readonly string _data;
  readonly Action<string> _say;

  public static IEnumerable<string> UntestedNames =>
    _knobs.Where(k => Untried(k.Keys)).Select(k => k.Name);

  string _results => Path.Combine(_data, "tuning.json");

  string _running => Path.Combine(_data, "tuning-running.txt");

  string _unsafe => Path.Combine(_data, "tuning-unsafe.json");

  public Tuner(Engine engine, string engineDir, string data, Action<string> say) {
    (this._engine, this._engineDir, this._data, this._say) = (engine, engineDir, data, say);
  }

  public static List<Trial> History(string data) =>
    Store.Load<List<Trial>>(Path.Combine(data, "tuning.json"));

  public async Task<Dictionary<string, string>> Run(
    Dictionary<string, string> start,
    bool thorough,
    CancellationToken cancel
  ) {
    var search = new TuneSearch {
      Unsafe = SkipInterruptedRun(),
      Runs = thorough ? 3 : 2,
      Thorough = thorough,
      Best = new(start),
    };
    SetThreadExecutionState(0x80000001);
    try {
      await MeasureStart(search, cancel);
      var family = Engines.Of(start);
      if (family == Family.External) {
        await ExplainServer(start, cancel);
      }
      var knobs = KnobsFor(family)
        .Where(k =>
          thorough || (!k.ThoroughOnly && (family == Family.External || !Untried(k.Keys)))
        );
      foreach (var knob in knobs) {
        foreach (string[] option in knob.Options) {
          cancel.ThrowIfCancellationRequested();
          await TryOption(search, knob.Name, knob.Keys, option, cancel);
        }
      }
    } finally {
      await Finish(start, search.Best);
    }
    return search.Best;
  }

  List<string> SkipInterruptedRun() {
    var unsafeList = Store.Load<List<string>>(_unsafe);
    if (File.Exists(_running)) {
      string last = File.ReadAllText(_running);
      unsafeList.Add(last);
      Store.Save(_unsafe, unsafeList);
      File.Delete(_running);
      _say(
        $"Skipping from now on, because the last run did not finish it: "
          + $"{last.Split('|')[^1]}"
      );
    }
    return unsafeList;
  }

  async Task MeasureStart(TuneSearch search, CancellationToken cancel) {
    _say("Measuring the current settings first.");
    var (prompt, reply, reference, why) = await Measure(
      search.Best,
      search.Runs,
      null,
      double.MaxValue,
      cancel
    );
    if (why != null) {
      throw new Exception("The current settings could not be measured: " + why);
    }
    Record(search.Best, "current settings", prompt, reply, "start");
    search.Reference = reference;
    search.BestTime = Seconds(prompt, reply);
    if (search.BestTime == double.MaxValue) {
      throw new Exception("The engine reported no speed, so there is nothing to compare.");
    }
  }

  async Task ExplainServer(Dictionary<string, string> start, CancellationToken cancel) {
    await _engine.Start(_engineDir, start, Path.Combine(_data, "slots"), cancel);
    if (_engine.ServerKind == Server.Generic) {
      _say(
        "This server cannot be reconfigured from outside, so only the speed is "
          + "measured. Nothing is tuned."
      );
    } else if (_engine.ServerKind == Server.Ollama) {
      _say(
        "Ollama: each test request carries the options. Ollama only keeps them "
          + "for requests that carry them, so use the result to write a Modelfile "
          + "(PARAMETER lines) rather than expecting chats to change. Flash "
          + "attention and KV cache type are set when Ollama starts; set "
          + "OLLAMA_FLASH_ATTENTION and OLLAMA_KV_CACHE_TYPE yourself and rerun."
      );
    } else {
      _say("LM Studio: the model is unloaded and loaded again with each setting.");
    }
  }

  IEnumerable<(string Name, string[] Keys, string[][] Options, bool ThoroughOnly)> KnobsFor(
    Family family
  ) {
    var knobs = _knobs;
    if (family == Family.External) {
      knobs = _engine.ServerKind switch {
        Server.LmStudio => _lmStudioKnobs,
        Server.Ollama => _ollamaKnobs,
        _ => Array.Empty<(string Name, string[] Keys, string[][] Options, bool ThoroughOnly)>(),
      };
    }
    return knobs.Where(k =>
      k.Keys.All(key => Engines.Supports(Settings.All.First(s => s.Key == key), family))
    );
  }

  async Task TryOption(
    TuneSearch search,
    string knob,
    string[] keys,
    string[] option,
    CancellationToken cancel
  ) {
    if (keys.Select((k, i) => search.Best.GetValueOrDefault(k, "") == option[i]).All(x => x)) {
      return;
    }
    var next = new Dictionary<string, string>(search.Best);
    for (int i = 0; i < keys.Length; i++) {
      next[keys[i]] = option[i];
    }
    string change = $"{knob} = {(option[0] == "" ? "default" : option[0])}";
    if (Settings.Validate(next).Count > 0) {
      return;
    }
    string mark = $"{ModelName(next)}|{next["ctx"]}|{change}";
    if (search.Unsafe.Contains(mark)) {
      _say($"{change}: skipped, it did not finish last time.");
      return;
    }

    Directory.CreateDirectory(_data);
    File.WriteAllText(_running, mark);
    var trial = await Measure(next, search.Runs, search.Reference, search.BestTime * .97, cancel);
    File.Delete(_running);
    if (trial.Why != null) {
      Record(next, change, 0, 0, "failed: " + trial.Why);
      if (++search.Failures == 3) {
        throw new Exception(
          "Three setups in a row failed, so tuning stopped. Last reason: " + trial.Why
        );
      }
      return;
    }
    search.Failures = 0;
    string outcome =
      trial.Answers == null ? "not faster"
      : Quality.Compare(trial.Answers, search.Reference) is { Ok: false } q
        ? "faster but less accurate: " + q.Summary
      : "kept";
    Record(next, change, trial.Prompt, trial.Reply, outcome);
    if (outcome == "kept") {
      search.Best = next;
      search.BestTime = Seconds(trial.Prompt, trial.Reply);
    }
  }

  async Task Finish(Dictionary<string, string> start, Dictionary<string, string> best) {
    if (
      Engines.Of(start) == Family.External
      && _engine.ServerKind == Server.LmStudio
      && _engine.Status == Engine.State.Ready
    ) {
      try {
        if (await _engine.ApplyRemote(best, CancellationToken.None) is { } err) {
          _say("Could not load the best settings back: " + err);
        } else {
          _say("The model is loaded with the best settings.");
        }
      } catch { }
    }
    _engine.Stop();
    if (File.Exists(_running)) {
      File.Delete(_running);
    }
    SetThreadExecutionState(0x80000000);
  }

  static JsonObject OllamaOptions(Dictionary<string, string> v) {
    var o = new JsonObject();
    if (long.TryParse(v.GetValueOrDefault("ctx"), out long c) && c > 0) {
      o["num_ctx"] = c;
    }
    if (long.TryParse(v.GetValueOrDefault("remoteBatch"), out long b) && b > 0) {
      o["num_batch"] = b;
    }
    if (long.TryParse(v.GetValueOrDefault("remoteGpuLayers"), out long g) && g >= 0) {
      o["num_gpu"] = g;
    }
    return o;
  }

  static string ModelName(Dictionary<string, string> v) =>
    Engines.Of(v) == Family.External ? v.GetValueOrDefault("remoteModel", "") : v["model"];

  static bool Untried(string[] keys) =>
    keys.Any(k => Settings.All.First(s => s.Key == k).Status == "Untested");

  static double Seconds(double prompt, double reply) =>
    prompt > 0 && reply > 0 ? 3000 / prompt + 256 / reply : double.MaxValue;

  [DllImport("kernel32.dll")]
  static extern uint SetThreadExecutionState(uint flags);

  void Record(
    Dictionary<string, string> v,
    string change,
    double prompt,
    double reply,
    string outcome
  ) {
    var all = History(_data);
    all.Add(
      new(
        DateTime.Now,
        ModelName(v),
        change,
        Math.Round(prompt, 1),
        Math.Round(reply, 2),
        outcome
      )
    );
    Store.Save(_results, all.TakeLast(500).ToList());
    SpeedBook.Record(_data, v, prompt, reply, Specs.GpuName);
    _say(
      $"{change}: "
        + $"{(prompt > 0 ? $"reads {prompt:0} tok/s, writes {reply:0.0} tok/s, " : "")}"
        + $"{outcome}"
    );
  }

  async Task<(double Prompt, double Reply, List<Answer> Answers, string Why)> Measure(
    Dictionary<string, string> values,
    int runs,
    List<Answer> reference,
    double toBeat,
    CancellationToken cancel
  ) {
    var v = new Dictionary<string, string>(values) {
      ["chatSnapshot"] = "false",
      ["chunk"] = "0",
      ["parallel"] = "1",
      ["hsOn"] = "false",
    };
    bool remote = Engines.Of(v) == Family.External;
    JsonObject options = remote && _engine.ServerKind == Server.Ollama ? OllamaOptions(v) : null;
    try {
      if (await PrepareEngine(v, remote, cancel) is { } problem) {
        return (0, 0, null, problem);
      }
      var (p, r) = await Speeds(runs, options, cancel);
      var answers =
        reference == null || Seconds(p, r) < toBeat
          ? await Quality.Run(_engine, cancel, options)
          : null;
      return (p, r, answers, null);
    } catch (Exception e) when (!cancel.IsCancellationRequested) {
      return (0, 0, null, _engine.StopReason is { Length: > 0 } why ? why : e.Message);
    }
  }

  async Task<string> PrepareEngine(
    Dictionary<string, string> v,
    bool remote,
    CancellationToken cancel
  ) {
    string slots = Path.Combine(_data, "slots");
    if (remote) {
      if (_engine.Status != Engine.State.Ready) {
        var gone = await _engine.Start(_engineDir, v, slots, cancel);
        if (gone.Count > 0) {
          return string.Join(" ", gone);
        }
      }
      return await _engine.ApplyRemote(v, cancel);
    }
    _engine.Stop();
    for (int i = 0; i < 30 && !RoomToLoad(v); i++) {
      await Task.Delay(1000, cancel);
    }
    var problems = await _engine.Start(_engineDir, v, slots, cancel);
    cancel.ThrowIfCancellationRequested();
    return problems.Count > 0 ? string.Join(" ", problems) : null;
  }

  static bool RoomToLoad(Dictionary<string, string> v) {
    return Safety.Preflight(Memory.Read(), Limits.From(v), v, Engine.OtherEngines()).Count == 0;
  }

  async Task<(double Prompt, double Reply)> Speeds(
    int runs,
    JsonObject options,
    CancellationToken cancel
  ) {
    var prompt = new List<double>();
    var reply = new List<double>();
    await Quality.Ask(_engine, "Warm-up.\n" + Quality.Cases[0].Prompt, null, 8, cancel, options);
    for (int i = 0; i < runs; i++) {
      var read = await Quality.Ask(
        _engine,
        $"Run {i}.\n" + Quality.Cases[0].Prompt,
        null,
        8,
        cancel,
        options
      );
      var write = await Quality.Ask(
        _engine,
        $"Run {i}. Describe a lighthouse in about 200 words.",
        null,
        128,
        cancel,
        options
      );
      prompt.Add(read.PromptPerSecond);
      reply.Add(write.ReplyPerSecond);
    }
    double Middle(List<double> x) => x.Order().ElementAt((x.Count - 1) / 2);
    return (Middle(prompt), Middle(reply));
  }
}
