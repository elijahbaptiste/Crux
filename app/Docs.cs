using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace CruxDesk;

// Turns attached files into plain text, and finds the passages of a folder that match a question.
public static class Docs
{
    const long MaxEntry = 30_000_000; // unpacked size of one part of an Office file
    public static readonly string[] TextTypes = ".txt .md .log .csv .tsv .json .jsonl .xml .yaml .yml .toml .ini .cfg .html .htm .css .js .ts .tsx .jsx .py .cs .c .h .cpp .hpp .cc .java .go .rs .rb .php .sh .ps1 .bat .cmd .sql .comp .glsl .xaml .tex .srt".Split(' ');
    public static readonly string[] ImageTypes = { ".png", ".jpg", ".jpeg" };

    public static string Extract(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".pdf") return Pdf(path);
        if (ext is ".docx" or ".pptx" or ".xlsx") return Office(path, ext);
        if (!TextTypes.Contains(ext)) throw new Exception("that file type is not supported.");
        var text = File.ReadAllText(path);
        return text.Contains('\0') ? throw new Exception("it looks like a binary file.") : text;
    }

    static XDocument Xml(ZipArchiveEntry e)
    {
        if (e.Length > MaxEntry) throw new Exception("it is too large once unpacked.");
        using var s = e.Open();
        return XDocument.Load(s);
    }

    static string Office(string path, string ext)
    {
        using var zip = ZipFile.OpenRead(path);
        IEnumerable<ZipArchiveEntry> Parts(string pattern) => zip.Entries.Where(e => Regex.IsMatch(e.FullName, pattern))
            .OrderBy(e => int.TryParse(Regex.Match(e.Name, @"\d+").Value, out var n) ? n : 0);
        var out_ = new StringBuilder();
        // paragraphs are <p>, their text runs <t>, in both Word and PowerPoint
        void Paragraphs(ZipArchiveEntry e)
        {
            foreach (var p in Xml(e).Descendants().Where(x => x.Name.LocalName == "p"))
                out_.AppendLine(string.Concat(p.Descendants().Where(x => x.Name.LocalName is "t" or "tab").Select(x => x.Name.LocalName == "tab" ? "\t" : x.Value)));
        }
        if (ext == ".docx") foreach (var e in Parts(@"^word/document\.xml$")) Paragraphs(e);
        else if (ext == ".pptx") foreach (var e in Parts(@"^ppt/slides/slide\d+\.xml$")) { out_.AppendLine($"--- {Path.GetFileNameWithoutExtension(e.Name)} ---"); Paragraphs(e); }
        else
        {
            var shared = Parts(@"^xl/sharedStrings\.xml$").SelectMany(e => Xml(e).Root.Elements())
                .Select(si => string.Concat(si.Descendants().Where(x => x.Name.LocalName == "t").Select(x => x.Value))).ToList();
            foreach (var e in Parts(@"^xl/worksheets/sheet\d+\.xml$"))
            {
                out_.AppendLine($"--- {Path.GetFileNameWithoutExtension(e.Name)} ---");
                foreach (var row in Xml(e).Descendants().Where(x => x.Name.LocalName == "row"))
                    out_.AppendLine(string.Join("\t", row.Elements().Select(c =>
                    {
                        var value = c.Elements().FirstOrDefault(x => x.Name.LocalName is "v" or "is")?.Value ?? "";
                        return (string)c.Attribute("t") == "s" && int.TryParse(value, out var i) && i < shared.Count ? shared[i] : value;
                    })));
            }
        }
        return out_.ToString().Trim();
    }

    // PDF text comes from pdftotext (Poppler), which ships with Git for Windows.
    static string Pdf(string path)
    {
        var exe = new[] { @"C:\Program Files\Git\mingw64\bin\pdftotext.exe" }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(d => d != "").Select(d => Path.Combine(d, "pdftotext.exe")))
            .FirstOrDefault(File.Exists) ?? throw new Exception("reading PDFs needs pdftotext (it comes with Git for Windows).");
        var output = Path.GetTempFileName();
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-layout", "-enc", "UTF-8", path, output }) info.ArgumentList.Add(a);
            using var p = Process.Start(info);
            if (!p.WaitForExit(60_000)) { p.Kill(true); throw new Exception("reading the PDF took too long."); }
            var text = File.ReadAllText(output).Trim();
            return p.ExitCode == 0 && text != "" ? text : throw new Exception("no text could be read from it (scanned pages have none).");
        }
        finally { File.Delete(output); }
    }

    static IEnumerable<string> Words(string s) => Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}_]{2,}").Select(m => m.Value);

    // Keyword ranking (BM25) over ~1500-character passages. No embedding model, so no extra memory.
    // shortcut: rereads the folder for each question; index it once if folders get large.
    public static List<(string Name, string Text)> Search(string folder, string question, int top)
    {
        var passages = new List<(string Name, string Text, List<string> Words)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        foreach (var file in Directory.EnumerateFiles(folder, "*", options).Take(2000))
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (!TextTypes.Contains(ext) && ext is not (".docx" or ".pptx" or ".xlsx" or ".pdf")) continue;
            if (new FileInfo(file).Length > 5_000_000 || passages.Count > 20_000) continue;
            string text; try { text = Extract(file); } catch { continue; }
            var name = Path.GetRelativePath(folder, file);
            for (int at = 0; at < text.Length; at += 1300)
            {
                var piece = text.Substring(at, Math.Min(1500, text.Length - at));
                passages.Add((name, piece, Words(piece).ToList()));
            }
        }
        var query = Words(question).Distinct().ToList();
        if (passages.Count == 0 || query.Count == 0) return new();
        double average = passages.Average(p => p.Words.Count) + 1;
        var idf = query.ToDictionary(q => q, q => { int n = passages.Count(p => p.Words.Contains(q)); return Math.Log(1 + (passages.Count - n + 0.5) / (n + 0.5)); });
        return passages.Select(p => (p, Score: query.Sum(q => { int f = p.Words.Count(w => w == q); return idf[q] * f * 2.2 / (f + 1.2 * (0.25 + 0.75 * p.Words.Count / average)); })))
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).Take(top).Select(x => (x.p.Name, x.p.Text)).ToList();
    }
}
