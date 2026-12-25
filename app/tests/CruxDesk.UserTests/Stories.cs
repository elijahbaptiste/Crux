using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.WindowsAPI;

namespace CruxDesk.UserTests;

public class ChatStories
{
    [Fact]
    public void A_new_user_without_a_model_is_told_what_to_do() => Desk.Story("first-run", d =>
    {
        Assert.Contains("First click Models", d.Screen());
        d.Send("hello");
        Desk.Until(() => d.Warning.Contains("No model chosen"), "the warning about the model");
        d.Click("WarningClose");
        Desk.Until(() => !d.Shows("WarningText"), "the warning goes away");
        Assert.Null(d.Saved("hello"));
    }, d => d.Settings["model"] = "");

    [Fact]
    public void Load_and_unload_with_the_button() => Desk.Story("load-unload", d =>
    {
        Assert.Equal("Model not loaded", d.Status);
        d.Click("LoadButton");
        Desk.Until(() => d.Status == "Ready", "Ready", 60);
        Assert.Equal("Unload model", d.Id("LoadButton").Name);
        d.Click("LoadButton");
        Desk.Until(() => d.Status == "Model not loaded", "unloaded");
        Desk.Until(() => System.Diagnostics.Process.GetProcessesByName("llama-server").Length == 0, "the engine is gone");
    });

    [Fact]
    public void Send_a_message_and_read_the_reply() => Desk.Story("send", d =>
    {
        d.Send("good morning");
        var reply = d.Reply("good morning");
        Assert.StartsWith("abab", (string)reply["Content"]);
        Desk.Until(() => d.Screen(d.Id("Scroll")).Contains("abababab"), "the reply on screen");
        Assert.Contains("good morning", d.Screen(d.Id("Scroll")));
        Assert.Contains("good morning", d.Screen(d.Id("ChatList"))); // the chat is named after it
        Assert.Equal("", d.Text("Input"));
    });

    [Fact]
    public void Enter_sends_and_Shift_Enter_makes_a_new_line() => Desk.Story("keys", d =>
    {
        d.Type("Input", "first line");
        d.Id("Input").Focus(); d.Key(VirtualKeyShort.END);
        d.Key(VirtualKeyShort.RETURN, VirtualKeyShort.SHIFT);
        Desk.Until(() => d.Text("Input").Contains('\n'), "a new line");
        Assert.Null(d.Saved("first line"));
        d.Key(VirtualKeyShort.RETURN);
        d.Reply("first line");
    });

    [Fact]
    public void Stop_ends_a_long_reply_and_the_app_carries_on() => Desk.Story("stop", d =>
    {
        d.Send("take your time");
        Desk.Until(() => d.Shows("StopButton") && d.Status == "Answering", "answering", 60);
        Thread.Sleep(1500);
        d.Click("StopButton");
        var reply = d.Reply("take your time");
        Assert.Contains("Stopped", (string)reply["Note"]);
        Assert.InRange(((string)reply["Content"]).Length, 2, 1100);
        Desk.Until(() => d.Shows("SendButton"), "Send is back");
        d.Click("NewChat"); d.Send("still there"); d.Reply("still there");
    });

    [Fact]
    public void Escape_also_stops() => Desk.Story("escape", d =>
    {
        d.Send("take your time");
        Desk.Until(() => d.Status == "Answering", "answering", 60);
        d.Id("Input").Focus(); d.Key(VirtualKeyShort.ESCAPE);
        Assert.Contains("Stopped", (string)d.Reply("take your time")["Note"]);
    });

    [Fact]
    public void A_message_in_another_chat_waits_its_turn() => Desk.Story("queue", d =>
    {
        d.Send("take your time");
        Desk.Until(() => d.Status == "Answering", "answering", 60);
        d.Click("NewChat");
        d.Type("Input", "second question"); // Send is hidden while a reply is written, so Enter queues the message
        d.Id("Input").Focus(); d.Key(VirtualKeyShort.RETURN);
        Desk.Until(() => d.Screen(d.Id("Scroll")).Contains("Waiting for the earlier reply"), "the waiting note");
        Assert.DoesNotContain("assistant", d.Saved("second question").ToJsonString());
        d.Click("StopButton");
        d.Reply("second question");
    });

    [Fact]
    public void Regenerate_replaces_Branch_copies_and_Edit_puts_the_text_back() => Desk.Story("actions", d =>
    {
        d.Send("tell me something"); d.Reply("tell me something");
        Desk.Until(() => d.Shows("SendButton"), "done");
        d.Press("Regenerate");
        Desk.Until(() => d.Requests().Count == 2 && d.Shows("SendButton"), "a second answer", 60);
        Assert.Equal(2, d.Saved("tell me something")["Messages"].AsArray().Count);
        d.Press("Branch");
        Desk.Until(() => d.Chats().Count == 2, "a second chat");
        Assert.Contains("(branch)", d.Screen(d.Id("ChatList")));
        d.Press("Edit");
        Desk.Until(() => d.Text("Input") == "tell me something", "the text is back in the box");
        Assert.Equal(3, d.Chats().Count);
    });

