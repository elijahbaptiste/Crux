using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using CruxDesk;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class ProfileTests
{
    public static IEnumerable<object[]> Private => Settings.All.Where(s => !ProfileFile.Shareable(s)).Select(s => new object[] { s.Key });

    static string Shared(string key, string value) => JsonSerializer.Serialize(new { cruxdeskProfile = 1, name = "x", values = new Dictionary<string, string> { [key] = value } });

    [Theory, MemberData(nameof(Private))]
    public void A_file_from_someone_else_cannot_set(string key)
    {
        var mine = Settings.Defaults();
        var s = Settings.All.Single(x => x.Key == key);
        var hostile = s.Kind == Kind.Bool ? "true" : s.Kind == Kind.Choice ? s.Choices.Last(c => c != "") : "7777";
        if (hostile == mine[key]) hostile = s.Kind == Kind.Bool ? "false" : s.Kind == Kind.Choice ? s.Choices.First() : "8888";
        Assert.Equal(mine[key], ProfileFile.Import(Shared(key, hostile), mine).Values[key]);
    }

    [Theory]
    [InlineData("engineKind")] [InlineData("serverUrl")] [InlineData("remoteModel")] [InlineData("engineDir")] [InlineData("model")] [InlineData("extraArgs")]
    [InlineData("extraEnv")] [InlineData("tools")] [InlineData("toolsFolder")] [InlineData("apiLan")] [InlineData("apiKey")] [InlineData("system")]
    [InlineData("killRun")] [InlineData("allowBigCtx")] [InlineData("hsOn")] [InlineData("hsPreload")]
    public void Sensitive_settings_are_never_shared(string key) => Assert.False(ProfileFile.Shareable(Settings.All.Single(s => s.Key == key)));

    [Fact]
    public void Export_then_import_keeps_shared_values_and_leaves_out_private_ones()
    {
        var mine = Make.Values(("ubatch", "512"), ("engineDir", @"C:\secret-folder"), ("apiKey", "secret-key-123"));
        var text = ProfileFile.Export("n", mine);
        Assert.DoesNotContain("secret", text);
        var (name, back) = ProfileFile.Import(text, Settings.Defaults());
        Assert.Equal("n", name); Assert.Equal("512", back["ubatch"]);
    }

    [Theory]
    [InlineData("{}")] [InlineData("[]")] [InlineData("not json")] [InlineData("{\"cruxdeskProfile\":1}")]
    public void Anything_else_is_refused(string text) => Assert.ThrowsAny<Exception>(() => ProfileFile.Import(text, Settings.Defaults()));

    [Fact]
    public void An_invalid_value_refuses_the_whole_file() => Assert.ThrowsAny<Exception>(() => ProfileFile.Import(Shared("ctx", "0"), Settings.Defaults()));

    [Fact]
    public void Long_chats_are_cut_at_a_user_turn()
    {
        var talk = Enumerable.Range(0, 10).Select(i => new Msg { Role = i % 2 == 0 ? "user" : "assistant", Content = "turn " + i }).ToList();
        Assert.Equal(6, SmartContext.Cut(talk));
        Assert.Equal(0, SmartContext.Cut(talk.Take(3).ToList()));
        var chat = new Chat { Messages = talk, Summarized = 6 };
        Assert.Equal(0, SmartContext.Skip(chat, false)); Assert.Equal(6, SmartContext.Skip(chat, true));
    }
}

[Trait("Category", "Regression")]
public class TextAndFileTests
{
    [Fact]
    public void Compression_removes_padding_and_repeats()
    {
        var line = "This sentence is repeated and is longer than forty characters.";
        Assert.Equal($"Title here\n\n{line}\nx\n", Compressor.Compress($"**Title**  here\n\n\n\n---\n{line}\nx\n{line}\n"));
        Assert.Equal("a\nb\n", Compressor.Compress("<!-- hidden -->a\r\nb\r\nb\r\n"));
    }

