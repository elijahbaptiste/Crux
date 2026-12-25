using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public static class Snapshots {
  public static string Name(string identity, IReadOnlyList<int> tokens, int b) =>
    Convert
      .ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(identity + "|" + string.Join(",", tokens.Take(b))))
      )[..16]
      .ToLowerInvariant() + $"_{b}.bin";

  public static int Best(string dir, string identity, IReadOnlyList<int> tokens) =>
    !Directory.Exists(dir)
      ? 0
      : Directory
        .GetFiles(dir, "*_*.bin")
        .Select(f =>
          int.TryParse(Path.GetFileNameWithoutExtension(f).Split('_')[^1], out int b)
          && b <= tokens.Count
          && Path.GetFileName(f) == Name(identity, tokens, b)
            ? b
            : 0
        )
        .DefaultIfEmpty(0)
        .Max();

  public static async Task Slot(Engine e, string action, string file, CancellationToken cancel) =>
    await e.Post($"/slots/0?action={action}", new JsonObject { ["filename"] = file }, cancel);

  public static string Identity(Dictionary<string, string> v) =>
    string.Join("|", v["model"], v["ctk"], v["ctv"], v["ctx"]);

  public static string ChatFile(string identity, string chatId) {
    byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
    return $"chat_{chatId}_{Convert.ToHexString(hash)[..8].ToLowerInvariant()}.bin";
  }

  public static async Task<int> Prefill(
    Engine e,
    string dir,
    string identity,
    List<int> tokens,
    int chunk,
    Action<string> say,
    CancellationToken cancel
  ) {
    int start = Best(dir, identity, tokens);
    if (start > 0) {
      say($"Restoring a saved checkpoint at {start:N0} tokens");
      await Slot(e, "restore", Name(identity, tokens, start), cancel);
    }
    for (int b = chunk; b < tokens.Count; b += chunk) {
      if (b <= start) {
        continue;
      }
      say($"Reading the document: {b:N0} of {tokens.Count:N0} tokens");
      var ids = new JsonArray(tokens.Take(b).Select(t => (JsonNode)t).ToArray());
      await e.Post(
        "/completion",
        new JsonObject {
          ["prompt"] = ids,
          ["n_predict"] = 1,
          ["temperature"] = 0,
          ["cache_prompt"] = true,
        },
        cancel
      );
      await Slot(e, "save", Name(identity, tokens, b), cancel);
    }
    return start;
  }

  public static void Prune(string dir, double budgetGiB) {
    if (!Directory.Exists(dir)) {
      return;
    }
    var files = new DirectoryInfo(dir)
      .GetFiles("*.bin")
      .Where(f => Regex.IsMatch(f.Name, @"^([0-9a-f]{16}_\d+|chat_[0-9a-f]+_[0-9a-f]{8})\.bin$"))
      .OrderByDescending(f => f.LastWriteTimeUtc)
      .ToList();
    double total = 0;
    foreach (var f in files) {
      total += f.Length;
      if (total > budgetGiB * (1L << 30)) {
        f.Delete();
      }
    }
  }
}
