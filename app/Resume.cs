using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public enum ResumeResult {
  NotUsed,
  Restored,
  Saved,
  NotSaved,
  Reread,
  Rejected,
}

public record ResumeOutcome(ResumeResult Result, long Bytes = 0, string Why = "");

public record ResumeRequest(
  string Folder,
  string Key,
  IReadOnlyList<int> Tokens,
  int DocumentEnd,
  double BudgetGiB,
  string ChatId,
  string Title,
  bool SlotIsLive,
  bool NewDocument
);

public record ProbeStep(int Id, double Logprob);

public class SavedDocument {
  public string Key { get; set; }
  public string Prefix { get; set; }
  public int Tokens { get; set; }
  public List<int> Tail { get; set; }
  public List<ProbeStep> Expected { get; set; }
  public long Bytes { get; set; }
  public string Sha { get; set; }
  public string Chat { get; set; }
  public string Title { get; set; }
}

public sealed class Resume {
  public const int MinTokens = 4096;
  const int _tailTokens = 16;
  const int _probeTokens = 8;
  const int _boundarySlack = 64;
  const double _tolerance = 0.05;
  readonly Func<string, JsonNode, CancellationToken, Task<JsonNode>> _post;
  readonly HashSet<string> _rejected = new();

  public Resume(Func<string, JsonNode, CancellationToken, Task<JsonNode>> post) => _post = post;

  public async Task<ResumeOutcome> Open(
    ResumeRequest r,
    Action<string> say,
    CancellationToken cancel
  ) {
    int end = Math.Min(r.DocumentEnd, r.Tokens.Count - _tailTokens);
    if (end < MinTokens || _rejected.Contains(r.Key)) {
      return new(ResumeResult.NotUsed);
    }
    var (file, saved) = Find(r, end);
    if (saved != null) {
      return r.SlotIsLive
        ? new(ResumeResult.NotUsed)
        : await Restore(r, file, saved, say, cancel);
    }
    return r.SlotIsLive && !r.NewDocument
      ? new(ResumeResult.NotUsed)
      : await Save(r, end, say, cancel);
  }

  public static string Key(string engineSignature) {
    string[] lines = engineSignature.Split('\n');
    string folder = Path.GetDirectoryName(lines[0]) ?? "";
    var parts = new List<string> { lines[0] };
    for (int i = 1; i < lines.Length; i++) {
      if (lines[i] is "--host" or "--port" or "--api-key" or "--slot-save-path") {
        i++;
        continue;
      }
      parts.Add(lines[i]);
      parts.AddRange(Named(folder, lines[i]).Select(Stamp));
    }
    if (Directory.Exists(folder)) {
      parts.AddRange(
        Directory
          .GetFiles(folder)
          .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll" or ".so")
          .OrderBy(f => f, StringComparer.Ordinal)
          .Select(Stamp)
      );
    }
    return Hash(string.Join("\n", parts));
  }

  public static int SharedStart(IReadOnlyList<int> a, IReadOnlyList<int> b) {
    int n = 0;
    while (n < a.Count && n < b.Count && a[n] == b[n]) {
      n++;
    }
    return n;
  }

  public static JsonArray DocumentsOnly(JsonArray messages) {
    const string close = "</document>";
    for (int i = messages.Count - 1; i >= 0; i--) {
      if (
        messages[i]["content"] is JsonValue content
        && content.ToString() is var text
        && text.LastIndexOf(close, StringComparison.Ordinal) is var at and >= 0
      ) {
        var start = new JsonArray(messages.Take(i + 1).Select(m => m.DeepClone()).ToArray());
        start[i]["content"] = text[..(at + close.Length)];
        return start;
      }
    }
    return null;
  }

  public static SavedDocument Read(string stateFile) {
    try {
      var saved = JsonSerializer.Deserialize<SavedDocument>(
        File.ReadAllText(Path.ChangeExtension(stateFile, ".json"))
      );
      return saved is { Key: not null, Tail: not null, Expected: not null } ? saved : null;
    } catch (Exception e) when (e is IOException or JsonException) {
      return null;
    }
  }

