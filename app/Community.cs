using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Suggestion(SharedResult Result, bool SameModel, bool SameDriver, bool LessRam);

public static class Community {
  const string _repo = "elijahbaptiste/Crux";
  const int _mostFiles = 40;
  const int _longestAddress = 7000;

  public const string Listing =
    $"https://api.github.com/repos/{_repo}/contents/community?ref=main";
  public const string Files = $"https://raw.githubusercontent.com/{_repo}/main/community/";

  public static async Task<(List<SharedResult> Results, int Skipped)> Fetch(
    string gpu,
    Func<string, CancellationToken, Task<string>> get,
    CancellationToken cancel
  ) {
    string json;
    try {
      json = await get(Listing, cancel);
    } catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) {
      return (new(), 0);
    }
    string prefix = SharedResult.GpuKey(gpu) + "--";
    var names = JsonNode
      .Parse(json)
      .AsArray()
      .Select(f => (string)f["name"])
      .Where(n => n != null && n.StartsWith(prefix) && Regex.IsMatch(n, @"^[a-z0-9-]+\.json$"))
      .Take(_mostFiles);
    var results = new List<SharedResult>();
    int skipped = 0;
    foreach (string name in names) {
      try {
        results.Add(SharedResult.Parse(await get(Files + name, cancel)));
      } catch (Exception) when (!cancel.IsCancellationRequested) {
        skipped++;
      }
    }
    return (results, skipped);
  }

  public static async Task<string> Download(string url, CancellationToken cancel) {
    using var http = new HttpClient {
      Timeout = TimeSpan.FromSeconds(20),
      MaxResponseContentBufferSize = 1 << 20,
    };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CruxDesk");
    return await http.GetStringAsync(url, cancel);
  }

  public static List<Suggestion> Suggest(
    IEnumerable<SharedResult> results,
    Machine mine,
    string model
  ) =>
    results
      .Where(r =>
        SharedResult.GpuKey(r.Measured.Gpu) == SharedResult.GpuKey(mine.Gpu)
        && Math.Abs(r.Measured.VramGiB - mine.VramGiB) <= 0.6
      )
      .Select(r => new Suggestion(
        r,
        SharedResult.ModelKey(model) == SharedResult.ModelKey(r.Measured.Model),
        mine.Driver != "" && mine.Driver == r.Measured.Driver,
        r.Measured.RamGiB > mine.RamGiB + 1
      ))
      .OrderByDescending(s => s.SameModel)
      .ThenBy(s => s.LessRam)
      .ThenByDescending(s => s.SameDriver)
      .ThenByDescending(s => s.Result.Measured.Method == SharedResult.AppMethod)
      .ThenByDescending(s => s.Result.Measured.ReplyPerSecond)
      .ToList();

  public static string Describe(Suggestion s) {
    var m = s.Result.Measured;
    var lines = new List<string> {
      s.Result.Name,
      $"Reads {m.PromptPerSecond:0} tok/s, writes {m.ReplyPerSecond:0.0}"
        + $" tok/s "
        + $"({m.Runs} run{(m.Runs == 1 ? "" : "s")}, {m.ChecksPassed} of "
        + $"{m.ChecksTotal} "
        + "answer checks right)",
      m.Method == SharedResult.AppMethod
        ? "Measured with CruxDesk's benchmark and reported by a user. Not " + "verified."
        : $"Recorded engine test, not CruxDesk's benchmark: {m.Source}",
      $"Card: {m.Gpu}, {m.VramGiB:0} GB. Driver: {Or(m.Driver)}. Engine: " + $"{m.EngineVersion}",
      $"Model: {m.Model}",
      s.SameModel ? "Same model as yours." : "A DIFFERENT model: settings may not suit yours.",
    };
    if (!s.SameDriver) {
      lines.Add("Your driver differs, or one of the two is not recorded.");
    }
    if (s.LessRam) {
      lines.Add($"Measured with {m.RamGiB:0} GB of memory, which is more than you have.");
    }
    lines.Add("");
    lines.Add("Settings it changes from the defaults:");
    lines.AddRange(
      s.Result.Values.Where(p => p.Value != Settings.All.First(x => x.Key == p.Key).Default)
        .Select(p => $"  {Settings.All.First(x => x.Key == p.Key).Label}: {p.Value}")
    );
    return string.Join("\n", lines);
  }

  public static (string Url, bool CopyFirst) Submission(SharedResult result) {
    string page =
      $"https://github.com/{_repo}/new/main?filename=community/" + $"{result.FileName}";
    string full = page + "&value=" + Uri.EscapeDataString(result.ToJson());
    return full.Length <= _longestAddress ? (full, false) : (page, true);
  }

  static string Or(string text) => text == "" ? "not recorded" : text;
}