    [Fact]
    public void Deleting_a_chat_asks_first() => Desk.Story("delete", d =>
    {
        d.Send("delete me later"); d.Reply("delete me later");
        Desk.Until(() => d.Shows("SendButton"), "done");
        AutomationElement Cross() => d.Id("ChatList").FindFirstDescendant(c => c.ByControlType(ControlType.Button));
        Desk.Invoke(Cross());
        d.Answer("Cancel");
        Assert.NotNull(d.Saved("delete me later"));
        Desk.Invoke(Cross());
        d.Answer("OK");
        Desk.Until(() => d.Saved("delete me later") == null, "the chat is gone");
    });

    [Fact]
    public void An_engine_crash_is_explained_and_the_next_message_works() => Desk.Story("crash", d =>
    {
        d.Send("please crash");
        Desk.Until(() => d.Shows("SendButton") && d.Saved("please crash") != null && d.Status == "Model not loaded", "the crash is noticed", 60);
        Desk.Until(() => (d.Warning + d.Screen(d.Id("Scroll"))).Contains("stopped by itself") || (string)d.Reply("please crash")["Note"] != null, "an explanation");
        d.Click("NewChat"); d.Send("are you back");
        Assert.StartsWith("abab", (string)d.Reply("are you back")["Content"]);
    });

    [Fact]
    public void An_engine_error_is_shown() => Desk.Story("error", d =>
    {
        d.Send("please fail");
        Desk.Until(() => (d.Warning + d.Screen(d.Id("Scroll"))).Contains("asked to fail"), "the engine's message", 60);
        Desk.Until(() => d.Shows("SendButton"), "Send is back");
    });

    [Fact]
    public void Chats_and_settings_are_still_there_after_a_restart() => Desk.Story("restart", d =>
    {
        d.Send("remember this"); d.Reply("remember this");
        Desk.Until(() => d.Shows("SendButton"), "done");
        d.Click("ThemeButton");
        d.Close();
        Assert.True((bool)d.Prefs()["Light"]);
        Assert.Equal(0, System.Diagnostics.Process.GetProcessesByName("llama-server").Length);
        d.Start();
        Desk.Until(() => d.Screen(d.Id("Scroll")).Contains("remember this"), "the old chat on screen");
    });

    [Fact]
    public void An_attached_file_is_sent_with_the_question() => Desk.Story("attach", d =>
    {
        d.Click("AttachButton");
        var dialog = d.Dialog();
        var name = Desk.Get(() => dialog.FindFirstDescendant(c => c.ByAutomationId("1148").And(c.ByControlType(ControlType.Edit))), "the file name box");
        name.AsTextBox().Text = Path.Combine(d.Work, "cats.txt");
        d.Key(VirtualKeyShort.RETURN);
        Desk.Until(() => d.Buttons("cats.txt  ✕").Length == 1, "the attachment");
        d.Send("what is in the file");
        d.Reply("what is in the file");
        Assert.Contains(d.Requests(), r => r.Contains("The cat sleeps on the radiator."));
    });
}

public class SafetyStories
{
    static void Tools(Desk d) { d.Settings["tools"] = "true"; d.Settings["toolsFolder"] = d.Work; }

    [Fact]
    public void A_file_is_not_written_when_the_user_presses_Enter_on_the_question() => Desk.Story("refuse-write", d =>
    {
        d.Send("write a note");
        d.Dialog("Allow the AI");
        d.Key(VirtualKeyShort.RETURN); // Cancel is the default button
        var reply = d.Reply("write a note");
        Assert.Contains("[denied]", (string)reply["Content"]);
        Assert.False(File.Exists(Path.Combine(d.Work, "note.txt")));
    }, Tools);

    [Fact]
    public void A_file_is_written_once_the_user_allows_it() => Desk.Story("allow-write", d =>
    {
        d.Send("write a note");
        d.Answer("Allow once", "Allow the AI");
        Assert.Contains("[tool] write_file", (string)d.Reply("write a note")["Content"]);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(d.Work, "note.txt")));
    }, Tools);

    [Fact]
    public void A_dangerous_context_size_is_flagged_and_nothing_is_sent() => Desk.Story("bad-context", d =>
    {
        d.Click("OpenSettings");
        Desk.Until(() => d.Id("ProfileState").Name.Contains("at least 512"), "the problem under the profile");
    }, d => { d.Settings["ctx"] = "100"; });

    [Fact]
    public void Sending_with_a_dangerous_setting_is_refused() => Desk.Story("bad-send", d =>
    {
        d.Send("hello");
        Desk.Until(() => d.Warning.Contains("at least 512"), "the refusal");
        Assert.Null(d.Saved("hello"));
        Assert.Empty(d.Requests());
    }, d => d.Settings["ctx"] = "100");

    [Fact]
    public void With_automatic_loading_off_nothing_loads_by_itself() => Desk.Story("no-auto-load", d =>
    {
        d.Send("hello");
        Desk.Until(() => d.Warning.Contains("not loaded"), "the explanation");
        Assert.Equal(0, System.Diagnostics.Process.GetProcessesByName("llama-server").Length);
        Assert.Equal("hello", d.Text("Input")); // the words are not lost
    }, d => d.Settings["autoLoad"] = "false");
}

