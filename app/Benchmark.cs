using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace CruxDesk;

public static class Benchmark {
  const int _replyTokens = 128;

  public static async Task<SharedResult> Run(
    Engine engine,
    string engineDir,
    Dictionary<string, string> values,
    Machine machine,
    string slots,
    Action<string> say,
    CancellationToken cancel
  ) {
    if (Engines.Of(values) == Family.External) {
      throw new Exception(
        "The benchmark needs an engine that CruxDesk starts itself: CruxVK or " + "llama.cpp."
      );
    }
    var v = new Dictionary<string, string>(values) {
      ["chatSnapshot"] = "false",
      ["chunk"] = "0",
      ["parallel"] = "1",
      ["hsOn"] = "false",
    };
    try {
      say("Loading the model.");
      var problems = await engine.Start(engineDir, v, slots, cancel);
      cancel.ThrowIfCancellationRequested();
      if (problems.Count > 0) {
        throw new Exception(string.Join("\n", problems));
      }
      var left = engine.Family == Family.LlamaCpp ? Engines.Skipped.ToList() : new();
      var (prompt, reply, promptTokens) = await Speeds(engine, say, cancel);
      say("Checking the answers.");
      var answers = await Quality.Run(engine, cancel);
      string exe = Path.Combine(engineDir, "llama-server.exe");
      var measured = Describe(machine, v, await Version(exe, cancel)) with {
        Runs = SharedResult.MinimumRuns,
        PromptTokens = promptTokens,
        ReplyTokens = _replyTokens,
        PromptPerSecond = Math.Round(prompt, 1),
        ReplyPerSecond = Math.Round(reply, 2),
        ChecksPassed = answers.Count(a => a.Passed),
        ChecksTotal = answers.Count,
      };
      return new($"{machine.Gpu}, {measured.Model}", Effective(v, left), measured);
    } finally {
      engine.Stop();
    }
  }

  static Measured Describe(Machine machine, Dictionary<string, string> v, string version) =>
    new() {
      Method = SharedResult.AppMethod,
      Date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
      App = Updater.Current.ToString(),
      EngineKind = v.GetValueOrDefault("engineKind", "cruxvk"),
      EngineVersion = version,
      Gpu = machine.Gpu,
      VramGiB = Math.Round(machine.VramGiB, 1),
      Driver = machine.Driver,
      Cpu = machine.Cpu,
      Cores = machine.Cores,
      RamGiB = Math.Round(machine.RamGiB),
      Os = "Windows " + Environment.OSVersion.Version,
      Model = Path.GetFileName(v["model"]),
      ModelBytes = new FileInfo(v["model"]).Length,
    };

  static Dictionary<string, string> Effective(Dictionary<string, string> v, List<string> leftOut) {
    var shared = SharedResult.Pick(v);
    var family = Engines.Of(v);
    foreach (var s in Settings.All.Where(s => shared.ContainsKey(s.Key))) {
      if (!Engines.Supports(s, family) || (s.Flag != null && leftOut.Contains(s.Flag))) {
        shared[s.Key] = s.Default;
      }
    }
    return shared;
  }

  static async Task<(double Prompt, double Reply, int PromptTokens)> Speeds(
    Engine engine,
    Action<string> say,
    CancellationToken cancel
  ) {
    var prompt = new List<double>();
    var reply = new List<double>();
    int tokens = 0;
    string document = Quality.Cases[0].Prompt;
    await Quality.Ask(engine, "Warm-up.\n" + document, null, 8, cancel);
    for (int i = 1; i <= SharedResult.MinimumRuns; i++) {
      var read = await Quality.Ask(engine, $"Run {i}.\n" + document, null, 8, cancel);
      var write = await Quality.Ask(
        engine,
        $"Run {i}. Describe a lighthouse in about 200 words.",
        null,
        _replyTokens,
        cancel
      );
      prompt.Add(read.PromptPerSecond);
      reply.Add(write.ReplyPerSecond);
      tokens = read.PromptTokens;
      say(
        $"Run {i} of {SharedResult.MinimumRuns}: reads {read.PromptPerSecond:0}"
          + $" tok/s, "
          + $"writes {write.ReplyPerSecond:0.0} tok/s."
      );
    }
    double Middle(List<double> x) => x.Order().ElementAt((x.Count - 1) / 2);
    return (Middle(prompt), Middle(reply), tokens);
  }

  public static async Task<string> Version(string exe, CancellationToken cancel) {
    var info = new ProcessStartInfo(exe, "--version") {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      WorkingDirectory = Path.GetDirectoryName(exe),
    };
    using var p = Process.Start(info);
    Job.Add(p);
    try {
      var output = p.StandardOutput.ReadToEndAsync(cancel);
      var errors = p.StandardError.ReadToEndAsync(cancel);
      await p.WaitForExitAsync(cancel).WaitAsync(TimeSpan.FromSeconds(15), cancel);
      var found = Regex.Match(await output + "\n" + await errors, @"^version: (.+?)\s*$", _lines);
      return found.Success ? found.Groups[1].Value : "";
    } catch (TimeoutException) {
      return "";
    } finally {
      if (!p.HasExited) {
        p.Kill(true);
      }
    }
  }

  const RegexOptions _lines = RegexOptions.Multiline;
}
