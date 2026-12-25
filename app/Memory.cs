using System.Runtime.InteropServices;

namespace CruxDesk;

public static class Memory {
  [StructLayout(LayoutKind.Sequential)]
  struct Status {
    public uint Length;
    public uint Load;
    public ulong TotalPhys;
    public ulong AvailPhys;
    public ulong TotalPage;
    public ulong AvailPage;
    public ulong TotalVirt;
    public ulong AvailVirt;
    public ulong AvailExt;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct Value {
    public uint CStatus;
    public long Large;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct Item {
    public IntPtr Name;
    public Value Value;
  }

  const double _giB = 1024d * 1024 * 1024;
  static readonly object _gate = new();
  static IntPtr _query;
  static IntPtr _counter;

  public static Mem Read() {
    var s = new Status { Length = (uint)Marshal.SizeOf<Status>() };
    if (!GlobalMemoryStatusEx(ref s)) {
      return new Mem(0, 0, 1, -1);
    }
    return new Mem(
      s.AvailPhys / _giB,
      s.TotalPhys / _giB,
      1 - (double)s.AvailPage / s.TotalPage,
      Vram()
    );
  }

  [DllImport("kernel32.dll")]
  static extern bool GlobalMemoryStatusEx(ref Status s);

  [DllImport("pdh.dll")]
  static extern uint PdhOpenQuery(IntPtr source, IntPtr user, out IntPtr query);

  [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
  static extern uint PdhAddEnglishCounter(
    IntPtr query,
    string path,
    IntPtr user,
    out IntPtr counter
  );

  [DllImport("pdh.dll")]
  static extern uint PdhCollectQueryData(IntPtr query);

  [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
  static extern uint PdhGetArray(
    IntPtr counter,
    uint format,
    ref uint size,
    out uint count,
    IntPtr buffer
  );

  static double Vram() {
    lock (_gate) {
      if (_query == IntPtr.Zero) {
        if (PdhOpenQuery(IntPtr.Zero, IntPtr.Zero, out _query) != 0) {
          return -1;
        }
        if (
          PdhAddEnglishCounter(
            _query,
            @"\GPU Adapter Memory(*)\Dedicated Usage",
            IntPtr.Zero,
            out _counter
          ) != 0
        ) {
          return -1;
        }
      }
      if (PdhCollectQueryData(_query) != 0) {
        return -1;
      }
      const uint Large = 0x400;
      uint size = 0;
      PdhGetArray(_counter, Large, ref size, out uint count, IntPtr.Zero);
      if (size == 0) {
        return -1;
      }
      var buf = Marshal.AllocHGlobal((int)size);
      try {
        if (PdhGetArray(_counter, Large, ref size, out count, buf) != 0) {
          return -1;
        }
        long max = 0;
        for (int i = 0; i < count; i++) {
          max = Math.Max(
            max,
            Marshal.PtrToStructure<Item>(buf + i * Marshal.SizeOf<Item>()).Value.Large
          );
        }
        return max / _giB;
      } finally {
        Marshal.FreeHGlobal(buf);
      }
    }
  }
}