    static string Zip(TempDir tmp, string name, params (string Entry, string Xml)[] parts)
    {
        var path = Path.Combine(tmp.Path, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, xml) in parts) { using var w = new StreamWriter(zip.CreateEntry(entry).Open()); w.Write(xml); }
        return path;
    }

    [Fact]
    public void Text_is_read_from_Office_files()
    {
        using var tmp = new TempDir();
        Assert.Equal("Hello Word", Docs.Extract(Zip(tmp, "a.docx", ("word/document.xml", "<d><p><t>Hello </t><t>Word</t></p></d>"))));
        var slides = Docs.Extract(Zip(tmp, "a.pptx", ("ppt/slides/slide2.xml", "<d><p><t>second</t></p></d>"), ("ppt/slides/slide1.xml", "<d><p><t>first</t></p></d>")));
        Assert.True(slides.IndexOf("first") < slides.IndexOf("second"));
        var sheet = Docs.Extract(Zip(tmp, "a.xlsx", ("xl/sharedStrings.xml", "<s><si><t>name</t></si></s>"),
            ("xl/worksheets/sheet1.xml", "<w><row><c t=\"s\"><v>0</v></c><c><v>42</v></c></row></w>")));
        Assert.Contains("name\t42", sheet);
    }

    [Fact]
    public void Unsupported_and_binary_files_are_refused()
    {
        using var tmp = new TempDir();
        Assert.ThrowsAny<Exception>(() => Docs.Extract(tmp.File("a.exe", "text")));
        Assert.ThrowsAny<Exception>(() => Docs.Extract(tmp.File("a.txt", "a\0b")));
    }

    [Fact]
    public void Folder_search_finds_the_matching_file_and_caps_the_count()
    {
        using var tmp = new TempDir();
        tmp.File("cats.txt", "The cat sleeps on the warm radiator."); tmp.File("tax.txt", "Quarterly tax forms are due in April."); tmp.File("skip.bin", "tax forms");
        var hit = Docs.Search(tmp.Path, "when are tax forms due", 5);
        Assert.Equal("tax.txt", hit[0].Name); Assert.DoesNotContain(hit, h => h.Name == "skip.bin");
        Assert.Empty(Docs.Search(tmp.Path, "zebra", 5)); Assert.Empty(Docs.Search(tmp.Path, "", 5));
    }

    [Fact]
    public void Split_models_are_grouped_and_incomplete_ones_hidden()
    {
        var found = Models.Group(new[] { new ModelFile("m-00002-of-00002.gguf", 2, null), new ModelFile("m-00001-of-00002.gguf", 1, null),
            new ModelFile("half-00001-of-00003.gguf", 1, null), new ModelFile("readme.md", 1, null), new ModelFile("one.GGUF", 4, null) });
        Assert.Equal(2, found.Count);
        var split = found.Single(m => m.Files.Count == 2);
        Assert.Equal(3, split.Size); Assert.Contains("00001", split.Files[0].Path);
    }

    [Theory]
    [InlineData(5, "Fits")] [InlineData(12, "Needs part")] [InlineData(23, "Very tight")] [InlineData(40, "Too big")]
    public void Fit_estimate(long gib, string starts) => Assert.StartsWith(starts, Models.Fit(gib << 30, 16));

    [Theory]
    [InlineData("../x.gguf")] [InlineData("a/../../x.gguf")] [InlineData("C:\\x.gguf")] [InlineData("a//b.gguf")] [InlineData("..\\x.gguf")]
    public void Download_names_from_the_internet_stay_in_the_folder(string name) => Assert.ThrowsAny<Exception>(() => Models.Target(@"D:\models", "org/repo", name));

    [Fact]
    public void Snapshot_lookup_resumes_before_an_edit_and_pruning_touches_only_its_own_files()
    {
        using var tmp = new TempDir();
        var tokens = Enumerable.Range(0, 100).ToList();
        tmp.File(Snapshots.Name("id", tokens, 64));
        var edited = new List<int>(tokens) { [80] = -1 };
        Assert.Equal(64, Snapshots.Best(tmp.Path, "id", edited));
        Assert.Equal(0, Snapshots.Best(tmp.Path, "other", edited));
        Assert.Equal(0, Snapshots.Best(Path.Combine(tmp.Path, "none"), "id", edited));
        var mine = tmp.File("keep-me.bin");
        Snapshots.Prune(tmp.Path, 0);
        Assert.Equal(new[] { mine }, Directory.GetFiles(tmp.Path));
    }

    [Fact]
    public void Saved_data_survives_and_a_broken_file_is_kept_aside()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "sub", "chats.json");
        Assert.Empty(Store.Load<List<Chat>>(path));
        Store.Save(path, new List<Chat> { new() { Title = "one" } });
        Assert.Equal("one", Store.Load<List<Chat>>(path).Single().Title);
        Assert.False(File.Exists(path + ".tmp"));
        File.WriteAllText(path, "{broken");
        Assert.Empty(Store.Load<List<Chat>>(path));
        Assert.Equal("{broken", File.ReadAllText(path + ".broken"));
    }

    static string Release(string tag, string url, string digest, bool draft = false, bool pre = false) =>
        JsonSerializer.Serialize(new { tag_name = tag, draft, prerelease = pre, html_url = "p", assets = new[] { new { name = "CruxDesk.zip", size = 5, browser_download_url = url, digest } } });
    const string Good = "https://github.com/elijahbaptiste/cruxvk/releases/download/x/CruxDesk.zip";

    [Fact]
    public void Updates_come_only_from_real_releases_of_this_project_with_a_checksum()
    {
        var list = "[" + string.Join(",", Release("cruxdesk-v0.2.0", Good, "sha256:ab"), Release("cruxdesk-v0.10.0", Good, "sha256:ab"),
            Release("cruxdesk-v9.0.0", Good, "sha256:ab", draft: true), Release("cruxdesk-v9.1.0", Good, "sha256:ab", pre: true),
            Release("cruxdesk-v8.0.0", "https://example.com/CruxDesk.zip", "sha256:ab"), Release("cruxdesk-v7.0.0", Good, null),
            Release("engine-v6.0.0", Good, "sha256:ab")) + "]";
        Assert.Equal(new Version(0, 10, 0), Updater.Pick(list, new Version(0, 1, 0)).Version);
        Assert.Null(Updater.Pick(list, new Version(0, 10, 0)));
        Assert.Null(Updater.Pick("[]", new Version(0, 1, 0)));
    }

    [Fact]
    public void Quantize_arguments_and_layer_rules()
    {
        Assert.Equal(2, Quantizer.Rules("attn_v=q8_0\r\n\n ffn_up.*=q6_k").Count);
        Assert.ThrowsAny<Exception>(() => Quantizer.Rules("attn_v q8_0"));
        Assert.Equal("--imatrix m.dat --tensor-type a=q8_0 s.gguf o.gguf Q4_K_M", string.Join(" ", Quantizer.Args("s.gguf", "o.gguf", "Q4_K_M", "m.dat", new[] { "a=q8_0" }, false)));
        Assert.Equal("--dry-run s.gguf Q8_0", string.Join(" ", Quantizer.Args("s.gguf", null, "Q8_0", "", Array.Empty<string>(), true)));
        Assert.ThrowsAny<Exception>(() => Quantizer.ChatText(new[] { new Chat() }));
        Assert.Contains("aaaa", Quantizer.ChatText(new[] { new Chat { Messages = { new Msg { Content = new string('a', 20_000) } } } }));
    }

    [Fact]
    public void Quality_guard_reports_a_lost_answer()
    {
        List<Answer> All(bool pass) => Quality.Cases.Select(c => new Answer(pass ? c.Expect : "no", pass, 1, 1, 1)).ToList();
        Assert.True(Quality.Compare(All(true), All(true)).Ok);
        Assert.False(Quality.Compare(All(false), All(true)).Ok);
        Assert.True(Quality.Compare(All(false), All(false)).Ok); // no worse than the reference
        Assert.False(Quality.Compare(All(false), null).Ok);
    }

    [Fact]
    public void Stalls_are_counted_but_not_the_wait_for_the_first_word()
    {
        var meter = new Meter(); meter.Begin(0);
        foreach (var at in new[] { 3.0, 3.1, 4.5, 4.6 }) meter.Piece(at);
        meter.End(5, 3, 9);
        var reply = meter.Replies.Single();
        Assert.Equal(1, reply.Stalls); Assert.Equal(1.4, reply.LongestStall, 3); Assert.Equal(5, reply.Seconds);
        meter.Begin(10); meter.End(11, 0, 0); Assert.Single(meter.Replies);
        for (int i = 0; i < 400; i++) meter.Add(new(1, 1, 1));
        Assert.Equal(300, meter.Samples.Count);
    }

    [Fact]
    public void Expert_trace_is_counted_and_a_cut_off_record_ignored()
    {
        using var tmp = new TempDir();
        var trace = Path.Combine(tmp.Path, "trace.bin");
        using (var w = new BinaryWriter(File.Create(trace)))
        {
            w.Write((ushort)0); w.Write((ushort)2); w.Write(2u); w.Write(0); w.Write(1u);
            foreach (var id in new[] { 3, 5, 3, 7 }) w.Write(id);
            for (int i = 0; i < 4; i++) w.Write(1f);
            w.Write((ushort)1); w.Write((ushort)2); w.Write(9u); w.Write(0L);
        }
        var heat = Experts.Read(trace);
        Assert.Single(heat); Assert.Equal(2, heat[0][3]); Assert.Equal(.5, Experts.Coverage(heat, 8, .125));
        Assert.Equal(0, Experts.Count(trace));
        File.WriteAllText(trace + ".json", "{\"n_expert\": 128}");
        Assert.Equal(128, Experts.Count(trace));
        Assert.Contains("experts 0 to 127", Experts.Report(heat, 128));
    }

    [Fact]
    public void A_timeline_is_grouped_and_a_cut_off_line_skipped()
    {
        var steps = Timeline.Parse(new[] { "{\"end\":1000,\"ops\":[[\"FLASH_ATTN_EXT\",\"a\",0,100],[\"MUL_MAT_ID q4\",\"f\",100,200]]}", "{\"end\":2000,\"ops\":[[\"MUL_MAT_VEC\",\"o\",0,50]]}", "{\"end\":30" });
        var totals = Timeline.Totals(steps);
        Assert.Equal(2, steps.Count); Assert.Equal(100, totals[0]); Assert.Equal(200, totals[1]); Assert.Equal(50, totals[2]); Assert.Equal(950, totals[^1]);
        Assert.Contains("MUL_MAT_ID", Timeline.Summary(steps)); Assert.Equal("Nothing was recorded.", Timeline.Summary(new List<Step>()));
    }

    [Fact]
    public void Hardware_report_shows_fit_and_upgrades_without_inventing_speeds()
    {
        var model = new Model("m", new() { new ModelFile(@"D:\m\big.gguf", 30L << 30, null) });
        var report = Hardware.Report(new Machine("card", 8, "x16", "cpu", 8, 16), new[] { model }, new List<Trial>());
        Assert.Contains("Too big", report); Assert.Contains("With 64 GB of memory: big.gguf becomes", report); Assert.Contains("Speed not measured", report);
        Assert.Contains("None found", Hardware.Report(new Machine("card", 8, "x16", "cpu", 8, 16), Array.Empty<Model>(), new List<Trial>()));
    }

    [Theory]
    [InlineData("x = 1 # note", "py", 'c')] [InlineData("x = 1 // note", "cs", 'c')] [InlineData("select 1 -- note", "sql", 'c')]
    [InlineData("say(\"hi\")", "js", 's')] [InlineData("return 42", "c", 'n')] [InlineData("if x", "py", 'k')]
    public void Code_highlighting_marks_and_keeps_the_text(string code, string language, char kind)
    {
        var parts = Markdown.Highlight(code, language);
        Assert.Equal(code, string.Concat(parts.Select(p => p.Text)));
        Assert.Contains(parts, p => p.Kind == kind);
    }
}
