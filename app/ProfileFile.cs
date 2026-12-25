using System.Text.Json;
using System.Text.Json.Nodes;

namespace CruxDesk;

public static class ProfileFile {
  public static bool Shareable(Setting s) =>
    s.Kind is not (Kind.File or Kind.Folder)
    && s.Group
      is not ("Safety" or "Server and extras" or "Documents, images and tools" or "Hot switch")
    && s.Key
      is not (
        "system"
        or "expertTrace"
        or "kvDumpMax"
        or "engineKind"
        or "serverUrl"
        or "remoteModel"
      );

  public static string Export(string name, Dictionary<string, string> values) =>
    JsonSerializer.Serialize(
      new {
        cruxdeskProfile = 1,
        name,
        values = Settings
          .All.Where(Shareable)
          .ToDictionary(s => s.Key, s => values.GetValueOrDefault(s.Key, s.Default)),
      },
      new JsonSerializerOptions { WriteIndented = true }
    );

  public static (string Name, Dictionary<string, string> Values) Import(
    string json,
    Dictionary<string, string> mine
  ) {
    var j = JsonNode.Parse(json) as JsonObject;
    if (j?["cruxdeskProfile"] == null || j["values"] is not JsonObject given) {
      throw new Exception("This is not a CruxDesk profile file.");
    }
    var values = new Dictionary<string, string>(mine);
    foreach (var s in Settings.All.Where(Shareable)) {
      if (
        given[s.Key] is JsonValue v
        && v.TryGetValue(out string text)
        && (s.Choices == null || s.Choices.Contains(text))
      ) {
        values[s.Key] = text;
      }
    }
    var bad = Settings.Validate(values);
    return bad.Count > 0
      ? throw new Exception(string.Join("\n", bad))
      : ((string)j["name"] is { Length: > 0 } n ? n : "Imported", values);
  }
}
