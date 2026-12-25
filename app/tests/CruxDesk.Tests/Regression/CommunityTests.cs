using System.Net;
using System.Text.Json.Nodes;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class CommunityTests {
  static readonly Machine _vega = new("Radeon RX Vega", 8, "x16", "cpu", 8, 16, "31.0.1");

  public static IEnumerable<object[]> Seeds =>
    Directory
      .GetFiles(Path.Combine(Make.AppFolder, "..", "community"), "*.json")
      .Select(f => new object[] { Path.GetFileName(f) });

  public static IEnumerable<object[]> NeverShared =>
    Settings
      .All.Where(s => !SharedResult.Keys.Contains(s.Key))
      .Select(s => new object[] { s.Key });

  [Theory, MemberData(nameof(Seeds))]
  public void Every_shared_file_in_the_repository_is_valid(string name) {
    var r = SharedResult.Parse(
      File.ReadAllText(Path.Combine(Make.AppFolder, "..", "community", name))
    );
    Assert.StartsWith(
      SharedResult.GpuKey(r.Measured.Gpu) + "--" + SharedResult.ModelKey(r.Measured.Model),
      name
    );
    Assert.Matches("^[a-z0-9-]+\\.json$", name);
    if (r.Measured.Method == SharedResult.RecordMethod) {
      Assert.EndsWith("--seed0001.json", name);
    }
  }

  [Theory, MemberData(nameof(NeverShared))]
  public void A_shared_result_cannot_set(string key) {
    var s = Settings.All.Single(x => x.Key == key);
    var hostile = Good() with { Values = new() { [key] = s.Default } };
    Assert.ThrowsAny<Exception>(() => SharedResult.Parse(hostile.ToJson()));
    Assert.ThrowsAny<Exception>(() => hostile.ApplyTo(Settings.Defaults()));
  }

  [Theory]
  [InlineData("ctx", "511")]
  [InlineData("ctx", "262145")]
  [InlineData("batch", "-1")]
  [InlineData("ubatch", "99999")]
  [InlineData("moeCache", "100000")]
  [InlineData("threads", "0")]
  [InlineData("threads", "8 --host 0.0.0.0")]
  [InlineData("cpuShare", "1.5")]
  [InlineData("cpuShare", "NaN")]
  [InlineData("ngl", "1e2")]
  [InlineData("ctx", "")]
  [InlineData("loadMode", "mlock")]
  [InlineData("overrideTensor", ".*=CPU")]
  [InlineData("ctk", "q9")]
  [InlineData("faVega", "1")]
  [InlineData("specType", null)]
  public void Unsafe_values_are_refused(string key, string value) =>
    Assert.ThrowsAny<Exception>(() =>
      SharedResult.Parse((Good() with { Values = new() { [key] = value } }).ToJson())
    );

  [Theory]
  [InlineData("measured", "apiKey", "secret")]
  [InlineData("measured", "gpu", "")]
  [InlineData("measured", "model", "C:\\Users\\someone\\m.gguf")]
  [InlineData("measured", "cpu", "two\nlines")]
  [InlineData("values", "extraArgs", "--host 0.0.0.0")]
  [InlineData(null, "command", "calc.exe")]
  public void Extra_or_private_fields_are_refused(string part, string key, string value) {
    var root = JsonNode.Parse(Good().ToJson()).AsObject();
    var into = part == null ? root : root[part].AsObject();
    into[key] = value;
    Assert.ThrowsAny<Exception>(() => SharedResult.Parse(root.ToJsonString()));
  }

  [Fact]
  public void A_huge_file_is_refused() =>
    Assert.ThrowsAny<Exception>(() =>
      SharedResult.Parse(Good().ToJson() + new string(' ', SharedResult.MaximumBytes))
    );

  [Fact]
  public void A_good_result_survives_a_round_trip() {
    var back = SharedResult.Parse(Good().ToJson());
    Assert.Equal(Good().Measured, back.Measured);
    Assert.Equal("34", back.Values["ncmoe"]);
    Assert.Equal(Good().FileName, back.FileName);
  }

  [Theory]
  [InlineData("0 (stand-in)", 3, 5, 10, "stand-in")]
  [InlineData("", 3, 5, 10, "version")]
  [InlineData("0 (unknown)", 3, 5, 10, "version")]
  [InlineData("13171 (88405c1af)", 2, 5, 10, "incomplete")]
  [InlineData("13171 (88405c1af)", 3, 4, 10, "answer check")]
  [InlineData("13171 (88405c1af)", 3, 5, 0, "incomplete")]
  public void A_bad_run_is_never_a_valid_result(
    string version,
    int runs,
    int passed,
    double speed,
    string why
  ) {
    var r = Good();
    r = r with {
      Measured = r.Measured with {
        EngineVersion = version,
        Runs = runs,
        ChecksPassed = passed,
        ReplyPerSecond = speed,
      },
    };
    Assert.Contains(r.Problems(), p => p.Contains(why));
    var card = BenchmarkCard.Lines(r, new List<string>());
    Assert.Contains(card, l => l.Text.StartsWith(BenchmarkCard.Invalid));
    Assert.ThrowsAny<Exception>(() => SharedResult.Parse(r.ToJson()));
  }

  [Fact]
  public void A_good_card_shows_the_run_and_no_warning() {
    var card = string.Join(
      "\n",
      BenchmarkCard.Lines(Good(), new List<string>()).Select(l => l.Text)
    );
    Assert.DoesNotContain(BenchmarkCard.Invalid, card);
    foreach (
      string want in new[] {
        "Radeon RX Vega, 8 GB",
        "Writes 10.7 tok/s",
        "Median of 3 runs",
        "5 of 5 right",
        "13171 (88405c1af)",
        "ncmoe 34",
      }
    ) {
      Assert.Contains(want, card);
    }
  }

  [Fact]
  public void Applying_changes_speed_settings_only() {
    var mine = Make.Values(
      ("model", @"C:\m.gguf"),
      ("apiKey", "secret-key-123"),
      ("maxVram", "7"),
      ("temperature", "0.2"),
      ("ubatch", "256"),
      ("moeCache", "512")
    );
    var next = Good().ApplyTo(mine);
    Assert.Equal("34", next["ncmoe"]);
    Assert.Equal("1024", next["ubatch"]);
    Assert.Equal(Settings.Defaults()["moeCache"], next["moeCache"]);
    foreach (string key in new[] { "model", "apiKey", "maxVram", "temperature" }) {
      Assert.Equal(mine[key], next[key]);
    }
  }

  [Fact]
  public void The_original_vega_profile_can_be_shared_whole() {
    var vega = Settings.BuiltIn.First(b => b.Name.StartsWith("CruxVK: RX Vega")).Values;
    Assert.Empty(SharedResult.Unshared(vega));
    var r = Good() with { Values = SharedResult.Pick(vega) };
    Assert.Empty(r.Problems());
  }

  [Theory]
  [InlineData("extraArgs", "--no-warmup")]
  [InlineData("powerMode", "quiet")]
  [InlineData("faTune", "4,16,64,256,8,0,0")]
  public void Settings_a_shared_file_cannot_hold_are_reported(string key, string value) =>
    Assert.Single(SharedResult.Unshared(Make.Values((key, value))));

  [Fact]
  public void Suggestions_need_the_same_card_and_put_the_same_model_first() {
    var same = Good();
    var other = Good() with { Measured = same.Measured with { Model = "other.gguf" } };
    var card = Good() with { Measured = same.Measured with { Gpu = "Radeon RX 6600" } };
    var memory = Good() with { Measured = same.Measured with { VramGiB = 16 } };
    var got = Community.Suggest(
      new[] { other, card, memory, same },
      _vega with {
        Gpu = "AMD Radeon(TM) RX Vega",
      },
      @"D:\models\model-00001-of-00002.gguf"
    );
    Assert.Equal(new[] { same, other }, got.Select(s => s.Result));
    Assert.True(got[0].SameModel);
    Assert.True(got[0].SameDriver);
    Assert.Contains("DIFFERENT model", Community.Describe(got[1]));
  }

  [Fact]
  public async Task Fetching_reads_only_files_for_this_card_and_skips_bad_ones() {
    var asked = new List<string>();
    var (results, skipped) = await Community.Fetch(
      "Radeon RX Vega",
      (url, _) => {
        asked.Add(url);
        return Task.FromResult(
          url == Community.Listing
            ? "[{\"name\":\"radeon-rx-vega--a--1.json\"},"
              + "{\"name\":\"radeon-rx-vega--b--2.json\"},"
              + "{\"name\":\"radeon-rx-vega--../x.json\"},"
              + "{\"name\":\"geforce-rtx-3060--c--3.json\"},{\"name\":\"README.md\"}]"
          : url.EndsWith("--a--1.json") ? Good().ToJson()
          : "{}"
        );
      },
      CancellationToken.None
    );
    Assert.Single(results);
    Assert.Equal(1, skipped);
    Assert.Equal(3, asked.Count);
    Assert.All(asked.Skip(1), u => Assert.StartsWith(Community.Files + "radeon-rx-vega--", u));
  }

  [Fact]
  public async Task A_library_that_does_not_exist_yet_is_empty() {
    var (results, skipped) = await Community.Fetch(
      "card",
      (_, _) => throw new HttpRequestException("no", null, HttpStatusCode.NotFound),
      CancellationToken.None
    );
    Assert.Empty(results);
    Assert.Equal(0, skipped);
  }

  [Fact]
  public void Sharing_opens_a_new_file_page_with_exactly_the_data() {
    var (url, copy) = Community.Submission(Good());
    Assert.False(copy);
    Assert.StartsWith(
      "https://github.com/elijahbaptiste/Crux/new/main?filename=community/radeon-rx-vega--",
      url
    );
    Assert.Equal(Good().ToJson(), Uri.UnescapeDataString(url.Split("&value=")[1]));
  }

  [Fact]
  public void A_file_name_holding_the_user_name_is_noticed() {
    var r = Good() with { Measured = Good().Measured with { Model = "Sam-finetune.gguf" } };
    Assert.True(r.Mentions("sam", "PC"));
    Assert.False(Good().Mentions("sam", "PC"));
  }

  public static SharedResult Good() =>
    new(
      "Vega test",
      new() { ["ncmoe"] = "34", ["ubatch"] = "1024" },
      new Measured {
        Method = SharedResult.AppMethod,
        Date = "2026-12-25",
        App = "0.1.0",
        EngineKind = "cruxvk",
        EngineVersion = "13171 (88405c1af)",
        Gpu = "Radeon RX Vega",
        VramGiB = 8,
        Driver = "31.0.1",
        Cpu = "cpu",
        Cores = 8,
        RamGiB = 16,
        Os = "Windows 10.0.26100",
        Model = "model.gguf",
        ModelBytes = 100,
        Runs = 3,
        PromptTokens = 3000,
        ReplyTokens = 128,
        PromptPerSecond = 173.9,
        ReplyPerSecond = 10.72,
        ChecksPassed = 5,
        ChecksTotal = 5,
      }
    );
}
