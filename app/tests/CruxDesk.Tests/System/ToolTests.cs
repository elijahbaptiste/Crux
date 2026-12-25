using System.Diagnostics;
using System.Text.Json;

namespace CruxDesk.Tests;

[Trait("Category", "System")]
public class ToolTests : IDisposable {
  readonly TempDir _tmp = new();
  readonly string _root;
  readonly List<string> _asked = new();

  bool _allow;

  Tools _box => new(_root, Path.Combine(_tmp.Path, "audit.log"), (title, _) => {
      _asked.Add(title);
      return _allow;
    });

  public ToolTests() {
    _root = _tmp.Dir("allowed");
    _tmp.File(
      Path.Combine("allowed", "cats.txt"),
      "The cat sleeps on the radiator.\nSecond line"
    );
    _tmp.File("secret.txt", "secret");
  }

  public void Dispose() => _tmp.Dispose();

  [Theory]
  [InlineData(@"..\secret.txt")]
  [InlineData(@"sub\..\..\secret.txt")]
  [InlineData(@"C:\Windows\win.ini")]
  [InlineData(@"\\server\share\x")]
  [InlineData("cats.txt:stream")]
  [InlineData("../secret.txt")]
  [InlineData("")]
  public async Task Paths_outside_the_folder_are_refused(string path) {
    foreach (string tool in new[] { "read_file", "list_dir" }) {
      Assert.StartsWith("Error", (await Run(tool, new { path })).Result);
    }
    _allow = true;
    Assert.StartsWith("Error", (await Run("write_file", new { path, content = "x" })).Result);
    Assert.Empty(_asked);
  }

  [Fact]
  public async Task A_junction_cannot_lead_out_of_the_folder() {
    string outside = _tmp.Dir("outside");
    _tmp.File(Path.Combine("outside", "o.txt"), "secret");
    string link = Path.Combine(_root, "link");
    using var p = Process.Start(
      new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") {
        CreateNoWindow = true,
        UseShellExecute = false,
      }
    );
    p.WaitForExit();
    Assert.True(Directory.Exists(link), "could not make the junction");
    Assert.Contains("link", (await Run("read_file", new { path = @"link\o.txt" })).Result);
    Assert.DoesNotContain(
      "secret",
      (await Run("search_files", new { path = ".", text = "secret" })).Result
    );
  }

  [Fact]
  public async Task Reading_inside_the_folder_does_not_ask() {
    Assert.Contains("radiator", (await Run("read_file", new { path = "cats.txt" })).Result);
    Assert.Equal(
      "Second line",
      (await Run("read_file", new { path = "cats.txt", start_line = 2 })).Result
    );
    Assert.Contains("cats.txt", (await Run("list_dir", new { path = "." })).Result);
    Assert.Contains(
      "cats.txt:1:",
      (await Run("search_files", new { path = ".", text = "RADIATOR" })).Result
    );
    Assert.Empty(_asked);
  }

  [Fact]
  public async Task A_refused_write_or_command_changes_nothing() {
    var write = await Run("write_file", new { path = "new.txt", content = "x" });
    var command = await Run("run_command", new { command = "New-Item made.txt" });
    Assert.True(write.Denied && command.Denied);
    Assert.Equal(2, _asked.Count);
    Assert.False(File.Exists(Path.Combine(_root, "new.txt")));
    Assert.False(File.Exists(Path.Combine(_root, "made.txt")));
  }

  [Fact]
  public async Task Allowed_actions_happen_and_are_logged() {
    _allow = true;
    await Run("write_file", new { path = @"sub\new.txt", content = "hello" });
    Assert.Equal("hello", File.ReadAllText(Path.Combine(_root, "sub", "new.txt")));
    string said = (await Run("run_command", new { command = "Write-Output (6*7)" })).Result;
    Assert.Contains("42", said);
    Assert.StartsWith("exit code 0", said);
    string log = File.ReadAllText(Path.Combine(_tmp.Path, "audit.log"));
    Assert.Contains("write_file", log);
    Assert.Contains("run_command", log);
  }

  [Fact]
  public async Task A_command_is_stopped_after_30_seconds() {
    _allow = true;
    var clock = Stopwatch.StartNew();
    string said = (await Run("run_command", new { command = "Start-Sleep 90" })).Result;
    Assert.Contains("stopped after 30 seconds", said);
    Assert.InRange(clock.Elapsed.TotalSeconds, 25, 60);
  }

  [Fact]
  public async Task Bad_calls_return_an_error_instead_of_failing() {
    Assert.StartsWith("Error", (await Run("format_disk", new { })).Result);
    Assert.StartsWith("Error", (await _box.Run("read_file", "{not json", default)).Result);
    Assert.StartsWith("Error", (await Run("run_command", new { command = " " })).Result);
  }

  [Fact]
  public void A_whole_drive_cannot_be_the_tools_folder() {
    Assert.ThrowsAny<Exception>(() => new Tools(@"C:\", "a.log", (_, _) => true));
    Assert.ThrowsAny<Exception>(() =>
      new Tools(Path.Combine(_tmp.Path, "missing"), "a.log", (_, _) => true)
    );
  }

  Task<(string Result, string Label, bool Denied)> Run(string name, object args) =>
    _box.Run(name, JsonSerializer.Serialize(args), default);
}
