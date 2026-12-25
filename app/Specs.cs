using Microsoft.Win32;

namespace CruxDesk;

public static class Specs {
  public static double Manual;
  static double? _vram;
  static string _name;

  public static double VramGiB => Manual > 0 ? Manual : (_vram ??= ReadCard().VramGiB);

  public static string GpuName => _name ??= ReadCard().Name;

  static (string Name, double VramGiB) ReadCard() {
    try {
      using var cls = Registry.LocalMachine.OpenSubKey(
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"
      );
      long best = 0;
      string card = "";
      foreach (string name in cls?.GetSubKeyNames() ?? Array.Empty<string>()) {
        using var key = cls.OpenSubKey(name);
        if (key?.GetValue("HardwareInformation.qwMemorySize") is { } x) {
          long size =
            x is long l ? l
            : x is byte[] b && b.Length >= 8 ? BitConverter.ToInt64(b, 0)
            : 0;
          if (size > best) {
            best = size;
            card = key.GetValue("DriverDesc") as string ?? "";
          }
        }
      }
      return (card, best / (double)(1L << 30));
    } catch {
      return ("", 0);
    }
  }
}
