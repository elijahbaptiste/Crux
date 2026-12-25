using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace CruxDesk;

public enum Found {
  Ready,
  Installed,
  NotFound,
}

public record Candidate(
  string Kind,
  string Name,
  Found State,
  string Folder,
  string Url,
  string Program,
  string Note,
  string DownloadPage
);

public static class EngineFinder {
  public const string OllamaPage = "https://ollama.com/download";
  public const string LmStudioPage = "https://lmstudio.ai/download";
  public const string KoboldPage = "https://github.com/LostRuins/koboldcpp/releases";
  public const string LlamaPage = "https://github.com/ggml-org/llama.cpp/releases";

  public static readonly (string Kind, string Name, string Url)[] Servers = {
    ("ollama", "Ollama", "http://127.0.0.1:11434"),
    ("lmstudio", "LM Studio", "http://127.0.0.1:1234"),
    ("koboldcpp", "KoboldCpp", "http://127.0.0.1:5001"),
  };
  static readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false }) {
    Timeout = TimeSpan.FromSeconds(2),
  };

  public static async Task<(bool Up, string Who)> Probe(
    string url,
    CancellationToken cancel = default
  ) {
    async Task<string> Get(string path) {
      try {
        using var r = await _http.GetAsync(url.TrimEnd('/') + path, cancel);
        return r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync(cancel) : null;
      } catch (Exception e)
        when (e is HttpRequestException or TaskCanceledException or OperationCanceledException) {
        return null;
      }
    }
    if (await Get("/api/version") is { } v && v.Contains("\"version\"")) {
      return (true, "ollama");
    }
    if (await Get("/api/v1/model") is { } k && k.Contains("\"result\"")) {
      return (true, "koboldcpp");
    }
    if (await Get("/api/v1/models") is { } m && m.Contains("\"models\"")) {
      return (true, "lmstudio");
    }
    if (await Get("/v1/models") != null) {
      return (true, "");
    }
    return (false, "");
  }

  public static string FindLlamaServer(string root, int depth, int limit = 400) {
    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) {
      return null;
    }
    int seen = 0;
    string Walk(string dir, int left) {
      try {
        if (File.Exists(Path.Combine(dir, "llama-server.exe"))) {
          return dir;
        }
        if (left == 0) {
          return null;
        }
        foreach (string sub in Directory.EnumerateDirectories(dir)) {
          if (++seen > limit) {
            return null;
          }
          string name = Path.GetFileName(sub);
          if (name.StartsWith('.') || name is "node_modules" or "Windows" or "$Recycle.Bin") {
            continue;
          }
          if (Walk(sub, left - 1) is { } hit) {
            return hit;
          }
        }
      } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
      return null;
    }
    return Walk(root, depth);
  }

  public static bool LooksLikeCrux(IReadOnlySet<string> flags) =>
    flags != null && flags.Contains("--moe-cache-mib");

  public static string ClassifyFolder(string folder) {
    string exe = Path.Combine(folder, "llama-server.exe");
    if (!File.Exists(exe)) {
      return null;
    }
    return LooksLikeCrux(Engines.ReadFlags(exe)) ? "cruxvk" : "llamacpp";
  }

  public static IEnumerable<(string Folder, int Depth)> LlamaRoots(string appRoot) {
    yield return (Path.Combine(appRoot, "engine"), 2);
    foreach (string p in Env("PATH").Split(';', StringSplitOptions.RemoveEmptyEntries)) {
      yield return (p.Trim(), 0);
    }
    string home = Env("USERPROFILE");
    foreach (
      var (sub, depth) in new[] { ("Downloads", 2), ("Desktop", 1), ("Documents", 1), ("", 1) }
    ) {
      if (home != "") {
        yield return (Path.Combine(home, sub), depth);
      }
    }
    DriveInfo[] drives;
    try {
      drives = DriveInfo.GetDrives();
    } catch {
      yield break;
    }
    foreach (var d in drives.Where(d => d.DriveType == DriveType.Fixed && d.IsReady)) {
      string[] top;
      try {
        top = Directory.GetDirectories(d.RootDirectory.FullName);
      } catch {
        continue;
      }
      foreach (
        string t in top.Where(t =>
          Path.GetFileName(t).Contains("llama", StringComparison.OrdinalIgnoreCase)
          || Path.GetFileName(t).Contains("crux", StringComparison.OrdinalIgnoreCase)
        )
      ) {
        yield return (t, 2);
      }
    }
  }

  public static async Task<List<Candidate>> Scan(
    string appRoot,
    CancellationToken cancel = default
  ) {
    string local = Env("LOCALAPPDATA");
    string programs = Env("ProgramFiles");
    string home = Env("USERPROFILE");
    var found = new List<Candidate>();
    var probes = Servers.Select(s => Probe(s.Url, cancel)).ToArray();
    await Task.WhenAll(probes);

    await AddEngineBuilds(appRoot, cancel, found);
    for (int i = 0; i < Servers.Length; i++) {
      AddServer(local, programs, home, found, probes, i);
    }
    return found;
  }

  static async Task AddEngineBuilds(
    string appRoot,
    CancellationToken cancel,
    List<Candidate> found
  ) {
    var folders = await Task.Run(
      () =>
        LlamaRoots(appRoot)
          .Select(r => FindLlamaServer(r.Folder, r.Depth))
          .Where(f => f != null)
          .Select(f => Path.GetFullPath(f))
          .Distinct(StringComparer.OrdinalIgnoreCase)
          .Take(6)
          .ToList(),
      cancel
    );
    string bundled = Path.GetFullPath(Path.Combine(appRoot, "engine"));
    foreach (string f in folders) {
      found.Add(
        string.Equals(f, bundled, StringComparison.OrdinalIgnoreCase)
          ? new(
            "cruxvk",
            "CruxVK (included)",
            Found.Ready,
            f,
            null,
            null,
            "Comes with CruxDesk. Every setting and the optimizing tools work with "
              + "this one.",
            null
          )
          : new(
            "build",
            "Engine build: " + Path.GetFileName(f.TrimEnd('\\', '/')),
            Found.Ready,
            f,
            null,
            null,
            $"Found in {f}"
              + $". The app starts and stops it for you; it checks what kind it is when "
              + $"you use it.",
            null
          )
      );
    }
    if (!found.Any(c => c.Kind == "cruxvk")) {
      found.Add(
        new(
          "cruxvk",
          "CruxVK",
          Found.NotFound,
          null,
          null,
          null,
          "CruxVK is included with the CruxDesk download. If you built it "
            + "yourself, use \"Add a folder\" below.",
          null
        )
      );
    }
    if (!found.Any(c => c.Kind == "build")) {
      found.Add(
        new(
          "llamacpp",
          "llama.cpp",
          Found.NotFound,
          null,
          null,
          null,
          "Download a build for your graphics card (Vulkan, CUDA or CPU), unzip "
            + "it, then use \"Add a folder\" below.",
          LlamaPage
        )
      );
    }
  }

  static void AddServer(
    string local,
    string programs,
    string home,
    List<Candidate> found,
    Task<(bool Up, string Who)>[] probes,
    int i
  ) {
    var (kind, name, url) = Servers[i];
    var (up, who) = probes[i].Result;
    string[] programs_ = kind switch {
      "ollama" => new[] {
        Path.Combine(local, "Programs", "Ollama", "ollama app.exe"),
        Path.Combine(local, "Programs", "Ollama", "ollama.exe"),
        Path.Combine(programs, "Ollama", "ollama.exe"),
      },
      "lmstudio" => new[] {
        Path.Combine(local, "Programs", "LM Studio", "LM Studio.exe"),
        Path.Combine(programs, "LM Studio", "LM Studio.exe"),
      },
      _ => Array.Empty<string>(),
    };
    string exe = local == "" ? null : programs_.FirstOrDefault(File.Exists);
    if (kind == "koboldcpp" && home != "") {
      exe = new[] { "Downloads", "Desktop", "Documents" }
        .Select(d => Path.Combine(home, d))
        .Where(Directory.Exists)
        .SelectMany(d => {
          try {
            return Directory.GetFiles(d, "koboldcpp*.exe");
          } catch {
            return Array.Empty<string>();
          }
        })
        .FirstOrDefault();
    }
    string page = kind switch {
      "ollama" => OllamaPage,
      "lmstudio" => LmStudioPage,
      _ => KoboldPage,
    };
    if (up && (who == kind || who == "")) {
      found.Add(new(kind, name, Found.Ready, null, url, exe, $"Running at {url}.", null));
    } else if (exe != null) {
      found.Add(
        new(
          kind,
          name,
          Found.Installed,
          Path.GetDirectoryName(exe),
          url,
          exe,
          kind == "lmstudio"
            ? "Installed, but its server is not running. Start it, then turn on the "
              + "server in LM Studio's Developer tab."
            : "Installed, but not running.",
          null
        )
      );
    } else {
      found.Add(
        new(
          kind,
          name,
          Found.NotFound,
          null,
          url,
          null,
          kind == "koboldcpp"
            ? "Not found in Downloads, Desktop or Documents. If you have it "
              + "elsewhere, start it and use \"Add a server\" below."
            : "Not found.",
          page
        )
      );
    }
  }

  public static async Task<string> Start(Candidate c, CancellationToken cancel) {
    if (c.Program == null || !File.Exists(c.Program)) {
      return "The program was not found any more.";
    }
    try {
      if (c.Kind == "lmstudio") {
        string lms = Path.Combine(Env("USERPROFILE"), ".lmstudio", "bin", "lms.exe");
        if (File.Exists(lms)) {
          Process.Start(
            new ProcessStartInfo(lms, "server start") {
              UseShellExecute = false,
              CreateNoWindow = true,
            }
          );
        } else {
          Process.Start(new ProcessStartInfo(c.Program) { UseShellExecute = true });
          return "LM Studio is open. Turn on the server in its Developer tab, load a "
            + "model, then press Scan again.";
        }
      } else if (c.Kind == "ollama") {
        Process.Start(
          new ProcessStartInfo(
            c.Program,
            c.Program.EndsWith("ollama.exe", StringComparison.OrdinalIgnoreCase) ? "serve" : ""
          ) {
            UseShellExecute = false,
            CreateNoWindow = true,
          }
        );
      } else {
        return "Start KoboldCpp yourself and load a model, then press Scan again.";
      }
    } catch (Exception e)
      when (e is System.ComponentModel.Win32Exception or InvalidOperationException) {
      return "Could not start it: " + e.Message;
    }
    for (int i = 0; i < 30; i++) {
      cancel.ThrowIfCancellationRequested();
      if ((await Probe(c.Url, cancel)).Up) {
        return null;
      }
      await Task.Delay(1000, cancel);
    }
    return "It did not answer within 30 seconds. Open it yourself, then press " + "Scan again.";
  }

  public static string NormalizeUrl(string text) {
    string t = (text ?? "").Trim().TrimEnd('/');
    if (t == "" || t.EndsWith(':')) {
      return null;
    }
    if (!t.Contains("://")) {
      t = "http://" + t;
    }
    if (t.EndsWith("/v1")) {
      t = t[..^3];
    }
    return
      Uri.TryCreate(t, UriKind.Absolute, out var u)
      && u.Scheme is "http" or "https"
      && u.Host != ""
      ? t
      : null;
  }

  static string Env(string name) => Environment.GetEnvironmentVariable(name) ?? "";
}
