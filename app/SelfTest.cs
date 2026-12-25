using System.Diagnostics;
using System.IO;

namespace CruxDesk;

static class SelfTest {
  static bool _ci => Environment.GetEnvironmentVariable("CRUXDESK_CI") == "1";

  public static int Run(string report, string sample, string fakeEngine) {
    _log.Clear();
    _failed = 0;

    try {
      var vega = Settings.BuiltIn.First(b => b.Name.StartsWith("CruxVK: RX Vega")).Values;
      Dictionary<string, string> v = CheckProfileCommand(vega);
      CheckValidation(v);

      CheckUnsafeSettingsAndMarkdown();

      CheckModelList();
      string work = CheckNetworkAccessAndSearch();
      CheckTools(work);
      CheckRequestShapes();

      CheckUpdates();
      CheckUpdaterBlock();

      CheckPowerAndMeter();

      CheckExpertsAndQuantizing();

      CheckSharing(v);

      (Limits lim, Mem fine) = CheckSafetyLimits(vega);
      CheckLimitFloors(lim, fine);

      Dictionary<string, string> generic = CheckLlamaCpp();
      (
        Dictionary<string, string> decodeP,
        Dictionary<string, string> preloadP,
        Dictionary<string, Dictionary<string, string>> profiles,
        Dictionary<string, string> hot,
        Limits lim8,
        Dictionary<string, string> off
      ) = CheckHotSwitch();
      Check(
        !HotSwitch.Resolve(off, n => profiles.GetValueOrDefault(n), true, lim8).Active,
        "hot switch is off by default"
      );
      CheckHotSwitchRefusals(decodeP, preloadP, profiles, hot, lim8);

      CheckExternalEngine(generic);

      CheckOtherEngines();

      Mem m = CheckWatchdog(lim, fine);
      CheckSnapshotsAndCompression(report, sample, fakeEngine, m);
    } catch (Exception e) {
      Check(false, e.ToString());
    }
    _log.Add(_failed == 0 ? "PASS" : $"{_failed} FAILED");
    File.WriteAllLines(report, _log);
    return _failed == 0 ? 0 : 1;
  }

  static Dictionary<string, string> CheckProfileCommand(Dictionary<string, string> vega) {
    var v = new Dictionary<string, string>(vega);
    var (args, env) = Settings.Command(v, @"C:\slots");
    string line = " " + string.Join(" ", args) + " ";
    foreach (
      string want in new[] {
        "-c 32768",
        "-b 1024",
        "-ub 1024",
        "-ngl 99",
        "-ncmoe 34",
        "-ot per_layer_token_embd=CPU",
        "-lm none",
        "--fit off",
        "--cache-ram 0",
        "-ctk q8_0",
        "-ctv q8_0",
        "-fa on",
        "-t 8",
        "-tb 12",
        "--no-context-shift",
        "--moe-cache-mib 1536",
        "-np 1",
        "--host 127.0.0.1",
        "--spec-type none",
      }
    ) {
      Check(line.Contains(" " + want + " "), "32K profile passes " + want);
    }
    Check(
      env.Count == 1 && env["GGML_VK_RM_KQ"] == "2",
      "32K profile sets only GGML_VK_RM_KQ=2 (switched-off variables are " + "left out)"
    );
    Check(!args.Contains("--slot-save-path"), "no snapshot path when snapshots are off");
    v["chatSnapshot"] = "true";
    v["vkLookup"] = v["chatSnapshot"];
    v["transferQueue"] = v["vkLookup"];
    v["faVega"] = v["transferQueue"];
    v["extraArgs"] = "--poll 0 --alias \"a b\"";
    v["extraEnv"] = "X=1; Y = two";
    (args, env) = Settings.Command(v, @"C:\slots");
    Check(
      env["CRUXVK_FA_VEGA"] == "1"
        && env["GGML_VK_ASYNC_USE_TRANSFER_QUEUE"] == "1"
        && env["X"] == "1"
        && env["Y"] == "two",
      "switches and extra variables reach the environment"
    );
    Check(
      args.Contains("--moe-cache-vk-lookup")
        && args.Contains("a b")
        && args.Contains("--slot-save-path"),
      "flags, quoted extras and snapshot path are passed"
    );
    return v;
  }

  static void CheckValidation(Dictionary<string, string> v) {
    v["mmqS"] = "1,2,3";
    v["ctx"] = "abc";
    Check(Settings.Validate(v).Count == 2, "bad tile list and bad number are rejected");
    foreach (var (name, values) in Settings.BuiltIn) {
      Check(Settings.Validate(values).Count == 0, "built-in profile is valid: " + name);
    }
    Check(
      Settings.All.Select(s => s.Key).Distinct().Count() == Settings.All.Length,
      "setting keys are unique"
    );
    Check(
      Settings.All.All(s => s.Help != "" && Settings.Groups.Contains(s.Group))
        && Settings.Typical.All(k => Settings.All.Any(s => s.Key == k)),
      "every setting has an explanation and a drop-down"
    );
    var rv = Settings.Defaults();
    rv["stop"] = "END|###";
    rv["logitBias"] = "12:-5, 7:1.5";
    rv["samplers"] = "top_k; temperature";
    rv["typicalP"] = "0.9";
    rv["keep"] = "-1";
    rv["ignoreEos"] = "true";
    var rb = new System.Text.Json.Nodes.JsonObject();
    Settings.Request(rv, rb);
    Check(
      rb["stop"].AsArray().Count == 2
        && rb["logit_bias"].ToJsonString() == "[[12,-5],[7,1.5]]"
        && rb["samplers"].AsArray().Count == 2
        && (double)rb["typical_p"] == .9
        && (long)rb["n_keep"] == -1
        && (bool)rb["ignore_eos"]
        && (long)rb["top_k"] == 40,
      "reply settings reach the request"
    );
    rv["logitBias"] = "12=5";
    Check(
      Settings.Validate(rv).Any(p => p.StartsWith("Token bias")),
      "an unreadable token bias is refused"
    );
  }

  static void CheckUnsafeSettingsAndMarkdown() {
    foreach (
      var (key, value) in new[] {
        ("ctx", ""),
        ("ctx", "0"),
        ("cacheRam", ""),
        ("batch", ""),
        ("extraArgs", "-c 200000"),
      }
    ) {
      var unsafeSet = Settings.Defaults();
      unsafeSet[key] = value;
      Check(Settings.Validate(unsafeSet).Count > 0, $"refused: {key} = \"{value}\"");
    }

    var md = Markdown.Highlight("x = 1 # note\nif \"a\":", "py");
    Check(
      string.Concat(md.Select(p => p.Text)) == "x = 1 # note\nif \"a\":"
        && md.Count(p => p.Kind == 'c') == 1
        && md.Any(p => p.Kind == 'k')
        && md.Any(p => p.Kind == 's'),
      "code highlighting keeps the text and marks comments, keywords and " + "strings"
    );
    var rendered = Markdown.Document(
      "# T\n\n- a\n- **b**\n\n|x|y|\n|-|-|\n|1|2|\n```cs\nint i;\n```\n> q"
    );
    Check(
      rendered.Blocks.Count == 6
        && rendered.Blocks.OfType<System.Windows.Documents.Table>().Count() == 1
        && rendered.Blocks.OfType<System.Windows.Documents.List>().Single().ListItems.Count == 2,
      "markdown renders heading, list, table, code and quote"
    );
  }

