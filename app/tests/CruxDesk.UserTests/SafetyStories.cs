using FlaUI.Core.WindowsAPI;

namespace CruxDesk.UserTests;

public class SafetyStories {
  [Fact]
  public void A_file_is_not_written_when_the_user_presses_Enter_on_the_question() =>
    Desk.Story(
      "refuse-write",
      d => {
        d.Send("write a note");
        d.Dialog("Allow the AI");
        d.Key(VirtualKeyShort.RETURN);
        var reply = d.Reply("write a note");
        Assert.Contains("[denied]", (string)reply["Content"]);
        Assert.False(File.Exists(Path.Combine(d.Work, "note.txt")));
      },
      Tools
    );

  [Fact]
  public void A_file_is_written_once_the_user_allows_it() =>
    Desk.Story(
      "allow-write",
      d => {
        d.Send("write a note");
        d.Answer("Allow once", "Allow the AI");
        Assert.Contains("[tool] write_file", (string)d.Reply("write a note")["Content"]);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(d.Work, "note.txt")));
      },
      Tools
    );

  [Fact]
  public void A_dangerous_context_size_is_flagged_and_nothing_is_sent() =>
    Desk.Story(
      "bad-context",
      d => {
        d.Click("OpenSettings");
        Desk.Until(
          () => d.Id("ProfileState").Name.Contains("at least 512"),
          "the problem under the profile"
        );
      },
      d => {
        d.Settings["ctx"] = "100";
      }
    );

  [Fact]
  public void Sending_with_a_dangerous_setting_is_refused() =>
    Desk.Story(
      "bad-send",
      d => {
        d.Send("hello");
        Desk.Until(() => d.Warning.Contains("at least 512"), "the refusal");
        Assert.Null(d.Saved("hello"));
        Assert.Empty(d.Requests());
      },
      d => d.Settings["ctx"] = "100"
    );

  [Fact]
  public void With_automatic_loading_off_nothing_loads_by_itself() =>
    Desk.Story(
      "no-auto-load",
      d => {
        d.Send("hello");
        Desk.Until(() => d.Warning.Contains("not loaded"), "the explanation");
        Assert.Equal(0, System.Diagnostics.Process.GetProcessesByName("llama-server").Length);
        Assert.Equal("hello", d.Text("Input"));
      },
      d => d.Settings["autoLoad"] = "false"
    );

  static void Tools(Desk d) {
    d.Settings["tools"] = "true";
    d.Settings["toolsFolder"] = d.Work;
  }
}
