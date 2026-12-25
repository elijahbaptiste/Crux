using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Answer(
  string Text,
  bool Passed,
  int PromptTokens,
  double PromptPerSecond,
  double ReplyPerSecond
);

public record Trial(
  DateTime At,
  string Model,
  string Change,
  double PromptPerSecond,
  double ReplyPerSecond,
  string Outcome
);

public static class Quality {
  public static readonly (string Name, string Prompt, string Expect)[] Cases = {
    ("needle near the start", Document("AB-7319", .1), "AB-7319"),
    ("needle near the end", Document("QX-4082", .8), "QX-4082"),
    ("arithmetic", "What is 17*23? Reply with only the number.", "391"),
    ("fact", "What is the capital of Australia? Reply with one word.", "Canberra"),
    (
      "code reading",
      "What does this Python print: print(sum(range(5))) ? Reply with only " + "the number.",
      "10"
    ),
  };

  public static async Task<Answer> Ask(
    Engine e,
    string prompt,
    string expect,
    int max,
    CancellationToken cancel,
    JsonObject ollamaOptions = null
  ) {
    if (!Engines.HasSlots(e.Family)) {
      var (said, n, pps, rps) =
        e.ServerKind == Server.Ollama
          ? await e.OllamaChat(prompt, max, ollamaOptions, cancel)
          : await e.Timed(
            new JsonObject {
              ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "user", ["content"] = prompt }
              ),
              ["temperature"] = 0,
              ["seed"] = 1,
              ["max_tokens"] = max,
            },
            cancel
          );
      string reply = said.Trim();
      return new(
        reply,
        expect == null
          || Regex.IsMatch(
            reply,
            $@"(?<![\w-]){Regex.Escape(expect)}(?![\w-])",
            RegexOptions.IgnoreCase
          ),
        n,
        pps,
        rps
      );
    }
    var j = await e.Post(
      "/v1/chat/completions",
      new JsonObject {
        ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }),
        ["temperature"] = 0,
        ["seed"] = 1,
        ["max_tokens"] = max,
        ["stream"] = false,
        ["cache_prompt"] = false,
        ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
      },
      cancel
    );
    string text = ((string)j["choices"][0]["message"]["content"] ?? "").Trim();
    var t = j["timings"];
    return new(
      text,
      expect == null
        || Regex.IsMatch(
          text,
          $@"(?<![\w-]){Regex.Escape(expect)}(?![\w-])",
          RegexOptions.IgnoreCase
        ),
      (int?)t?["prompt_n"] ?? 0,
      (double?)t?["prompt_per_second"] ?? 0,
      (double?)t?["predicted_per_second"] ?? 0
    );
  }

  public static async Task<List<Answer>> Run(
    Engine e,
    CancellationToken cancel,
    JsonObject ollamaOptions = null
  ) {
    var answers = new List<Answer>();
    foreach (var c in Cases) {
      answers.Add(await Ask(e, c.Prompt, c.Expect, 24, cancel, ollamaOptions));
    }
    return answers;
  }

  public static (bool Ok, string Summary) Compare(
    IReadOnlyList<Answer> now,
    IReadOnlyList<Answer> reference
  ) {
    var lost = Cases
      .Select((c, i) => (c.Name, i))
      .Where(x => !now[x.i].Passed && (reference == null || reference[x.i].Passed))
      .Select(x => x.Name)
      .ToList();
    string summary = $"{now.Count(a => a.Passed)} of {now.Count} questions right";
    if (reference != null) {
      summary +=
        $", {now.Where((a, i) => a.Text == reference[i].Text).Count()} of "
        + $"{now.Count} replies identical to the reference";
    }
    if (lost.Count > 0) {
      summary += $". Failed: {string.Join(", ", lost)}";
    }
    return (lost.Count == 0, summary);
  }

  static string Document(string code, double where) {
    var lines = Enumerable
      .Range(1, 220)
      .Select(i =>
        $"Log entry {i}: shelf {i * 7 % 31}" + $" was checked and nothing needed changing."
      )
      .ToList();
    lines.Insert((int)(lines.Count * where), $"Important: the vault code is {code}.");
    return string.Join("\n", lines) + "\n\nWhat is the vault code? Reply with only the code.";
  }
}

public record Machine(
  string Gpu,
  double VramGiB,
  string Link,
  string Cpu,
  int Cores,
  double RamGiB,
  string Driver = ""
);
