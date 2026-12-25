global using Xunit;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CruxDesk.UserTests;

public sealed class Desk : IDisposable {
  public static readonly string AppFolder = FindApp();
  public static readonly string EngineDir = Path.Combine(
    AppFolder,
    "tests",
    "FakeEngine",
    "bin",
    "Release",
    "net10.0"
  );
  public readonly string Root = Directory.CreateTempSubdirectory("cruxdesk-user-").FullName;
  public readonly Dictionary<string, string> Settings = new();
  readonly UIA3Automation _automation = new();

  public string Data => Path.Combine(Root, "data");

  public string Work => Path.Combine(Root, "work");

  public int Port { get; } = Tests.Ports.Free();

  public Window Window => _app.GetMainWindow(_automation, TimeSpan.FromSeconds(30));

  public string Status => Id("StatusText").Name;

  public string Warning => Shows("WarningText") ? Text("WarningText") : "";

  public bool NoDialog => Windows().Length == 0;

  Application _app;

  public Desk() {
    Close_leftovers();
    Directory.CreateDirectory(Data);
    Directory.CreateDirectory(Work);
    File.WriteAllText(Path.Combine(Work, "model.gguf"), "x");
    File.WriteAllText(Path.Combine(Work, "cats.txt"), "The cat sleeps on the radiator.");
    foreach (
      var (k, v) in new[] {
        ("engineDir", EngineDir),
        ("model", Path.Combine(Work, "model.gguf")),
        ("port", "" + Port),
        ("minFreeStart", "1"),
        ("maxVramIdle", "999"),
        ("maxVram", "999"),
        ("extraEnv", "FAKE_REQUESTS=" + Path.Combine(Root, "requests.jsonl")),
      }
    ) {
      Settings[k] = v;
    }
  }

  public Desk Start() {
    string prefs = Path.Combine(Data, "prefs.json");
    if (!File.Exists(prefs)) {
      File.WriteAllText(
        prefs,
        JsonSerializer.Serialize(
          new {
            Profile = "32K balanced",
            Values = Settings,
            SkipUpdateCheck = true,
            VramAsked = true,
          }
        )
      );
    }
    var info = new ProcessStartInfo(
      Path.Combine(AppFolder, "bin", "Release", "net10.0-windows", "CruxDesk.exe")
    ) {
      UseShellExecute = false,
    };
    info.Environment["CRUXDESK_DATA"] = Data;
    _app = Application.Launch(info);
    Until(
      () => Window.FindFirstDescendant(c => c.ByAutomationId("SendButton")) != null,
      "the window appears",
      60
    );
    Window.Focus();
    return this;
  }

  public static void Until(Func<bool> done, string what, int seconds = 30) {
    var clock = Stopwatch.StartNew();
    Exception last = null;
    while (clock.Elapsed.TotalSeconds < seconds) {
      try {
        if (done()) {
          return;
        }
      } catch (Exception e) {
        last = e;
      }
      Thread.Sleep(100);
    }
    Assert.Fail($"Waited {seconds} s for: {what}. {last?.Message}");
  }

  public static T Get<T>(Func<T> find, string what, int seconds = 30)
    where T : class {
    T found = null;
    Until(() => (found = find()) != null, what, seconds);
    return found;
  }

  public AutomationElement Id(string id, AutomationElement under = null) =>
    Get(() => (under ?? Window).FindFirstDescendant(c => c.ByAutomationId(id)), id);

  public bool Shows(string id) =>
    Window.FindFirstDescendant(c => c.ByAutomationId(id)) is { } e && !e.IsOffscreen;

  public void Click(string id, AutomationElement under = null) => Invoke(Id(id, under));

  public static void Invoke(AutomationElement e) {
    Until(() => e.IsEnabled, e.Name + " is enabled");
    if (e.Patterns.Invoke.IsSupported) {
      e.Patterns.Invoke.Pattern.Invoke();
    } else if (e.Patterns.Toggle.IsSupported) {
      e.Patterns.Toggle.Pattern.Toggle();
    } else {
      e.Click();
    }
    Thread.Sleep(150);
  }

  public AutomationElement[] Buttons(string name, AutomationElement under = null) =>
    (under ?? Window).FindAllDescendants(c =>
      c.ByControlType(ControlType.Button).And(c.ByName(name))
    );

  public void Press(string name, AutomationElement under = null) =>
    Invoke(Get(() => Buttons(name, under).LastOrDefault(), "button " + name));

  public void Type(string id, string text) => Id(id).AsTextBox().Text = text;

  public string Text(string id) =>
    Id(id).Patterns.Value.IsSupported ? Id(id).Patterns.Value.Pattern.Value.Value : Id(id).Name;

  public string Screen(AutomationElement under = null) =>
    string.Join(
      "\n",
      (under ?? Window)
        .FindAllDescendants()
        .Select(e => {
          try {
            if (e.Patterns.Value.IsSupported) {
              return e.Patterns.Value.Pattern.Value.Value;
            }
            if (e.Patterns.Text.IsSupported) {
              return e.Patterns.Text.Pattern.DocumentRange.GetText(-1);
            }
            return e.Name;
          } catch {
            return "";
          }
        })
    );

  public void Key(VirtualKeyShort key, VirtualKeyShort? with = null) {
    if (with is { } w) {
      Keyboard.TypeSimultaneously(w, key);
    } else {
      Keyboard.Press(key);
    }
    if (with == null) {
      Keyboard.Release(key);
    }
    Thread.Sleep(200);
  }

  public void Send(string text) {
    Type("Input", text);
    Click("SendButton");
  }

