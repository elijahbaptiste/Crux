namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class EstimateTests : IDisposable {
  const long _giB = 1L << 30;
  readonly TempDir _tmp = new();

  public void Dispose() => _tmp.Dispose();

  static Pc Pc(
    double vram = 8,
    double ram = 32,
    double free = 24,
    string gpu = "Radeon RX Vega 56",
    List<Measurement> measured = null,
    List<SharedResult> community = null
  ) =>
    new(
      gpu,
      vram,
      ram,
      free,
      0.3,
      Limits.From(Settings.Defaults(), ram, vram),
      measured ?? new(),
      community ?? new()
    );

  static Estimate Of(Dictionary<string, string> v, Pc pc = null, ModelShape shape = null) =>
    Estimate.Of(new("moe.gguf", 15 * _giB, shape ?? TestModel.Mixture().Shape(), v), pc ?? Pc());

  [Fact]
  public void The_header_gives_the_design_and_tensor_sizes() {
    var shape = TestModel.Mixture(4).Shape();
    Assert.Equal(
      ("moe", 4, 2048, 256, 8),
      (shape.Architecture, shape.Layers, shape.Embedding, shape.Experts, shape.ExpertsUsed)
    );
    Assert.Equal(new[] { 4 }, shape.HeadsKv);
    Assert.Equal(
      180L << 20,
      shape.Tensors.Single(t => t.Name == "blk.3.ffn_gate_exps.weight").Bytes
    );
  }

  [Fact]
  public void A_cut_short_or_foreign_file_is_refused() {
    byte[] header = TestModel.Mixture(2).Header();
    Assert.Throws<EndOfStreamException>(() =>
      Gguf.Read(new MemoryStream(header[..(header.Length / 2)]), _giB)
    );
    Assert.Throws<InvalidDataException>(() => Gguf.Read(new MemoryStream(new byte[64]), 64));
    Assert.Throws<InvalidDataException>(() => Gguf.Read(new MemoryStream(header), header.Length));
  }

  [Fact]
  public void Impossible_counts_are_refused_before_anything_is_reserved() {
    byte[] header = TestModel.Mixture(2).Header();
    BitConverter.GetBytes(ulong.MaxValue).CopyTo(header, 8);
    Assert.Throws<InvalidDataException>(() => Gguf.Read(new MemoryStream(header), _giB));
  }

  [Fact]
  public void A_damaged_local_file_gives_no_details() {
    File.WriteAllText(_tmp.File("bad.gguf"), "not a model");
    Assert.Null(ModelReader.LocalModel(_tmp.File("bad.gguf")));
    Assert.Null(ModelReader.LocalModel(_tmp.File("missing.gguf")));
  }

  [Fact]
  public void Split_files_are_read_together() {
    var first = TestModel.Mixture(2).Number("split.count", 2);
    var second = new TestModel().Tensor("blk.1.extra.weight", 1 << 20);
    string a = first.Save(_tmp.File("m-00001-of-00002.gguf"));
    second.Save(_tmp.File("m-00002-of-00002.gguf"));
    Assert.Contains(ModelReader.LocalModel(a).Tensors, t => t.Name == "blk.1.extra.weight");
  }

  [Fact]
  public async Task Only_the_start_of_an_online_model_is_fetched() {
    var made = TestModel.Mixture(4);
    var asked = new List<(string Url, int From, int Length)>();
    byte[] header = made.Header();
    var model = new Model("m", new() { new ModelFile("q/m.gguf", made.Length, null) });
    var shape = await ModelReader.Remote(
      "who/repo",
      model,
      (url, from, length, _) => {
        asked.Add((url, from, length));
        return Task.FromResult(header.Skip(from).Take(length).ToArray());
      },
      CancellationToken.None
    );
    Assert.Equal(4, shape.Layers);
    Assert.Equal("https://huggingface.co/who/repo/resolve/main/q/m.gguf", asked.Single().Url);
    Assert.True(asked[0].Length <= 4 << 20);
  }

  [Theory]
  [InlineData("who/../repo", "m.gguf")]
  [InlineData("who/repo?x=1", "m.gguf")]
  [InlineData("who/repo", "../m.gguf")]
  public async Task Odd_names_are_never_fetched(string repo, string path) {
    var model = new Model("m", new() { new ModelFile(path, 100, null) });
    Assert.Null(
      await ModelReader.Remote(
        repo,
        model,
        (_, _, _, _) => throw new Exception("fetched"),
        CancellationToken.None
      )
    );
  }

  [Fact]
  public async Task A_server_that_sends_junk_gives_no_details() {
    var model = new Model("m", new() { new ModelFile("m.gguf", _giB, null) });
    Assert.Null(
      await ModelReader.Remote(
        "who/repo",
        model,
        (_, _, length, _) => Task.FromResult(new byte[Math.Min(length, 100)]),
        CancellationToken.None
      )
    );
  }

  [Fact]
  public void Settings_move_memory_between_card_and_system() {
    var shape = TestModel.Mixture().Shape();
    var all = Footprint.Of(shape, Make.Values(("moeCache", "0")));
    var moved = Footprint.Of(shape, Make.Values(("moeCache", "0"), ("ncmoe", "34")));
    Assert.Equal(34 * 180 / 1024.0, all.GpuWeightsGiB - moved.GpuWeightsGiB, 3);
    Assert.Equal(34 * 180 / 1024.0, moved.RamWeightsGiB - all.RamWeightsGiB, 3);
    Assert.True(moved.RamReadGiB < 1);
  }

  [Theory]
  [InlineData("ctx", "65536", "ctx", "8192")]
  [InlineData("ctk", "f16", "ctk", "q8_0")]
  [InlineData("ubatch", "1024", "ubatch", "256")]
  public void Smaller_settings_need_less_of_the_card(
    string key,
    string big,
    string same,
    string small
  ) {
    var shape = TestModel.Mixture().Shape();
    Assert.True(
      Footprint.Of(shape, Make.Values((key, big))).GpuGiB
        > Footprint.Of(shape, Make.Values((same, small))).GpuGiB
    );
  }

  [Fact]
  public void The_expert_cache_counts_only_when_experts_are_in_memory_and_the_engine_has_one() {
    var shape = TestModel.Mixture().Shape();
    Assert.Equal(0, Footprint.Of(shape, Make.Values()).GpuCacheGiB);
    Assert.Equal(1.5, Footprint.Of(shape, Make.Values(("ncmoe", "34"))).GpuCacheGiB, 3);
    var stock = Make.Values(("ncmoe", "34"), ("engineKind", "llamacpp"));
    Assert.Equal(0, Footprint.Of(shape, stock).GpuCacheGiB);
  }

  [Fact]
  public void Too_big_settings_come_with_changes_that_fit() {
    var values = Make.Values();
    var estimate = Of(values);
    Assert.Equal(Verdict.TooBig, estimate.Verdict);
    Assert.Null(estimate.Speed);
    var fix = estimate.Fixes.First();
    Assert.Equal("ncmoe", fix.Changes.Single().Key);
    foreach (var change in fix.Changes) {
      values[change.Key] = change.To;
    }
    Assert.Equal(Verdict.Fits, Of(values).Verdict);
  }

  [Fact]
  public void Changes_never_touch_the_safety_settings() {
    var safety = Settings.All.Where(s => s.Group == "Safety").Select(s => s.Key).ToHashSet();
    foreach (double vram in new[] { 4.0, 6, 8, 12 }) {
      var fixes = Of(Make.Values(("ctx", "131072")), Pc(vram)).Fixes;
      Assert.DoesNotContain(fixes.SelectMany(f => f.Changes), c => safety.Contains(c.Key));
    }
  }

  [Fact]
  public void The_answer_follows_what_is_free_now() {
    var values = Make.Values(("ncmoe", "34"));
    Assert.Equal(Verdict.Fits, Of(values).Verdict);
    Assert.Equal(Verdict.FitsAfterClosing, Of(values, Pc(free: 6)).Verdict);
    Assert.Equal(Verdict.TooBig, Of(values, Pc(ram: 8, free: 6)).Verdict);
    Assert.Equal(Verdict.Unknown, Of(values, Pc(vram: 0)).Verdict);
  }

  [Fact]
  public void A_server_says_its_settings_cannot_be_seen() {
    var estimate = Of(Make.Values(("engineKind", "external")));
    Assert.Equal(Estimate.ServerNote, estimate.Notes.Single());
    Assert.Empty(estimate.Fixes);
    Assert.Null(estimate.Use);
  }

  [Fact]
  public void A_speed_guess_is_a_labelled_range_and_needs_a_known_card() {
    var values = Make.Values(("ncmoe", "34"));
    var speed = Of(values).Speed;
    Assert.Equal(SpeedBook.Estimated, speed.Source);
    Assert.True(speed.Low < speed.High);
    Assert.Contains("about", speed.Text);
    Assert.Null(Of(values, Pc(gpu: "Mystery Card")).Speed);
  }

  [Fact]
  public void Your_own_run_replaces_the_guess() {
    string model = TestModel.Mixture().Save(_tmp.File("moe.gguf"));
    var values = Make.Values(("ncmoe", "34"), ("model", model));
    SpeedBook.Record(_tmp.Path, values, 170, 11, "Radeon RX Vega 56");
    var shape = ModelReader.LocalModel(model);
    var pc = Pc(measured: SpeedBook.Load(_tmp.Path));
    long bytes = ModelReader.Bytes(model);
    var exact = Estimate.Of(new(model, bytes, shape, values), pc).Speed;
    Assert.Equal((SpeedBook.OnThisPc, 11.0, 11.0), (exact.Source, exact.Low, exact.High));
    var changed = new Dictionary<string, string>(values) { ["ctx"] = "16384" };
    var other = Estimate.Of(new(model, bytes, shape, changed), pc).Speed;
    Assert.Equal(SpeedBook.FromYourRuns, other.Source);
    Assert.True(other.Low < other.High);
    var similar = Estimate.Of(new("another.gguf", bytes, shape, values), pc).Speed;
    Assert.Equal(SpeedBook.FromYourRuns, similar.Source);
    Assert.Contains("moe.gguf", similar.Detail);
  }

  [Fact]
  public void A_shared_result_from_the_same_card_is_labelled_community() {
    var shared = new SharedResult(
      "theirs",
      new(),
      new Measured {
        Gpu = "Radeon RX Vega 56",
        VramGiB = 8,
        Model = "moe.gguf",
        ModelBytes = 15 * _giB,
        ReplyPerSecond = 12,
      }
    );
    var speed = Of(Make.Values(("ncmoe", "34")), Pc(community: new() { shared })).Speed;
    Assert.Equal(SpeedBook.FromCommunity, speed.Source);
    Assert.Contains("Not verified", speed.Detail);
  }

  [Fact]
  public void Hardware_report_uses_the_estimate_when_there_is_one() {
    var model = new Model("m", new() { new ModelFile(@"D:\m\big.gguf", 30L << 30, null) });
    string report = Hardware.Report(
      new Machine("card", 8, "x16", "cpu", 8, 16),
      new[] { model },
      new List<Trial>(),
      _ => "Should run (estimated)"
    );
    Assert.Contains("Should run (estimated)", report);
  }
}
