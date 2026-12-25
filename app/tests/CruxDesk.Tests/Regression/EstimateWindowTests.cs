using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class EstimateWindowTests {
  [Fact]
  public void Applying_a_change_updates_the_window() {
    var values = Make.Values();
    var pc = new Pc(
      "Radeon RX Vega 56",
      8,
      32,
      24,
      0.3,
      Limits.From(values, 32, 8),
      new(),
      new()
    );
    var seen = OnUiThread(() => {
      var host = new EstimateHost(
        () => values,
        () => pc,
        fix => fix.Changes.ForEach(c => values[c.Key] = c.To)
      );
      var window = new EstimateWindow(host, "moe.gguf", 15L << 30, TestModel.Mixture().Shape());
      var body = (StackPanel)((ScrollViewer)window.Content).Content;
      string before = Words(body);
      var apply = body.Children.OfType<DockPanel>().First().Children.OfType<Button>().Single();
      apply.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
      return (before, After: Words(body));
    });
    Assert.Contains("Too big", seen.before);
    Assert.Contains("Changes that would help", seen.before);
    Assert.Contains("Should run", seen.After);
    Assert.Contains("(estimated)", seen.After);
    Assert.NotEqual("", values["ncmoe"]);
  }

  static string Words(Panel body) =>
    string.Join("\n", body.Children.OfType<TextBlock>().Select(t => t.Text));

  static T OnUiThread<T>(Func<T> work) {
    T result = default;
    Exception failed = null;
    var thread = new Thread(() => {
      try {
        result = work();
      } catch (Exception e) {
        failed = e;
      }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    return failed == null ? result : throw new Exception(failed.ToString());
  }
}
