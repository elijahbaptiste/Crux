using System.IO;
using System.Text.Json;

namespace CruxDesk;

public static class Store {
  public static T Load<T>(string path)
    where T : new() {
    if (!File.Exists(path)) {
      return new T();
    }
    try {
      return JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T();
    } catch {
      File.Copy(path, path + ".broken", true);
      return new T();
    }
  }

  public static void Save<T>(string path, T value) {
    Directory.CreateDirectory(Path.GetDirectoryName(path));
    File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
    File.Move(path + ".tmp", path, true);
  }
}
