using System.Diagnostics;

namespace CruxDesk.Tests;

[Trait("Category", "Stress")]
public class StressTests : IDisposable {
  readonly Rig _rig = new();

  public void Dispose() => _rig.Dispose();

  [Fact]
  public async Task Loading_and_stopping_many_times_leaves_nothing_behind() {
    using var self = Process.GetCurrentProcess();
    for (int i = 0; i < 3; i++) {
      await Cycle();
    }
    self.Refresh();
    int handles = self.HandleCount;
    for (int i = 0; i < 25; i++) {
      await Cycle();
    }
    self.Refresh();
    Assert.Empty(Rig.Engines_());
    Assert.InRange(self.HandleCount - handles, int.MinValue, 500);
  }

  [Fact]
  public async Task Many_replies_at_once_all_arrive() {
    _rig.V["extraEnv"] = "";
    await _rig.Ready();
    var replies = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => _rig.Reply("hi")));
    Assert.All(replies, r => Assert.Equal(80, r.Length));
  }

  [Fact]
  public async Task Hours_of_use_in_miniature_do_not_grow_memory() {
    int seconds = int.TryParse(
      Environment.GetEnvironmentVariable("CRUXDESK_SOAK_SECONDS"),
      out int asked
    )
      ? asked
      : 60;
    _rig.V["extraEnv"] = "";
    await _rig.Ready();
    await _rig.Reply("warm up");
    long before = GC.GetTotalMemory(true);
    int replies = 0;
    for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; replies++) {
      Assert.Equal(80, (await _rig.Reply("again")).Length);
    }
    long grown = GC.GetTotalMemory(true) - before;
    Assert.True(replies > 0);
    Assert.True(grown < 50L << 20, $"{grown >> 20} MiB kept after {replies} replies");
  }

  [Fact]
  public void A_very_large_chat_history_saves_and_loads() {
    string file = Path.Combine(_rig.Tmp.Path, "chats.json");
    var chats = Enumerable.Range(0, 2000).Select(i => new string('x', 5000) + i).ToList();
    Store.Save(file, chats);
    Assert.Equal(chats, Store.Load<List<string>>(file));
  }

  async Task Cycle() {
    await _rig.Ready();
    _rig.Engine.Stop();
  }
}
