using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace CruxDesk;

public record Release(Version Version, string Url, long Size, string Sha256, string Page);

public static class Updater {
  public const string Script = """
    param([int]$AppPid, [string]$From, [string]$To, [switch]$NoStart)
    $ErrorActionPreference = 'Stop'
    $backup = "$From-previous"
    try {
        Wait-Process -Id $AppPid -Timeout 60 -ErrorAction SilentlyContinue
        if (Get-Process -Id $AppPid -ErrorAction SilentlyContinue) { $NoStart = $true; throw 'The app did not close.' }
        $engine = { Get-Process llama-server -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$To\*" } }
        for ($i = 0; (& $engine) -and $i -lt 30; $i++) { Start-Sleep 1 }
        if (& $engine) { throw 'The engine did not stop.' }
        if (Test-Path $backup) { Remove-Item $backup -Recurse -Force }
        New-Item -ItemType Directory $backup | Out-Null
        Get-ChildItem $To -Exclude data | Copy-Item -Destination $backup -Recurse -Force
        try { Get-ChildItem $From -Exclude data | Copy-Item -Destination $To -Recurse -Force }
        catch { Get-ChildItem $backup | Copy-Item -Destination $To -Recurse -Force; throw }
        Remove-Item $From, $backup -Recurse -Force -ErrorAction SilentlyContinue
    } catch {
        New-Item -ItemType Directory -Force "$To\data" | Out-Null
        "$(Get-Date -Format s) Update failed: $_" | Add-Content "$To\data\crash.log"
    }
    if (-not $NoStart) { Start-Process "$To\CruxDesk.exe" -WorkingDirectory $To }
    """;
  const string _repo = "elijahbaptiste/Crux";
  const string _asset = "CruxDesk.zip";
  const string _prefix = "cruxdesk-v";

  public static Version Current { get; } = Trim(typeof(Updater).Assembly.GetName().Version);

  public static Release Pick(string json, Version current) =>
    JsonNode
      .Parse(json)
      .AsArray()
      .Where(r => !(bool)r["draft"] && !(bool)r["prerelease"])
      .Select(r => {
        string tag = (string)r["tag_name"];
        var file = r["assets"].AsArray().FirstOrDefault(a => (string)a["name"] == _asset);
        if (
          file == null
          || !tag.StartsWith(_prefix)
          || !Version.TryParse(tag[_prefix.Length..], out var version)
        ) {
          return null;
        }
        string url = (string)file["browser_download_url"];
        string digest = (string)file["digest"];
        if (
          !url.StartsWith(
            $"https://github.com/{_repo}/releases/download/",
            StringComparison.OrdinalIgnoreCase
          )
          || digest?.StartsWith("sha256:") != true
        ) {
          return null;
        }
        return new Release(
          Trim(version),
          url,
          (long)file["size"],
          digest[7..],
          (string)r["html_url"]
        );
      })
      .Where(r => r != null && r.Version > current)
      .MaxBy(r => r.Version);

  public static async Task<Release> Check(CancellationToken cancel) {
    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CruxDesk");
    return Pick(
      await http.GetStringAsync(
        $"https://api.github.com/repos/{_repo}/releases?per_page=30",
        cancel
      ),
      Current
    );
  }

  public static bool CanInstall(string root, string exeFolder) =>
    string.Equals(
      Path.TrimEndingDirectorySeparator(root),
      Path.TrimEndingDirectorySeparator(exeFolder),
      StringComparison.OrdinalIgnoreCase
    )
    && File.Exists(Path.Combine(root, "CruxDesk.exe"))
    && Directory.GetFiles(root, "*.csproj").Length == 0;

  public static async Task<string> Fetch(
    Release r,
    Action<long> progress,
    CancellationToken cancel
  ) {
    string work = Path.Combine(Path.GetTempPath(), $"cruxdesk-update-{r.Version}");
    string zip = Path.Combine(work, _asset);
    await Models.Download(r.Url, zip, r.Size, r.Sha256, progress, cancel);
    using (var f = File.OpenRead(zip)) {
      if (
        !Convert
          .ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(f, cancel))
          .Equals(r.Sha256, StringComparison.OrdinalIgnoreCase)
      ) {
        throw new Exception(
          "The saved update does not match its checksum. Delete " + work + " and try again."
        );
      }
    }
    string unpacked = Path.Combine(work, "unpacked");
    if (Directory.Exists(unpacked)) {
      Directory.Delete(unpacked, true);
    }
    ZipFile.ExtractToDirectory(zip, unpacked);
    string app = Path.Combine(unpacked, "CruxDesk");
    return File.Exists(Path.Combine(app, "CruxDesk.exe"))
      ? app
      : throw new Exception("The download is not a CruxDesk build.");
  }

  public static void Install(string from, string to) {
    string script = Path.Combine(Path.GetDirectoryName(from), "apply.ps1");
    File.WriteAllText(script, Script);
    var info = new ProcessStartInfo("powershell.exe") {
      UseShellExecute = false,
      CreateNoWindow = true,
      WorkingDirectory = Path.GetTempPath(),
    };
    foreach (
      string a in new[] {
        "-NoProfile",
        "-ExecutionPolicy",
        "Bypass",
        "-File",
        script,
        "-AppPid",
        Environment.ProcessId.ToString(),
        "-From",
        from,
        "-To",
        to,
      }
    ) {
      info.ArgumentList.Add(a);
    }
    Process.Start(info);
  }

  static Version Trim(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}
