using System.IO;

namespace CruxDesk;

public static class PcReader {
  const double _systemGiB = 4;

  static string CommunityPath(string data) => Path.Combine(data, "community.json");

  public static Pc Read(Dictionary<string, string> values, bool loaded, string data) {
    var memory = Memory.Read();
    double ram = memory.TotalGiB;
    double free = loaded ? Math.Max(0, ram - _systemGiB) : memory.FreeGiB;
    double used = loaded ? 0 : Math.Max(0, memory.VramGiB);
    return new Pc(
      Specs.GpuName,
      Specs.VramGiB,
      ram,
      free,
      used,
      Limits.From(values, ram, Specs.VramGiB),
      SpeedBook.Load(data),
      Community(data),
      loaded
    );
  }

  public static List<SharedResult> Community(string data) {
    var results = new List<SharedResult>();
    foreach (string json in Store.Load<List<string>>(CommunityPath(data))) {
      try {
        results.Add(SharedResult.Parse(json));
      } catch (Exception) { }
    }
    return results;
  }

  public static void KeepCommunity(string data, IEnumerable<SharedResult> results) {
    var kept = results.Select(r => r.ToJson()).ToList();
    if (kept.Count > 0) {
      Store.Save(CommunityPath(data), kept);
    }
  }
}
