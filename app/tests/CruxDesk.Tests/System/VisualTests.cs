using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CruxDesk.Tests;

[Trait("Category", "Visual")]
public class VisualTests : IDisposable {
  const int _wide = 32;
  const int _high = 20;
  readonly TempDir _tmp = new();

  public void Dispose() => _tmp.Dispose();

  [Theory, MemberData(nameof(ProgramTests.Screens), MemberType = typeof(ProgramTests))]
  public void A_screen_looks_as_it_did(string name) {
    string picture = Path.Combine(_tmp.Path, name + ".png");
    Launcher.Screenshot(_tmp.Dir("data"), picture);
    byte[] now = Fingerprint(picture);
    string results = Directory.CreateDirectory(Path.Combine(Make.AppFolder, "results")).FullName;
    File.AppendAllText(
      Path.Combine(results, "visual-actual.txt"),
      $"{name} {Convert.ToBase64String(now)}\n"
    );
    string golden = Path.Combine(AppContext.BaseDirectory, "Golden", "screens.txt");
    string line = File.Exists(golden)
      ? File.ReadAllLines(golden).FirstOrDefault(l => l.StartsWith(name + " "))
      : null;
    if (line == null) {
      return;
    }
    byte[] before = Convert.FromBase64String(line[(name.Length + 1)..]);
    var gaps = before.Zip(now, (a, b) => Math.Abs(a - b)).ToList();
    double changed = gaps.Count(g => g > 24) / (double)gaps.Count;
    Assert.True(
      before.Length == now.Length && changed <= .04 && gaps.Average() <= 4,
      $"{name} looks different: {changed:P1} of it changed, average " + $"{gaps.Average():0.0}"
    );
  }

  static byte[] Fingerprint(string path) {
    var picture = new BitmapImage();
    picture.BeginInit();
    picture.CacheOption = BitmapCacheOption.OnLoad;
    picture.DecodePixelWidth = _wide;
    picture.DecodePixelHeight = _high;
    picture.UriSource = new Uri(path);
    picture.EndInit();
    var gray = new FormatConvertedBitmap(picture, PixelFormats.Gray8, null, 0);
    byte[] cells = new byte[_wide * _high];
    gray.CopyPixels(cells, _wide, 0);
    return cells;
  }
}
