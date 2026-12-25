using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.WindowsAPI;

namespace CruxDesk.UserTests;

public class ChatStories {
  [Fact]
  public void A_new_user_without_a_model_is_told_what_to_do() =>
    Desk.Story(
      "first-run",
      d => {
        Assert.Contains("First click Models", d.Screen());
        d.Send("hello");
        Desk.Until(() => d.Warning.Contains("No model chosen"), "the warning about the model");
        d.Click("WarningClose");
        Desk.Until(() => !d.Shows("WarningText"), "the warning goes away");
        Assert.Null(d.Saved("hello"));
      },
      d => d.Settings["model"] = ""
    );

  [Fact]
  public void Load_and_unload_with_the_button() => Desk.Story("load-unload", d => {
      Assert.Equal("Model not loaded", d.Status);
      d.Click("LoadButton");
      Desk.Until(() => d.Status == "Ready", "Ready", 60);
      Assert.Equal("Unload model", d.Id("LoadButton").Name);
      d.Click("LoadButton");
      Desk.Until(() => d.Status == "Model not loaded", "unloaded");
      Desk.Until(
        () => System.Diagnostics.Process.GetProcessesByName("llama-server").Length == 0,
        "the engine is gone"
      );
    });

  [Fact]
  public void Send_a_message_and_read_the_reply() => Desk.Story("send", d => {
      d.Send("good morning");
      var reply = d.Reply("good morning");
      Assert.StartsWith("abab", (string)reply["Content"]);
      Desk.Until(() => d.Screen(d.Id("Scroll")).Contains("abababab"), "the reply on screen");
      Assert.Contains("good morning", d.Screen(d.Id("Scroll")));
      Assert.Contains("good morning", d.Screen(d.Id("ChatList")));
      Assert.Equal("", d.Text("Input"));
    });

  [Fact]
  public void Enter_sends_and_Shift_Enter_makes_a_new_line() => Desk.Story("keys", d => {
      d.Type("Input", "first line");
      d.Id("Input").Focus();
      d.Key(VirtualKeyShort.END);
      d.Key(VirtualKeyShort.RETURN, VirtualKeyShort.SHIFT);
      Desk.Until(() => d.Text("Input").Contains('\n'), "a new line");
      Assert.Null(d.Saved("first line"));
      d.Key(VirtualKeyShort.RETURN);
      d.Reply("first line");
    });

  [Fact]
  public void Stop_ends_a_long_reply_and_the_app_carries_on() => Desk.Story("stop", d => {
      d.Send("take your time");
      Desk.Until(() => d.Shows("StopButton") && d.Status == "Answering", "answering", 60);
      Thread.Sleep(1500);
      d.Click("StopButton");
      var reply = d.Reply("take your time");
      Assert.Contains("Stopped", (string)reply["Note"]);
      Assert.InRange(((string)reply["Content"]).Length, 2, 1100);
      Desk.Until(() => !d.Shows("StopButton"), "Send is back");
      d.Click("NewChat");
      d.Send("still there");
      d.Reply("still there");
    });

  [Fact]
  public void Escape_also_stops() => Desk.Story("escape", d => {
      d.Send("take your time");
      Desk.Until(() => d.Status == "Answering", "answering", 60);
      d.Id("Input").Focus();
      d.Key(VirtualKeyShort.ESCAPE);
      Assert.Contains("Stopped", (string)d.Reply("take your time")["Note"]);
    });

  [Fact]
  public void A_message_in_another_chat_waits_its_turn() => Desk.Story("queue", d => {
      d.Send("take your time");
      Desk.Until(() => d.Status == "Answering", "answering", 60);
      d.Click("NewChat");
      d.Type("Input", "second question");
      Desk.Until(() => d.Id("SendButton").Name == "Queue", "the Queue button");
      d.Click("SendButton");
      Desk.Until(
        () => d.Screen(d.Id("Scroll")).Contains("Waiting for the earlier reply"),
        "the waiting note"
      );
      Assert.DoesNotContain("assistant", d.Saved("second question").ToJsonString());
      d.Click("StopButton");
      d.Reply("second question");
    });

