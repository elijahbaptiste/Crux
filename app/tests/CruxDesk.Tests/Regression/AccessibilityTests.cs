namespace CruxDesk.Tests;

[Trait("Category", "Accessibility")]
public class ContrastTests {
  public static IEnumerable<object[]> Texts =>
    from light in new[] { true, false }
    from text in new[] { "T1", "T2", "T3", "AccentText", "Neg", "Pos" }
    from back in new[] { "Bg0", "Bg", "Card", "Raised" }
    select new object[] { light, text, back };

  [Theory, MemberData(nameof(Texts))]
  public void Text_stands_out_from_its_background(bool light, string text, string back) {
    var colors = Palette.Colors(light);
    double a = Luminance(colors[text]);
    double b = Luminance(colors[back]);
    double ratio = (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    Assert.True(ratio >= 4.5, $"{text} on {back} is {ratio:0.00} to 1");
  }

  static double Luminance(string color) {
    double Part(int at) {
      double v = Convert.ToInt32(color.Substring(at, 2), 16) / 255.0;
      return v <= .03928 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
    }
    return .2126 * Part(1) + .7152 * Part(3) + .0722 * Part(5);
  }
}
