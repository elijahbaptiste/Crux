using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CruxDesk.Tests;

[Trait("Category", "Visual")]
public class VisualTests : IDisposable {
  const int _wide = 160;
  const int _high = 100;
  const int _strongGap = 32;
  const int _strongCellsAllowed = 5;
  readonly string _data = Path.Combine(Path.GetTempPath(), "cruxdesk-visual");
  readonly TempDir _tmp = new();

  public VisualTests() => Clear();

  public void Dispose() {
    Clear();
    _tmp.Dispose();
  }

  [Theory, MemberData(nameof(ProgramTests.Screens), MemberType = typeof(ProgramTests))]
  public void A_screen_looks_as_it_did(string name) {
    string picture = Path.Combine(_tmp.Path, name + ".png");
    for (int again = 0; again < 2; again++) {
      Clear();
      Launcher.Screenshot(Directory.CreateDirectory(_data).FullName, picture);
      File.AppendAllText(
        Path.Combine(
          Directory.CreateDirectory(Path.Combine(Make.AppFolder, "results")).FullName,
          "visual-actual.txt"
        ),
        $"{name} {Convert.ToBase64String(Fingerprint(picture))}\n"
      );
    }
    Clear();
    Launcher.Screenshot(Directory.CreateDirectory(_data).FullName, picture);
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
    string difference = Difference(before, now);
    Assert.True(difference == null, $"{name} looks different: {difference}");
  }

  [Theory]
  [InlineData(0, true)]
  [InlineData(2, true)]
  [InlineData(3, false)]
  public void A_change_the_size_of_a_small_icon_is_noticed(int side, bool same) {
    byte[] before = new byte[_wide * _high];
    byte[] now = new byte[_wide * _high];
    for (int y = 0; y < side; y++) {
      for (int x = 0; x < side; x++) {
        now[y * _wide + x] = 160;
      }
    }
    Assert.Equal(same, Difference(before, now) == null);
  }

  static string Difference(byte[] before, byte[] now) {
    if (before.Length != now.Length) {
      return "the saved screen has another size";
    }
    var gaps = before.Zip(now, (a, b) => Math.Abs(a - b)).ToList();
    int strong = gaps.Count(g => g > _strongGap);
    return strong <= _strongCellsAllowed && gaps.Average() <= 4
      ? null
      : $"{strong} cells changed strongly, average {gaps.Average():0.0}";
  }

  void Clear() {
    if (Directory.Exists(_data)) {
      Directory.Delete(_data, true);
    }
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
