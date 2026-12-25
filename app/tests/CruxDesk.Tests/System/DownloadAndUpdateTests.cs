using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace CruxDesk.Tests;

[Trait("Category", "System")]
public class DownloadAndUpdateTests : IDisposable {
  readonly Rig _rig = new();
  static readonly byte[] _blob = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
  static readonly string _hash = Convert.ToHexString(SHA256.HashData(_blob));

  public void Dispose() => _rig.Dispose();

  [Theory]
  [InlineData("", 1000)]
  [InlineData("?norange", 1000)]
  [InlineData("", 0)]
  [InlineData("", 9000)]
  public async Task A_download_resumes_and_is_verified(string query, int already) {
    await _rig.Ready();
    string target = Path.Combine(_rig.Tmp.Path, "dl", "m.gguf");
    Directory.CreateDirectory(Path.GetDirectoryName(target));
    if (already > 0) {
      File.WriteAllBytes(
        target + ".part",
        Enumerable.Range(0, already).Select(i => (byte)i).ToArray()
      );
    }
    await Models.Download(
      $"http://127.0.0.1:{_rig.V["port"]}/file{query}",
      target,
      _blob.Length,
      _hash,
      _ => { },
      default
    );
    Assert.Equal(_blob, File.ReadAllBytes(target));
    Assert.False(File.Exists(target + ".part"));
  }

  [Fact]
  public async Task A_wrong_checksum_deletes_the_download() {
    await _rig.Ready();
    string target = Path.Combine(_rig.Tmp.Path, "m.gguf");
    await Assert.ThrowsAnyAsync<Exception>(() =>
      Models.Download(
        $"http://127.0.0.1:{_rig.V["port"]}/file",
        target,
        _blob.Length,
        new string('0', 64),
        _ => { },
        default
      )
    );
    Assert.False(File.Exists(target));
    Assert.False(File.Exists(target + ".part"));
  }

  [Fact]
  public async Task An_update_is_unpacked_only_if_it_matches_and_is_a_CruxDesk_build() {
    var version = new Version(999, 1, Environment.ProcessId);
    string folder = Path.Combine(Path.GetTempPath(), $"cruxdesk-update-{version}");
    string zip = Path.Combine(Directory.CreateDirectory(folder).FullName, "CruxDesk.zip");
    try {
      using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) {
        z.CreateEntry("CruxDesk/CruxDesk.exe");
      }
      var release = new Release(
        version,
        "http://127.0.0.1:1/x",
        new FileInfo(zip).Length,
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))),
        "p"
      );
      Assert.True(
        File.Exists(Path.Combine(await Updater.Fetch(release, _ => { }, default), "CruxDesk.exe"))
      );
      await Assert.ThrowsAnyAsync<Exception>(() =>
        Updater.Fetch(release with { Sha256 = "00" }, _ => { }, default)
      );
      File.Delete(zip);
      using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) {
        z.CreateEntry("something/else.txt");
      }
      var other = release with {
        Size = new FileInfo(zip).Length,
        Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))),
      };
      await Assert.ThrowsAnyAsync<Exception>(() => Updater.Fetch(other, _ => { }, default));
    } finally {
      Directory.Delete(folder, true);
    }
  }

  [Fact]
  public void The_update_script_keeps_data_and_rolls_back_when_it_fails() {
    string work = _rig.Tmp.Dir("update");
    string Put(string relative, string text) =>
      _rig.Tmp.File(Path.Combine("update", relative), text);
    string Read(string relative) => File.ReadAllText(Path.Combine(work, relative));
    void Apply() {
      var info = new ProcessStartInfo("powershell.exe") {
        UseShellExecute = false,
        CreateNoWindow = true,
      };
      foreach (
        string a in new[] {
          "-NoProfile",
          "-ExecutionPolicy",
          "Bypass",
          "-File",
          Put("apply.ps1", Updater.Script),
          "-AppPid",
          "999999",
          "-From",
          Path.Combine(work, "new"),
          "-To",
          Path.Combine(work, "app"),
          "-NoStart",
        }
      ) {
        info.ArgumentList.Add(a);
      }
      using var p = Process.Start(info);
      Assert.True(p.WaitForExit(60000));
    }
    Put("app/a.txt", "old");
    Put("app/z.txt", "old");
    Put("app/data/chats.json", "mine");
    Put("new/a.txt", "new");
    Put("new/z.txt", "new");
    Put("new/data/chats.json", "theirs");
    Apply();
    Assert.False(Directory.Exists(Path.Combine(work, "new")));
    Assert.Equal("new", Read("app/a.txt"));
    Assert.Equal("mine", Read("app/data/chats.json"));
    Put("app/a.txt", "old");
    Put("app/z.txt", "old");
    Put("new/a.txt", "new");
    Put("new/z.txt", "new");
    using (
      new FileStream(
        Path.Combine(work, "app/z.txt"),
        FileMode.Open,
        FileAccess.Read,
        FileShare.Read
      )
    ) {
      Apply();
    }
    Assert.Equal("old", Read("app/a.txt"));
    Assert.True(File.Exists(Path.Combine(work, "app/data/crash.log")));
    Assert.False(Updater.CanInstall(work, work + "\\bin"));
  }
}
