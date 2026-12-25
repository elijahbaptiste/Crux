using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace CruxDesk;

public static class Markdown {
  static readonly FontFamily _mono = new("Cascadia Mono, Consolas");
  static readonly HashSet<string> _keywords = new(
    (
      "abstract and as assert async await base bool break byte case catch "
      + "char class const continue def default defer del delete do double elif "
      + "else enum except export extends extern false False final finally "
      + "float fn for foreach from func function global go if implements "
      + "import in int interface internal is lambda let long match mod mut "
      + "namespace new nil None not null or out override package pass private "
      + "protected pub public raise readonly record ref return select sealed "
      + "self short signed sizeof static string struct super switch template "
      + "then this throw throws trait true True try type typedef typeof uint "
      + "union unsigned use using var virtual void volatile where while with "
      + "yield echo fi done esac SELECT FROM WHERE INSERT UPDATE DELETE JOIN "
      + "ORDER BY GROUP"
    ).Split(' ')
  );

  public static FrameworkElement View(string source) {
    var box = new RichTextBox(Document(source)) {
      IsReadOnly = true,
      IsDocumentEnabled = true,
      BorderThickness = new Thickness(0),
      Background = Brushes.Transparent,
      Padding = new Thickness(0),
    };
    box.SetResourceReference(Control.ForegroundProperty, "T1");
    box.PreviewMouseWheel += (_, e) => {
      e.Handled = true;
      (box.Parent as UIElement)?.RaiseEvent(
        new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) {
          RoutedEvent = UIElement.MouseWheelEvent,
        }
      );
    };
    return box;
  }

  public static FlowDocument Document(string source) {
    var doc = new FlowDocument {
      PagePadding = new Thickness(0),
      FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
      FontSize = 14,
    };
    string[] lines = (source ?? "").Replace("\r\n", "\n").Split('\n');
    for (int i = 0; i < lines.Length; i++) {
      string line = lines[i];
      if (TryAddCode(doc, lines, ref i) || line.Trim() == "") {
        continue;
      }
      if (TryAddHeading(doc, line) || TryAddRule(doc, line) || TryAddTable(doc, lines, ref i)) {
        continue;
      }
      if (TryAddList(doc, lines, ref i)) {
        continue;
      }
      if (line.StartsWith('>')) {
        doc.Blocks.Add(Quote(line));
        continue;
      }
      doc.Blocks.Add(Para(line));
    }
    return doc;
  }

  static bool TryAddCode(FlowDocument doc, string[] lines, ref int i) {
    var fence = Regex.Match(lines[i], @"^\s*```\s*([\w+#-]*)");
    if (!fence.Success) {
      return false;
    }
    var code = new List<string>();
    while (++i < lines.Length && !lines[i].TrimStart().StartsWith("```")) {
      code.Add(lines[i]);
    }
    AddCode(doc, string.Join("\n", code), fence.Groups[1].Value.ToLowerInvariant());
    return true;
  }

  static bool TryAddHeading(FlowDocument doc, string line) {
    var h = Regex.Match(line, @"^(#{1,6})\s+(.*)");
    if (!h.Success) {
      return false;
    }
    var p = Para(h.Groups[2].Value);
    p.FontSize = Math.Max(14, 24 - 3 * h.Groups[1].Length);
    p.FontWeight = FontWeights.SemiBold;
    doc.Blocks.Add(p);
    return true;
  }

  static bool TryAddRule(FlowDocument doc, string line) {
    if (!Regex.IsMatch(line, @"^\s*([-*_])(\s*\1){2,}\s*$")) {
      return false;
    }
    var p = new Paragraph { BorderThickness = new Thickness(0, 0, 0, 1), FontSize = 2 };
    p.SetResourceReference(Block.BorderBrushProperty, "T3");
    doc.Blocks.Add(p);
    return true;
  }

  static bool TryAddTable(FlowDocument doc, string[] lines, ref int i) {
    if (
      !lines[i].TrimStart().StartsWith('|')
      || i + 1 >= lines.Length
      || !Regex.IsMatch(lines[i + 1], @"^\s*\|?[\s:|-]*-[\s:|-]*$")
    ) {
      return false;
    }
    var rows = new List<string> { lines[i] };
    for (i += 2; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++) {
      rows.Add(lines[i]);
    }
    i--;
    doc.Blocks.Add(TableOf(rows));
    return true;
  }

  static bool TryAddList(FlowDocument doc, string[] lines, ref int i) {
    var item = Regex.Match(lines[i], @"^(\s*)([-*+]|\d+[.)])\s+(.*)");
    if (!item.Success) {
      return false;
    }
    bool ordered = char.IsDigit(item.Groups[2].Value[0]);
    var list = new List {
      MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
      Margin = new Thickness(item.Groups[1].Length * 8, 4, 0, 4),
      Padding = new Thickness(22, 0, 0, 0),
    };
    if (ordered) {
      list.StartIndex = Math.Max(
        1,
        int.TryParse(item.Groups[2].Value.TrimEnd('.', ')'), out int n) ? n : 1
      );
    }
    int indent = item.Groups[1].Length;
    while (true) {
      var p = Para(item.Groups[3].Value);
      p.Margin = new Thickness(0, 1, 0, 1);
      list.ListItems.Add(new ListItem(p));
      if (i + 1 >= lines.Length) {
        break;
      }
      var next = Regex.Match(lines[i + 1], @"^(\s*)([-*+]|\d+[.)])\s+(.*)");
      if (
        !next.Success
        || next.Groups[1].Length != indent
        || char.IsDigit(next.Groups[2].Value[0]) != ordered
      ) {
        break;
      }
      item = next;
      i++;
    }
    doc.Blocks.Add(list);
    return true;
  }

  static Paragraph Quote(string line) {
    var p = Para(line.TrimStart('>', ' '));
    p.BorderThickness = new Thickness(3, 0, 0, 0);
    p.Padding = new Thickness(10, 0, 0, 0);
    p.SetResourceReference(Block.BorderBrushProperty, "Accent");
    return p;
  }

  public static List<(string Text, char? Kind)> Highlight(string code, string language) {
    bool hash =
      language
      is "py"
        or "python"
        or "sh"
        or "bash"
        or "shell"
        or "powershell"
        or "ps1"
        or "ruby"
        or "rb"
        or "yaml"
        or "yml"
        or "toml";
    string comment =
      hash ? @"#.*"
      : language == "sql" ? @"--.*"
      : @"//.*|/\*[\s\S]*?\*/";
    string pattern =
      $@"(?<c>{comment})|(?<s>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`)|(?<n>\b\d+(?:\.\d+)?\b)|(?<w>\b[A-Za-z_]\w*\b)";
    var parts = new List<(string, char?)>();
    int at = 0;
    foreach (Match m in Regex.Matches(code, pattern)) {
      char? kind =
        m.Groups["c"].Success ? 'c'
        : m.Groups["s"].Success ? 's'
        : m.Groups["n"].Success ? 'n'
        : _keywords.Contains(m.Value) ? 'k'
        : null;
      if (kind == null) {
        continue;
      }
      if (m.Index > at) {
        parts.Add((code[at..m.Index], null));
      }
      parts.Add((m.Value, kind));
      at = m.Index + m.Length;
    }
    if (at < code.Length) {
      parts.Add((code[at..], null));
    }
    return parts;
  }

  static Paragraph Para(string text) {
    var p = new Paragraph { Margin = new Thickness(0, 4, 0, 4) };
    Inline(p.Inlines, text);
    return p;
  }

  static Table TableOf(List<string> rows) {
    var table = new Table { CellSpacing = 0, BorderThickness = new Thickness(1, 1, 0, 0) };
    table.SetResourceReference(Block.BorderBrushProperty, "Line");
    var group = new TableRowGroup();
    table.RowGroups.Add(group);
    foreach (string r in rows) {
      var row = new TableRow();
      group.Rows.Add(row);
      foreach (string cell in r.Trim().Trim('|').Split('|')) {
        var p = Para(cell.Trim());
        p.Margin = new Thickness(0);
        var c = new TableCell(p) {
          Padding = new Thickness(8, 3, 8, 3),
          BorderThickness = new Thickness(0, 0, 1, 1),
        };
        c.SetResourceReference(TableCell.BorderBrushProperty, "Line");
        if (group.Rows.Count == 1) {
          c.FontWeight = FontWeights.SemiBold;
        }
        row.Cells.Add(c);
      }
    }
    return table;
  }

  static void Inline(InlineCollection into, string text) {
    int at = 0;
    foreach (
      Match m in Regex.Matches(
        text,
        @"`([^`]+)`|\*\*(.+?)\*\*|(?<![\w*])\*(?!\s)([^*]+?)\*(?![\w*])|~~(.+?)~~|\[([^\]]+)\]\((https?://[^)\s]+)\)"
      )
    ) {
      if (m.Index > at) {
        into.Add(new Run(text[at..m.Index]));
      }
      at = m.Index + m.Length;
      if (m.Groups[1].Success) {
        var r = new Run(m.Groups[1].Value) { FontFamily = _mono };
        r.SetResourceReference(TextElement.BackgroundProperty, "Raised");
        into.Add(r);
      } else if (m.Groups[2].Success) {
        var b = new Bold();
        Inline(b.Inlines, m.Groups[2].Value);
        into.Add(b);
      } else if (m.Groups[3].Success) {
        into.Add(new Italic(new Run(m.Groups[3].Value)));
      } else if (m.Groups[4].Success) {
        into.Add(
          new Span(new Run(m.Groups[4].Value)) { TextDecorations = TextDecorations.Strikethrough }
        );
      } else {
        string url = m.Groups[6].Value;
        var link = new Hyperlink(new Run(m.Groups[5].Value)) {
          ToolTip = url,
          Cursor = Cursors.Hand,
        };
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentText");
        link.Click += (_, _) => {
          if (
            MessageBox.Show(
              $"Open this link in your browser?\n\n{url}",
              "CruxDesk",
              MessageBoxButton.OKCancel
            ) == MessageBoxResult.OK
          ) {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
          }
        };
        into.Add(link);
      }
    }
    if (at < text.Length) {
      into.Add(new Run(text[at..]));
    }
  }

  static void AddCode(FlowDocument doc, string code, string language) {
    var copy = new Button {
      Content = language == "" ? "Copy code" : $"Copy {language}",
      FontSize = 12,
      HorizontalAlignment = HorizontalAlignment.Right,
    };
    copy.Click += (_, _) => Clipboard.SetText(code);
    doc.Blocks.Add(new BlockUIContainer(copy) { Margin = new Thickness(0, 6, 0, 0) });
    var p = new Paragraph {
      FontFamily = _mono,
      FontSize = 13,
      Padding = new Thickness(12),
      Margin = new Thickness(0, 2, 0, 8),
    };
    p.SetResourceReference(Block.BackgroundProperty, "Card");
    foreach (var (text, kind) in Highlight(code, language)) {
      var run = new Run(text);
      if (kind != null) {
        run.SetResourceReference(
          TextElement.ForegroundProperty,
          kind switch {
            'c' => "T3",
            's' => "Pos",
            'n' => "AccentText",
            _ => "Key",
          }
        );
      }
      p.Inlines.Add(run);
    }
    doc.Blocks.Add(p);
  }
}
