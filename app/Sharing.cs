using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CruxDesk;

// Profiles as files. A file from someone else may only change speed and reply settings, never anything that
// picks a program or a folder, runs commands, opens the network or loosens a safety limit.
public static class ProfileFile
{
    public static bool Shareable(Setting s) =>
        s.Kind is not (Kind.File or Kind.Folder)
        && s.Group is not ("Safety" or "Server and extras" or "Documents, images and tools" or "Hot switch")
        && s.Key is not ("system" or "expertTrace" or "kvDumpMax" or "engineKind" or "serverUrl" or "remoteModel"); // which engine, and where chats are sent, stay with the user

    public static string Export(string name, Dictionary<string, string> values) => JsonSerializer.Serialize(new
    {
        cruxdeskProfile = 1, name,
        values = Settings.All.Where(Shareable).ToDictionary(s => s.Key, s => values.GetValueOrDefault(s.Key, s.Default)),
    }, new JsonSerializerOptions { WriteIndented = true });

    // `mine` supplies everything a shared file is not allowed to set.
    public static (string Name, Dictionary<string, string> Values) Import(string json, Dictionary<string, string> mine)
    {
        var j = JsonNode.Parse(json) as JsonObject;
        if (j?["cruxdeskProfile"] == null || j["values"] is not JsonObject given) throw new Exception("This is not a CruxDesk profile file.");
        var values = new Dictionary<string, string>(mine);
        foreach (var s in Settings.All.Where(Shareable))
            if (given[s.Key] is JsonValue v && v.TryGetValue(out string text) && (s.Choices == null || s.Choices.Contains(text))) values[s.Key] = text;
        var bad = Settings.Validate(values);
        return bad.Count > 0 ? throw new Exception(string.Join("\n", bad)) : ((string)j["name"] is { Length: > 0 } n ? n : "Imported", values);
    }
}

// When a chat nears the context size, the older turns are replaced by a summary in what the model reads.
// The chat on screen keeps every message.
public static class SmartContext
{
    // First message to keep word for word: about the last four, starting on a user turn.
    public static int Cut(IReadOnlyList<Msg> messages)
    {
        for (int i = messages.Count - 4; i > 0; i--)
            if (messages[i].Role == "user") return i;
        return 0;
    }

    // With the setting off the model reads every message again.
    public static int Skip(Chat chat, bool on) => on ? chat.Summarized : 0;

    public static async Task<string> Summarize(Engine e, IEnumerable<Msg> messages, string previous, int ctx, CancellationToken cancel)
    {
        var text = new StringBuilder();
        foreach (var m in messages)
        {
            foreach (var f in m.Files ?? new()) text.Append($"[attached {f.Name}]\n{f.Text}\n");
            text.Append($"{m.Role}: {m.Content}\n");
        }
        // pieces small enough to leave room for the reply (about 3 characters to a token)
        var summary = previous ?? "";
        foreach (var piece in text.ToString().Chunk(Math.Max(1000, ctx * 3 / 2)))
        {
            var j = await e.Post("/v1/chat/completions", new JsonObject
            {
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] =
                    "Summarize this conversation so it can be continued. Keep names, numbers, decisions, code identifiers and open questions. Reply with only the summary.\n\n" +
                    (summary == "" ? "" : $"Summary so far:\n{summary}\n\nWhat came next:\n") + new string(piece) }),
                ["temperature"] = 0, ["max_tokens"] = Math.Min(700, ctx / 5), ["stream"] = false,
                ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
            }, cancel);
            summary = ((string)j["choices"][0]["message"]["content"])?.Trim() is { Length: > 0 } s ? s : throw new Exception("The model returned an empty summary.");
        }
        return summary;
    }
}
