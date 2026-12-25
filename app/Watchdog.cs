using System.Diagnostics;

namespace CruxDesk;

public sealed class Watchdog {
  public volatile bool Loading = true;

  public Watchdog(
    Process target,
    Limits limits,
    Func<Mem> read,
    Action<string> onKill,
    int intervalMs = 500
  ) {
    new Thread(() => {
      try {
        while (!target.HasExited) {
          string why = Safety.Breach(read(), limits, Loading);
          if (why != null) {
            onKill(why);
            target.Kill(true);
            return;
          }
          Thread.Sleep(intervalMs);
        }
      } catch (Exception e) {
        try {
          if (!target.HasExited) {
            target.Kill(true);
            onKill("The safety monitor failed, so the model was stopped: " + e.Message);
          }
        } catch { }
      }
    }) {
      IsBackground = true,
      Priority = ThreadPriority.AboveNormal,
    }.Start();
  }
}
