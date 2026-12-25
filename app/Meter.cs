namespace CruxDesk;

public record Sample(double FreeRam, double Vram, double TokensPerSecond);

public record Reply(
  DateTime At,
  double ReadSeconds,
  double WriteTokensPerSecond,
  int Stalls,
  double LongestStall,
  double Seconds
);

public sealed class Meter {
  public const double StallSeconds = .5;
  public readonly Queue<Sample> Samples = new();
  public readonly List<Reply> Replies = new();

  public double Now;
  double _started;
  double _previous = -1;
  double _longest;
  int _stalls;
  int _pieces;

  public void Add(Sample s) {
    Samples.Enqueue(s);
    if (Samples.Count > 300) {
      Samples.Dequeue();
    }
  }

  public void Begin(double seconds) {
    _started = seconds;
    _previous = -1;
    _longest = 0;
    _pieces = 0;
    _stalls = _pieces;
    Now = 0;
  }

  public void Piece(double seconds) {
    if (_previous >= 0) {
      double gap = seconds - _previous;
      if (gap > StallSeconds) {
        _stalls++;
        _longest = Math.Max(_longest, gap);
      }
    }
    _previous = seconds;
    _pieces++;
  }

  public void End(double seconds, double readSeconds, double writeSpeed) {
    Now = 0;
    if (_pieces == 0) {
      return;
    }
    Replies.Add(
      new(DateTime.Now, readSeconds, writeSpeed, _stalls, _longest, seconds - _started)
    );
    if (Replies.Count > 100) {
      Replies.RemoveAt(0);
    }
  }
}
