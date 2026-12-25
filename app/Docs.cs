using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CruxDesk;

public static class Docs {
  public static readonly string[] TextTypes = (
    ".txt .md .log .csv .tsv .json .jsonl .xml .yaml .yml .toml .ini .cfg "
    + ".html .htm .css .js .ts .tsx .jsx .py .cs .c .h .cpp .hpp .cc .java "
    + ".go .rs .rb .php .sh .ps1 .bat .cmd .sql .comp .glsl .xaml .tex .srt"
  ).Split(' ');
  public static readonly string[] ImageTypes = { ".png", ".jpg", ".jpeg" };
  const long _maxEntry = 30_000_000;

  public static string Extract(string path) {
    string ext = Path.GetExtension(path).ToLowerInvariant();
    if (ext == ".pdf") {
      return Pdf(path);
    }
    if (ext is ".docx" or ".pptx" or ".xlsx") {
      return Office(path, ext);
    }
    if (!TextTypes.Contains(ext)) {
      throw new Exception("that file type is not supported.");
    }
    string text = File.ReadAllText(path);
    return text.Contains('\0') ? throw new Exception("it looks like a binary file.") : text;
  }

  public static List<(string Name, string Text)> Search(string folder, string question, int top) {
    var passages = new List<(string Name, string Text, List<string> Words)>();
    var options = new EnumerationOptions {
      RecurseSubdirectories = true,
      MaxRecursionDepth = 6,
      IgnoreInaccessible = true,
      AttributesToSkip =
        FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
    };
    foreach (string file in Directory.EnumerateFiles(folder, "*", options).Take(2000)) {
      string ext = Path.GetExtension(file).ToLowerInvariant();
      if (!TextTypes.Contains(ext) && ext is not (".docx" or ".pptx" or ".xlsx" or ".pdf")) {
        continue;
      }
      if (new FileInfo(file).Length > 5_000_000 || passages.Count > 20_000) {
        continue;
      }
      string text;
      try {
        text = Extract(file);
      } catch {
        continue;
      }
      string name = Path.GetRelativePath(folder, file);
      for (int at = 0; at < text.Length; at += 1300) {
        string piece = text.Substring(at, Math.Min(1500, text.Length - at));
        passages.Add((name, piece, Words(piece).ToList()));
      }
    }
    var query = Words(question).Distinct().ToList();
    if (passages.Count == 0 || query.Count == 0) {
      return new();
    }
    double average = passages.Average(p => p.Words.Count) + 1;
    var idf = query.ToDictionary(
      q => q,
      q => {
        int n = passages.Count(p => p.Words.Contains(q));
        return Math.Log(1 + (passages.Count - n + 0.5) / (n + 0.5));
      }
    );
    return passages
      .Select(p =>
        (
          p,
          Score: query.Sum(q => {
            int f = p.Words.Count(w => w == q);
            return idf[q] * f * 2.2 / (f + 1.2 * (0.25 + 0.75 * p.Words.Count / average));
          })
        )
      )
      .Where(x => x.Score > 0)
      .OrderByDescending(x => x.Score)
      .Take(top)
      .Select(x => (x.p.Name, x.p.Text))
      .ToList();
  }

  static XDocument Xml(ZipArchiveEntry e) {
    if (e.Length > _maxEntry) {
      throw new Exception("it is too large once unpacked.");
    }
    using var s = e.Open();
    return XDocument.Load(s);
  }

  static string Office(string path, string ext) {
    using var zip = ZipFile.OpenRead(path);
    IEnumerable<ZipArchiveEntry> Parts(string pattern) =>
      zip
        .Entries.Where(e => Regex.IsMatch(e.FullName, pattern))
        .OrderBy(e => int.TryParse(Regex.Match(e.Name, @"\d+").Value, out int n) ? n : 0);
    var out_ = new StringBuilder();
    void Paragraphs(ZipArchiveEntry e) {
      foreach (var p in Xml(e).Descendants().Where(x => x.Name.LocalName == "p")) {
        out_.AppendLine(
          string.Concat(
            p.Descendants()
              .Where(x => x.Name.LocalName is "t" or "tab")
              .Select(x => x.Name.LocalName == "tab" ? "\t" : x.Value)
          )
        );
      }
    }
    if (ext == ".docx") {
      foreach (var e in Parts(@"^word/document\.xml$")) {
        Paragraphs(e);
      }
    } else if (ext == ".pptx") {
      foreach (var e in Parts(@"^ppt/slides/slide\d+\.xml$")) {
        out_.AppendLine($"--- {Path.GetFileNameWithoutExtension(e.Name)} ---");
        Paragraphs(e);
      }
    } else {
      var shared = Parts(@"^xl/sharedStrings\.xml$")
        .SelectMany(e => Xml(e).Root.Elements())
        .Select(si =>
          string.Concat(si.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value))
        )
        .ToList();
      foreach (var e in Parts(@"^xl/worksheets/sheet\d+\.xml$")) {
        out_.AppendLine($"--- {Path.GetFileNameWithoutExtension(e.Name)} ---");
        foreach (var row in Xml(e).Descendants().Where(x => x.Name.LocalName == "row")) {
          out_.AppendLine(
            string.Join(
              "\t",
              row.Elements()
                .Select(c => {
                  string value = c.Elements()
                    .FirstOrDefault(x => x.Name.LocalName is "v" or "is")
                    ?.Value
                    ?? "";
                  return
                    (string)c.Attribute("t") == "s"
                    && int.TryParse(value, out int i)
                    && i < shared.Count
                    ? shared[i]
                    : value;
                })
            )
          );
        }
      }
    }
    return out_.ToString().Trim();
  }

  static string Pdf(string path) {
    string exe = new[] { @"C:\Program Files\Git\mingw64\bin\pdftotext.exe" }
      .Concat(
        (Environment.GetEnvironmentVariable("PATH") ?? "")
          .Split(';')
          .Where(d => d != "")
          .Select(d => Path.Combine(d, "pdftotext.exe"))
      )
      .FirstOrDefault(File.Exists)
      ?? throw new Exception("reading PDFs needs pdftotext (it comes with Git for Windows).");
    string output = Path.GetTempFileName();
    try {
      var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
      foreach (string a in new[] { "-layout", "-enc", "UTF-8", path, output }) {
        info.ArgumentList.Add(a);
      }
      using var p = Process.Start(info);
      if (!p.WaitForExit(60_000)) {
        p.Kill(true);
        throw new Exception("reading the PDF took too long.");
      }
      string text = File.ReadAllText(output).Trim();
      return p.ExitCode == 0 && text != ""
        ? text
        : throw new Exception("no text could be read from it (scanned pages have none).");
    } finally {
      File.Delete(output);
    }
  }

  static IEnumerable<string> Words(string s) =>
    Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}_]{2,}").Select(m => m.Value);
}
