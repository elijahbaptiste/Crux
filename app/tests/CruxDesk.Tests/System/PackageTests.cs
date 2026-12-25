using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

[Trait("Category", "Package")]
public class PackageTests : IDisposable {
  readonly Rig _rig = new();

  public void Dispose() => _rig.Dispose();

  static string Setting(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
      ? value
      : throw new Exception($"Set {name} first. See 'Checks' in DEVELOPING.md.");

  static string Hash(string file) =>
    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

  string Unzip(string zip, string name) {
    string into = _rig.Tmp.Dir(name);
    ZipFile.ExtractToDirectory(zip, into);
    return Path.Combine(into, "CruxDesk");
  }

  static void Run(string program, params string[] args) {
    var info = new ProcessStartInfo(program) { UseShellExecute = false };
    foreach (string a in args) {
      info.ArgumentList.Add(a);
    }
    using var p = Process.Start(info);
    if (!p.WaitForExit(180_000)) {
      p.Kill(true);
      Assert.Fail($"{program} did not finish");
    }
    Assert.Equal(0, p.ExitCode);
  }

  static void PowerShell(string script, params string[] args) =>
    Run(
      "powershell.exe",
      new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(args).ToArray()
    );

  [Fact]
  public void The_zip_matches_its_checksum_and_holds_everything_it_needs() {
    string zip = Setting("CRUXDESK_PACKAGE");
    Assert.Equal(
      $"{Hash(zip)}  {Path.GetFileName(zip)}",
      File.ReadAllText(zip + ".sha256").Trim()
    );
    string app = Unzip(zip, "contents");
    foreach (
      string file in new[] {
        "CruxDesk.exe",
        "coreclr.dll",
        "engine/llama-server.exe",
        "engine/vcruntime140.dll",
        "engine/vcruntime140_1.dll",
        "engine/msvcp140.dll",
        "engine/vcomp140.dll",
        "install.ps1",
        "SETUP.md",
        "LICENSE",
        "THIRD-PARTY-NOTICES.txt",
      }
    ) {
      Assert.True(File.Exists(Path.Combine(app, file)), $"the zip has no {file}");
    }
    Assert.False(Directory.Exists(Path.Combine(app, "data")), "the zip carries a data folder");
    bool testOnly = Path.GetFileName(zip).Contains("TEST-ONLY");
    Assert.Equal(testOnly, File.Exists(Path.Combine(app, "TEST-ONLY.txt")));
    Assert.Equal(
      testOnly,
      File.Exists(Path.Combine(app, "engine", "llama-server.runtimeconfig.json"))
    );
  }

  [Fact]
  public void The_app_from_the_zip_starts_and_passes_the_window_test() {
    string exe = Path.Combine(Unzip(Setting("CRUXDESK_PACKAGE"), "start"), "CruxDesk.exe");
    Environment.SetEnvironmentVariable("CRUXDESK_DATA", _rig.Tmp.Dir("start-data"));
    string picture = Path.Combine(_rig.Tmp.Path, "start.png");
    Run(exe, "--screenshot", picture);
    Assert.True(File.Exists(picture), "no picture was saved");
    string report = Path.Combine(_rig.Tmp.Path, "ui.txt");
    Run(exe, "--uitest", _rig.EngineDir, report);
    Assert.DoesNotContain(File.ReadAllLines(report), line => line.StartsWith("FAIL"));
  }

  [Fact]
  public async Task An_installed_older_copy_updates_to_this_zip() {
    string zip = Setting("CRUXDESK_PACKAGE");
    var version = Version.Parse(Setting("CRUXDESK_PACKAGE_VERSION"));
    string old = Unzip(Setting("CRUXDESK_OLD_PACKAGE"), "old");
    string installed = Path.Combine(_rig.Tmp.Path, "installed");
    PowerShell(
      Path.Combine(old, "install.ps1"),
      "-To",
      installed,
      "-StartMenu",
      _rig.Tmp.Dir("menu")
    );
    string chats = _rig.Tmp.File(Path.Combine("installed", "data", "chats.json"), "[]");
    Assert.True(Updater.CanInstall(installed, installed));

    var release = Updater.Pick(AsPublished(zip, version), new Version(0, 0, 0));
    Assert.NotNull(release);
    Assert.Equal(version, release.Version);

    string work = Path.Combine(Path.GetTempPath(), $"cruxdesk-update-{version}");
    if (Directory.Exists(work)) {
      Directory.Delete(work, true);
    }
    int port = Make.FreePort();
    using var server = new HttpListener();
    server.Prefixes.Add($"http://localhost:{port}/");
    server.Start();
    var serving = Serve(server, zip);
    string from = await Updater.Fetch(
      release with {
        Url = $"http://localhost:{port}/CruxDesk.zip",
      },
      _ => { },
      default
    );
    await serving;

    string script = _rig.Tmp.File("apply.ps1", Updater.Script);
    PowerShell(script, "-AppPid", "999999", "-From", from, "-To", installed, "-NoStart");
    Assert.False(File.Exists(Path.Combine(installed, "data", "crash.log")));
    Assert.Equal("[]", File.ReadAllText(chats));
    var built = FileVersionInfo.GetVersionInfo(Path.Combine(installed, "CruxDesk.dll"));
    Assert.Equal($"{version}.0", built.FileVersion);
    Environment.SetEnvironmentVariable("CRUXDESK_DATA", _rig.Tmp.Dir("after-data"));
    string picture = Path.Combine(_rig.Tmp.Path, "after.png");
    Run(Path.Combine(installed, "CruxDesk.exe"), "--screenshot", picture);
    Assert.True(File.Exists(picture), "the updated app saved no picture");
  }

  static async Task Serve(HttpListener server, string file) {
    var context = await server.GetContextAsync();
    byte[] bytes = File.ReadAllBytes(file);
    context.Response.ContentLength64 = bytes.Length;
    await context.Response.OutputStream.WriteAsync(bytes);
    context.Response.Close();
  }

  static string AsPublished(string zip, Version version) {
    string tag = $"cruxdesk-v{version}";
    string repo = "https://github.com/elijahbaptiste/Crux/releases";
    var asset = new JsonObject {
      ["name"] = "CruxDesk.zip",
      ["size"] = new FileInfo(zip).Length,
      ["digest"] = "sha256:" + Hash(zip),
      ["browser_download_url"] = $"{repo}/download/{tag}/CruxDesk.zip",
    };
    var release = new JsonObject {
      ["tag_name"] = tag,
      ["draft"] = false,
      ["prerelease"] = false,
      ["html_url"] = $"{repo}/tag/{tag}",
      ["assets"] = new JsonArray(asset),
    };
    return new JsonArray(release).ToJsonString();
  }
}
