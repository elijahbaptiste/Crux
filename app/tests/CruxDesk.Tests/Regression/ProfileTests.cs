using System.Text.Json;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class ProfileTests {
  public static IEnumerable<object[]> Private =>
    Settings.All.Where(s => !ProfileFile.Shareable(s)).Select(s => new object[] { s.Key });

  [Theory, MemberData(nameof(Private))]
  public void A_file_from_someone_else_cannot_set(string key) {
    var mine = Settings.Defaults();
    var s = Settings.All.Single(x => x.Key == key);
    string hostile =
      s.Kind == Kind.Bool ? "true"
      : s.Kind == Kind.Choice ? s.Choices.Last(c => c != "")
      : "7777";
    if (hostile == mine[key]) {
      hostile =
        s.Kind == Kind.Bool ? "false"
        : s.Kind == Kind.Choice ? s.Choices.First()
        : "8888";
    }
    Assert.Equal(mine[key], ProfileFile.Import(Shared(key, hostile), mine).Values[key]);
  }

  [Theory]
  [InlineData("engineKind")]
  [InlineData("serverUrl")]
  [InlineData("remoteModel")]
  [InlineData("engineDir")]
  [InlineData("model")]
  [InlineData("extraArgs")]
  [InlineData("extraEnv")]
  [InlineData("tools")]
  [InlineData("toolsFolder")]
  [InlineData("apiLan")]
  [InlineData("apiKey")]
  [InlineData("system")]
  [InlineData("killRun")]
  [InlineData("allowBigCtx")]
  [InlineData("hsOn")]
  [InlineData("hsPreload")]
  public void Sensitive_settings_are_never_shared(string key) =>
    Assert.False(ProfileFile.Shareable(Settings.All.Single(s => s.Key == key)));

  [Fact]
  public void Export_then_import_keeps_shared_values_and_leaves_out_private_ones() {
    var mine = Make.Values(
      ("ubatch", "512"),
      ("engineDir", @"C:\secret-folder"),
      ("apiKey", "secret-key-123")
    );
    string text = ProfileFile.Export("n", mine);
    Assert.DoesNotContain("secret", text);
    var (name, back) = ProfileFile.Import(text, Settings.Defaults());
    Assert.Equal("n", name);
    Assert.Equal("512", back["ubatch"]);
  }

  [Theory]
  [InlineData("{}")]
  [InlineData("[]")]
  [InlineData("not json")]
  [InlineData("{\"cruxdeskProfile\":1}")]
  public void Anything_else_is_refused(string text) =>
    Assert.ThrowsAny<Exception>(() => ProfileFile.Import(text, Settings.Defaults()));

  [Fact]
  public void An_invalid_value_refuses_the_whole_file() =>
    Assert.ThrowsAny<Exception>(() =>
      ProfileFile.Import(Shared("ctx", "0"), Settings.Defaults())
    );

  [Fact]
  public void Long_chats_are_cut_at_a_user_turn() {
    var talk = Enumerable
      .Range(0, 10)
      .Select(i => new Msg { Role = i % 2 == 0 ? "user" : "assistant", Content = "turn " + i })
      .ToList();
    Assert.Equal(6, SmartContext.Cut(talk));
    Assert.Equal(0, SmartContext.Cut(talk.Take(3).ToList()));
    var chat = new Chat { Messages = talk, Summarized = 6 };
    Assert.Equal(0, SmartContext.Skip(chat, false));
    Assert.Equal(6, SmartContext.Skip(chat, true));
  }

  static string Shared(string key, string value) =>
    JsonSerializer.Serialize(
      new {
        cruxdeskProfile = 1,
        name = "x",
        values = new Dictionary<string, string> { [key] = value },
      }
    );
}
