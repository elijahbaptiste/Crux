namespace CruxDesk.Tests;

static class Golden {
  public static void Check(string name, IEnumerable<string> now) {
    string[] lines = now.ToArray();
    if (Environment.GetEnvironmentVariable("CRUXDESK_WRITE_GOLDEN") is { Length: > 0 } to) {
      File.WriteAllLines(Path.Combine(to, name), lines);
      return;
    }
    Assert.Equal(
      File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Golden", name)),
      lines
    );
  }
}
