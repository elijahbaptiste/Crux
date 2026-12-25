using System.Text;

namespace CruxDesk.Tests;

public sealed class TestModel {
  readonly List<(string Key, uint Type, object Value)> _keys = new();
  readonly List<(string Name, long Bytes)> _tensors = new();

  public TestModel Text(string key, string value) => Add(key, 8, value);

  public TestModel Number(string key, uint value) => Add(key, 4, value);

  public TestModel List(string key, params uint[] values) => Add(key, 9, values);

  public TestModel Tensor(string name, long bytes) {
    _tensors.Add((name, bytes));
    return this;
  }

  public static TestModel Mixture(int layers = 40, long expertMiB = 180) {
    var model = new TestModel()
      .Text("general.architecture", "moe")
      .Number("moe.block_count", (uint)layers)
      .Number("moe.embedding_length", 2048)
      .Number("moe.context_length", 131072)
      .Number("moe.attention.head_count", 16)
      .Number("moe.attention.head_count_kv", 4)
      .Number("moe.expert_count", 256)
      .Number("moe.expert_used_count", 8)
      .Tensor("token_embd.weight", 200L << 20)
      .Tensor("output.weight", 200L << 20);
    for (int i = 0; i < layers; i++) {
      model
        .Tensor($"blk.{i}.attn_q.weight", 40L << 20)
        .Tensor($"blk.{i}.ffn_gate_exps.weight", expertMiB << 20);
    }
    return model;
  }

  public long Length => Header().Length + _tensors.Sum(t => t.Bytes) + Padding(Header().Length);

  public byte[] Header() {
    var bytes = new MemoryStream();
    using var w = new BinaryWriter(bytes);
    w.Write(0x46554747u);
    w.Write(3u);
    w.Write((ulong)_tensors.Count);
    w.Write((ulong)_keys.Count);
    foreach (var (key, type, value) in _keys) {
      Write(w, key);
      w.Write(type);
      if (value is string s) {
        Write(w, s);
      } else if (value is uint[] list) {
        w.Write(4u);
        w.Write((ulong)list.Length);
        foreach (uint item in list) {
          w.Write(item);
        }
      } else {
        w.Write((uint)value);
      }
    }
    long offset = 0;
    foreach (var (name, size) in _tensors) {
      Write(w, name);
      w.Write(1u);
      w.Write((ulong)size);
      w.Write(0u);
      w.Write((ulong)offset);
      offset += size;
    }
    w.Flush();
    return bytes.ToArray();
  }

  public ModelShape Shape() => Gguf.Read(new MemoryStream(Header()), Length);

  public string Save(string path) {
    using var file = File.Create(path);
    file.Write(Header());
    file.SetLength(Length);
    return path;
  }

  static long Padding(long length) => (32 - length % 32) % 32;

  static void Write(BinaryWriter w, string text) {
    byte[] bytes = Encoding.UTF8.GetBytes(text);
    w.Write((ulong)bytes.Length);
    w.Write(bytes);
  }

  TestModel Add(string key, uint type, object value) {
    _keys.Add((key, type, value));
    return this;
  }
}
