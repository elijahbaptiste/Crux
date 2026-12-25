using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CruxDesk;

public record Measured {
  public string Method { get; init; } = "";
  public string Date { get; init; } = "";
  public string App { get; init; } = "";
  public string EngineKind { get; init; } = "";
  public string EngineVersion { get; init; } = "";
  public string Gpu { get; init; } = "";
  public double VramGiB { get; init; }
  public string Driver { get; init; } = "";
  public string Cpu { get; init; } = "";
  public int Cores { get; init; }
  public double RamGiB { get; init; }
  public string Os { get; init; } = "";
  public string Model { get; init; } = "";
  public long ModelBytes { get; init; }
  public int Runs { get; init; }
  public int PromptTokens { get; init; }
  public int ReplyTokens { get; init; }
  public double PromptPerSecond { get; init; }
  public double ReplyPerSecond { get; init; }
  public int ChecksPassed { get; init; }
  public int ChecksTotal { get; init; }
  public string Source { get; init; } = "";
}

public record SharedResult(string Name, Dictionary<string, string> Values, Measured Measured) {
  public const string AppMethod = "app benchmark";
  public const string RecordMethod = "recorded engine test";
  public const int MinimumRuns = 3;
  public const int MaximumBytes = 20_000;
  const int _maximumText = 160;

  static readonly Dictionary<string, (double Low, double High)> _ranges = new() {
    ["ctx"] = (512, 262144),
    ["batch"] = (32, 8192),
    ["ubatch"] = (32, 4096),
    ["ngl"] = (0, 999),
    ["ncmoe"] = (0, 999),
    ["cacheRam"] = (0, 4096),
    ["threads"] = (1, 128),
    ["threadsBatch"] = (1, 128),
    ["moeCache"] = (0, 4096),
    ["cpuShare"] = (0, 1),
    ["rmKq"] = (1, 8),
    ["draftMax"] = (1, 16),
    ["draftMin"] = (0, 16),
    ["draftUbatch"] = (1, 4096),
  };

  static readonly Dictionary<string, string[]> _words = new() {
    ["overrideTensor"] = new[] { "", "per_layer_token_embd=CPU" },
    ["loadMode"] = new[] { "", "auto", "none", "mmap" },
  };

  static readonly string[] _listed = (
    "ctk ctv flashAttn fit specType ctkd ctvd directIo inGraph "
    + "shareBuffers "
    + "faVega uploadBatch transferQueue backendSampling noHotSwitch"
  ).Split(' ');

  static readonly HashSet<string> _notSpeed = new(
    (
      "engineKind engineDir model autoLoad serverUrl remoteModel remoteBatch "
      + "remoteFlash "
      + "remoteKvGpu remoteGpuLayers port apiKey apiLan apiCors timeout "
      + "metrics logLevel "
      + "unloadMinutes snapshotDir snapshotGiB chatSnapshot chunk compress "
      + "parallel "
      + "cacheStats submitStats rowListLog expertTrace kvDump kvDumpMax hsOn "
      + "hsPreload "
      + "hsDecode hsMargin hsRefill hsRefillTail powerMode"
    ).Split(' ')
  );

  static readonly HashSet<string> _speedGroups = new() {
    "Model and memory",
    "Context",
    "Processor and speed",
    "Expert cache",
    "Speculative decoding",
    "Vulkan and kernels",
    "Workgroup overrides",
  };

  static readonly JsonSerializerOptions _format = new() {
    WriteIndented = true,
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
  };

  public static IEnumerable<string> Keys => _ranges.Keys.Concat(_words.Keys).Concat(_listed);

  public string ToJson() {
    var root = new JsonObject {
      ["cruxdeskProfile"] = 1,
      ["name"] = Name,
      ["values"] = JsonSerializer.SerializeToNode(Values, _format),
      ["measured"] = JsonSerializer.SerializeToNode(Measured, _format),
    };
    return root.ToJsonString(_format) + "\n";
  }

  public static SharedResult Parse(string json) {
    if (json.Length > MaximumBytes) {
      throw new Exception("The file is too big to be a shared result.");
    }
    if (
      JsonNode.Parse(json) is not JsonObject root
      || root.Count != 4
      || root["cruxdeskProfile"]?.ToString() != "1"
      || root["values"] is not JsonObject values
      || root["measured"] is not JsonObject measured
    ) {
      throw new Exception("This is not a shared CruxDesk result.");
    }
    var result = new SharedResult(
      (string)root["name"],
      values.Deserialize<Dictionary<string, string>>(_format),
      measured.Deserialize<Measured>(_format)
    );
    var bad = result.Problems();
    return bad.Count == 0 ? result : throw new Exception(string.Join("\n", bad));
  }

  public List<string> Problems() {
    var bad = new List<string>();
    AddValueProblems(bad);
    AddTextProblems(bad);
    AddMeasurementProblems(bad);
    return bad;
  }

  public static Dictionary<string, string> Pick(Dictionary<string, string> values) =>
    Keys.ToDictionary(k => k, k => values.GetValueOrDefault(k, Find(k).Default).Trim());

  public Dictionary<string, string> ApplyTo(Dictionary<string, string> mine) {
    var bad = Problems();
    if (bad.Count > 0) {
      throw new Exception(string.Join("\n", bad));
    }
    var next = new Dictionary<string, string>(mine);
    foreach (string key in Keys) {
      next[key] = Values.GetValueOrDefault(key, Find(key).Default);
    }
    bad = Settings.Validate(next);
    return bad.Count == 0 ? next : throw new Exception(string.Join("\n", bad));
  }