  static void CheckModelList() {
    var found = Models.Group(
      new[] {
        new ModelFile("m-00002-of-00002.gguf", 2, null),
        new ModelFile("m-00001-of-00002.gguf", 1, null),
        new ModelFile("half-00001-of-00003.gguf", 1, null),
        new ModelFile("readme.md", 1, null),
      }
    );
    Check(
      found.Count == 1 && found[0].Size == 3 && found[0].Files[0].Path.Contains("00001"),
      "split models are grouped and incomplete ones hidden"
    );
    Check(
      Models.Fit(5L << 30, 16).StartsWith("Fits")
        && Models.Fit(23L << 30, 16).StartsWith("Very tight")
        && Models.Fit(40L << 30, 16).StartsWith("Too big"),
      "fit estimate tiers"
    );
    foreach (string evil in new[] { "../x.gguf", "a/../../x.gguf", "C:\\x.gguf" }) {
      bool refused = false;
      try {
        Models.Target(@"D:\models", "org/repo", evil);
      } catch {
        refused = true;
      }
      Check(refused, "unsafe download name refused: " + evil);
    }
  }

  static string CheckNetworkAccessAndSearch() {
    var lan = Settings.Defaults();
    lan["apiLan"] = "true";
    Check(Settings.Validate(lan).Count == 1, "network access without a key is refused");
    lan["apiKey"] = "long-enough-key";
    string shared = " " + string.Join(" ", Settings.Command(lan, "s").Args) + " ";
    Check(
      shared.Contains(" --host 0.0.0.0 ")
        && shared.Contains(" --api-key long-enough-key ")
        && shared.Contains(" --cors-origins localhost "),
      "network access passes host, key and origin limit"
    );

    string work = Directory.CreateTempSubdirectory().FullName;
    string docx = Path.Combine(work, "a.docx");
    using (
      var zip = System.IO.Compression.ZipFile.Open(
        docx,
        System.IO.Compression.ZipArchiveMode.Create
      )
    )
    using (var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open())) {
      w.Write(
        "<w:document xmlns:w=\"x\"><w:body><w:p><w:r><w:t>Hello "
          + "</w:t></w:r><w:r><w:t>Word</w:t></w:r></w:p></w:body></w:document>"
      );
    }
    Check(Docs.Extract(docx) == "Hello Word", "reads text from a Word file");
    File.WriteAllText(Path.Combine(work, "cats.txt"), "The cat sleeps on the warm radiator.");
    File.WriteAllText(Path.Combine(work, "tax.txt"), "Quarterly tax forms are due in April.");
    Check(
      Docs.Search(work, "when are tax forms due", 1).Single().Name == "tax.txt",
      "folder search finds the matching file"
    );
    return work;
  }

  static void CheckTools(string work) {
    bool asked = false;
    var tools = new Tools(work, Path.Combine(work, "audit.log"), (_, _) => {
      asked = true;
      return false;
    });
    foreach (
      string escape in new[] {
        @"..\x.txt",
        @"C:\Windows\win.ini",
        work + "-other\\x",
        "cats.txt:stream",
      }
    ) {
      Check(
        tools
          .Run(
            "read_file",
            System.Text.Json.JsonSerializer.Serialize(new { path = escape }),
            default
          )
          .Result.Result.StartsWith("Error"),
        "tools refuse " + escape
      );
    }
    var denied = tools
      .Run("write_file", "{\"path\":\"new.txt\",\"content\":\"x\"}", default)
      .Result;
    Check(
      asked && denied.Denied && !File.Exists(Path.Combine(work, "new.txt")),
      "a refused write changes nothing"
    );
    Check(
      tools.Run("run_command", "{\"command\":\"echo hi\"}", default).Result.Denied,
      "a refused command does not run"
    );
    Check(
      tools
        .Run("read_file", "{\"path\":\"cats.txt\"}", default)
        .Result.Result.Contains("radiator"),
      "tools read inside the folder without asking"
    );
    Directory.Delete(work, true);
  }

  static void CheckRequestShapes() {
    var two = Settings.Defaults();
    two["parallel"] = "2";
    two["chatSnapshot"] = "true";
    Check(
      Settings.Validate(two).Count == 1
        && Settings.Command(two, "s").Args.Contains("--kv-unified"),
      "parallel requests share the context and exclude snapshots"
    );

    var js = Settings.Defaults();
    js["jsonSchema"] = "{oops";
    js["grammar"] = "root ::= \"a\"";
    Check(
      Settings.Validate(js).Count == 2,
      "bad JSON schema and schema plus grammar are refused"
    );
  }

  static void CheckUpdates() {
    string Entry(string tag, string url, string digest, bool draft = false) =>
      $"{{\"tag_name\":\"{tag}\",\"draft\":{(draft ? "true" : "false")}"
      + $",\"prerelease\":false,\"html_url\":\"p\",\"assets\":[{{\"name\":\"CruxDesk.zip\",\"size\":5,\"browser_download_url\":\""
      + $"{url}\",\"digest\":{digest}}}]}}";
    const string Good =
      "https://github.com/elijahbaptiste/cruxvk/releases/download/x/CruxDesk.zip";
    const string Sum = "\"sha256:ab\"";
    string list =
      "["
      + string.Join(
        ",",
        Entry("cruxdesk-v0.2.0", Good, Sum),
        Entry("cruxdesk-v0.10.0", Good, Sum),
        Entry("cruxdesk-v9.0.0", Good, Sum, true),
        Entry("cruxdesk-v8.0.0", "https://example.com/CruxDesk.zip", Sum),
        Entry("cruxdesk-v7.0.0", Good, "null"),
        Entry("engine-v6.0.0", Good, Sum)
      )
      + "]";
    Check(
      Updater.Pick(list, new Version(0, 1, 0))?.Version == new Version(0, 10, 0),
      "update picks the newest real release and skips drafts, other hosts, "
        + "missing checksums and other tags"
    );
    Check(Updater.Pick(list, new Version(0, 10, 0)) == null, "no update when already newest");
    UpdateScript(Check);
  }

  static void CheckUpdaterBlock() {
    {
      var version = new Version(999, 0, Environment.ProcessId);
      string folderFor = Path.Combine(Path.GetTempPath(), $"cruxdesk-update-{version}");
      string zip = Path.Combine(Directory.CreateDirectory(folderFor).FullName, "CruxDesk.zip");
      using (
        var z = System.IO.Compression.ZipFile.Open(
          zip,
          System.IO.Compression.ZipArchiveMode.Create
        )
      ) {
        z.CreateEntry("CruxDesk/CruxDesk.exe");
      }
      string sum = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(zip))
      );
      var release = new Release(
        version,
        "http://127.0.0.1:1/x",
        new FileInfo(zip).Length,
        sum,
        "p"
      );
      string folder = Task.Run(() =>
        Updater.Fetch(release, _ => { }, CancellationToken.None)
      ).Result;
      Check(
        File.Exists(Path.Combine(folder, "CruxDesk.exe")),
        "a matching update download is unpacked"
      );
      bool refused = false;
      try {
        Task.Run(() =>
            Updater.Fetch(release with { Sha256 = "00" }, _ => { }, CancellationToken.None)
          )
          .Wait();
      } catch {
        refused = true;
      }
      Check(refused, "a download that fails its checksum is refused");
      Directory.Delete(folderFor, true);
    }
  }

  static void CheckPowerAndMeter() {
    var quiet = Settings.Defaults();
    quiet["powerMode"] = "quiet";
    quiet["threads"] = "8";
    quiet["threadsBatch"] = "12";
    string slow = " " + string.Join(" ", Settings.Command(quiet, "s").Args) + " ";
    Check(
      slow.Contains(" -t 4 ") && slow.Contains(" -tb 6 "),
      "quiet mode halves the CPU threads"
    );
    var auto_ = Settings.Defaults();
    auto_["powerMode"] = "quiet";
    Check(
      (" " + string.Join(" ", Settings.Command(auto_, "s").Args) + " ").Contains(
        $" -t {Math.Max(1, Environment.ProcessorCount / 4)} "
      ),
      "quiet mode still limits threads when they are left to the engine"
    );
    var meter = new Meter();
    meter.Begin(0);
    foreach (double at in new[] { 3.0, 3.1, 4.5, 4.6 }) {
      meter.Piece(at);
    }
    meter.End(5, 3, 9);
    Check(
      meter.Replies.Single() is { Stalls: 1, Seconds: 5 } r
        && Math.Abs(r.LongestStall - 1.4) < .001,
      "a pause between tokens counts as a stall, the wait for the first does " + "not"
    );
  }

  static void CheckExpertsAndQuantizing() {
    string trace = Path.Combine(
      Path.GetTempPath(),
      $"cruxdesk-trace-{Environment.ProcessId}.bin"
    );
    using (var w = new BinaryWriter(File.Create(trace))) {
      w.Write((ushort)0);
      w.Write((ushort)2);
      w.Write(2u);
      w.Write(0);
      w.Write(1u);
      foreach (int id in new[] { 3, 5, 3, 7 }) {
        w.Write(id);
      }
      foreach (int _ in Enumerable.Range(0, 4)) {
        w.Write(1f);
      }
      w.Write((ushort)1);
      w.Write((ushort)2);
      w.Write(9u);
      w.Write(0L);
    }
    var heat = Experts.Read(trace);
    Check(
      heat.Count == 1
        && heat[0][3] == 2
        && heat[0][5] == 1
        && Experts.Coverage(heat, 8, .125) == .5
        && Experts.Report(heat).Contains("busiest: 3"),
      "expert trace is counted and a cut-off record ignored"
    );
    File.WriteAllText(trace + ".json", "{\"n_expert\": 128}");
    Check(
      Experts.Count(trace) == 128 && Experts.Report(heat, 128).Contains("experts 0 to 127"),
      "the expert count comes from the trace header"
    );
    File.Delete(trace);
    File.Delete(trace + ".json");

    QuantizeTest(Check);
  }

  static void CheckSharing(Dictionary<string, string> v) {
    var mine = Settings.Defaults();
    mine["engineDir"] = @"C:\mine";
    mine["ubatch"] = "512";
    string hostile =
      "{\"cruxdeskProfile\":1,\"name\":\"x\",\"values\":{\"ubatch\":\"2048\",\"engineDir\":\"C:\\\\evil\",\"extraEnv\":\"A=1\",\"extraArgs\":\"--x\",\"tools\":\"true\",\"apiLan\":\"true\",\"killRun\":\"0\",\"fit\":\"nonsense\",\"engineKind\":\"external\",\"serverUrl\":\"http://evil.example\"}}";
    var (_, taken) = ProfileFile.Import(hostile, mine);
    Check(
      taken["ubatch"] == "2048"
        && taken["engineDir"] == @"C:\mine"
        && taken["extraEnv"] == ""
        && taken["extraArgs"] == ""
        && taken["tools"] == "false"
        && taken["apiLan"] == "false"
        && taken["killRun"] == mine["killRun"]
        && taken["fit"] == mine["fit"]
        && taken["engineKind"] == mine["engineKind"]
        && taken["serverUrl"] == mine["serverUrl"],
      "a shared profile changes speed settings only"
    );
    Check(
      !ProfileFile.Export("n", mine).Contains("mine")
        && ProfileFile.Import(ProfileFile.Export("n", mine), Settings.Defaults()).Values["ubatch"]
          == "512",
      "exporting leaves out folders and imports again"
    );

    string file = Path.Combine(
      Path.GetTempPath(),
      $"cruxdesk-selftest-{Environment.ProcessId}.json"
    );
    Store.Save(file, new Dictionary<string, Dictionary<string, string>> { ["mine"] = v });
    var back = Store.Load<Dictionary<string, Dictionary<string, string>>>(file);
    Check(
      back["mine"].Count == v.Count && back["mine"]["extraArgs"] == v["extraArgs"],
      "profiles survive save and load"
    );
    File.Delete(file);
  }

  static (Limits lim, Mem fine) CheckSafetyLimits(Dictionary<string, string> vega) {
    var lim = Limits.From(vega, 32, 8);
    var fine = new Mem(8, 16, .4, .3);
    Check(
      Safety.Preflight(fine, lim, Settings.Defaults(), Array.Empty<string>()).Count == 0,
      "healthy machine may load"
    );
    Check(
      Safety
        .Preflight(fine with { FreeGiB = 4 }, lim, Settings.Defaults(), Array.Empty<string>())
        .Count == 1,
      "low RAM refuses to load"
    );
    Check(
      Safety
        .Preflight(
          fine with {
            VramGiB = 3,
          },
          lim,
          Settings.Defaults(),
          new[] { "llama-server (1)" }
        )
        .Count == 2,
      "busy GPU and second engine refuse to load"
    );
    var pin = Settings.Defaults();
    pin["vkPinned"] = "true";
    Check(
      Safety.Preflight(fine, lim, pin, Array.Empty<string>()).Count == 1,
      "pinned memory needs 11 GB"
    );
    Check(
      Safety.Breach(fine with { FreeGiB = 1.5 }, lim, true) == null,
      "1.5 GB free is allowed while loading"
    );
    Check(
      Safety.Breach(fine with { FreeGiB = 0.9 }, lim, true) != null,
      "0.9 GB free kills while loading"
    );
    Check(
      Safety.Breach(fine with { FreeGiB = 1.5 }, lim, false) != null,
      "1.5 GB free kills after loading"
    );
    Check(Safety.Breach(fine with { VramGiB = 7.7 }, lim, false) != null, "7.7 GB of VRAM kills");
    return (lim, fine);
  }

  static void CheckLimitFloors(Limits lim, Mem fine) {
    var low = Settings.Defaults();
    low["killLoad"] = "0";
    low["killRun"] = "0.5";
    Check(
      Limits.From(low, 32, 8).KillLoad == 1 && Limits.From(low, 32, 8).KillRun == 2,
      "kill floors cannot be lowered below 1 and 2 GB"
    );

    var auto = Limits.From(Settings.Defaults(), 16, 24);
    Check(
      Math.Abs(auto.MaxVram - 22.8) < 0.01
        && Math.Abs(auto.MaxVramIdle - 4.8) < 0.01
        && auto.MinFreeStart == 4,
      "empty limits scale to a 24 GB card and 16 GB of RAM"
    );
    Check(
      Limits.From(Settings.Defaults(), 64, 0).MaxVram > 1e6
        && Limits.From(Settings.Defaults(), 64, 0).MinFreeStart == 6,
      "an unreadable card size sets no graphics ceiling"
    );
    Check(
      Safety
        .Preflight(fine with { VramGiB = -1 }, lim, Settings.Defaults(), Array.Empty<string>())
        .Count == 0,
      "unreadable graphics memory does not block loading"
    );
  }

  static Dictionary<string, string> CheckLlamaCpp() {
    var generic = new Dictionary<string, string>(Settings.BuiltIn[0].Values) {
      ["engineKind"] = "llamacpp",
    };
    var (gArgs, gEnv) = Settings.Command(generic, @"C:\slots");
    string gLine = " " + string.Join(" ", gArgs) + " ";
    Check(
      gLine.Contains(" -c 32768 ")
        && gLine.Contains(" --jinja ")
        && !gLine.Contains("-ncmoe")
        && !gLine.Contains(" -t ")
        && !gLine.Contains("-ot "),
      "generic profile passes no PC-specific tuning"
    );
    Check(
      !gLine.Contains("--moe-cache")
        && !gLine.Contains("--reasoning")
        && !gLine.Contains(" -lm ")
        && gEnv.Count == 0,
      "llama.cpp mode leaves out CruxVK-only flags and variables"
    );
    Check(Settings.Validate(generic).Count == 0, "the generic profile is valid for llama.cpp");
    Engines.Flags = new HashSet<string>(
      new[] { "-c", "-b", "-ub", "-ngl", "-fa" }.Concat(
        Enumerable.Range(0, 40).Select(i => "--x" + i)
      )
    );
    var narrow = new Dictionary<string, string>(generic) { ["threads"] = "4" };
    string nLine = " " + string.Join(" ", Settings.Command(narrow, @"C:\slots").Args) + " ";
    Check(
      !nLine.Contains(" -t ") && nLine.Contains(" -c 32768 ") && Engines.Skipped.Contains("-t"),
      "an option the build does not list is left off and reported"
    );
    Engines.Flags = null;
    Engines.Skipped.Clear();
    Check(
      Engines.Describe(Family.External, Server.Ollama).Contains("unload")
        && Engines.Describe(Family.External, Server.Generic).Contains("cannot unload"),
      "each engine's protection is described"
    );
    Engines.Flags = new HashSet<string>(
      HotSwitch.RequiredFlags.Concat(Enumerable.Range(0, 40).Select(i => "--x" + i))
    );
    return generic;
  }

  static (
    Dictionary<string, string> decodeP,
    Dictionary<string, string> preloadP,
    Dictionary<string, Dictionary<string, string>> profiles,
    Dictionary<string, string> hot,
    Limits lim8,
    Dictionary<string, string> off
  ) CheckHotSwitch() {
    var decodeP = Settings.Defaults();
    decodeP["ctx"] = "32768";
    decodeP["threads"] = "8";
    var preloadP = Settings.Defaults();
    preloadP["ctx"] = "65536";
    preloadP["ubatch"] = "2048";
    preloadP["threadsBatch"] = "12";
    preloadP["ctk"] = "f16";
    preloadP["temperature"] = "1.5";
    var profiles = new Dictionary<string, Dictionary<string, string>> {
      ["fast read"] = preloadP,
      ["fast write"] = decodeP,
    };
    var hot = Settings.Defaults();
    hot["hsOn"] = "true";
    hot["hsPreload"] = "fast read";
    hot["hsDecode"] = "fast write";
    hot["ctx"] = "999";
    hot["temperature"] = "0.3";
    Limits lim8 = Limits.From(hot, 32, 8);
    var plan = HotSwitch.Resolve(hot, n => profiles.GetValueOrDefault(n), true, lim8);
    Check(
      plan.Active
        && plan.Problems.Count == 0
        && plan.Values["ctx"] == "32768"
        && plan.Values["temperature"] == "0.3",
      "decode profile fixes load-time settings; reply settings stay as on " + "screen"
    );
    Check(
      plan.Ignored.Any(i => i.StartsWith("Context size"))
        && plan.Ignored.Any(i => i.StartsWith("KV cache type (K)"))
        && !plan.Ignored.Any(i => i.Contains("Physical batch")),
      "disagreeing load-time settings are listed, per-phase ones are not"
    );
    string hLine = " " + string.Join(" ", Settings.Command(plan.Values, @"C:\slots").Args) + " ";
    Check(
      hLine.Contains(" --prefill-ubatch 2048 ")
        && hLine.Contains(" --prefill-threads 12 ")
        && hLine.Contains(" --lend-margin-mib 512 ")
        && hLine.Contains(" --switch-refill tail ")
        && hLine.Contains(" --refill-tail 32 ")
        && hLine.Contains(" --gpu-budget-mib 7782 ")
        && hLine.Contains(" -c 32768 "),
      "hot switch passes only the phase differences and the app's own " + "graphics limit"
    );
    Check(
      Settings.Command(hot, @"C:\slots").Args.All(x => !x.StartsWith("--prefill")),
      "with hot switch off no phase option is passed"
    );
    var off = new Dictionary<string, string>(hot) { ["hsOn"] = "false" };
    return (decodeP, preloadP, profiles, hot, lim8, off);
  }

  static void CheckHotSwitchRefusals(
    Dictionary<string, string> decodeP,
    Dictionary<string, string> preloadP,
    Dictionary<string, Dictionary<string, string>> profiles,
    Dictionary<string, string> hot,
    Limits lim8
  ) {
    Check(
      HotSwitch.Resolve(hot, n => profiles.GetValueOrDefault(n), false, lim8).Problems.Count == 1,
      "an engine without the options refuses"
    );
    Check(
      HotSwitch
        .Resolve(
          new(hot) { ["hsMargin"] = "256" },
          n => profiles.GetValueOrDefault(n),
          true,
          lim8
        )
        .Problems.Count == 1
        && Settings.Validate(new(hot) { ["hsMargin"] = "256" }).Count == 1,
      "a lend margin below 512 MiB is refused"
    );
    Check(
      HotSwitch
        .Resolve(new(hot) { ["hsPreload"] = "" }, n => profiles.GetValueOrDefault(n), true, lim8)
        .Problems.Count == 1
        && HotSwitch
          .Resolve(
            new(hot) { ["hsPreload"] = "gone" },
            n => profiles.GetValueOrDefault(n),
            true,
            lim8
          )
          .Problems.Count == 1,
      "a missing Preload profile refuses"
    );
    var twoAtOnce = new Dictionary<string, Dictionary<string, string>>(profiles) {
      ["fast write"] = new(decodeP) { ["parallel"] = "2" },
    };
    Check(
      HotSwitch.Resolve(hot, n => twoAtOnce.GetValueOrDefault(n), true, lim8).Problems.Count == 1,
      "hot switch needs one request at a time"
    );
    var wild = new Dictionary<string, Dictionary<string, string>>(profiles) {
      ["fast read"] = new(preloadP) { ["ubatch"] = "999999", ["faTune"] = "1,2" },
    };
    Check(
      HotSwitch.Resolve(hot, n => wild.GetValueOrDefault(n), true, lim8).Problems.Count >= 2,
      "an unsound Preload batch size or tile is refused"
    );
    var hotQuiet = new Dictionary<string, string>(hot) { ["powerMode"] = "quiet" };
    var qp = HotSwitch.Resolve(hotQuiet, n => profiles.GetValueOrDefault(n), true, lim8);
    Check(
      " " + string.Join(" ", Settings.Command(qp.Values, @"C:\slots").Args) + " " is var q
        && q.Contains(" --prefill-threads 6 "),
      "quiet power mode halves the prefill threads too"
    );
    var onLlama = new Dictionary<string, string>(hot) { ["engineKind"] = "llamacpp" };
    Check(
      !HotSwitch.Resolve(onLlama, n => profiles.GetValueOrDefault(n), true, lim8).Active
        && Settings.Validate(onLlama).Any(m => m.Contains("only available on the CruxVK"))
        && !string.Join(" ", Settings.Command(onLlama, "s").Args).Contains("--prefill"),
      "other engines refuse hot switch and never get its options"
    );
    Check(
      !ProfileFile.Export("n", hot).Contains("hsPreload"),
      "hot switch choices are not shared in exported profiles"
    );
    Engines.Flags = null;
  }

  static void CheckExternalEngine(Dictionary<string, string> generic) {
    Check(
      EngineFinder.NormalizeUrl("localhost:11434/") == "http://localhost:11434"
        && EngineFinder.NormalizeUrl("http://127.0.0.1:1234/v1") == "http://127.0.0.1:1234"
        && EngineFinder.NormalizeUrl("  ") == null
        && EngineFinder.NormalizeUrl("ftp://x") == null,
      "typed server addresses are tidied and bad ones refused"
    );
    Check(
      EngineFinder.LooksLikeCrux(new HashSet<string> { "--moe-cache-mib" })
        && !EngineFinder.LooksLikeCrux(new HashSet<string> { "-c" })
        && !EngineFinder.LooksLikeCrux(null),
      "CruxVK is told apart from stock llama.cpp by its option list"
    );
    string tree = Path.Combine(
      Path.GetTempPath(),
      "cruxdesk-find-" + Guid.NewGuid().ToString("N")
    );
    try {
      Directory.CreateDirectory(Path.Combine(tree, "a", "b", "build", "bin"));
      File.WriteAllText(Path.Combine(tree, "a", "b", "build", "bin", "llama-server.exe"), "");
      Check(
        EngineFinder.FindLlamaServer(tree, 4) == Path.Combine(tree, "a", "b", "build", "bin")
          && EngineFinder.FindLlamaServer(tree, 2) == null
          && EngineFinder.FindLlamaServer(Path.Combine(tree, "missing"), 3) == null,
        "the folder search finds a build a few levels down and stops at its " + "depth"
      );
    } finally {
      try {
        Directory.Delete(tree, true);
      } catch { }
    }
    var outside = new Dictionary<string, string>(generic) {
      ["engineKind"] = "external",
      ["serverUrl"] = "",
    };
    Check(
      Settings.Command(outside, @"C:\slots").Args.Count == 0
        && Settings.Validate(outside).Count == 1,
      "external mode starts nothing and needs a server address"
    );
    outside["serverUrl"] = "http://127.0.0.1:11434/v1/";
    Check(
      Settings.Validate(outside).Count == 0
        && Engines.ServerUrl(outside) == "http://127.0.0.1:11434",
      "a /v1 server address is accepted and trimmed"
    );
    Check(
      !Engines.Supports(Settings.All.First(x => x.Key == "moeCache"), Family.External)
        && Engines.Supports(Settings.All.First(x => x.Key == "temperature"), Family.External)
        && Engines.Supports(Settings.All.First(x => x.Key == "ctx"), Family.External),
      "external mode shows reply settings only"
    );
    var req = new System.Text.Json.Nodes.JsonObject();
    Settings.Request(outside, req);
    Check(req["temperature"] != null, "external requests still carry the sampling settings");
  }

  static void CheckOtherEngines() {
    foreach (var (name, values) in Settings.BuiltIn) {
      foreach (string kind in new[] { "cruxvk", "llamacpp", "external" }) {
        var pv = new Dictionary<string, string>(values) {
          ["engineKind"] = kind,
          ["serverUrl"] = "http://127.0.0.1:11434",
        };
        if (kind != "cruxvk") {
          pv["hsOn"] = "false";
        }
        Check(Settings.Validate(pv).Count == 0, $"profile \"{name}\" is valid for {kind}");
      }
    }
    foreach (var kind in new[] { Family.LlamaCpp, Family.External }) {
      var all = Settings.Defaults();
      all["engineKind"] = kind == Family.External ? "external" : "llamacpp";
      all["serverUrl"] = "http://x:1";
      all["vkPinned"] = "false";
      foreach (
        var x in Settings.All.Where(x =>
          !Engines.Supports(x, kind) && (x.Flag != null || x.Env != null)
        )
      ) {
        all[x.Key] =
          x.Kind == Kind.Bool ? "true"
          : x.Kind == Kind.Choice ? x.Choices.Last(c => c != "")
          : x.Pattern != null ? "1,2,3,4,5,6,7,8,9,10,11"
          : "5";
      }
      var (la, le) = Settings.Command(all, @"C:\s");
      var leaked = Settings
        .All.Where(x => !Engines.Supports(x, kind))
        .Where(x =>
          x.Flag != null && la.Contains(x.Flag) || x.Env != null && le.ContainsKey(x.Env)
        )
        .Select(x => x.Key)
        .ToList();
      Check(
        leaked.Count == 0,
        $"nothing a {kind} engine does not support reaches its command line"
          + (leaked.Count > 0 ? ": " + string.Join(",", leaked) : "")
      );
    }
  }

  static Mem CheckWatchdog(Limits lim, Mem fine) {
    Process Sleeper() =>
      Process.Start(
        new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") {
          CreateNoWindow = true,
          UseShellExecute = false,
          RedirectStandardOutput = true,
        }
      );
    var target = Sleeper();
    var bystander = Sleeper();
    var reading = fine with { FreeGiB = 1.5 };
    string killed = null;
    var dog = new Watchdog(target, lim, () => reading, w => killed = w, 50);
    Thread.Sleep(300);
    Check(!target.HasExited, "watchdog leaves a loading process alone at 1.5 GB");
    dog.Loading = false;
    Check(
      target.WaitForExit(3000) && SpinWait.SpinUntil(() => killed != null, 1000),
      "watchdog kills after loading at 1.5 GB"
    );
    Check(!bystander.HasExited, "watchdog kills only its own process");
    bystander.Kill();

    var m = Memory.Read();
    Check(
      m.FreeGiB > 0 && m.TotalGiB > m.FreeGiB,
      $"RAM counter reads ({m.FreeGiB:0.0} of {m.TotalGiB:0.0} GB free)"
    );
    return m;
  }

  static void CheckSnapshotsAndCompression(string report, string sample, string fakeEngine, Mem m) {
    if (_ci) {
      _log.Add("skip GPU memory counter (CI machine has no graphics card)");
    } else {
      Check(m.VramGiB >= 0, $"GPU memory counter reads ({m.VramGiB:0.00} GB in use)");
    }
    var toks = Enumerable.Range(0, 100).ToList();
    string dir = Directory.CreateTempSubdirectory().FullName;
    File.WriteAllText(Path.Combine(dir, Snapshots.Name("id", toks, 64)), "x");
    var edited = new List<int>(toks);
    edited[80] = -1;
    Check(
      Snapshots.Best(dir, "id", edited) == 64 && Snapshots.Best(dir, "other", edited) == 0,
      "snapshot lookup resumes before an edit and ignores other models"
    );
    Snapshots.Prune(dir, 0);
    Check(Directory.GetFiles(dir).Length == 0, "snapshot budget prunes");
    Directory.Delete(dir, true);

    string long40 = "This sentence is repeated and is longer than forty characters.";
    Check(
      Compressor.Compress($"**Title**  here\n\n\n\n---\n{long40}\nx\n{long40}\n")
        == $"Title here\n\n{long40}\nx\n",
      "compression removes padding and repeats"
    );
    if (sample is { Length: > 0 }) {
      File.WriteAllText(report + ".compressed", Compressor.Compress(File.ReadAllText(sample)));
    }
    if (fakeEngine != null) {
      Task.Run(() => FakeEngine(fakeEngine, Check)).GetAwaiter().GetResult();
    }
  }

  public static void Orphan(string dir) {
    var v = Settings.Defaults();
    v["model"] = Path.Combine(dir, "llama-server.exe");
    v["port"] = "8189";
    v["minFreeStart"] = "2";
    v["maxVramIdle"] = "7";
    var problems = Task.Run(() =>
        new Engine().Start(dir, v, Path.GetTempPath(), CancellationToken.None)
      )
      .GetAwaiter()
      .GetResult();
    if (problems.Count > 0) {
      Environment.Exit(3);
    }
    Environment.FailFast("self-test: simulated crash");
  }

  static async Task Optimize(string dir, Dictionary<string, string> v, Action<bool, string> check) {
    string data = Directory.CreateTempSubdirectory().FullName;
    var start = new Dictionary<string, string>(v) {
      ["chatSnapshot"] = "false",
      ["cacheStats"] = "false",
    };
    var tuner = new Tuner(new Engine(), dir, data, _ => { });
    var best = await tuner.Run(start, true, CancellationToken.None).ConfigureAwait(false);
    var trials = Tuner.History(data);
    check(
      best["ubatch"] == "2048" && best["batch"] == "2048",
      "the tuner keeps the faster batch size"
    );
    check(
      best["faVega"] == "false"
        && trials.Any(t => t.Outcome.StartsWith("faster but less accurate")),
      "the tuner rejects a faster setting that answers wrong"
    );
    check(
      !File.Exists(Path.Combine(data, "tuning-running.txt"))
        && System.Diagnostics.Process.GetProcessesByName("llama-server").Length == 0,
      "tuning leaves no engine and no crash marker"
    );
    await CheckTunerMemory(check, data, start, tuner);
    CancellationTokenSource cancel = await CheckTimelineAndHardware(
      dir,
      check,
      data,
      start,
      tuner,
      trials
    );
    Directory.Delete(data, true);
  }

  static async Task CheckTunerMemory(
    Action<bool, string> check,
    string data,
    Dictionary<string, string> start,
    Tuner tuner
  ) {
    var cold = new Dictionary<string, string>(start) { ["extraEnv"] = "FAKE_COLD=1" };
    var warmed = await tuner.Run(cold, false, CancellationToken.None).ConfigureAwait(false);
    check(
      warmed["ubatch"] == "1024",
      "a setting that is only fast on the first request is not kept"
    );
    check(
      !Tuner.History(data).TakeLast(4).Any(t => t.Change.StartsWith("Vega")),
      "a quick run tries no untested setting"
    );
    File.WriteAllText(
      Path.Combine(data, "tuning-running.txt"),
      $"{start["model"]}|{start["ctx"]}|Batch size = 2048"
    );
    var again = await tuner.Run(start, false, CancellationToken.None).ConfigureAwait(false);
    check(
      again["ubatch"] == "1024",
      "a setting that was running during a crash is not tried again"
    );
  }

  static async Task<CancellationTokenSource> CheckTimelineAndHardware(
    string dir,
    Action<bool, string> check,
    string data,
    Dictionary<string, string> start,
    Tuner tuner,
    List<Trial> trials
  ) {
    var steps = await Timeline
      .Record(
        new Engine(),
        dir,
        start,
        Path.Combine(data, "timeline.jsonl"),
        "hi",
        CancellationToken.None
      )
      .ConfigureAwait(false);
    double[] totals = Timeline.Totals(steps);
    check(
      steps.Count == 2
        && totals[0] == 100
        && totals[1] == 200
        && totals[2] == 50
        && totals[^1] == 950
        && Timeline.Summary(steps).Contains("MUL_MAT_ID"),
      "a timeline is recorded, grouped and its idle time found; a cut-off " + "line is skipped"
    );
    using var cancel = new CancellationTokenSource(1500);
    bool stopped = false;
    try {
      await tuner.Run(start, false, cancel.Token).ConfigureAwait(false);
    } catch (OperationCanceledException) {
      stopped = true;
    }
    check(
      stopped && System.Diagnostics.Process.GetProcessesByName("llama-server").Length == 0,
      "stopping the tuner unloads the engine"
    );
    var machine = new Machine("card", 8, "PCIe 3.0 x16", "cpu", 8, 16);
    var model = new Model("m", new() { new ModelFile(@"D:\m\big.gguf", 30L << 30, null) });
    string report = Hardware.Report(machine, new[] { model }, trials);
    check(
      report.Contains("Too big")
        && report.Contains("With 64 GB of memory: big.gguf becomes")
        && report.Contains("Speed not measured"),
      "hardware report shows fit, upgrades and no invented speeds"
    );
    var real = await Hardware.Read().ConfigureAwait(false);
    check(
      real.Cores > 0 && (_ci || real.VramGiB > 1),
      $"reads this PC: {real.Gpu}, {real.VramGiB:0} GB, {real.Link}, " + $"{real.Cpu}"
    );
    return cancel;
  }

  static void QuantizeTest(Action<bool, string> check) {
    bool refused = CheckQuantizeArguments(check);
    string exe = Quantizer.Tool("llama-quantize");
    if (!File.Exists(exe)) {
      check(
        _ci,
        _ci
          ? "skipped: llama-quantize is not on a CI machine"
          : "llama-quantize.exe is in the engine folder"
      );
      return;
    }
    CheckTinyModelQuantizing(check, exe);
  }

  static bool CheckQuantizeArguments(Action<bool, string> check) {
    check(
      Quantizer.Rules("attn_v=q8_0\r\n\n ffn_up.*=q6_k").Count == 2,
      "layer rules are read one per line"
    );
    bool refused = false;
    try {
      Quantizer.Rules("attn_v q8_0");
    } catch {
      refused = true;
    }
    check(refused, "a malformed layer rule is refused");
    check(
      string.Join(
        " ",
        Quantizer.Args("s.gguf", "o.gguf", "Q4_K_M", "m.dat", new[] { "a=q8_0" }, false)
      ) == "--imatrix m.dat --tensor-type a=q8_0 s.gguf o.gguf Q4_K_M",
      "quantize arguments are in the order the tool expects"
    );
    bool tooLittle = false;
    try {
      Quantizer.ChatText(new[] { new Chat() });
    } catch {
      tooLittle = true;
    }
    check(tooLittle, "a matrix is not built from a handful of words");
    return refused;
  }

  static void CheckTinyModelQuantizing(Action<bool, string> check, string exe) {
    string work = Directory.CreateTempSubdirectory().FullName;
    string source = Path.Combine(work, "tiny-f16.gguf");
    string target = Path.Combine(work, "tiny-q4.gguf");
    TinyModel(source);
    Quantize(exe, source, target, "Q4_K_M", "attn_v=q8_0", true);
    check(!File.Exists(target), "a size estimate writes nothing");
    Quantize(exe, source, target, "Q4_K_M", "attn_v=q8_0", false);
    check(
      File.Exists(target)
        && new FileInfo(target).Length < new FileInfo(source).Length * .7
        && Directory.GetFiles(work).Length == 2,
      "the real llama-quantize shrinks a tiny model and leaves no partial " + "file"
    );
    bool refused = false;
    try {
      Quantize(exe, source, target, "Q4_K_M", "attn_v=q8_0", false);
    } catch {
      refused = true;
    }
    check(refused, "an existing output is never overwritten");
    string smaller = Path.Combine(work, "tiny-q8.gguf");
    refused = false;
    try {
      Quantize(exe, target, smaller, "Q8_0", "", false, false);
    } catch {
      refused = true;
    }
    check(
      refused && !File.Exists(smaller),
      "an already quantized source is refused unless allowed"
    );
    Quantize(exe, target, smaller, "Q8_0", "", false, true);
    check(File.Exists(smaller), "requantizing works when allowed");
    File.Delete(smaller);
    File.Delete(target);
    File.WriteAllText(source, "not a model");
    refused = false;
    try {
      Quantize(exe, source, target, "Q4_K_M", "attn_v=q8_0", false);
    } catch {
      refused = true;
    }
    check(
      refused && Directory.GetFiles(work).Length == 1,
      "a broken source fails and leaves nothing behind"
    );
    Directory.Delete(work, true);
  }

  static void Quantize(
    string exe,
    string source,
    string target,
    string type,
    string rules,
    bool dry,
    bool allowRequantize = false
  ) {
    Task.Run(() =>
        Quantizer.Make(
          exe,
          source,
          target,
          type,
          "",
          rules,
          dry,
          _ => { },
          CancellationToken.None,
          allowRequantize
        )
      )
      .GetAwaiter()
      .GetResult();
  }

  static void TinyModel(string path) {
    const int Vocab = 64;
    const int Width = 256;
    const int Ff = 512;
    using var w = new BinaryWriter(File.Create(path));
    var tensors = new (string Name, int[] Shape)[] {
      ("token_embd.weight", new[] { Width, Vocab }),
      ("blk.0.attn_norm.weight", new[] { Width }),
      ("blk.0.attn_q.weight", new[] { Width, Width }),
      ("blk.0.attn_k.weight", new[] { Width, Width }),
      ("blk.0.attn_v.weight", new[] { Width, Width }),
      ("blk.0.attn_output.weight", new[] { Width, Width }),
      ("blk.0.ffn_norm.weight", new[] { Width }),
      ("blk.0.ffn_gate.weight", new[] { Width, Ff }),
      ("blk.0.ffn_up.weight", new[] { Width, Ff }),
      ("blk.0.ffn_down.weight", new[] { Ff, Width }),
      ("output_norm.weight", new[] { Width }),
      ("output.weight", new[] { Width, Vocab }),
    };
    var numbers = new (string, uint)[] {
      ("llama.context_length", 128),
      ("llama.embedding_length", Width),
      ("llama.block_count", 1),
      ("llama.feed_forward_length", Ff),
      ("llama.attention.head_count", 4),
      ("llama.attention.head_count_kv", 4),
      ("llama.rope.dimension_count", 64),
      ("general.file_type", 1),
    };
    WriteModelHeader(w, tensors.Length, numbers, Vocab);
    WriteTensorTable(w, tensors);
    WriteTensorData(w, tensors);
  }

  static void WriteString(BinaryWriter w, string s) {
    byte[] b = System.Text.Encoding.UTF8.GetBytes(s);
    w.Write((ulong)b.Length);
    w.Write(b);
  }

  static void Align(BinaryWriter w) {
    while (w.BaseStream.Position % 32 != 0) {
      w.Write((byte)0);
    }
  }

  static void WriteModelHeader(BinaryWriter w, int tensors, (string, uint)[] numbers, int vocab) {
    w.Write("GGUF"u8);
    w.Write(3u);
    w.Write((ulong)tensors);
    w.Write((ulong)(numbers.Length + 4));
    WriteString(w, "general.architecture");
    w.Write(8u);
    WriteString(w, "llama");
    foreach (var (key, value) in numbers) {
      WriteString(w, key);
      w.Write(4u);
      w.Write(value);
    }
    WriteString(w, "llama.attention.layer_norm_rms_epsilon");
    w.Write(6u);
    w.Write(1e-5f);
    WriteString(w, "tokenizer.ggml.model");
    w.Write(8u);
    WriteString(w, "llama");
    WriteString(w, "tokenizer.ggml.tokens");
    w.Write(9u);
    w.Write(8u);
    w.Write((ulong)vocab);
    for (int i = 0; i < vocab; i++) {
      WriteString(w, "t" + i);
    }
  }

  static void WriteTensorTable(BinaryWriter w, (string Name, int[] Shape)[] tensors) {
    long offset = 0;
    foreach (var (name, shape) in tensors) {
      WriteString(w, name);
      w.Write((uint)shape.Length);
      foreach (int n in shape) {
        w.Write((ulong)n);
      }
      w.Write(shape.Length == 1 ? 0u : 1u);
      w.Write((ulong)offset);
      long bytes = shape.Aggregate(1L, (a, b) => a * b) * (shape.Length == 1 ? 4 : 2);
      offset += (bytes + 31) / 32 * 32;
    }
    Align(w);
  }

  static void WriteTensorData(BinaryWriter w, (string Name, int[] Shape)[] tensors) {
    var random = new Random(1);
    foreach (var (_, shape) in tensors) {
      int count = shape.Aggregate(1, (a, b) => a * b);
      for (int i = 0; i < count; i++) {
        if (shape.Length == 1) {
          w.Write(1f);
        } else {
          w.Write(BitConverter.HalfToUInt16Bits((Half)(random.NextSingle() - .5f)));
        }
      }
      Align(w);
    }
  }

  static void UpdateScript(Action<bool, string> check) {
    string work = Directory.CreateTempSubdirectory().FullName;
    string Put(string relative, string text) {
      string p = Path.Combine(work, relative);
      Directory.CreateDirectory(Path.GetDirectoryName(p));
      File.WriteAllText(p, text);
      return p;
    }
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
      p.WaitForExit(30000);
    }
    Put("app/a.txt", "old");
    Put("app/z.txt", "old");
    Put("app/data/chats.json", "mine");
    Put("new/a.txt", "new");
    Put("new/z.txt", "new");
    Put("new/data/chats.json", "theirs");
    Apply();
    check(
      !Directory.Exists(Path.Combine(work, "new")),
      "a finished update removes its unpacked copy"
    );
    check(
      Read("app/a.txt") == "new" && Read("app/data/chats.json") == "mine",
      "update replaces the program and leaves data alone"
    );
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
    check(
      Read("app/a.txt") == "old" && File.Exists(Path.Combine(work, "app/data/crash.log")),
      "a failed update restores the old files and logs why"
    );
    check(!Updater.CanInstall(work, work + "\\bin"), "a source build never replaces itself");
    Directory.Delete(work, true);
  }

  static async Task FakeEngine(string dir, Action<bool, string> check) {
    var v = Settings.Defaults();
    v["model"] = Path.Combine(dir, "llama-server.exe");
    v["port"] = "8189";
    v["minFreeStart"] = "2";
    v["maxVramIdle"] = "7";
    v["chatSnapshot"] = "true";
    v["cacheStats"] = v["chatSnapshot"];
    v["apiKey"] = "test-key-123";
    var engine = new Engine();
    var none = CancellationToken.None;
    string slots = Directory.CreateTempSubdirectory().FullName;
    string fakeExe = Path.Combine(dir, "llama-server.exe");
    CheckOptionList(check, fakeExe);
    var problems = await engine.Start(dir, v, slots, none).ConfigureAwait(false);
    check(
      problems.Count == 0 && engine.Status == Engine.State.Ready,
      "loads and waits for /health " + string.Join(" ", problems)
    );
    CancellationTokenSource stop = await CheckStreaming(check, engine, none, slots);
    int pid = System.Diagnostics.Process.GetProcessesByName("llama-server").Single().Id;
    engine.Stop();
    check(
      engine.Status == Engine.State.Off
        && System.Diagnostics.Process.GetProcessesByName("llama-server").All(p => p.Id != pid),
      "unload ends the engine process"
    );
    await CheckDownloads(dir, check, v, engine, none, slots);
    await Optimize(dir, v, check).ConfigureAwait(false);
    await CheckSummaries(dir, check, v, engine, none, slots);
    v["minFreeStart"] = "999";
    check(
      (await engine.Start(dir, v, slots, none).ConfigureAwait(false)).Count == 1,
      "refuses to load without enough free RAM"
    );
    Directory.Delete(slots, true);
  }

  static void CheckOptionList(Action<bool, string> check, string fakeExe) {
    var plain = Engines.ReadFlags(fakeExe);
    check(
      plain != null
        && plain.Contains("-ub")
        && !plain.Contains("--moe-cache-mib")
        && !EngineFinder.LooksLikeCrux(plain),
      "the engine's --help is read, and a stock option list is not taken for " + "CruxVK"
    );
    Environment.SetEnvironmentVariable("FAKE_CRUX", "1");
    Environment.SetEnvironmentVariable("FAKE_HOTSWITCH", "1");
    var crux = Engines.ReadFlags(fakeExe);
    check(
      EngineFinder.LooksLikeCrux(crux) && HotSwitch.RequiredFlags.All(crux.Contains),
      "a CruxVK option list with the hot switch options is recognised"
    );
    Environment.SetEnvironmentVariable("FAKE_CRUX", null);
    Environment.SetEnvironmentVariable("FAKE_HOTSWITCH", null);
  }

  static async Task<CancellationTokenSource> CheckStreaming(
    Action<bool, string> check,
    Engine engine,
    CancellationToken none,
    string slots
  ) {
    var messages = new System.Text.Json.Nodes.JsonArray(
      new System.Text.Json.Nodes.JsonObject { ["role"] = "user", ["content"] = "hi" }
    );
    var tokens = await engine.Tokens(messages, false, none).ConfigureAwait(false);
    check(tokens.Count == 20000, "counts prompt tokens");
    await Snapshots
      .Prefill(engine, slots, "id", tokens, 8192, _ => { }, none)
      .ConfigureAwait(false);
    check(
      Snapshots.Best(slots, "id", tokens) == 16384,
      "document checkpoints are saved and found again"
    );
    string text = "";
    using var stop = new CancellationTokenSource();
    try {
      await engine
        .Stream(
          new(),
          j => {
            text += (string)j["choices"][0]["delta"]["content"];
            if (text.Length >= 6) {
              stop.Cancel();
            }
          },
          stop.Token
        )
        .ConfigureAwait(false);
    } catch (OperationCanceledException) { }
    check(
      stop.IsCancellationRequested && text.Length is >= 6 and < 60,
      "streams a reply and the stop button cuts it off"
    );
    check(
      engine.Hits == 30 && engine.Misses == 10,
      "totals expert cache hits from the engine log"
    );
    return stop;
  }

  static async Task CheckDownloads(
    string dir,
    Action<bool, string> check,
    Dictionary<string, string> v,
    Engine engine,
    CancellationToken none,
    string slots
  ) {
    byte[] blob = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
    string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(blob));
    await engine.Start(dir, v, slots, none).ConfigureAwait(false);
    string target = Path.Combine(slots, "dl", "m.gguf");
    Directory.CreateDirectory(Path.GetDirectoryName(target));
    File.WriteAllBytes(target + ".part", blob[..1000]);
    await Models
      .Download("http://127.0.0.1:8189/file", target, blob.Length, hash, _ => { }, none)
      .ConfigureAwait(false);
    check(
      File.ReadAllBytes(target).SequenceEqual(blob),
      "download resumes a partial file and verifies it"
    );
    File.Delete(target);
    bool rejected = false;
    try {
      await Models
        .Download(
          "http://127.0.0.1:8189/file",
          target,
          blob.Length,
          new string('0', 64),
          _ => { },
          none
        )
        .ConfigureAwait(false);
    } catch {
      rejected = true;
    }
    check(
      rejected && !File.Exists(target) && !File.Exists(target + ".part"),
      "download with a wrong checksum is deleted"
    );
    engine.Stop();
  }

  static async Task CheckSummaries(
    string dir,
    Action<bool, string> check,
    Dictionary<string, string> v,
    Engine engine,
    CancellationToken none,
    string slots
  ) {
    var talk = Enumerable
      .Range(0, 10)
      .Select(i => new Msg { Role = i % 2 == 0 ? "user" : "assistant", Content = "turn " + i })
      .ToList();
    check(
      SmartContext.Cut(talk) == 6 && SmartContext.Cut(talk.Take(3).ToList()) == 0,
      "summarizing keeps the last turns and starts on a user message"
    );
    var summed = new Chat { Messages = talk, Summarized = 6 };
    check(
      SmartContext.Skip(summed, false) == 0 && SmartContext.Skip(summed, true) == 6,
      "turning summaries off sends every message again"
    );
    await engine.Start(dir, v, slots, none).ConfigureAwait(false);
    check(
      await SmartContext.Summarize(engine, talk, null, 4096, none).ConfigureAwait(false) == "10",
      "older turns are summarized by the model"
    );
    engine.Stop();
  }

  static readonly List<string> _log = new();
  static int _failed;

  static void Check(bool ok, string what) {
    _log.Add((ok ? "ok   " : "FAIL ") + what);
    if (!ok) {
      _failed++;
    }
  }
}
