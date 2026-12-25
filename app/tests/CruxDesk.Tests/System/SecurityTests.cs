using System.IO.Compression;
using System.Text.RegularExpressions;

namespace CruxDesk.Tests;

[Trait("Category", "Security")]
public class SecurityTests : IDisposable {
  readonly TempDir _tmp = new();

  public void Dispose() => _tmp.Dispose();

  [Fact]
  public void The_engine_listens_only_to_this_PC_unless_asked() {
    var (args, _) = Settings.Command(Make.Values(), "slots");
    Assert.Equal("127.0.0.1", args[args.IndexOf("--host") + 1]);
  }

  [Theory]
  [InlineData("a/b", "../../evil.exe")]
  [InlineData("a/b", "..\\evil.exe")]
  [InlineData("..", "evil.exe")]
  [InlineData("a/b", "c:\\evil.exe")]
  public void A_download_name_cannot_leave_the_models_folder(string repo, string file) =>
    Assert.ThrowsAny<Exception>(() => Models.Target(_tmp.Path, repo, file));

  [Theory]
  [InlineData("..\\secret.txt")]
  [InlineData("../secret.txt")]
  [InlineData("C:\\Windows\\win.ini")]
  [InlineData("\\\\server\\share\\x")]
  [InlineData("a.txt:hidden")]
  public void File_tools_stay_inside_the_allowed_folder(string path) {
    var tools = new Tools(_tmp.Dir("allowed"), _tmp.File("audit.log"), (_, _) => false);
    Assert.ThrowsAny<Exception>(() => tools.Safe(path));
  }

  [Fact]
  public void An_update_archive_cannot_write_outside_its_folder() {
    string zip = Path.Combine(_tmp.Path, "bad.zip");
    using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) {
      z.CreateEntry("../escaped.txt");
    }
    Assert.ThrowsAny<Exception>(() => ZipFile.ExtractToDirectory(zip, _tmp.Dir("out")));
    Assert.False(File.Exists(Path.Combine(_tmp.Path, "escaped.txt")));
  }

  [Fact]
  public void No_key_or_token_is_stored_in_the_source() {
    var secret = new Regex(
      "ghp_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{60}|hf_[A-Za-z0-9]{34}|sk-[A-Za-z0-9_-]{40}"
        + "|AKIA[0-9A-Z]{16}|BEGIN [A-Z ]*PRIVATE KEY-----"
    );
    var found = Directory
      .EnumerateFiles(Make.AppFolder, "*", SearchOption.AllDirectories)
      .Where(f => Regex.IsMatch(f, @"\.(cs|xaml|json|ps1|csproj|md|txt)$"))
      .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]"))
      .Where(f => secret.IsMatch(File.ReadAllText(f)))
      .ToList();
    Assert.Empty(found);
  }
}
