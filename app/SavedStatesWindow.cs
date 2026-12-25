using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace CruxDesk;

public class SavedStatesWindow : Window {
  readonly string _folder;
  readonly double _budgetGiB;
  readonly StackPanel _page = new() { Margin = new Thickness(20) };

  public SavedStatesWindow(string folder, double budgetGiB) {
    _folder = folder;
    _budgetGiB = budgetGiB;
    Title = "Saved states";
    Width = 640;
    SizeToContent = SizeToContent.Height;
    MaxHeight = 600;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;
    SetResourceReference(BackgroundProperty, "Bg");
    SetResourceReference(ForegroundProperty, "T1");
    Content = new ScrollViewer {
      Content = _page,
      VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    Fill();
  }

  public static string Size(long bytes) =>
    bytes >= 1L << 30
      ? $"{bytes / (double)(1L << 30):0.0} GB"
      : $"{Math.Max(1, bytes >> 20):N0} MB";

  void Fill() {
    _page.Children.Clear();
    var states = Resume.States(_folder);
    _page.Children.Add(
      Line(
        "These files hold what the model read, including the text of your "
          + "documents and "
          + "chats. Anyone who can read this folder can get at it: "
          + _folder
      )
    );
    _page.Children.Add(
      Line(
        states.Count == 0
          ? "Nothing is saved."
          : $"{Size(states.Sum(f => f.Length))} used of a {_budgetGiB:0.#} GB limit."
      )
    );
    foreach (var file in states) {
      _page.Children.Add(Row(file));
    }
    if (states.Count > 0) {
      var all = new Button {
        Content = "Delete all",
        Margin = new Thickness(0, 12, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Left,
      };
      all.Click += (_, _) => Remove(states);
      _page.Children.Add(all);
    }
  }

  DockPanel Row(FileInfo file) {
    string what =
      file.Name.StartsWith("chat_") ? "Chat snapshot"
      : file.Name.StartsWith("doc_")
        ? "Document: " + (Resume.Read(file.FullName)?.Title ?? "unfinished")
      : "Document checkpoint";
    string label = $"{what}, {Size(file.Length)}, {file.LastWriteTime:g}";
    var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
    var delete = new Button {
      Content = "Delete",
      Margin = new Thickness(8, 0, 0, 0),
      MinWidth = 64,
    };
    AutomationProperties.SetName(delete, "Delete " + label);
    delete.Click += (_, _) => Remove(new[] { file });
    DockPanel.SetDock(delete, Dock.Right);
    row.Children.Add(delete);
    row.Children.Add(Line(label));
    return row;
  }

  static TextBlock Line(string text) =>
    new() {
      Text = text,
      TextWrapping = TextWrapping.Wrap,
      VerticalAlignment = VerticalAlignment.Center,
      Margin = new Thickness(0, 0, 0, 8),
    };

  void Remove(IEnumerable<FileInfo> files) {
    foreach (var f in files) {
      Resume.Delete(f.FullName);
    }
    Fill();
  }
}
