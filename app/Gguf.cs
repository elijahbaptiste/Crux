using System.IO;
using System.Text;

namespace CruxDesk;

public record TensorSize(string Name, long Bytes);

public record ModelShape {
  public string Architecture { get; init; } = "";
  public int Layers { get; init; }
  public int Embedding { get; init; }
  public int[] Heads { get; init; } = Array.Empty<int>();
  public int[] HeadsKv { get; init; } = Array.Empty<int>();
  public int KeyLength { get; init; }
  public int ValueLength { get; init; }
  public int TrainedContext { get; init; }
  public int Experts { get; init; }
  public int ExpertsUsed { get; init; }
  public int SlidingWindow { get; init; }
  public int[] SlidingLayers { get; init; } = Array.Empty<int>();
  public int Parts { get; init; } = 1;
  public List<TensorSize> Tensors { get; init; } = new();
}

public static class Gguf {
  public const int MostParts = 100;
  const uint _magic = 0x46554747;
  const int _mostTensors = 100_000;
  const int _mostKeys = 20_000;
  const int _longestString = 4 << 20;
  const long _longestArray = 8_000_000;
  const int _mostLayers = 1024;

  public static ModelShape Read(Stream stream, long fileLength) {
    var reader = new HeaderReader(stream);
    if (reader.U32() != _magic || reader.U32() is not (2 or 3)) {
      throw new InvalidDataException("Not a GGUF model file.");
    }
    long tensors = reader.Count(_mostTensors);
    long keys = reader.Count(_mostKeys);
    var numbers = new Dictionary<string, long>();
    var lists = new Dictionary<string, int[]>();
    string architecture = "";
    for (long i = 0; i < keys; i++) {
      string key = reader.Text();
      uint type = reader.U32();
      if (key == "general.architecture" && type == HeaderReader.StringType) {
        architecture = reader.Text();
      } else if (type == HeaderReader.ArrayType) {
        if (reader.Array(Wanted(key)) is { } list) {
          lists[key] = list;
        }
      } else if (reader.Value(type) is { } number) {
        numbers[key] = number;
      }
    }
    var sizes = Sizes(
      reader,
      tensors,
      numbers.GetValueOrDefault("general.alignment", 32),
      fileLength
    );
    return Describe(architecture, numbers, lists, sizes);
  }

  public static ModelShape Join(IReadOnlyList<ModelShape> parts) =>
    parts[0] with {
      Tensors = parts.SelectMany(p => p.Tensors).ToList(),
    };

  static bool Wanted(string key) =>
    key.EndsWith(".attention.head_count")
    || key.EndsWith(".attention.head_count_kv")
    || key.EndsWith(".attention.sliding_window_pattern");

  static List<TensorSize> Sizes(HeaderReader reader, long count, long alignment, long fileLength) {
    var found = new List<(string Name, long Offset)>();
    for (long i = 0; i < count; i++) {
      string name = reader.Text();
      uint dimensions = reader.U32();
      if (dimensions > 4) {
        throw new InvalidDataException("A tensor has too many dimensions.");
      }
      for (uint d = 0; d < dimensions; d++) {
        reader.U64();
      }
      reader.U32();
      found.Add((name, (long)Math.Min(reader.U64(), long.MaxValue)));
    }
    if (alignment is < 1 or > (1 << 20)) {
      throw new InvalidDataException("The file has an impossible alignment.");
    }
    long start = (reader.Used + alignment - 1) / alignment * alignment;
    long end = fileLength - start;
    found.Sort((a, b) => a.Offset.CompareTo(b.Offset));
    var sizes = new List<TensorSize>(found.Count);
    for (int i = 0; i < found.Count; i++) {
      long next = i + 1 < found.Count ? found[i + 1].Offset : end;
      if (found[i].Offset < 0 || next < found[i].Offset || next > end) {
        throw new InvalidDataException("A tensor lies outside the file.");
      }
      sizes.Add(new(found[i].Name, next - found[i].Offset));
    }
    return sizes;
  }

