using System.IO;
using System.Windows;

namespace CruxDesk;

public partial class App : Application {
  public static readonly string Root = FindRoot();

  public static string Data =>
    Environment.GetEnvironmentVariable("CRUXDESK_DATA") is { Length: > 0 } d
      ? d
      : Path.Combine(Root, "data");

  Mutex _single;

  protected override void OnStartup(StartupEventArgs e) {
    base.OnStartup(e);
    if (e.Args.Length >= 2 && e.Args[0] == "--selftest") {
      Shutdown(
        SelfTest.Run(e.Args[1], e.Args.ElementAtOrDefault(2), e.Args.ElementAtOrDefault(3))
      );
      return;
    }
    if (e.Args.Length >= 2 && e.Args[0] == "--selftest-orphan") {
      SelfTest.Orphan(e.Args[1]);
    }
    _single = new Mutex(true, "CruxDesk-single-instance", out bool first);
    if (!first && e.Args.FirstOrDefault() is not ("--uitest" or "--screenshot")) {
      MessageBox.Show("CruxDesk is already open.", "CruxDesk");
      Shutdown();
      return;
    }
    void Crash(object error) {
      try {
        Directory.CreateDirectory(Data);
        File.AppendAllText(Path.Combine(Data, "crash.log"), $"{DateTime.Now:s} {error}\n\n");
      } catch { }
    }
    AppDomain.CurrentDomain.UnhandledException += (_, x) => Crash(x.ExceptionObject);
    DispatcherUnhandledException += (_, x) => {
      x.Handled = true;
      Crash(x.Exception);
      MessageBox.Show(
        x.Exception.Message + "\n\nDetails are in data\\crash.log.",
        "CruxDesk hit a problem"
      );
    };
    var window = new MainWindow();
    if (e.Args.Length >= 2 && e.Args[0] == "--screenshot") {
      window.ScreenshotTo(e.Args[1]);
    }
    if (e.Args.Length >= 3 && e.Args[0] == "--uitest") {
      window.UiTest(e.Args[1], e.Args[2]);
    }
    window.Show();
  }

  static string FindRoot() {
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
      if (File.Exists(Path.Combine(d.FullName, "engine", "llama-server.exe"))) {
        return d.FullName;
      }
    }
    return AppContext.BaseDirectory;
  }
}