  public static List<string> Unshared(Dictionary<string, string> v) {
    var shared = Keys.ToHashSet();
    var family = Engines.Of(v);
    var list = Settings
      .All.Where(s =>
        (_speedGroups.Contains(s.Group) || s.Key is "extraArgs" or "extraEnv")
        && !shared.Contains(s.Key)
        && !_notSpeed.Contains(s.Key)
        && Engines.Supports(s, family)
        && v.GetValueOrDefault(s.Key, s.Default).Trim() != s.Default
      )
      .Select(s => s.Label)
      .ToList();
    if (v.GetValueOrDefault("powerMode") == "quiet") {
      list.Add("Power mode");
    }
    return list;
  }

  public bool Mentions(params string[] names) =>
    names.Any(n =>
      n.Length >= 3
      && (
        Name.Contains(n, StringComparison.OrdinalIgnoreCase)
        || Measured.Model.Contains(n, StringComparison.OrdinalIgnoreCase)
      )
    );

  public static string GpuKey(string gpu) =>
    Slug(Regex.Replace(gpu ?? "", @"\((TM|R)\)|\b(AMD|NVIDIA|Intel)\b", "", _anyCase));

  public static string ModelKey(string path) {
    string name = (path ?? "").Split('/', '\\')[^1];
    return Slug(Regex.Replace(name, @"(-\d{5}-of-\d{5})?\.gguf$", "", _anyCase));
  }

  [JsonIgnore]
  public string FileName {
    get {
      string hash = Convert
        .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ToJson())))[..8]
        .ToLowerInvariant();
      return $"{Cut(GpuKey(Measured.Gpu))}--{Cut(ModelKey(Measured.Model))}--{hash}" + $".json";
    }
  }

  const RegexOptions _anyCase = RegexOptions.IgnoreCase;

  static string Cut(string slug) => slug.Length > 60 ? slug[..60] : slug;

  static string Slug(string text) =>
    Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

  static Setting Find(string key) => Settings.All.First(s => s.Key == key);

  void AddValueProblems(List<string> bad) {
    if (Values == null) {
      bad.Add("No settings.");
      return;
    }
    foreach (var (key, value) in Values) {
      if (!Allowed(key, value)) {
        bad.Add($"Setting not allowed in a shared result: {key} = {value}");
      }
    }
  }

  static bool Allowed(string key, string value) {
    if (value == null) {
      return false;
    }
    if (_words.TryGetValue(key, out var words)) {
      return words.Contains(value);
    }
    if (_ranges.TryGetValue(key, out var range)) {
      var s = Find(key);
      if (value == "") {
        return s.Default == "";
      }
      var style = s.Kind == Kind.Int ? NumberStyles.None : NumberStyles.AllowDecimalPoint;
      return double.TryParse(value, style, CultureInfo.InvariantCulture, out double n)
        && n >= range.Low
        && n <= range.High;
    }
    if (!_listed.Contains(key)) {
      return false;
    }
    var listed = Find(key);
    return listed.Kind == Kind.Bool ? value is "true" or "false" : listed.Choices.Contains(value);
  }

  void AddTextProblems(List<string> bad) {
    var m = Measured;
    if (m == null || string.IsNullOrWhiteSpace(Name)) {
      bad.Add("The name or the measurement is missing.");
      return;
    }
    var texts = new[] {
      Name,
      m.Method,
      m.Date,
      m.App,
      m.EngineKind,
      m.EngineVersion,
      m.Gpu,
      m.Driver,
      m.Cpu,
      m.Os,
      m.Model,
      m.Source,
    };
    if (texts.Any(t => t == null || t.Length > _maximumText || t.Any(char.IsControl))) {
      bad.Add("A text field is missing, too long or has control characters.");
    } else if (new[] { Name, m.Model, m.Source }.Any(t => t.Contains('\\') || t.Contains('/'))) {
      bad.Add("A field holds a path. Only file names are allowed.");
    }
  }

  void AddMeasurementProblems(List<string> bad) {
    var m = Measured;
    if (m == null || bad.Any(b => b.StartsWith("A text field") || b.StartsWith("The name"))) {
      return;
    }
    bool app = m.Method == AppMethod;
    if (!app && (m.Method != RecordMethod || m.Source == "")) {
      bad.Add("Unknown way of measuring.");
    }
    if (m.EngineKind is not ("cruxvk" or "llamacpp")) {
      bad.Add("Only CruxVK and llama.cpp results can be shared.");
    }
    if (m.EngineVersion.Contains("stand-in")) {
      bad.Add("It was measured with the stand-in engine, not a real one.");
    } else if (app && !Regex.IsMatch(m.EngineVersion, @"^\d+ \([0-9a-f]{6,40}\)$")) {
      bad.Add("The engine did not report a version.");
    }
    if (m.Gpu is "" or "unknown" || m.Model == "" || m.VramGiB is not (> 0 and < 1024)) {
      bad.Add("The graphics card or the model is unknown.");
    }
    if (
      m.Runs < (app ? MinimumRuns : 1)
      || m.PromptPerSecond is not (> 0 and < 1_000_000)
      || m.ReplyPerSecond is not (> 0 and < 100_000)
    ) {
      bad.Add("The measurement is incomplete.");
    }
    int needed = app ? Quality.Cases.Length : 1;
    if (m.ChecksTotal < needed || m.ChecksPassed != m.ChecksTotal) {
      bad.Add($"The answer check failed ({m.ChecksPassed} of {m.ChecksTotal} right).");
    }
  }
}
