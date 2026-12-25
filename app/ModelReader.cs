using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace CruxDesk;

public static class ModelReader {
  const int _firstPiece = 4 << 20;
  const int _mostHeader = 64 << 20;
  static readonly ConcurrentDictionary<string, ModelShape> _known = new();
  static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
  static readonly Regex _repo = new(@"^[\w.-]+/[\w.-]+\z");

  public static ModelShape Local(IReadOnlyList<string> files) {
    try {
      string stamp = string.Join(
        "|",
        files.Select(f => $"{f}:{new FileInfo(f).Length}:{File.GetLastWriteTimeUtc(f).Ticks}")
      );
      return _known.GetOrAdd(stamp, _ => Gguf.Join(files.Select(ReadFile).ToList()));
    } catch (Exception e)
      when (e
          is IOException
            or InvalidDataException
            or UnauthorizedAccessException
            or ArgumentException
      ) {
      return null;
    }
  }

  public static ModelShape LocalModel(string firstFile) =>
    string.IsNullOrWhiteSpace(firstFile) || !File.Exists(firstFile)
      ? null
      : Local(PartsOf(firstFile));

  public static long Bytes(string firstFile) =>
    PartsOf(firstFile).Where(File.Exists).Sum(f => new FileInfo(f).Length);

  public static List<string> PartsOf(string firstFile) {
    var split = Regex.Match(firstFile, @"-00001-of-(\d{5})\.gguf\z", RegexOptions.IgnoreCase);
    if (!split.Success) {
      return new() { firstFile };
    }
    int count = Math.Min(int.Parse(split.Groups[1].Value), Gguf.MostParts);
    string stem = firstFile[..split.Index];
    return Enumerable
      .Range(1, count)
      .Select(i => $"{stem}-{i:00000}-of-{split.Groups[1].Value}.gguf")
      .ToList();
  }

  public static Task<ModelShape> Remote(string repo, Model model, CancellationToken cancel) =>
    Remote(repo, model, Fetch, cancel);

  public static async Task<ModelShape> Remote(
    string repo,
    Model model,
    Func<string, int, int, CancellationToken, Task<byte[]>> fetch,
    CancellationToken cancel
  ) {
    if (!_repo.IsMatch(repo) || repo.Contains("..") || model.Files.Count > Gguf.MostParts) {
      return null;
    }
    try {
      var parts = new List<ModelShape>();
      foreach (var file in model.Files) {
        string path = string.Join("/", file.Path.Split('/').Select(Uri.EscapeDataString));
        if (path.Split('/').Any(p => p is "" or "." or "..")) {
          return null;
        }
        string url = $"{Models.HuggingFace}/{repo}/resolve/main/{path}";
        parts.Add(await RemoteHeader(url, file.Size, fetch, cancel));
      }
      return Gguf.Join(parts);
    } catch (Exception e)
      when (e is IOException or InvalidDataException or HttpRequestException or ArgumentException
        || (e is OperationCanceledException && !cancel.IsCancellationRequested)
      ) {
      return null;
    }
  }

  static ModelShape ReadFile(string path) {
    using var stream = new BufferedStream(File.OpenRead(path), 1 << 16);
    return Gguf.Read(stream, stream.Length);
  }

  static async Task<ModelShape> RemoteHeader(
    string url,
    long size,
    Func<string, int, int, CancellationToken, Task<byte[]>> fetch,
    CancellationToken cancel
  ) {
    var header = new MemoryStream();
    for (int want = _firstPiece; ; want *= 4) {
      int end = (int)Math.Min(Math.Min(want, _mostHeader), size);
      int have = (int)header.Length;
      byte[] piece = await fetch(url, have, end - have, cancel);
      header.Position = have;
      header.Write(piece);
      header.Position = 0;
      try {
        return Gguf.Read(header, size);
      } catch (EndOfStreamException) when (end < size && end < _mostHeader && piece.Length > 0) { }
    }
  }

  static async Task<byte[]> Fetch(string url, int from, int length, CancellationToken cancel) {
    using var request = new HttpRequestMessage(HttpMethod.Get, url);
    request.Headers.Range = new RangeHeaderValue(from, from + length - 1);
    using var response = await _http.SendAsync(
      request,
      HttpCompletionOption.ResponseHeadersRead,
      cancel
    );
    response.EnsureSuccessStatusCode();
    if (response.StatusCode != System.Net.HttpStatusCode.PartialContent && from > 0) {
      throw new IOException("The server did not send the part that was asked for.");
    }
    using var body = await response.Content.ReadAsStreamAsync(cancel);
    byte[] piece = new byte[length];
    int got = await body.ReadAtLeastAsync(piece, length, false, cancel);
    return got == length ? piece : piece[..got];
  }
}