  static ModelShape Describe(
    string architecture,
    Dictionary<string, long> numbers,
    Dictionary<string, int[]> lists,
    List<TensorSize> sizes
  ) {
    int N(string key, int most) =>
      (int)Math.Clamp(numbers.GetValueOrDefault($"{architecture}.{key}"), 0, most);
    int[] PerLayer(string key) {
      if (lists.TryGetValue($"{architecture}.{key}", out var list)) {
        return list;
      }
      return N(key, 1 << 16) is var one and > 0 ? new[] { one } : Array.Empty<int>();
    }
    return new ModelShape {
      Architecture = architecture,
      Layers = N("block_count", _mostLayers),
      Embedding = N("embedding_length", 1 << 17),
      Heads = PerLayer("attention.head_count"),
      HeadsKv = PerLayer("attention.head_count_kv"),
      KeyLength = N("attention.key_length", 1 << 16),
      ValueLength = N("attention.value_length", 1 << 16),
      TrainedContext = N("context_length", 1 << 30),
      Experts = N("expert_count", 1 << 14),
      ExpertsUsed = N("expert_used_count", 1 << 14),
      SlidingWindow = N("attention.sliding_window", 1 << 30),
      SlidingLayers = lists.GetValueOrDefault(
        $"{architecture}.attention.sliding_window_pattern",
        Array.Empty<int>()
      ),
      Parts = (int)Math.Clamp(numbers.GetValueOrDefault("split.count", 1), 1, MostParts),
      Tensors = sizes,
    };
  }

  sealed class HeaderReader {
    public const uint StringType = 8;
    public const uint ArrayType = 9;
    const int _keptItems = 2048;
    readonly Stream _stream;
    readonly byte[] _buffer = new byte[1 << 16];

    public long Used { get; private set; }

    public HeaderReader(Stream stream) => _stream = stream;

    public uint U32() => BitConverter.ToUInt32(Take(4), 0);

    public ulong U64() => BitConverter.ToUInt64(Take(8), 0);

    public long Count(long most) {
      ulong n = U64();
      return n <= (ulong)most
        ? (long)n
        : throw new InvalidDataException("The model header is larger than expected.");
    }

    public string Text() {
      int length = (int)Count(_longestString);
      if (length <= _buffer.Length) {
        return Encoding.UTF8.GetString(Take(length), 0, length);
      }
      Skip(length);
      return "";
    }

    public long? Value(uint type) {
      switch (type) {
        case 0:
          return Take(1)[0];
        case 1:
          return (sbyte)Take(1)[0];
        case 2:
          return BitConverter.ToUInt16(Take(2), 0);
        case 3:
          return BitConverter.ToInt16(Take(2), 0);
        case 4:
          return U32();
        case 5:
          return BitConverter.ToInt32(Take(4), 0);
        case 6:
          Take(4);
          return null;
        case 7:
          return Take(1)[0];
        case StringType:
          Skip(Count(_longestString));
          return null;
        case 10:
          return (long)Math.Min(U64(), long.MaxValue);
        case 11:
          return BitConverter.ToInt64(Take(8), 0);
        case 12:
          Take(8);
          return null;
        default:
          throw new InvalidDataException("The model header has an unknown value type.");
      }
    }

    public int[] Array(bool keep) {
      uint type = U32();
      long count = Count(_longestArray);
      if (type == ArrayType) {
        throw new InvalidDataException("The model header nests arrays.");
      }
      var kept = keep && count <= _keptItems ? new int[count] : null;
      for (long i = 0; i < count; i++) {
        long? item = Value(type);
        if (kept != null) {
          kept[i] = (int)Math.Clamp(item ?? 0, 0, int.MaxValue);
        }
      }
      return kept;
    }

    void Skip(long length) {
      while (length > 0) {
        int step = (int)Math.Min(length, _buffer.Length);
        Take(step);
        length -= step;
      }
    }

    byte[] Take(int length) {
      _stream.ReadExactly(_buffer, 0, length);
      Used += length;
      return _buffer;
    }
  }
}
