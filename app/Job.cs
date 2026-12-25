using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CruxDesk;

static class Job {
  [StructLayout(LayoutKind.Sequential)]
  struct Basic {
    public long A;
    public long B;
    public uint Flags;
    public UIntPtr C;
    public UIntPtr D;
    public uint E;
    public UIntPtr F;
    public uint G;
    public uint H;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct Io {
    public ulong A;
    public ulong B;
    public ulong C;
    public ulong D;
    public ulong E;
    public ulong F;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct Extended {
    public Basic Basic;
    public Io Io;
    public UIntPtr P;
    public UIntPtr J;
    public UIntPtr Pp;
    public UIntPtr Pj;
  }

  static readonly IntPtr _handle = Create();

  public static bool Add(Process p) =>
    _handle != IntPtr.Zero && AssignProcessToJobObject(_handle, p.Handle);

  [DllImport("kernel32.dll")]
  static extern IntPtr CreateJobObject(IntPtr attributes, string name);

  [DllImport("kernel32.dll")]
  static extern bool SetInformationJobObject(
    IntPtr job,
    int infoClass,
    ref Extended info,
    int length
  );

  [DllImport("kernel32.dll")]
  static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

  static IntPtr Create() {
    var job = CreateJobObject(IntPtr.Zero, null);
    var info = new Extended { Basic = new Basic { Flags = 0x2000 } };
    return SetInformationJobObject(job, 9, ref info, Marshal.SizeOf<Extended>())
      ? job
      : IntPtr.Zero;
  }
}
