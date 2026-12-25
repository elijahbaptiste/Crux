using System.Diagnostics;
using FlaUI.Core.Definitions;

namespace CruxDesk.UserTests;

[Trait("Category", "Lifecycle")]
public class LifecycleStories {
  [Fact]
  public void Closing_during_a_reply_keeps_the_chat_and_stops_the_engine() =>
    Desk.Story("close-mid-reply", d => {
      Start_a_long_reply(d);
      d.Close();
      Nothing_is_left_running();
      d.Start();
      Desk.Until(() => d.Saved("take your time") != null, "the chat");
    });

  [Fact]
  public void Killing_the_app_during_a_reply_leaves_no_engine_and_readable_data() =>
    Desk.Story("killed", d => {
      Start_a_long_reply(d);
      d.Kill();
      Nothing_is_left_running();
      d.Start();
      d.Click("NewChat");
      d.Send("still works");
      d.Reply("still works");
    });

  [Fact]
  public void Minimising_during_a_reply_does_not_stop_it() => Desk.Story("minimise", d => {
      d.Send("show timings");
      d.Window.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Minimized);
      Thread.Sleep(3000);
      d.Window.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Normal);
      Assert.Equal(80, ((string)d.Reply("show timings")["Content"]).Length);
    });

  static void Start_a_long_reply(Desk d) {
    d.Send("take your time");
    Desk.Until(() => d.Status == "Answering", "the reply to start", 60);
  }

  static void Nothing_is_left_running() =>
    Desk.Until(
      () => Process.GetProcessesByName("llama-server").Length == 0,
      "the engine to stop"
    );
}
