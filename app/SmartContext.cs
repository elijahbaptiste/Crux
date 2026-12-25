using System.Text;
using System.Text.Json.Nodes;

namespace CruxDesk;

public static class SmartContext {
  public static int Cut(IReadOnlyList<Msg> messages) {
    for (int i = messages.Count - 4; i > 0; i--) {
      if (messages[i].Role == "user") {
        return i;
      }
    }
    return 0;
  }

  public static int Skip(Chat chat, bool on) => on ? chat.Summarized : 0;

  public static async Task<string> Summarize(
    Engine e,
    IEnumerable<Msg> messages,
    string previous,
    int ctx,
    CancellationToken cancel
  ) {
    var text = new StringBuilder();
    foreach (var m in messages) {
      foreach (var f in m.Files ?? new()) {
        text.Append($"[attached {f.Name}]\n{f.Text}\n");
      }
      text.Append($"{m.Role}: {m.Content}\n");
    }
    string summary = previous ?? "";
    foreach (char[] piece in text.ToString().Chunk(Math.Max(1000, ctx * 3 / 2))) {
      var j = await e.Post(
        "/v1/chat/completions",
        new JsonObject {
          ["messages"] = new JsonArray(
            new JsonObject {
              ["role"] = "user",
              ["content"] =
                "Summarize this conversation so it can be continued. Keep names, "
                + "numbers, decisions, code identifiers and open questions. Reply with "
                + "only the summary.\n\n"
                + (summary == "" ? "" : $"Summary so far:\n{summary}\n\nWhat came next:\n")
                + new string(piece),
            }
          ),
          ["temperature"] = 0,
          ["max_tokens"] = Math.Min(700, ctx / 5),
          ["stream"] = false,
          ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
        },
        cancel
      );
      summary = ((string)j["choices"][0]["message"]["content"])?.Trim() is { Length: > 0 } s
        ? s
        : throw new Exception("The model returned an empty summary.");
    }
    return summary;
  }
}