public class SettingsStories
{
    static AutomationElement Find(Desk d, string search, ControlType type)
    {
        d.Type("Search", search);
        return Desk.Get(() => d.Id("SettingsTabs").FindAllDescendants(c => c.ByControlType(type)).FirstOrDefault(e => !e.IsOffscreen), $"a {type} for {search}");
    }

    [Fact]
    public void Instructions_typed_in_Settings_reach_the_engine() => Desk.Story("instructions", d =>
    {
        d.Click("OpenSettings");
        Find(d, "Instructions for the AI", ControlType.Edit).AsTextBox().Text = "Answer like a pirate.";
        d.Click("CloseSettings");
        d.Send("hello"); d.Reply("hello");
        var sent = JsonNode.Parse(d.Requests().Single());
        Assert.Equal("system", (string)sent["messages"][0]["role"]);
        Assert.Equal("Answer like a pirate.", (string)sent["messages"][0]["content"]);
    });

    [Fact]
    public void The_search_box_narrows_the_settings() => Desk.Story("search", d =>
    {
        d.Click("OpenSettings");
        d.Type("Search", "Temperature");
        Desk.Until(() => d.Screen(d.Id("SettingsTabs")).Contains("Temperature"), "the setting");
        d.Type("Search", "zzzz-no-such-setting");
        Desk.Until(() => !d.Screen(d.Id("SettingsTabs")).Contains("Temperature"), "nothing left");
    });

    [Fact]
    public void Save_a_profile_keep_it_after_a_restart_and_delete_it() => Desk.Story("profiles", d =>
    {
        d.Click("OpenSettings");
        d.Type("ProfileName", "My profile");
        d.Click("SaveProfile");
        Desk.Until(() => File.ReadAllText(Path.Combine(d.Data, "profiles.json")).Contains("My profile"), "saved");
        d.Close(); d.Start();
        Assert.Equal("My profile", (string)d.Prefs()["Profile"]);
        d.Click("OpenSettings");
        d.Click("DeleteProfile");
        d.Answer("OK");
        Desk.Until(() => !File.ReadAllText(Path.Combine(d.Data, "profiles.json")).Contains("My profile"), "deleted");
    });

    [Fact]
    public void A_built_in_profile_name_cannot_be_taken() => Desk.Story("builtin-name", d =>
    {
        d.Click("OpenSettings");
        d.Type("ProfileName", "64K");
        d.Click("SaveProfile");
        Desk.Until(() => d.Warning.Contains("built-in"), "the refusal");
    });

    [Fact]
    public void Hot_switch_explains_why_it_is_not_available() => Desk.Story("hotswitch", d =>
    {
        d.Click("OpenSettings");
        d.Type("Search", "hot switch");
        Desk.Until(() => d.Screen(d.Id("SettingsTabs")).Contains("only available on the CruxVK"), "the explanation");
    }, d => d.Settings["engineKind"] = "llamacpp");

    [Fact]
    public void Every_window_opens_and_closes() => Desk.Story("windows", d =>
    {
        foreach (var (button, title) in new[] { ("OpenModels", "Models"), ("OpenPerformance", "Performance"), ("OpenOptimize", "Optimize"), ("OpenApi", "API access"), ("LogButton", "Engine log") })
        {
            d.Click(button);
            var w = d.Dialog(title);
            w.Close();
            Desk.Until(() => d.NoDialog, title + " closed");
        }
        d.Click("OpenSettings");
        d.Click("ShowCommand");
        var command = d.Dialog("What Load model will run");
        Assert.Contains("llama-server.exe", d.Screen(command));
        command.Close();
        d.Press("Find engines…");
        var finder = d.Dialog("Find engines");
        Desk.Until(() => d.Screen(finder).Contains("Ollama"), "the list", 60);
        d.Answer("Close", "Find engines");
    });

    [Fact]
    public void Chatting_through_a_server_that_is_already_running()
    {
        using var server = new Tests.FakeServer((p, _) => p == "/v1/models" ? (200, "{\"data\":[{\"id\":\"m\"}]}")
            : p == "/v1/chat/completions" ? (200, "data: {\"choices\":[{\"delta\":{\"content\":\"from the server\"}}]}\n\ndata: [DONE]\n\n") : null);
        Desk.Story("server", d =>
        {
            d.Send("hello server");
            Assert.Equal("from the server", (string)d.Reply("hello server")["Content"]);
            Assert.Equal(0, System.Diagnostics.Process.GetProcessesByName("llama-server").Length);
            d.Click("OpenApi");
            Assert.Contains(server.Url, d.Screen(d.Dialog("API access")));
        }, d => { d.Settings["engineKind"] = "external"; d.Settings["serverUrl"] = server.Url; });
    }
}
