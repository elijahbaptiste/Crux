namespace CruxDesk;

public class Prefs {
  public string Profile { get; set; }

  public Dictionary<string, string> Values { get; set; }

  public bool Light { get; set; }

  public bool SkipUpdateCheck { get; set; }

  public List<string> ModelFolders { get; set; }

  public string DownloadFolder { get; set; }

  public double VramGiB { get; set; }
  public bool VramAsked { get; set; }

  public bool CommunityAsked { get; set; }
}
