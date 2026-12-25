using Microsoft.Win32;

namespace CruxDesk;

public static class Specs {
  public static double Manual;
  static double? _vram;

  public static double VramGiB => Manual > 0 ? Manual : (_vram ??= ReadVram());

  static double ReadVram() {
    try {
      using var cls = Registry.LocalMachine.OpenSubKey(
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"
      );
      long best = 0;
      foreach (string name in cls?.GetSubKeyNames() ?? Array.Empty<string>()) {
        using var key = cls.OpenSubKey(name);
        if (key?.GetValue("HardwareInformation.qwMemorySize") is { } x) {
          best = Math.Max(
            best,
            x is long l ? l
              : x is byte[] b && b.Length >= 8 ? BitConverter.ToInt64(b, 0)
              : 0
          );
        }
      }
      return best / (double)(1L << 30);
    } catch {
      return 0;
    }
  }
}