  public JsonArray Chats() {
    string f = Path.Combine(Data, "chats.json");
    try {
      return File.Exists(f) ? JsonNode.Parse(File.ReadAllText(f)).AsArray() : new JsonArray();
    } catch (Exception e) when (e is IOException or JsonException) {
      return new JsonArray();
    }
  }

  public JsonObject Saved(string firstWords) =>
    Chats()
      .Select(c => c.AsObject())
      .FirstOrDefault(c =>
        c["Messages"].AsArray().Count > 0
        && ((string)c["Messages"][0]["Content"]).StartsWith(firstWords)
      );

  public JsonNode Reply(string firstWords, int seconds = 60) {
    JsonNode reply = null;
    Until(
      () =>
        (
          reply = Saved(firstWords)
            ?["Messages"].AsArray()
            .LastOrDefault(m => (string)m["Role"] == "assistant")
        ) != null,
      "a reply to " + firstWords,
      seconds
    );
    return reply;
  }

  public JsonNode Prefs() => JsonNode.Parse(File.ReadAllText(Path.Combine(Data, "prefs.json")));

  public List<string> Requests() =>
    File.Exists(Path.Combine(Root, "requests.jsonl"))
      ? File.ReadAllLines(Path.Combine(Root, "requests.jsonl")).ToList()
      : new();

  public Window Dialog(string title = null) {
    try {
      return Get(
        () => Windows().FirstOrDefault(w => title == null || w.Title.Contains(title)),
        "the window " + title
      );
    } catch (Xunit.Sdk.XunitException e) {
      Assert.Fail(e.Message + "\n" + State());
      return null;
    }
  }

  public void Answer(string button, string title = null) {
    var d = Dialog(title);
    Invoke(
      Get(
        () =>
          d.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName(button))),
        "button " + button
      )
    );
  }

  public void Kill() {
    _app.Kill();
    Until(() => _app.HasExited, "the app is gone", 30);
    _app = null;
  }

  public void Close() {
    if (_app == null) {
      return;
    }
    Window.Close();
    Until(() => _app.HasExited, "the app closes", 30);
    _app = null;
  }

  public static void Story(string name, Action<Desk> story, Action<Desk> before = null) {
    using var desk = new Desk();
    try {
      before?.Invoke(desk);
      story(desk.Start());
      desk.Close();
      string crash = Path.Combine(desk.Data, "crash.log");
      Assert.False(File.Exists(crash), File.Exists(crash) ? File.ReadAllText(crash) : "");
    } catch {
      string keep = Directory
        .CreateDirectory(Path.Combine(AppFolder, "user-test-failures", name))
        .FullName;
      try {
        Capture.Screen().ToFile(Path.Combine(keep, "screen.png"));
      } catch { }
      foreach (
        string f in Directory.Exists(desk.Data)
          ? Directory.GetFiles(desk.Data)
          : Array.Empty<string>()
      ) {
        try {
          File.Copy(f, Path.Combine(keep, Path.GetFileName(f)), true);
        } catch { }
      }
      throw;
    }
  }

  public void Dispose() {
    try {
      if (_app != null && !_app.HasExited) {
        _app.Kill();
      }
    } catch { }
    _automation.Dispose();
    Close_leftovers();
    try {
      Directory.Delete(Root, true);
    } catch { }
  }

  static string FindApp() {
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
      if (File.Exists(Path.Combine(d.FullName, "CruxDesk.csproj"))) {
        return d.FullName;
      }
    }
    throw new Exception("CruxDesk.csproj not found above " + AppContext.BaseDirectory);
  }

  static void Close_leftovers() {
    foreach (string name in new[] { "CruxDesk", "llama-server" }) {
      foreach (var p in Process.GetProcessesByName(name)) {
        try {
          p.Kill(true);
          p.WaitForExit(5000);
        } catch { }
      }
    }
  }

  string State() {
    string List(Func<IEnumerable<AutomationElement>> find) {
      try {
        return string.Join(
          " | ",
          find()
            .Select(x =>
              $"{x.Properties.ControlType.ValueOrDefault} '"
              + $"{x.Properties.Name.ValueOrDefault}' #"
              + $"{x.Properties.AutomationId.ValueOrDefault}"
            )
        );
      } catch (Exception x) {
        return "unreadable: " + x.Message;
      }
    }
    string crash = Path.Combine(Data, "crash.log");
    return "Top-level: "
      + List(() => _app.GetAllTopLevelWindows(_automation))
      + "\nThis process on the desktop: "
      + List(() => _automation.GetDesktop().FindAllChildren(c => c.ByProcessId(_app.ProcessId)))
      + "\nWindows inside the main one: "
      + List(() => Window.FindAllDescendants(c => c.ByControlType(ControlType.Window)))
      + "\nLog button: "
      + List(() => Window.FindAllDescendants(c => c.ByAutomationId("LogButton")))
      + "\nLog button enabled, offscreen, bounds: "
      + LogButtonState()
      + "\nCrash log: "
      + (File.Exists(crash) ? File.ReadAllText(crash) : "none");
  }

  string LogButtonState() {
    try {
      var b = Window.FindFirstDescendant(c => c.ByAutomationId("LogButton"));
      return $"{b.IsEnabled}, {b.IsOffscreen}, {b.BoundingRectangle}, window "
        + $"{Window.BoundingRectangle}";
    } catch (Exception x) {
      return x.Message;
    }
  }

  Window[] Windows() =>
    Window
      .ModalWindows.Concat(
        Window.FindAllChildren(c => c.ByControlType(ControlType.Window)).Select(e => e.AsWindow())
      )
      .Concat(_app.GetAllTopLevelWindows(_automation).Where(w => w.Title != "CruxDesk"))
      .ToArray();
}
