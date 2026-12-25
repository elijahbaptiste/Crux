using FlaUI.Core.Definitions;

namespace CruxDesk.UserTests;

[Trait("Category", "Accessibility")]
public class ReachStories {
  static readonly ControlType[] _controls = {
    ControlType.Button,
    ControlType.Edit,
    ControlType.ComboBox,
    ControlType.CheckBox,
    ControlType.Slider,
  };

  [Fact]
  public void Every_control_has_a_name_a_screen_reader_can_say() => Desk.Story("names", d => {
      var unnamed = Unnamed(d.Window).ToList();
      d.Click("OpenSettings");
      unnamed.AddRange(Unnamed(d.Window));
      foreach (
        var (button, title) in new[] {
          ("OpenModels", "Models"),
          ("OpenPerformance", "Performance"),
          ("OpenOptimize", "Optimize"),
          ("OpenApi", "API access"),
        }
      ) {
        d.Click(button);
        var w = d.Dialog(title);
        unnamed.AddRange(Unnamed(w));
        w.Close();
        Desk.Until(() => d.NoDialog, title + " closed");
      }
      Assert.True(unnamed.Count == 0, string.Join("\n", unnamed.Distinct()));
    });

  [Fact]
  public void The_window_still_works_at_its_smallest_size() => Desk.Story("small", d => {
      d.Window.Patterns.Transform.Pattern.Resize(400, 300);
      Thread.Sleep(500);
      var window = d.Window.BoundingRectangle;
      foreach (string id in new[] { "Input", "SendButton", "LoadButton", "AttachButton" }) {
        var at = d.Id(id).BoundingRectangle;
        Assert.True(window.Contains(at), $"{id} at {at} is outside the window {window}");
      }
      d.Send("small window");
      d.Reply("small window");
    });

  static IEnumerable<string> Unnamed(FlaUI.Core.AutomationElements.AutomationElement window) =>
    window
      .FindAllDescendants()
      .Where(e =>
        _controls.Contains(e.Properties.ControlType.ValueOrDefault)
        && !e.Properties.IsOffscreen.ValueOrDefault
        && string.IsNullOrWhiteSpace(e.Properties.Name.ValueOrDefault)
        && e.Parent.Properties.ControlType.ValueOrDefault
          is not (ControlType.ScrollBar or ControlType.Slider or ControlType.ComboBox)
      )
      .Select(e =>
        $"{e.Properties.ControlType.ValueOrDefault} "
        + $"'{e.Properties.AutomationId.ValueOrDefault}' in "
        + $"{window.Properties.Name.ValueOrDefault}"
      );
}
