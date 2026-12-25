using System.Text.RegularExpressions;

namespace CruxDesk;

public static class Compressor {
  public static string Compress(string t) {
    t = Regex.Replace(t, "<!--.*?-->", "", RegexOptions.Singleline);
    var output = new List<string>();
    var seen = new HashSet<string>();
    var lines = Regex.Split(t, "\r\n|\r|\n").ToList();
    if (lines.Count > 0 && lines[^1] == "") {
      lines.RemoveAt(lines.Count - 1);
    }
    foreach (string raw in lines) {
      string l = Regex.Replace(raw, "[ \t]+", " ").TrimEnd();
      if (Regex.IsMatch(l, @"^\s*([-*_=]{3,})\s*$")) {
        continue;
      }
      l = Regex.Replace(l, @"(\*\*|__)(.+?)\1", "$2");
      if (output.Count > 0 && l == output[^1] && l != "") {
        continue;
      }
      string k = l.Trim();
      if (k.Length >= 40 && !seen.Add(k)) {
        continue;
      }
      output.Add(l);
    }
    return Regex.Replace(string.Join("\n", output), "\n{3,}", "\n\n").Trim() + "\n";
  }
}
