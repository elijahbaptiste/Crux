namespace CruxDesk;

public static class Palette {
  const string _light =
    "Bg0 #F4F4F5 Bg #FAFAFA Card #FFFFFF Raised #F0F0F2 Line #22171717 T1 "
    + "#171717 "
    + "T2 #525252 T3 #6B6B6B Accent #E8960C AccentText #9A5B00 Neg #C81E1E "
    + "Pos "
    + "#147A39 Key #7C3AED";
  const string _dark =
    "Bg0 #0F0F10 Bg #141415 Card #19191B Raised #232325 Line #22EDEDED T1 "
    + "#EDEDED "
    + "T2 #A1A1A6 T3 #8F8F95 Accent #F0A73A AccentText #F0A73A Neg #EB6A6E "
    + "Pos "
    + "#4CC38A Key #B79CFF";

  public static Dictionary<string, string> Colors(bool light) =>
    (light ? _light : _dark).Split(' ').Chunk(2).ToDictionary(pair => pair[0], pair => pair[1]);
}