  public static void Delete(string stateFile) {
    foreach (string f in new[] { Path.ChangeExtension(stateFile, ".json"), stateFile }) {
      try {
        File.Delete(f);
      } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
  }

  public static List<FileInfo> States(string folder) =>
    !Directory.Exists(folder)
      ? new()
      : new DirectoryInfo(folder)
        .GetFiles("*.bin")
        .Where(f =>
          Regex.IsMatch(
            f.Name,
            @"^([0-9a-f]{16}_\d+|chat_[0-9a-f]+_[0-9a-f]{8}|doc_[0-9a-f]{16})\.bin$"
          )
        )
        .OrderByDescending(f => f.LastWriteTimeUtc)
        .ToList();

  public static void DeleteChat(string folder, string chatId) {
    foreach (var f in States(folder)) {
      if (f.Name.StartsWith($"chat_{chatId}_") || Read(f.FullName)?.Chat == chatId) {
        Delete(f.FullName);
      }
    }
  }

  static IEnumerable<string> Named(string folder, string argument) {
    string path = Path.Combine(folder, argument);
    if (!File.Exists(path)) {
      return Array.Empty<string>();
    }
    var split = Regex.Match(Path.GetFileName(path), @"^(.*)-\d{5}-of-(\d{5})\.gguf$");
    return split.Success
      ? Directory
        .GetFiles(
          Path.GetDirectoryName(Path.GetFullPath(path)),
          $"{split.Groups[1].Value}-*-of-{split.Groups[2].Value}.gguf"
        )
        .OrderBy(f => f, StringComparer.Ordinal)
      : new[] { path };
  }

  static string Stamp(string file) {
    var info = new FileInfo(file);
    return $"{info.Name}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
  }

  static string Hash(string text) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();

  static string PrefixHash(IReadOnlyList<int> tokens, int count) =>
    Hash(string.Join(",", tokens.Take(count)));

  static (string File, SavedDocument Saved) Find(ResumeRequest r, int end) =>
    States(r.Folder)
      .Where(f => f.Name.StartsWith("doc_"))
      .Select(f => (File: f.FullName, Saved: Read(f.FullName)))
      .Where(x =>
        x.Saved != null
        && x.Saved.Key == r.Key
        && x.Saved.Tokens >= end - _boundarySlack
        && x.Saved.Tokens < r.Tokens.Count
        && x.Saved.Prefix == PrefixHash(r.Tokens, x.Saved.Tokens)
      )
      .OrderByDescending(x => x.Saved.Tokens)
      .FirstOrDefault();

  async Task<ResumeOutcome> Restore(
    ResumeRequest r,
    string file,
    SavedDocument saved,
    Action<string> say,
    CancellationToken cancel
  ) {
    say("Checking the saved document");
    try {
      if (new FileInfo(file).Length != saved.Bytes || await FileHash(file, cancel) != saved.Sha) {
        Delete(file);
        return new(ResumeResult.Reread, Why: "the saved file is damaged or incomplete");
      }
      say("Reopening the saved document");
      await Slot("restore", file, cancel);
      var now = await Probe(r.Tokens, saved.Tokens, saved.Tail, cancel);
      if (now.Reused < saved.Tokens - 1 || !Same(saved.Expected, now.Steps)) {
        return await Reject(r.Key, file, cancel);
      }
      await Slot("restore", file, cancel);
      File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
      return new(ResumeResult.Restored, saved.Bytes);
    } catch (Exception e) when (e is not OperationCanceledException) {
      Delete(file);
      await TryErase(cancel);
      return new(ResumeResult.Reread, Why: e.Message);
    }
  }

  async Task<ResumeOutcome> Save(
    ResumeRequest r,
    int end,
    Action<string> say,
    CancellationToken cancel
  ) {
    string prefix = PrefixHash(r.Tokens, end);
    string file = Path.Combine(r.Folder, $"doc_{Hash(r.Key + prefix)}.bin");
    bool kept = false;
    try {
      Delete(file);
      await Erase(cancel);
      say($"Reading the document: {end:N0} tokens");
      await Complete(r.Tokens.Take(end), 1, false, cancel);
      say("Saving the document for next time");
      await Slot("save", file, cancel);
      long bytes = new FileInfo(file).Length;
      if (bytes > r.BudgetGiB * (1L << 30)) {
        return new(ResumeResult.NotSaved, bytes, "it is larger than the snapshot disk budget");
      }
      var tail = r.Tokens.Skip(end).Take(_tailTokens).ToList();
      var read = await Probe(r.Tokens, end, tail, cancel);
      say("Checking that it reopens correctly");
      await Slot("restore", file, cancel);
      var again = await Probe(r.Tokens, end, tail, cancel);
      if (again.Reused < end - 1 || !Same(read.Steps, again.Steps)) {
        return await Reject(r.Key, file, cancel);
      }
      await Slot("restore", file, cancel);
      var saved = new SavedDocument {
        Key = r.Key,
        Prefix = prefix,
        Tokens = end,
        Tail = tail,
        Expected = read.Steps,
        Bytes = bytes,
        Sha = await FileHash(file, cancel),
        Chat = r.ChatId,
        Title = r.Title,
      };
      Store.Save(Path.ChangeExtension(file, ".json"), saved);
      kept = true;
      return new(ResumeResult.Saved, bytes);
    } catch (Exception e) when (e is not OperationCanceledException) {
      await TryErase(cancel);
      return new(ResumeResult.NotSaved, Why: e.Message);
    } finally {
      if (!kept) {
        Delete(file);
      }
    }
  }

  async Task<ResumeOutcome> Reject(string key, string file, CancellationToken cancel) {
    _rejected.Add(key);
    Delete(file);
    await TryErase(cancel);
    return new(ResumeResult.Rejected);
  }

  Task<JsonNode> Slot(string action, string file, CancellationToken cancel) =>
    _post(
      $"/slots/0?action={action}",
      new JsonObject { ["filename"] = Path.GetFileName(file) },
      cancel
    );

  Task<JsonNode> Erase(CancellationToken cancel) =>
    _post("/slots/0?action=erase", new JsonObject(), cancel);

  async Task TryErase(CancellationToken cancel) {
    try {
      await Erase(cancel);
    } catch (Exception e) when (e is not OperationCanceledException) { }
  }

  Task<JsonNode> Complete(
    IEnumerable<int> tokens,
    int predict,
    bool reuse,
    CancellationToken cancel
  ) =>
    _post(
      "/completion",
      new JsonObject {
        ["prompt"] = new JsonArray(tokens.Select(t => (JsonNode)t).ToArray()),
        ["n_predict"] = predict,
        ["temperature"] = 0,
        ["top_k"] = 1,
        ["cache_prompt"] = reuse,
        ["ignore_eos"] = true,
        ["n_probs"] = 1,
        ["id_slot"] = 0,
        ["stream"] = false,
      },
      cancel
    );

  async Task<(int Reused, List<ProbeStep> Steps)> Probe(
    IReadOnlyList<int> tokens,
    int end,
    List<int> tail,
    CancellationToken cancel
  ) {
    var j = await Complete(tokens.Take(end).Concat(tail), _probeTokens, true, cancel);
    if (
      j["completion_probabilities"] is not JsonArray steps
      || j["timings"]?["cache_n"] == null
      || steps.Any(s => s?["id"] == null || s["logprob"] == null)
    ) {
      throw new Exception("this engine does not report what is needed to check a saved state");
    }
    return (
      (int)j["timings"]["cache_n"],
      steps.Select(s => new ProbeStep((int)s["id"], (double)s["logprob"])).ToList()
    );
  }

  static bool Same(List<ProbeStep> a, List<ProbeStep> b) =>
    a.Count > 0
    && a.Count == b.Count
    && a.Zip(b)
      .All(p =>
        p.First.Id == p.Second.Id && Math.Abs(p.First.Logprob - p.Second.Logprob) <= _tolerance
      );

  static async Task<string> FileHash(string file, CancellationToken cancel) {
    using var stream = File.OpenRead(file);
    return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancel));
  }
}
