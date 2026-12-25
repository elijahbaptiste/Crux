namespace Style;

internal static class SourceFiles {
  private static readonly string[] _extensions = [".cs", ".xaml", ".ps1", ".csproj", ".yml"];

  private static readonly string[] _skippedFolders = ["bin", "obj", "dist", "data", "engine"];

  public static IEnumerable<string> Under(string root) {
    if (File.Exists(root)) {
      return [root];
    }

    return Directory
      .EnumerateFiles(root, "*", SearchOption.AllDirectories)
      .Where(path => _extensions.Contains(Path.GetExtension(path)))
      .Where(path => !IsSkipped(Path.GetRelativePath(root, path)))
      .Order(StringComparer.Ordinal);
  }

  private static bool IsSkipped(string relativePath) {
    string[] parts = relativePath.Split(Path.DirectorySeparatorChar);
    return parts.SkipLast(1).Any(part => _skippedFolders.Contains(part));
  }
}
