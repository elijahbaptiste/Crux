using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CruxDesk;

// Wraps llama-quantize and llama-imatrix (built from cruxvk-next, CPU only, kept in engine\).
public static class Quantizer
{
    public static readonly string[] Types = { "Q4_K_M", "Q4_K_S", "Q5_K_M", "Q6_K", "Q8_0", "Q3_K_M", "IQ4_XS", "IQ3_XS", "IQ3_XXS", "IQ2_M", "IQ2_S", "IQ2_XS", "IQ2_XXS" };
    public static string Tool(string name, string engineDir = null) => Path.Combine(string.IsNullOrEmpty(engineDir) ? Path.Combine(App.Root, "engine") : engineDir, name + ".exe");

    // One "tensor-name=type" per line. Names may be patterns, as llama-quantize reads them.
    public static List<string> Rules(string text)
    {
        var rules = (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l != "").ToList();
        var bad = rules.FirstOrDefault(r => !Regex.IsMatch(r, @"^[^=\s]+=[A-Za-z0-9_]+$"));
        return bad == null ? rules : throw new Exception($"Layer rule \"{bad}\" is not name=type, for example attn_v=q8_0.");
    }

    public static List<string> Args(string source, string output, string type, string imatrix, IEnumerable<string> rules, bool dryRun, bool requantize = false)
    {
        var args = new List<string>();
        if (dryRun) args.Add("--dry-run");
        if (requantize) args.Add("--allow-requantize");
        if (imatrix != "") args.AddRange(new[] { "--imatrix", imatrix });
        foreach (var r in rules) args.AddRange(new[] { "--tensor-type", r });
        args.Add(source); if (!dryRun) args.Add(output);
        args.Add(type);
        return args;
    }

    public static async Task Make(string exe, string source, string output, string type, string imatrix, string rules, bool dryRun, Action<string> say, CancellationToken cancel, bool requantize = false)
    {
        if (!File.Exists(source)) throw new Exception("Pick the source model first.");
        if (imatrix != "" && !File.Exists(imatrix)) throw new Exception("The importance matrix file was not found.");
        var list = Rules(rules);
        if (dryRun) { await Run(exe, Args(source, null, type, imatrix, list, true, requantize), say, cancel); return; }
        if (output == "" || !output.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) throw new Exception("The output name must end in .gguf.");
        if (File.Exists(output)) throw new Exception("That output file already exists. Pick another name.");
        // shortcut: a generous guess. From a full model the result is smaller; from a quantized one it can be several times bigger
        var need = Siblings(source).Sum(f => new FileInfo(f).Length) * (requantize ? 4 : 1);
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(output)));
        if (drive.AvailableFreeSpace < need) throw new Exception($"Not enough space on {drive.Name}: {need / 1e9:0} GB may be needed.");
        var part = output[..^5] + ".part.gguf";
        try
        {
            await Run(exe, Args(source, part, type, imatrix, list, false, requantize), say, cancel);
            File.Move(part, output);
        }
        finally { if (File.Exists(part)) File.Delete(part); }
    }

    // All files of a split model, or just the one.
    static IEnumerable<string> Siblings(string first)
    {
        var m = Regex.Match(first, @"-00001-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);
        return !m.Success ? new[] { first } : Enumerable.Range(1, int.Parse(m.Groups[1].Value))
            .Select(i => first[..m.Index] + $"-{i:00000}-of-{m.Groups[1].Value}.gguf").Where(File.Exists);
    }

    // Sample text for the importance matrix: what was actually said and attached in the chats.
    public static string ChatText(IEnumerable<Chat> chats)
    {
        var text = new StringBuilder();
        foreach (var m in chats.SelectMany(c => c.Messages))
        {
            foreach (var f in m.Files ?? new()) if (f.Image == null) text.AppendLine(f.Text);
            text.AppendLine(m.Content);
        }
        return text.Length >= 20_000 ? text.ToString() : throw new Exception($"Your chats hold {text.Length:N0} characters. At least 20,000 are needed for a useful importance matrix.");
    }

    public static Task Imatrix(string exe, string model, string textFile, string output, Action<string> say, CancellationToken cancel) =>
        !File.Exists(model) ? throw new Exception("Pick the source model first.")
        : Run(exe, new() { "-m", model, "-f", textFile, "-o", output, "-ngl", "0", "-c", "512", "--save-frequency", "8" }, say, cancel);

    // Runs a tool under the same safety rules as the engine: tied to the app, low priority, watched for memory.
    static async Task Run(string exe, List<string> args, Action<string> say, CancellationToken cancel)
    {
        if (!File.Exists(exe)) throw new Exception($"{Path.GetFileName(exe)} is missing from the engine folder.");
        var others = Engine.OtherEngines().ToList();
        if (others.Count > 0) throw new Exception("Another model program is running: " + string.Join(", ", others) + ".");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = new Process { StartInfo = info };
        var tail = new Queue<string>(); string killed = null;
        DataReceivedEventHandler read = (_, e) =>
        {
            if (e.Data == null) return;
            lock (tail) { tail.Enqueue(e.Data); if (tail.Count > 12) tail.Dequeue(); }
            say(e.Data);
        };
        p.OutputDataReceived += read; p.ErrorDataReceived += read;
        p.Start();
        try
        {
            if (!Job.Add(p)) throw new Exception("Could not tie the tool to this app, so it was not left running.");
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            // the graphics card is not used here, so only system memory is limited
            _ = new Watchdog(p, Limits.From(Settings.Defaults()) with { MaxVram = 1000 }, Memory.Read, why => killed = why);
            await p.WaitForExitAsync(cancel);
        }
        finally { if (!p.HasExited) { p.Kill(true); p.WaitForExit(10000); } }
        p.WaitForExit(); // drain the output
        if (killed != null) throw new Exception(killed);
        if (p.ExitCode != 0) throw new Exception($"{Path.GetFileName(exe)} failed:\n" + string.Join("\n", tail));
    }
}
