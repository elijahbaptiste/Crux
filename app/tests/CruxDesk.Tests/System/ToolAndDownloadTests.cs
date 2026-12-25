using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using CruxDesk;

namespace CruxDesk.Tests;

[Trait("Category", "System")]
public class ToolTests : IDisposable
{
    readonly TempDir tmp = new();
    readonly string root;
    readonly List<string> asked = new();
    bool allow;
    Tools Box => new(root, Path.Combine(tmp.Path, "audit.log"), (title, _) => { asked.Add(title); return allow; });
    public ToolTests() { root = tmp.Dir("allowed"); tmp.File(Path.Combine("allowed", "cats.txt"), "The cat sleeps on the radiator.\nSecond line"); tmp.File("secret.txt", "secret"); }
    public void Dispose() => tmp.Dispose();

    Task<(string Result, string Label, bool Denied)> Run(string name, object args) => Box.Run(name, JsonSerializer.Serialize(args), default);

    [Theory]
    [InlineData(@"..\secret.txt")] [InlineData(@"sub\..\..\secret.txt")] [InlineData(@"C:\Windows\win.ini")] [InlineData(@"\\server\share\x")]
    [InlineData("cats.txt:stream")] [InlineData("../secret.txt")] [InlineData("")]
    public async Task Paths_outside_the_folder_are_refused(string path)
    {
        foreach (var tool in new[] { "read_file", "list_dir" }) Assert.StartsWith("Error", (await Run(tool, new { path })).Result);
        allow = true;
        Assert.StartsWith("Error", (await Run("write_file", new { path, content = "x" })).Result);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_junction_cannot_lead_out_of_the_folder()
    {
        var outside = tmp.Dir("outside"); tmp.File(Path.Combine("outside", "o.txt"), "secret");
        var link = Path.Combine(root, "link");
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false });
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "could not make the junction");
        Assert.Contains("link", (await Run("read_file", new { path = @"link\o.txt" })).Result);
        Assert.DoesNotContain("secret", (await Run("search_files", new { path = ".", text = "secret" })).Result);
    }

    [Fact]
    public async Task Reading_inside_the_folder_does_not_ask()
    {
        Assert.Contains("radiator", (await Run("read_file", new { path = "cats.txt" })).Result);
        Assert.Equal("Second line", (await Run("read_file", new { path = "cats.txt", start_line = 2 })).Result);
        Assert.Contains("cats.txt", (await Run("list_dir", new { path = "." })).Result);
        Assert.Contains("cats.txt:1:", (await Run("search_files", new { path = ".", text = "RADIATOR" })).Result);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_refused_write_or_command_changes_nothing()
    {
        var write = await Run("write_file", new { path = "new.txt", content = "x" });
        var command = await Run("run_command", new { command = "New-Item made.txt" });
        Assert.True(write.Denied && command.Denied);
        Assert.Equal(2, asked.Count);
        Assert.False(File.Exists(Path.Combine(root, "new.txt"))); Assert.False(File.Exists(Path.Combine(root, "made.txt")));
    }

    [Fact]
    public async Task Allowed_actions_happen_and_are_logged()
    {
        allow = true;
        await Run("write_file", new { path = @"sub\new.txt", content = "hello" });
        Assert.Equal("hello", File.ReadAllText(Path.Combine(root, "sub", "new.txt")));
        var said = (await Run("run_command", new { command = "Write-Output (6*7)" })).Result;
        Assert.Contains("42", said); Assert.StartsWith("exit code 0", said);
        var log = File.ReadAllText(Path.Combine(tmp.Path, "audit.log"));
        Assert.Contains("write_file", log); Assert.Contains("run_command", log);
    }

    [Fact]
    public async Task A_command_is_stopped_after_30_seconds()
    {
        allow = true;
        var clock = Stopwatch.StartNew();
        var said = (await Run("run_command", new { command = "Start-Sleep 90" })).Result;
        Assert.Contains("stopped after 30 seconds", said);
        Assert.InRange(clock.Elapsed.TotalSeconds, 25, 60);
    }

    [Fact]
    public async Task Bad_calls_return_an_error_instead_of_failing()
    {
        Assert.StartsWith("Error", (await Run("format_disk", new { })).Result);
        Assert.StartsWith("Error", (await Box.Run("read_file", "{not json", default)).Result);
        Assert.StartsWith("Error", (await Run("run_command", new { command = " " })).Result);
    }

    [Fact]
    public void A_whole_drive_cannot_be_the_tools_folder()
    {
        Assert.ThrowsAny<Exception>(() => new Tools(@"C:\", "a.log", (_, _) => true));
        Assert.ThrowsAny<Exception>(() => new Tools(Path.Combine(tmp.Path, "missing"), "a.log", (_, _) => true));
    }
}

[Trait("Category", "System")]
public class DownloadAndUpdateTests : IDisposable
{
    readonly Rig rig = new();
    public void Dispose() => rig.Dispose();
    static readonly byte[] Blob = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
    static readonly string Hash = Convert.ToHexString(SHA256.HashData(Blob));

    [Theory]
    [InlineData("", 1000)] [InlineData("?norange", 1000)] [InlineData("", 0)] [InlineData("", 9000)]
    public async Task A_download_resumes_and_is_verified(string query, int already)
    {
        await rig.Ready();
        var target = Path.Combine(rig.Tmp.Path, "dl", "m.gguf");
        Directory.CreateDirectory(Path.GetDirectoryName(target));
        if (already > 0) File.WriteAllBytes(target + ".part", Enumerable.Range(0, already).Select(i => (byte)i).ToArray());
        await Models.Download($"http://127.0.0.1:{rig.V["port"]}/file{query}", target, Blob.Length, Hash, _ => { }, default);
        Assert.Equal(Blob, File.ReadAllBytes(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public async Task A_wrong_checksum_deletes_the_download()
    {
        await rig.Ready();
        var target = Path.Combine(rig.Tmp.Path, "m.gguf");
        await Assert.ThrowsAnyAsync<Exception>(() => Models.Download($"http://127.0.0.1:{rig.V["port"]}/file", target, Blob.Length, new string('0', 64), _ => { }, default));
        Assert.False(File.Exists(target)); Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public async Task An_update_is_unpacked_only_if_it_matches_and_is_a_CruxDesk_build()
    {
        var version = new Version(999, 1, Environment.ProcessId);
        var folder = Path.Combine(Path.GetTempPath(), $"cruxdesk-update-{version}");
        var zip = Path.Combine(Directory.CreateDirectory(folder).FullName, "CruxDesk.zip");
        try
        {
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) z.CreateEntry("CruxDesk/CruxDesk.exe");
            var release = new Release(version, "http://127.0.0.1:1/x", new FileInfo(zip).Length, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))), "p");
            Assert.True(File.Exists(Path.Combine(await Updater.Fetch(release, _ => { }, default), "CruxDesk.exe")));
            await Assert.ThrowsAnyAsync<Exception>(() => Updater.Fetch(release with { Sha256 = "00" }, _ => { }, default));
            File.Delete(zip);
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) z.CreateEntry("something/else.txt");
            var other = release with { Size = new FileInfo(zip).Length, Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))) };
            await Assert.ThrowsAnyAsync<Exception>(() => Updater.Fetch(other, _ => { }, default));
        }
        finally { Directory.Delete(folder, true); }
    }

    // Runs the real replace script on scratch folders.
    [Fact]
    public void The_update_script_keeps_data_and_rolls_back_when_it_fails()
    {
        var work = rig.Tmp.Dir("update");
        string Put(string relative, string text) => rig.Tmp.File(Path.Combine("update", relative), text);
        string Read(string relative) => File.ReadAllText(Path.Combine(work, relative));
        void Apply()
        {
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Put("apply.ps1", Updater.Script), "-AppPid", "999999", "-From", Path.Combine(work, "new"), "-To", Path.Combine(work, "app"), "-NoStart" }) info.ArgumentList.Add(a);
            using var p = Process.Start(info); Assert.True(p.WaitForExit(60000));
        }
        Put("app/a.txt", "old"); Put("app/z.txt", "old"); Put("app/data/chats.json", "mine");
        Put("new/a.txt", "new"); Put("new/z.txt", "new"); Put("new/data/chats.json", "theirs");
        Apply();
        Assert.False(Directory.Exists(Path.Combine(work, "new")));
        Assert.Equal("new", Read("app/a.txt")); Assert.Equal("mine", Read("app/data/chats.json"));
        Put("app/a.txt", "old"); Put("app/z.txt", "old"); Put("new/a.txt", "new"); Put("new/z.txt", "new");
        using (new FileStream(Path.Combine(work, "app/z.txt"), FileMode.Open, FileAccess.Read, FileShare.Read)) Apply(); // z cannot be overwritten
        Assert.Equal("old", Read("app/a.txt")); Assert.True(File.Exists(Path.Combine(work, "app/data/crash.log")));
        Assert.False(Updater.CanInstall(work, work + "\\bin"));
    }
}
