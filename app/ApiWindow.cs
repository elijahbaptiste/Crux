using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace CruxDesk;

public class ApiWindow : Window {
  public ApiWindow(string intro, params (string Label, string Value, bool CanCopy)[] rows) {
    Title = "API access";
    Width = 640;
    SizeToContent = SizeToContent.Height;
    MaxHeight = 600;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    SetResourceReference(BackgroundProperty, "Bg");
    SetResourceReference(ForegroundProperty, "T1");
    var page = new StackPanel { Margin = new Thickness(20) };
    page.Children.Add(
      new TextBlock {
        Text = intro,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 12),
      }
    );
    foreach (var (label, value, canCopy) in rows) {
      var caption = new TextBlock {
        Text = label,
        FontSize = 12,
        Margin = new Thickness(0, 8, 0, 2),
      };
      caption.SetResourceReference(TextBlock.ForegroundProperty, "T3");
      page.Children.Add(caption);
      var line = new DockPanel();
      if (canCopy) {
        var copy = new Button {
          Content = "Copy",
          Margin = new Thickness(8, 0, 0, 0),
          MinWidth = 64,
        };
        copy.Click += (_, _) => {
          try {
            Clipboard.SetText(value);
            copy.Content = "Copied";
          } catch {
            copy.Content = "Could not copy";
          }
        };
        DockPanel.SetDock(copy, Dock.Right);
        line.Children.Add(copy);
      }
      var field = new TextBox {
        Text = value,
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
        FontSize = 13,
      };
      AutomationProperties.SetName(field, label);
      line.Children.Add(field);
      page.Children.Add(line);
    }
    Content = new ScrollViewer {
      Content = page,
      VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
  }
}
