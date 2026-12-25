using System.Text.Json.Nodes;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace CruxDesk.UserTests;

public class SettingsStories {
  [Fact]
  public void Instructions_typed_in_Settings_reach_the_engine() => Desk.Story("instructions", d => {
      d.Click("OpenSettings");
      Find(d, "Instructions for the AI", ControlType.Edit).AsTextBox().Text =
        "Answer like a pirate.";
      d.Click("CloseSettings");
      d.Send("hello");
      d.Reply("hello");
      var sent = JsonNode.Parse(d.Requests().Single());
      Assert.Equal("system", (string)sent["messages"][0]["role"]);
      Assert.Equal("Answer like a pirate.", (string)sent["messages"][0]["content"]);
    });

  [Fact]
  public void The_search_box_narrows_the_settings() => Desk.Story("search", d => {
      d.Click("OpenSettings");
      d.Type("Search", "Temperature");
      Desk.Until(() => d.Screen(d.Id("SettingsTabs")).Contains("Temperature"), "the setting");
      d.Type("Search", "zzzz-no-such-setting");
      Desk.Until(() => !d.Screen(d.Id("SettingsTabs")).Contains("Temperature"), "nothing left");
    });

  [Fact]
  public void Save_a_profile_keep_it_after_a_restart_and_delete_it() =>
    Desk.Story("profiles", d => {
      d.Click("OpenSettings");
      d.Type("ProfileName", "My profile");
      d.Click("SaveProfile");
      Desk.Until(
        () => File.ReadAllText(Path.Combine(d.Data, "profiles.json")).Contains("My profile"),
        "saved"
      );
      d.Close();
      d.Start();
      Assert.Equal("My profile", (string)d.Prefs()["Profile"]);
      d.Click("OpenSettings");
      d.Click("DeleteProfile");
      d.Answer("OK");
      Desk.Until(
        () => !File.ReadAllText(Path.Combine(d.Data, "profiles.json")).Contains("My profile"),
        "deleted"
      );
    });

  [Fact]
  public void A_built_in_profile_name_cannot_be_taken() => Desk.Story("builtin-name", d => {
      d.Click("OpenSettings");
      d.Type("ProfileName", "64K");
      d.Click("SaveProfile");
      Desk.Until(() => d.Warning.Contains("built-in"), "the refusal");
    });

  [Fact]
  public void Hot_switch_explains_why_it_is_not_available() =>
    Desk.Story(
      "hotswitch",
      d => {
        d.Click("OpenSettings");
        d.Type("Search", "hot switch");
        Desk.Until(
          () => d.Screen(d.Id("SettingsTabs")).Contains("only available on the CruxVK"),
          "the explanation"
        );
      },
      d => d.Settings["engineKind"] = "llamacpp"
    );

  [Fact]
  public void Every_window_opens_and_closes() => Desk.Story("windows", d => {
      foreach (
        var (button, title) in new[] {
          ("OpenModels", "Models"),
          ("OpenPerformance", "Performance"),
          ("OpenOptimize", "Optimize"),
          ("OpenApi", "API access"),
          ("LogButton", "Engine log"),
        }
      ) {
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
  public void Chatting_through_a_server_that_is_already_running() {
    using var server = new Tests.FakeServer(
      (p, _) =>
        p == "/v1/models" ? (200, "{\"data\":[{\"id\":\"m\"}]}")
        : p == "/v1/chat/completions"
          ? (
            200,
            "data: {\"choices\":[{\"delta\":{\"content\":\"from the "
              + "server\"}}]}\n\ndata: [DONE]\n\n"
          )
        : null
    );
    Desk.Story(
      "server",
      d => {
        d.Send("hello server");
        Assert.Equal("from the server", (string)d.Reply("hello server")["Content"]);
        Assert.Equal(0, System.Diagnostics.Process.GetProcessesByName("llama-server").Length);
        d.Click("OpenApi");
        Assert.Contains(server.Url, d.Screen(d.Dialog("API access")));
      },
      d => {
        d.Settings["engineKind"] = "external";
        d.Settings["serverUrl"] = server.Url;
      }
    );
  }

  static AutomationElement Find(Desk d, string search, ControlType type) {
    d.Type("Search", search);
    return Desk.Get(
      () =>
        d.Id("SettingsTabs")
          .FindAllDescendants(c => c.ByControlType(type))
          .FirstOrDefault(e => !e.IsOffscreen),
      $"a {type} for {search}"
    );
  }
}
