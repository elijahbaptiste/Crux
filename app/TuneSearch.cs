namespace CruxDesk;

internal sealed class TuneSearch {
  public Dictionary<string, string> Best;
  public double BestTime;
  public List<Answer> Reference;
  public List<string> Unsafe;
  public int Runs;
  public int Failures;
  public bool Thorough;
}