  [Fact]
  public void Regenerate_replaces_Branch_copies_and_Edit_puts_the_text_back() =>
    Desk.Story("actions", d => {
      d.Send("tell me something");
      d.Reply("tell me something");
      Desk.Until(() => !d.Shows("StopButton"), "done");
      d.Press("Regenerate");
      Desk.Until(() => d.Requests().Count == 2 && !d.Shows("StopButton"), "a second answer", 60);
      Assert.Equal(2, d.Saved("tell me something")["Messages"].AsArray().Count);
      d.Press("Branch");
      Desk.Until(() => d.Chats().Count == 2, "a second chat");
      Assert.Contains("(branch)", d.Screen(d.Id("ChatList")));
      d.Press("Edit");
      Desk.Until(() => d.Text("Input") == "tell me something", "the text is back in the box");
      Assert.Equal(3, d.Chats().Count);
    });

  [Fact]
  public void Deleting_a_chat_asks_first() => Desk.Story("delete", d => {
      d.Send("delete me later");
      d.Reply("delete me later");
      Desk.Until(() => !d.Shows("StopButton"), "done");
      AutomationElement Cross() =>
        d.Id("ChatList").FindFirstDescendant(c => c.ByControlType(ControlType.Button));
      Desk.Invoke(Cross());
      d.Answer("Cancel");
      Assert.NotNull(d.Saved("delete me later"));
      Desk.Invoke(Cross());
      d.Answer("OK");
      Desk.Until(() => d.Saved("delete me later") == null, "the chat is gone");
    });

  [Fact]
  public void An_engine_crash_is_explained_and_the_next_message_works() =>
    Desk.Story("crash", d => {
      d.Send("please crash");
      Desk.Until(
        () =>
          !d.Shows("StopButton")
          && d.Saved("please crash") != null
          && d.Status == "Model not loaded",
        "the crash is noticed",
        60
      );
      Desk.Until(
        () =>
          (d.Warning + d.Screen(d.Id("Scroll"))).Contains("stopped by itself")
          || (string)d.Reply("please crash")["Note"] != null,
        "an explanation"
      );
      d.Click("NewChat");
      d.Send("are you back");
      Assert.StartsWith("abab", (string)d.Reply("are you back")["Content"]);
    });

  [Fact]
  public void An_engine_error_is_shown() => Desk.Story("error", d => {
      d.Send("please fail");
      Desk.Until(
        () => (d.Warning + d.Screen(d.Id("Scroll"))).Contains("asked to fail"),
        "the engine's message",
        60
      );
      Desk.Until(() => !d.Shows("StopButton"), "Send is back");
    });

  [Fact]
  public void Chats_and_settings_are_still_there_after_a_restart() => Desk.Story("restart", d => {
      d.Send("remember this");
      d.Reply("remember this");
      Desk.Until(() => !d.Shows("StopButton"), "done");
      d.Click("ThemeButton");
      d.Close();
      Assert.True((bool)d.Prefs()["Light"]);
      Assert.Empty(System.Diagnostics.Process.GetProcessesByName("llama-server"));
      d.Start();
      Desk.Until(
        () => d.Screen(d.Id("Scroll")).Contains("remember this"),
        "the old chat on screen"
      );
    });

  [Fact]
  public void An_attached_file_is_sent_with_the_question() => Desk.Story("attach", d => {
      d.Click("AttachButton");
      var dialog = d.Dialog();
      var name = Desk.Get(
        () =>
          dialog.FindFirstDescendant(c =>
            c.ByAutomationId("1148").And(c.ByControlType(ControlType.Edit))
          ),
        "the file name box"
      );
      name.AsTextBox().Text = Path.Combine(d.Work, "cats.txt");
      d.Key(VirtualKeyShort.RETURN);
      Desk.Until(() => d.Buttons("cats.txt  ✕").Length == 1, "the attachment");
      d.Send("what is in the file");
      d.Reply("what is in the file");
      Assert.Contains(d.Requests(), r => r.Contains("The cat sleeps on the radiator."));
    });
}
