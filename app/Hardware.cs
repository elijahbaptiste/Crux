using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace CruxDesk;

public static class Hardware {
  const string _probe = """
    $g = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0*' -ErrorAction SilentlyContinue |
        Where-Object { $_.'HardwareInformation.qwMemorySize' } | Sort-Object 'HardwareInformation.qwMemorySize' -Descending | Select-Object -First 1
    $d = Get-PnpDevice -Class Display -Status OK | Where-Object FriendlyName -eq $g.DriverDesc | Select-Object -First 1
    $speed = ($d | Get-PnpDeviceProperty DEVPKEY_PciDevice_CurrentLinkSpeed).Data
    $width = ($d | Get-PnpDeviceProperty DEVPKEY_PciDevice_CurrentLinkWidth).Data
    $c = Get-CimInstance Win32_Processor | Select-Object -First 1
    @{ gpu = $g.DriverDesc; vram = $g.'HardwareInformation.qwMemorySize'; speed = $speed; width = $width; cpu = $c.Name; cores = $c.NumberOfCores; driver = $g.DriverVersion } | ConvertTo-Json -Compress
    """;

  public static async Task<Machine> Read() {
    var info = new ProcessStartInfo("powershell.exe") {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
    };
    foreach (
      string a in new[] {
        "-NoProfile",
        "-EncodedCommand",
        Convert.ToBase64String(
          System.Text.Encoding.Unicode.GetBytes(
            "$ProgressPreference='SilentlyContinue'\n" + _probe
          )
        ),
      }
    ) {
      info.ArgumentList.Add(a);
    }
    using var p = Process.Start(info);
    string text = await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(60));
    var j = JsonNode.Parse(text);
    string link =
      (int?)j["speed"] is int s && (int?)j["width"] is int w
        ? $"PCIe {s}.0 x{w}"
        : "not reported";
    return new(
      (string)j["gpu"] ?? "unknown",
      ((long?)j["vram"] ?? 0) / (double)(1L << 30),
      link,
      ((string)j["cpu"])?.Trim() ?? "unknown",
      (int?)j["cores"] ?? 0,
      Memory.Read().TotalGiB,
      (string)j["driver"] ?? ""
    );
  }

  public static string Report(
    Machine m,
    IReadOnlyList<Model> models,
    IReadOnlyList<Trial> history,
    Func<Model, string> fit = null
  ) {
    var lines = new List<string> {
      $"Graphics card: {m.Gpu}, {m.VramGiB:0} GB, link {m.Link}" + $" (as Windows reports it)",
      $"Processor: {m.Cpu}, {m.Cores} cores",
      $"Memory: {m.RamGiB:0} GB",
      "",
      "Your models:",
    };
    foreach (
      var model in models.Where(x =>
        !x.Name.Contains("mmproj", StringComparison.OrdinalIgnoreCase)
      )
    ) {
      var best = history
        .Where(t =>
          t.ReplyPerSecond > 0
          && t.Outcome is "kept" or "start"
          && string.Equals(t.Model, model.Files[0].Path, StringComparison.OrdinalIgnoreCase)
        )
        .LastOrDefault();
      lines.Add(
        $"  {Path.GetFileName(model.Files[0].Path)} ({model.Size / 1e9:0.0}"
          + $" GB): "
          + (fit?.Invoke(model) ?? Models.Fit(model.Size, m.RamGiB, m.VramGiB))
          + ". "
          + (
            best == null
              ? "Speed not measured, run the auto-tuner."
              : $"Measured: reads {best.PromptPerSecond:0} tok/s, writes "
                + $"{best.ReplyPerSecond:0.0} tok/s."
          )
      );
    }
    if (models.Count == 0) {
      lines.Add("  None found. Add a folder under Models.");
    }
    lines.Add("");
    lines.Add("What more memory would change (fit only, not speed):");
    foreach (
      var (what, ram, vram) in new[] {
        ("32 GB of memory", 32d, m.VramGiB),
        ("64 GB of memory", 64d, m.VramGiB),
        ("a 16 GB graphics card", m.RamGiB, 16d),
        ("a 24 GB graphics card", m.RamGiB, 24d),
      }
    ) {
      if (ram < m.RamGiB || vram < m.VramGiB || (ram == m.RamGiB && vram == m.VramGiB)) {
        continue;
      }
      var moved = models
        .Where(x => Models.Fit(x.Size, ram, vram) != Models.Fit(x.Size, m.RamGiB, m.VramGiB))
        .Select(x =>
          $"{Path.GetFileName(x.Files[0].Path)} becomes \"" + $"{Models.Fit(x.Size, ram, vram)}\""
        )
        .ToList();
      lines.Add(
        $"  With {what}: "
          + (
            moved.Count == 0
              ? "no change for the models you have."
              : string.Join("; ", moved) + "."
          )
      );
    }
    return string.Join("\n", lines);
  }
}
