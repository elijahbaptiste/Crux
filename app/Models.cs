using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record ModelFile(string Path, long Size, string Sha256);

public record Model(string Name, List<ModelFile> Files) {
  public long Size => Files.Sum(f => f.Size);
}

public static class Models {
  public const string HuggingFace = "https://huggingface.co";
  static readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
  static readonly Regex _part = new(@"-(\d{5})-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);

  public static List<Model> Group(IEnumerable<ModelFile> files) =>
    files
      .Where(f => f.Path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
      .GroupBy(f => _part.Replace(f.Path, ".gguf"), StringComparer.OrdinalIgnoreCase)
      .Select(g => new Model(
        g.Key,
        g.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList()
      ))
      .Where(m =>
        _part.Match(m.Files[0].Path) is not { Success: true } p
        || m.Files.Count == int.Parse(p.Groups[2].Value)
      )
      .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
      .ToList();

  public static List<Model> Local(IEnumerable<string> folders) {
    var options = new EnumerationOptions {
      RecurseSubdirectories = true,
      MaxRecursionDepth = 4,
      IgnoreInaccessible = true,
    };
    return Group(
      folders
        .Where(Directory.Exists)
        .SelectMany(d => Directory.EnumerateFiles(d, "*.gguf", options))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(f => new ModelFile(f, new FileInfo(f).Length, null))
    );
  }

  public static string Fit(long bytes, double ramGiB, double vramGiB = 8) {
    double g = bytes / (double)(1L << 30);
    if (g <= vramGiB - 1.5) {
      return "Fits on the graphics card";
    }
    if (g <= ramGiB * 0.6 + vramGiB - 1) {
      return "Needs part in system memory";
    }
    if (g <= ramGiB + vramGiB) {
      return "Very tight: only expert (MoE) models with careful settings";
    }
    return "Too big for this PC";
  }

  public static async Task<List<(string Id, long Downloads)>> Search(
    string query,
    CancellationToken cancel
  ) {
    string json = await _http.GetStringAsync(
      $"{HuggingFace}/api/models?filter=gguf&sort=downloads&limit=25&search="
        + $"{Uri.EscapeDataString(query)}",
      cancel
    );
    return JsonNode
      .Parse(json)
      .AsArray()
      .Select(m => ((string)m["id"], (long?)m["downloads"] ?? 0))
      .ToList();
  }

  public static async Task<List<Model>> Files(string repo, CancellationToken cancel) {
    string json = await _http.GetStringAsync(
      $"{HuggingFace}/api/models/{repo}/tree/main?recursive=true",
      cancel
    );
    return Group(
      JsonNode
        .Parse(json)
        .AsArray()
        .Where(f => (string)f["type"] == "file")
        .Select(f => new ModelFile(
          (string)f["path"],
          (long?)f["lfs"]?["size"] ?? (long)f["size"],
          (string)f["lfs"]?["oid"]
        ))
    );
  }

  public static string Target(string folder, string repo, string path) {
    string[] parts = (repo + "/" + path).Split('/', '\\');
    if (
      parts.Any(p => p is "" or "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
    ) {
      throw new Exception("The download has an unsafe file name.");
    }
    return Path.Combine(new[] { folder }.Concat(parts).ToArray());
  }

  public static async Task Download(
    string url,
    string target,
    long size,
    string sha256,
    Action<long> progress,
    CancellationToken cancel
  ) {
    if (File.Exists(target) && new FileInfo(target).Length == size) {
      return;
    }
    Directory.CreateDirectory(Path.GetDirectoryName(target));
    string part = target + ".part";
    long have = File.Exists(part) ? new FileInfo(part).Length : 0;
    if (have > size) {
      File.Delete(part);
      have = 0;
    }
    var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target)));
    if (drive.AvailableFreeSpace < size - have + (1L << 30)) {
      throw new Exception(
        $"Not enough disk space on {drive.Name}: {(size - have) / 1e9:0.0}" + $" GB needed."
      );
    }
    if (have < size) {
      using var request = new HttpRequestMessage(HttpMethod.Get, url);
      if (have > 0) {
        request.Headers.Range = new RangeHeaderValue(have, null);
      }
      using var response = await _http.SendAsync(
        request,
        HttpCompletionOption.ResponseHeadersRead,
        cancel
      );
      response.EnsureSuccessStatusCode();
      if (response.StatusCode != System.Net.HttpStatusCode.PartialContent) {
        have = 0;
      }
      using var from = await response.Content.ReadAsStreamAsync(cancel);
      using var to = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create);
      byte[] buffer = new byte[1 << 20];
      int n;
      while ((n = await from.ReadAsync(buffer, cancel)) > 0) {
        await to.WriteAsync(buffer.AsMemory(0, n), cancel);
        progress(have += n);
      }
    }
    if (new FileInfo(part).Length != size) {
      throw new Exception("The download ended early. Press Download again to resume.");
    }
    if (sha256 != null) {
      using var f = File.OpenRead(part);
      if (
        !Convert
          .ToHexString(await SHA256.HashDataAsync(f, cancel))
          .Equals(sha256, StringComparison.OrdinalIgnoreCase)
      ) {
        f.Close();
        File.Delete(part);
        throw new Exception(
          "The downloaded file does not match its checksum, so it was deleted."
        );
      }
    }
    File.Move(part, target, true);
  }
}
