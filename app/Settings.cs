using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CruxDesk;

public enum Kind {
  Text,
  Int,
  Number,
  Bool,
  Choice,
  File,
  Folder,
}

public record Setting(
  string Key,
  string Group,
  string Label,
  Kind Kind,
  string Default,
  string Help,
  string Status = "",
  string Flag = null,
  string Env = null,
  string[] Choices = null,
  string Pattern = null,
  string Api = null
);

public static class Settings {
  public static readonly string[] Groups = {
    "Model and memory",
    "Context",
    "Processor and speed",
    "Sampling",
    "Replies and output",
    "Expert cache",
    "Speculative decoding",
    "Hot switch",
    "Prompts and snapshots",
    "Documents, images and tools",
    "Server and extras",
    "Safety",
    "Vulkan and kernels",
    "Workgroup overrides",
  };

  public static readonly HashSet<string> Typical = new(
    (
      "autoLoad hsOn hsPreload hsDecode engineKind serverUrl remoteModel "
      + "model engineDir ngl ncmoe ctk ctv ctx threads powerMode temperature "
      + "topP topK minP repeatPenalty seed maxTokens thinking system stop "
      + "moeCache cacheStats specType draftModel draftMax summarize compress "
      + "chatSnapshot searchFolder mmproj tools toolsFolder port apiKey apiLan "
      + "unloadMinutes "
      + "minFreeStart maxVram vramManual allowBigCtx"
    ).Split(' ')
  );

  public static readonly (string Name, string Text)[] Prompts = {
    ("No instructions", ""),
    ("Short answers", "Answer briefly and directly. Use as few words as possible."),
    (
      "Friendly teacher",
      "Explain things step by step in simple words, like a patient teacher. "
        + "Use everyday examples."
    ),
    (
      "Coding helper",
      "You are a careful programming assistant. Give working code in code "
        + "blocks and explain it briefly."
    ),
    ("Storyteller", "You are a creative storyteller. Write vivid, imaginative prose."),
  };
  const string _proven = "Proven";
  const string _untested = "Untested";
  const string _off = "Leave off";
  static readonly string[] _kvTypes = {
    "",
    "f16",
    "q8_0",
    "q5_1",
    "q5_0",
    "q4_1",
    "q4_0",
    "f32",
    "bf16",
  };

  public static readonly Setting[] All = {
    new(
      "engineKind",
      "Model and memory",
      "Engine",
      Kind.Choice,
      "cruxvk",
      "CruxVK is the engine this app is made for and offers every setting. "
        + "It is included in the release download; if you built the app from "
        + "source, put its llama-server.exe in the engine folder first. A "
        + "llama.cpp build you downloaded (CUDA, HIP, Vulkan, CPU, or a fork "
        + "such as ik_llama.cpp) is started by the app too, with the options it "
        + "understands. A server that is already running, such as Ollama or LM "
        + "Studio, is only chatted with: the app cannot load models into it or "
        + "watch its memory.",
      Choices: Engines.All.Select(e => e.Id).ToArray()
    ),
    new(
      "serverUrl",
      "Model and memory",
      "Server address",
      Kind.Text,
      "http://127.0.0.1:11434",
      "Where the running server listens. Ollama: http://127.0.0.1:11434. LM "
        + "Studio: http://127.0.0.1:1234. KoboldCpp: http://127.0.0.1:5001."
    ),
    new(
      "remoteModel",
      "Model and memory",
      "Model name on the server",
      Kind.Text,
      "",
      "The name the server knows the model by, for example qwen3:8b in "
        + "Ollama. Load it in the server first. Empty uses whatever the server "
        + "has loaded."
    ),
    new(
      "hsOn",
      "Hot switch",
      "Use hot switch",
      Kind.Bool,
      "false",
      "Reads your prompt with the Preload profile, switches once, then "
        + "writes the reply with the Decode profile. Off unless the engine build "
        + "supports it. Only on the CruxVK engine."
    ),
    new(
      "hsPreload",
      "Hot switch",
      "Preload profile",
      Kind.Text,
      "",
      "The saved profile used while the prompt is read. Only its batch size, "
        + "CPU threads, cache lending and attention tile are used; anything else "
        + "that differs is listed before loading and ignored."
    ),
    new(
      "hsDecode",
      "Hot switch",
      "Decode profile",
      Kind.Text,
      "",
      "The saved profile used for everything fixed when the engine starts "
        + "(model, context, KV cache type, layer placement) and for writing the "
        + "reply. Empty uses the profile you are editing."
    ),
    new(
      "hsMargin",
      "Hot switch",
      "Graphics memory kept free while lending (MiB)",
      Kind.Int,
      "512",
      "While the prompt is read, the expert cache's graphics memory is lent "
        + "to the batch buffers. This much is always kept free. Not below 512."
    ),
    new(
      "hsRefill",
      "Hot switch",
      "Fill the expert cache at the switch",
      Kind.Choice,
      "tail",
      "tail: at the switch, refill the expert cache with the experts the "
        + "last prompt tokens used, so decoding starts warm (adds a pause "
        + "estimated at 0.14 s). none: decoding starts with the cache as the "
        + "prompt left it. profile: refill from the static expert profile. On by "
        + "default; not measured on a real model yet, so test it and set none if "
        + "it does not help.",
      _untested,
      Choices: new[] { "none", "tail", "profile" }
    ),
    new(
      "hsRefillTail",
      "Hot switch",
      "Refill from the last N prompt tokens",
      Kind.Int,
      "32",
      "Used with tail. 16 to 64 is the range the design calls for.",
      _untested
    ),
    new(
      "remoteBatch",
      "Model and memory",
      "Batch size on the server",
      Kind.Int,
      "",
      "LM Studio: loads the model with this evaluation batch size. Ollama: "
        + "used by the tuner's test requests only (num_batch); the app cannot "
        + "make Ollama keep it for chats. Empty leaves it to the server.",
      _untested
    ),
    new(
      "remoteFlash",
      "Model and memory",
      "Flash attention on the server",
      Kind.Choice,
      "",
      "LM Studio only: loads the model with flash attention on or off. "
        + "Ollama sets this when it starts (OLLAMA_FLASH_ATTENTION), not here.",
      _untested,
      Choices: new[] { "", "on", "off" }
    ),
    new(
      "remoteKvGpu",
      "Model and memory",
      "KV cache on the graphics card (server)",
      Kind.Choice,
      "",
      "LM Studio only: where the chat memory lives. Ollama sets its cache "
        + "type when it starts (OLLAMA_KV_CACHE_TYPE), not here.",
      _untested,
      Choices: new[] { "", "on", "off" }
    ),
    new(
      "remoteGpuLayers",
      "Model and memory",
      "Layers on the graphics card (server)",
      Kind.Int,
      "",
      "Ollama: used by the tuner's test requests only (num_gpu). 99 asks for " + "all layers.",
      _untested
    ),
    new(
      "autoLoad",
      "Model and memory",
      "Load the model when I send a message",
      Kind.Bool,
      "true",
      "On: sending a message loads the model if it is not loaded, and "
        + "restarts it after you change settings. Off: you get an error and load "
        + "the model yourself with Load model."
    ),
    new(
      "model",
      "Model and memory",
      "Model file (GGUF)",
      Kind.File,
      "",
      "The model to load. For split models pick part 1.",
      Flag: "-m"
    ),
    new(
      "engineDir",
      "Model and memory",
      "Engine folder",
      Kind.Folder,
      "",
      "Folder with llama-server.exe. Empty uses the bundled engine. If "
        + "loading stalls with an engine in a new folder, antivirus is a likely "
        + "cause: add an exclusion for the folder."
    ),
    new(
      "ctx",
      "Context",
      "Context size (tokens)",
      Kind.Int,
      "32768",
      "How much the model can see at once. Bigger needs more memory.",
      _proven,
      "-c"
    ),
    new(
      "batch",
      "Processor and speed",
      "Logical batch size (-b)",
      Kind.Int,
      "1024",
      "Prompt tokens handed to the engine at once.",
      _proven,
      "-b"
    ),
    new(
      "ubatch",
      "Processor and speed",
      "Physical batch size (-ub)",
      Kind.Int,
      "1024",
      "Tokens per GPU pass. 2048 prefills faster but runs out of memory at " + "96K.",
      _proven,
      "-ub"
    ),
    new(
      "ngl",
      "Model and memory",
      "Layers on the GPU",
      Kind.Int,
      "99",
      "99 means all of them.",
      _proven,
      "-ngl"
    ),
    new(
      "ncmoe",
      "Model and memory",
      "Expert layers kept in RAM",
      Kind.Int,
      "",
      "For mixture-of-experts models: the expert weights of the first N "
        + "layers stay in system memory, which saves graphics memory. Empty "
        + "keeps them on the graphics card.",
      _proven,
      "-ncmoe"
    ),
    new(
      "overrideTensor",
      "Model and memory",
      "Tensor placement override",
      Kind.Text,
      "",
      "pattern=buffer pairs, for example per_layer_token_embd=CPU. Empty for " + "none.",
      _proven,
      "-ot"
    ),
    new(
      "loadMode",
      "Model and memory",
      "Load mode",
      Kind.Choice,
      "none",
      "none avoided the worst RAM dips while loading. mlock locks the model " + "in RAM.",
      _proven,
      "-lm",
      Choices: new[] { "", "auto", "none", "mmap", "mlock", "mmap+mlock", "dio" }
    ),
    new(
      "fit",
      "Model and memory",
      "Auto-fit to GPU memory",
      Kind.Choice,
      "on",
      "Lets the engine lower the context or move layers to the CPU when the "
        + "model would not fit in graphics memory. Only options you left empty "
        + "are changed.",
      _proven,
      "--fit",
      Choices: new[] { "off", "on" }
    ),
    new(
      "cacheRam",
      "Model and memory",
      "Prompt cache in RAM (MiB)",
      Kind.Int,
      "1024",
      "RAM the engine may use to keep recent prompts. 0 turns it off. It "
        + "cannot be left empty, because the engine's own default (8192 MiB) is "
        + "too much for many PCs.",
      _proven,
      "--cache-ram"
    ),
    new(
      "ctk",
      "Model and memory",
      "KV cache type (K)",
      Kind.Choice,
      "q8_0",
      "Smaller types save GPU memory.",
      _proven,
      "-ctk",
      Choices: _kvTypes
    ),
    new(
      "ctv",
      "Model and memory",
      "KV cache type (V)",
      Kind.Choice,
      "q8_0",
      "Same choice as K, for the other half of the model's memory of the " + "chat.",
      _proven,
      "-ctv",
      Choices: _kvTypes
    ),
    new(
      "flashAttn",
      "Model and memory",
      "Flash attention",
      Kind.Choice,
      "on",
      "A faster attention method that uses less memory.",
      _proven,
      "-fa",
      Choices: new[] { "on", "off", "auto" }
    ),
    new(
      "threads",
      "Processor and speed",
      "CPU threads (generation)",
      Kind.Int,
      "",
      "Processor threads used while writing a reply. Empty lets the engine "
        + "choose from your CPU.",
      _proven,
      "-t"
    ),
    new(
      "threadsBatch",
      "Processor and speed",
      "CPU threads (prefill)",
      Kind.Int,
      "",
      "Processor threads used while reading your message. Empty uses the " + "same as above.",
      _proven,
      "-tb"
    ),
    new(
      "parallel",
      "Processor and speed",
      "Requests at once",
      Kind.Int,
      "1",
      "Above 1 lets other API programs be served together. They share the "
        + "context, use more memory, and chat snapshots are off.",
      _untested,
      "-np"
    ),
    new(
      "powerMode",
      "Processor and speed",
      "Power mode",
      Kind.Choice,
      "balanced",
      "Applies at the next model load. quiet: lowest priority and half the "
        + "CPU threads, so the PC stays usable and runs cooler. max: normal "
        + "priority. Graphics card clocks and fans are not changed.",
      Choices: new[] { "quiet", "balanced", "max" }
    ),
    new(
      "contextShift",
      "Context",
      "Disable context shift",
      Kind.Bool,
      "true",
      "Stops the engine silently dropping old text.",
      _proven,
      "--no-context-shift"
    ),
    new(
      "moeCache",
      "Expert cache",
      "Expert cache size (MiB)",
      Kind.Int,
      "1536",
      "GPU memory for experts that live in RAM. 1536 for 16-64K, 512 for "
        + "96K. 0 disables. The eviction rule (half-life of 128 tokens) is fixed "
        + "in the engine.",
      _proven,
      "--moe-cache-mib"
    ),
    new(
      "noHotSwitch",
      "Expert cache",
      "Disable cache buffer lending",
      Kind.Bool,
      "false",
      "Buffer lending lends the compute buffer to the expert cache during "
        + "decoding. It is on unless disabled here.",
      Env: "CRUXVK_NO_BORROW"
    ),
    new(
      "cpuShare",
      "Expert cache",
      "CPU share of cache misses (0-1)",
      Kind.Number,
      "",
      "Policy: the CPU computes this share of misses instead of uploading " + "them.",
      _untested,
      "--moe-cache-cpu-share"
    ),
    new(
      "missCpuMax",
      "Expert cache",
      "CPU-computed misses per layer (cap)",
      Kind.Int,
      "",
      "Policy. Slower than 0 at every value tried.",
      _off,
      "--moe-miss-cpu-max"
    ),
    new(
      "directIo",
      "Expert cache",
      "Read experts with direct I/O",
      Kind.Choice,
      "",
      "Empty lets the engine decide from free RAM. 1 forces on, 0 off.",
      Env: "LLAMA_MOE_CACHE_DIRECT_IO",
      Choices: new[] { "", "0", "1" }
    ),
    new(
      "inGraph",
      "Expert cache",
      "In-graph lookup for small batches",
      Kind.Choice,
      "",
      "0 keeps the lookup on the CPU for every batch.",
      Env: "LLAMA_MOE_CACHE_IN_GRAPH",
      Choices: new[] { "", "0", "1" }
    ),
    new(
      "vkLookup",
      "Expert cache",
      "Vulkan expert lookup",
      Kind.Bool,
      "false",
      "Looks up and fills the cache on the GPU. Kernel tests pass; never run " + "with a model.",
      _untested,
      "--moe-cache-vk-lookup"
    ),
    new(
      "vkPinned",
      "Expert cache",
      "Pinned expert memory",
      Kind.Bool,
      "false",
      "Needs the Vulkan lookup. Locks experts in memory and needs at least " + "11 GiB free RAM.",
      _untested,
      "--moe-cache-vk-pinned"
    ),
    new(
      "cacheStats",
      "Expert cache",
      "Show expert cache hit rate",
      Kind.Bool,
      "false",
      "Makes the engine log hits and misses for each layer so the app can "
        + "total them. The speed cost has not been measured.",
      Env: "CRUXVK_MOE_TRACE"
    ),
    new(
      "rmKq",
      "Vulkan and kernels",
      "K-quant matvec rows per workgroup (GGML_VK_RM_KQ)",
      Kind.Int,
      "2",
      "2 gave about +3% decode.",
      _proven,
      Env: "GGML_VK_RM_KQ"
    ),
    new(
      "faVega",
      "Vulkan and kernels",
      "Vega attention kernel",
      Kind.Bool,
      "false",
      "3 to 4 times faster on its own in kernel tests. Effect on a real "
        + "prompt is not measured.",
      _untested,
      Env: "CRUXVK_FA_VEGA"
    ),
    new(
      "uploadBatch",
      "Vulkan and kernels",
      "Batched uploads",
      Kind.Bool,
      "false",
      "Batches expert uploads from unpinned memory instead of waiting on " + "each one.",
      _untested,
      Env: "CRUXVK_UPLOAD_BATCH"
    ),
    new(
      "transferQueue",
      "Vulkan and kernels",
      "Use the transfer queue",
      Kind.Bool,
      "false",
      "Sends asynchronous copies on the GPU's transfer queue.",
      _untested,
      Env: "GGML_VK_ASYNC_USE_TRANSFER_QUEUE"
    ),
    new(
      "mvPacked",
      "Vulkan and kernels",
      "Packed fp16 q6_K matvec",
      Kind.Bool,
      "false",
      "No faster in sweeps.",
      _off,
      Env: "CRUXVK_MV_PACKED"
    ),
    new(
      "noTune",
      "Vulkan and kernels",
      "Disable CruxVK Vega matmul tiles",
      Kind.Bool,
      "false",
      "For A/B comparisons only.",
      Env: "GGML_VK_NO_TUNE"
    ),
    new(
      "submitStats",
      "Vulkan and kernels",
      "Log submit statistics",
      Kind.Bool,
      "false",
      "Diagnostic.",
      Env: "CRUXVK_SUBMIT_STATS"
    ),
    new(
      "faMaskOpt",
      "Vulkan and kernels",
      "Force attention mask optimisation",
      Kind.Bool,
      "false",
      "Skips masked blocks on GCN.",
      Env: "GGML_VK_FA_MASK_OPT"
    ),
    new(
      "faSparseOff",
      "Vulkan and kernels",
      "Disable sparse attention",
      Kind.Bool,
      "false",
      "For A/B comparisons.",
      Env: "GGML_VK_FA_SPARSE_DISABLE"
    ),
    new(
      "faFoldOff",
      "Vulkan and kernels",
      "Disable attention query folding",
      Kind.Bool,
      "false",
      "For A/B comparisons.",
      Env: "GGML_VK_FA_QTOK_FOLD_DISABLE"
    ),
    new(
      "forceLarge",
      "Vulkan and kernels",
      "Force large matmul tiles",
      Kind.Bool,
      "false",
      "For A/B comparisons on GCN.",
      Env: "GGML_VK_FORCE_L"
    ),
    new(
      "rowsOff",
      "Vulkan and kernels",
      "Disable KV row picking",
      Kind.Bool,
      "false",
      "Attention reads the whole cache range.",
      Env: "LLAMA_KV_ROWS_DISABLE"
    ),
    new(
      "rowsGroup",
      "Vulkan and kernels",
      "KV row group size",
      Kind.Int,
      "",
      "Empty is the engine default.",
      Env: "LLAMA_KV_ROWS_GROUP"
    ),
    new(
      "shareBuffers",
      "Vulkan and kernels",
      "Share compute buffers",
      Kind.Choice,
      "",
      "0 gives the draft context its own buffer.",
      Env: "LLAMA_SHARE_COMPUTE_BUFFERS",
      Choices: new[] { "", "0", "1" }
    ),
    new(
      "rowListLog",
      "Vulkan and kernels",
      "Log attention row lists",
      Kind.Bool,
      "false",
      "Diagnostic.",
      Env: "CRUXVK_FA_ROWLIST_LOG"
    ),
    new(
      "expertTrace",
      "Vulkan and kernels",
      "Expert trace file",
      Kind.Text,
      "",
      "Profiling: writes which experts were used.",
      Env: "LLAMA_EXPERT_TRACE_FILE"
    ),
    new(
      "kvDump",
      "Vulkan and kernels",
      "KV dump folder",
      Kind.Folder,
      "",
      "Profiling: writes the KV cache to disk.",
      Env: "LLAMA_KV_DUMP_DIR"
    ),
    new(
      "kvDumpMax",
      "Vulkan and kernels",
      "KV dump limit",
      Kind.Int,
      "",
      "Stops dumping after this many.",
      Env: "LLAMA_KV_DUMP_MAX"
    ),
    new(
      "mvWg",
      "Workgroup overrides",
      "Matvec workgroup (GGML_VK_MV_WG)",
      Kind.Choice,
      "",
      "q5_K/q6_K: 0 subgroup size, 1 large. Empty is the default.",
      _off,
      Env: "GGML_VK_MV_WG",
      Choices: new[] { "", "0", "1" }
    ),
    new(
      "mvMult",
      "Workgroup overrides",
      "Matvec subgroup multiplier (GGML_VK_MV_MULT)",
      Kind.Int,
      "",
      "Default 4.",
      Env: "GGML_VK_MV_MULT"
    ),
    new(
      "faTune",
      "Workgroup overrides",
      "Attention tiles (GGML_VK_FA_TUNE)",
      Kind.Text,
      "",
      "7 numbers: "
        + "row_split,block_rows,block_cols,workgroup_size,d_split,shmem_staging,limit_occupancy. "
        + "Best found: 4,16,64,256,8,0,0 (+10%).",
      Env: "GGML_VK_FA_TUNE",
      Pattern: @"^\d+(,\d+){6}$"
    ),
    new(
      "mmqS",
      "Workgroup overrides",
      "Matmul tiles, small (GGML_VK_MMQ_S)",
      Kind.Text,
      "",
      "11 numbers: BS,BM,BN,BK,WM,WN,WMITER,TM,TN,TK,WARP.",
      Env: "GGML_VK_MMQ_S",
      Pattern: _tile
    ),
    new(
      "mmqM",
      "Workgroup overrides",
      "Matmul tiles, medium (GGML_VK_MMQ_M)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQ_M",
      Pattern: _tile
    ),
    new(
      "mmqL",
      "Workgroup overrides",
      "Matmul tiles, large (GGML_VK_MMQ_L)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQ_L",
      Pattern: _tile
    ),
    new(
      "mmqidS",
      "Workgroup overrides",
      "Expert matmul tiles, small (GGML_VK_MMQID_S)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQID_S",
      Pattern: _tile
    ),
    new(
      "mmqidM",
      "Workgroup overrides",
      "Expert matmul tiles, medium (GGML_VK_MMQID_M)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQID_M",
      Pattern: _tile
    ),
    new(
      "mmqidL",
      "Workgroup overrides",
      "Expert matmul tiles, large (GGML_VK_MMQID_L)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQID_L",
      Pattern: _tile
    ),
    new(
      "mmqkS",
      "Workgroup overrides",
      "Integer-dot tiles, small (GGML_VK_MMQK_S)",
      Kind.Text,
      "",
      "Same 11 numbers.",
      Env: "GGML_VK_MMQK_S",
      Pattern: _tile
    ),
    new(
      "mmqkM",
      "Workgroup overrides",
      "Integer-dot tiles, medium (GGML_VK_MMQK_M)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQK_M",
      Pattern: _tile
    ),
    new(
      "mmqkL",
      "Workgroup overrides",
      "Integer-dot tiles, large (GGML_VK_MMQK_L)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQK_L",
      Pattern: _tile
    ),
    new(
      "mmqidkS",
      "Workgroup overrides",
      "Expert integer-dot tiles, small (GGML_VK_MMQIDK_S)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQIDK_S",
      Pattern: _tile
    ),
    new(
      "mmqidkM",
      "Workgroup overrides",
      "Expert integer-dot tiles, medium (GGML_VK_MMQIDK_M)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQIDK_M",
      Pattern: _tile
    ),
    new(
      "mmqidkL",
      "Workgroup overrides",
      "Expert integer-dot tiles, large (GGML_VK_MMQIDK_L)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MMQIDK_L",
      Pattern: _tile
    ),
    new(
      "mmS",
      "Workgroup overrides",
      "Float matmul tiles, small (GGML_VK_MM_S)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MM_S",
      Pattern: _tile
    ),
    new(
      "mmM",
      "Workgroup overrides",
      "Float matmul tiles, medium (GGML_VK_MM_M)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MM_M",
      Pattern: _tile
    ),
    new(
      "mmL",
      "Workgroup overrides",
      "Float matmul tiles, large (GGML_VK_MM_L)",
      Kind.Text,
      "",
      "Tile sizes for matrix maths. 11 numbers, same order as the small set.",
      Env: "GGML_VK_MM_L",
      Pattern: _tile
    ),
    new(
      "specType",
      "Speculative decoding",
      "Type",
      Kind.Choice,
      "none",
      "draft-mtp with 1 draft token gave about +16% at 32K and 64K.",
      _proven,
      "--spec-type",
      Choices: new[] {
        "none",
        "draft-mtp",
        "draft-simple",
        "ngram-simple",
        "ngram-map-k",
        "ngram-map-k4v",
        "ngram-mod",
        "ngram-cache",
      }
    ),
    new(
      "draftModel",
      "Speculative decoding",
      "Draft model file",
      Kind.File,
      "",
      "Leave empty if the draft head is inside the main model.",
      Flag: "-md"
    ),
    new(
      "draftNgl",
      "Speculative decoding",
      "Draft layers on the GPU",
      Kind.Int,
      "",
      "How much of the draft model runs on the graphics card.",
      Flag: "-ngld"
    ),
    new(
      "draftMax",
      "Speculative decoding",
      "Max draft tokens",
      Kind.Int,
      "",
      "Use 1 with draft-mtp.",
      _proven,
      "--spec-draft-n-max"
    ),
    new(
      "draftMin",
      "Speculative decoding",
      "Min draft tokens",
      Kind.Int,
      "",
      "Skips drafting below this many tokens.",
      Flag: "--spec-draft-n-min"
    ),
    new(
      "draftPMin",
      "Speculative decoding",
      "Min draft probability",
      Kind.Number,
      "",
      "Stops drafting when the guess is less sure than this.",
      Flag: "--spec-draft-p-min"
    ),
    new(
      "ctkd",
      "Speculative decoding",
      "Draft KV type (K)",
      Kind.Choice,
      "",
      "q8_0 is the cheaper draft context used in the best result.",
      _proven,
      "-ctkd",
      Choices: _kvTypes
    ),
    new(
      "ctvd",
      "Speculative decoding",
      "Draft KV type (V)",
      Kind.Choice,
      "",
      "Memory type for the draft, second half.",
      _proven,
      "-ctvd",
      Choices: _kvTypes
    ),
    new(
      "draftUbatch",
      "Speculative decoding",
      "Draft batch size",
      Kind.Int,
      "",
      "8 in the best result.",
      _proven,
      "--spec-draft-n-ubatch"
    ),
    new(
      "followTarget",
      "Speculative decoding",
      "Draft follows target KV",
      Kind.Bool,
      "false",
      "No extra gain at 1 draft token.",
      _off,
      "--spec-draft-kv-follow-target"
    ),
    new(
      "specAdaptive",
      "Speculative decoding",
      "Adaptive draft length",
      Kind.Bool,
      "false",
      "No extra gain at 1 draft token.",
      _off,
      "--spec-adaptive"
    ),
    new(
      "breakeven",
      "Speculative decoding",
      "Adaptive: break-even acceptance",
      Kind.Number,
      "",
      "Acceptance rate below which drafting is shortened.",
      Flag: "--spec-adaptive-breakeven"
    ),
    new(
      "decay",
      "Speculative decoding",
      "Adaptive: decay",
      Kind.Number,
      "",
      "How quickly old acceptance results are forgotten.",
      Flag: "--spec-adaptive-decay"
    ),
    new(
      "growHold",
      "Speculative decoding",
      "Adaptive: steps before growing",
      Kind.Int,
      "",
      "Steps to wait before drafting longer.",
      Flag: "--spec-adaptive-grow-hold"
    ),
    new(
      "offSteps",
      "Speculative decoding",
      "Adaptive: steps before turning off",
      Kind.Int,
      "",
      "Poor steps before drafting is switched off.",
      Flag: "--spec-adaptive-off-steps"
    ),
    new(
      "probeEvery",
      "Speculative decoding",
      "Adaptive: tokens between probes",
      Kind.Int,
      "",
      "Tokens before drafting is tried again.",
      Flag: "--spec-adaptive-probe-every"
    ),
    new(
      "ngramN",
      "Speculative decoding",
      "ngram-simple lookup length",
      Kind.Int,
      "",
      "Words that must match to guess what comes next.",
      Flag: "--spec-ngram-simple-size-n"
    ),
    new(
      "ngramM",
      "Speculative decoding",
      "ngram-simple draft length",
      Kind.Int,
      "",
      "Words guessed after a match.",
      Flag: "--spec-ngram-simple-size-m"
    ),
    new(
      "backendSampling",
      "Sampling",
      "Backend (GPU) sampling",
      Kind.Bool,
      "false",
      "Picks tokens on the GPU.",
      _untested,
      "--backend-sampling"
    ),
    new(
      "temperature",
      "Sampling",
      "Temperature",
      Kind.Number,
      "0.7",
      "Lower is more predictable.",
      Api: "temperature"
    ),
    new(
      "topP",
      "Sampling",
      "Top P",
      Kind.Number,
      "0.9",
      "Picks only from the likeliest words that add up to this share.",
      Api: "top_p"
    ),
    new(
      "topK",
      "Sampling",
      "Top K",
      Kind.Int,
      "40",
      "Picks only from this many of the likeliest words.",
      Api: "top_k"
    ),
    new(
      "minP",
      "Sampling",
      "Min P",
      Kind.Number,
      "0.05",
      "Drops words far less likely than the best one.",
      Api: "min_p"
    ),
    new(
      "repeatPenalty",
      "Sampling",
      "Repeat penalty",
      Kind.Number,
      "1",
      "Above 1 discourages repeating. 1 is off.",
      Api: "repeat_penalty"
    ),
    new(
      "dry",
      "Sampling",
      "DRY repetition penalty strength",
      Kind.Number,
      "",
      "0 or empty is off.",
      Api: "dry_multiplier"
    ),
    new(
      "xtcProbability",
      "Sampling",
      "XTC probability",
      Kind.Number,
      "",
      "0 or empty is off.",
      Api: "xtc_probability"
    ),
    new(
      "xtcThreshold",
      "Sampling",
      "XTC threshold",
      Kind.Number,
      "",
      "How likely a word must be before XTC may drop it.",
      Api: "xtc_threshold"
    ),
    new(
      "mirostat",
      "Sampling",
      "Mirostat",
      Kind.Choice,
      "",
      "Replaces top K and top P when on.",
      Choices: new[] { "", "1", "2" },
      Api: "mirostat"
    ),
    new(
      "jsonSchema",
      "Replies and output",
      "Force JSON matching this schema",
      Kind.Text,
      "",
      "A JSON schema. Replies are constrained to it."
    ),
    new(
      "grammar",
      "Replies and output",
      "Grammar (GBNF)",
      Kind.Text,
      "",
      "Constrains replies. Do not use with a JSON schema."
    ),
    new(
      "chatTemplate",
      "Replies and output",
      "Chat template file",
      Kind.File,
      "",
      "A .jinja file. Empty uses the model's own.",
      Flag: "--chat-template-file"
    ),
    new("seed", "Sampling", "Seed", Kind.Int, "", "Empty is random.", Api: "seed"),
    new(
      "maxTokens",
      "Replies and output",
      "Longest reply (tokens)",
      Kind.Int,
      "",
      "Empty uses whatever context is left."
    ),
    new(
      "thinking",
      "Replies and output",
      "Let the model think first",
      Kind.Bool,
      "false",
      "Shows reasoning, and replies take longer."
    ),
    new(
      "system",
      "Replies and output",
      "Instructions for the AI",
      Kind.Text,
      "",
      "Optional system prompt."
    ),
    new(
      "compress",
      "Prompts and snapshots",
      "Compress attached documents",
      Kind.Bool,
      "false",
      "Removes repeated lines and padding before sending. Saves 68% on "
        + "repetitive prose and 0-5% on normal text. It damages code and JSON. "
        + "Answer quality not checked.",
      _untested
    ),
    new(
      "summarize",
      "Prompts and snapshots",
      "Summarize old messages in long chats",
      Kind.Bool,
      "false",
      "Near the context limit, older turns are replaced by a summary in what "
        + "the model reads. The chat on screen keeps everything. Details can be "
        + "lost."
    ),
    new(
      "chatSnapshot",
      "Prompts and snapshots",
      "Snapshot each chat",
      Kind.Bool,
      "false",
      "Saves the model state after each reply, so reopening a chat after a "
        + "restart can skip reprocessing it. Restores are not checked, and the "
        + "saved state contains the chat's text.",
      _untested
    ),
    new(
      "resumeDocs",
      "Prompts and snapshots",
      "Resume long documents",
      Kind.Bool,
      "false",
      "Saves the model state after it reads a long attached document, so "
        + "reopening it later can skip the rereading. Not yet proven with a real "
        + "model: each restore is checked, and the document is read again if the "
        + "check fails. Saved states are large and contain the document's text. "
        + "They use the snapshot folder and disk budget below.",
      _untested
    ),
    new(
      "chunk",
      "Prompts and snapshots",
      "Document checkpoints every N tokens",
      Kind.Int,
      "0",
      "8192 was tested. Saves checkpoints while reading a document so an "
        + "edited or similar one resumes partway. 0 is off."
    ),
    new(
      "snapshotDir",
      "Prompts and snapshots",
      "Snapshot folder",
      Kind.Folder,
      "",
      "Empty uses data\\slots in the app folder."
    ),
    new(
      "snapshotGiB",
      "Prompts and snapshots",
      "Snapshot disk budget (GiB)",
      Kind.Number,
      "6",
      "Oldest snapshots are deleted beyond this."
    ),
    new(
      "cacheReuse",
      "Prompts and snapshots",
      "Reuse cache by shifting (min tokens)",
      Kind.Int,
      "",
      "Not useful for hybrid models.",
      Flag: "--cache-reuse"
    ),
    new(
      "prefillExperts",
      "Prompts and snapshots",
      "Fewer experts while prefilling",
      Kind.Int,
      "",
      "6-17% faster, but it lost facts in tests.",
      _off,
      "--prefill-n-expert-used"
    ),
    new(
      "prefillExpertsOver",
      "Prompts and snapshots",
      "Fewer experts: only above N tokens per batch",
      Kind.Int,
      "",
      "Default 64.",
      _off,
      "--prefill-n-expert-threshold"
    ),
    new(
      "prefillWindowOver",
      "Prompts and snapshots",
      "Window: only above N tokens per batch",
      Kind.Int,
      "",
      "Default 64.",
      _off,
      "--prefill-attn-threshold"
    ),
    new(
      "prefillWindow",
      "Prompts and snapshots",
      "Attention window while prefilling",
      Kind.Int,
      "",
      "No real speed-up yet.",
      _off,
      "--prefill-attn-window"
    ),
    new(
      "prefillGlobal",
      "Prompts and snapshots",
      "Window: keep first N positions",
      Kind.Int,
      "",
      "Start positions that are always kept.",
      _off,
      "--prefill-attn-global"
    ),
    new(
      "prefillStride",
      "Prompts and snapshots",
      "Window: keep every K-th position",
      Kind.Int,
      "",
      "Also keeps one position in every this many.",
      _off,
      "--prefill-attn-stride"
    ),
    new(
      "searchFolder",
      "Documents, images and tools",
      "Folder to search with each question",
      Kind.Folder,
      "",
      "The best matching passages are attached to your message. Keyword "
        + "matching, not meaning. Empty is off."
    ),
    new(
      "searchTop",
      "Documents, images and tools",
      "Passages to attach",
      Kind.Int,
      "5",
      "About 400 tokens each."
    ),
    new(
      "mmproj",
      "Documents, images and tools",
      "Image support file (mmproj GGUF)",
      Kind.File,
      "",
      "Lets a vision model read PNG and JPG files. It needs extra memory and "
        + "has not been tested much.",
      _untested,
      "--mmproj"
    ),
    new(
      "tools",
      "Documents, images and tools",
      "Let the model use tools",
      Kind.Bool,
      "false",
      "It can list, read and search files in the folder below. Writing a "
        + "file or running a command always asks first."
    ),
    new(
      "toolsFolder",
      "Documents, images and tools",
      "Folder the tools may use",
      Kind.Folder,
      "",
      "One folder, not a whole drive."
    ),
    new(
      "minFreeStart",
      "Safety",
      "Free RAM needed to start loading (GiB)",
      Kind.Number,
      "",
      "Loading is refused below this. Empty uses 6, or a quarter of your RAM " + "on a small PC."
    ),
    new(
      "killLoad",
      "Safety",
      "Stop the engine below this free RAM while loading (GiB)",
      Kind.Number,
      "1",
      "Cannot go below 1."
    ),
    new(
      "killRun",
      "Safety",
      "Stop the engine below this free RAM after loading (GiB)",
      Kind.Number,
      "2",
      "Cannot go below 2."
    ),
    new(
      "maxVramIdle",
      "Safety",
      "GPU memory allowed in use before loading (GiB)",
      Kind.Number,
      "",
      "Other programs holding GPU memory can push the model into system RAM. "
        + "Empty uses a fifth of your card, at least 1."
    ),
    new(
      "maxVram",
      "Safety",
      "Stop the engine above this GPU memory (GiB)",
      Kind.Number,
      "",
      "Empty uses 95% of your card's memory."
    ),
    new(
      "vramManual",
      "Safety",
      "Graphics memory of your card (GB)",
      Kind.Number,
      "",
      "Only needed when Windows cannot report it, or reports it wrongly. The "
        + "memory limits and the \"fits on the graphics card\" hints use this. "
        + "Empty uses what Windows reports. Applies to every profile."
    ),
    new(
      "allowBigCtx",
      "Safety",
      "Allow context above 96K",
      Kind.Bool,
      "false",
      "Contexts above 96K are blocked by default because they need a lot of "
        + "memory and can freeze the PC. Turn this on only if you have the "
        + "memory for it."
    ),
    new(
      "port",
      "Server and extras",
      "Port",
      Kind.Int,
      "8177",
      "Local only. Kept apart from your other servers and test scripts."
    ),
    new(
      "apiKey",
      "Server and extras",
      "API key",
      Kind.Text,
      "",
      "Other programs must send this key to use the engine. Empty means any "
        + "program on this PC can. For a server that is already running, this is "
        + "the key the app sends to it.",
      Flag: "--api-key"
    ),
    new(
      "apiCors",
      "Server and extras",
      "Websites allowed to call the API",
      Kind.Text,
      "localhost",
      "localhost stops web pages you visit from using your model. The "
        + "engine's own default allows every site.",
      Flag: "--cors-origins"
    ),
    new(
      "apiLan",
      "Server and extras",
      "Allow other devices on your network",
      Kind.Bool,
      "false",
      "Needs an API key of at least 8 characters. Traffic is not encrypted, "
        + "so only use it on a network you trust. Windows may ask to allow it "
        + "through the firewall."
    ),
    new(
      "extraArgs",
      "Server and extras",
      "Extra engine options",
      Kind.Text,
      "",
      "Anything else from llama-server --help, for example: --poll 0 --prio "
        + "-1. Put quotes around values with spaces."
    ),
    new(
      "extraEnv",
      "Server and extras",
      "Extra environment variables",
      Kind.Text,
      "",
      "NAME=value pairs separated by semicolons."
    ),
    new(
      "typicalP",
      "Sampling",
      "Typical P",
      Kind.Number,
      "",
      "Keeps words that are typically surprising. 1 is off.",
      Api: "typical_p"
    ),
    new(
      "topNSigma",
      "Sampling",
      "Top-n-sigma",
      Kind.Number,
      "",
      "Drops words far from the best by this many deviations. -1 is off.",
      Api: "top_n_sigma"
    ),
    new(
      "presencePenalty",
      "Sampling",
      "Presence penalty",
      Kind.Number,
      "",
      "Discourages any word already used. 0 is off.",
      Api: "presence_penalty"
    ),
    new(
      "frequencyPenalty",
      "Sampling",
      "Frequency penalty",
      Kind.Number,
      "",
      "Discourages words more the more often they appear. 0 is off.",
      Api: "frequency_penalty"
    ),
    new(
      "repeatLastN",
      "Sampling",
      "Penalty window (tokens)",
      Kind.Int,
      "",
      "How far back the repeat penalties look. Default 64.",
      Api: "repeat_last_n"
    ),
    new(
      "dryBase",
      "Sampling",
      "DRY base",
      Kind.Number,
      "",
      "How sharply the DRY penalty grows. Default 1.75.",
      Api: "dry_base"
    ),
    new(
      "dryAllowed",
      "Sampling",
      "DRY allowed length",
      Kind.Int,
      "",
      "Repeats up to this long are not penalized. Default 2.",
      Api: "dry_allowed_length"
    ),
    new(
      "dryLastN",
      "Sampling",
      "DRY window (tokens)",
      Kind.Int,
      "",
      "How far back DRY looks. Default 64.",
      Api: "dry_penalty_last_n"
    ),
    new(
      "mirostatTau",
      "Sampling",
      "Mirostat target (tau)",
      Kind.Number,
      "",
      "Higher gives more varied text. Default 5.",
      Api: "mirostat_tau"
    ),
    new(
      "mirostatEta",
      "Sampling",
      "Mirostat learning rate (eta)",
      Kind.Number,
      "",
      "How quickly Mirostat adjusts. Default 0.1.",
      Api: "mirostat_eta"
    ),
    new(
      "dynatempRange",
      "Sampling",
      "Dynamic temperature range",
      Kind.Number,
      "",
      "Lets temperature move up and down by this much. 0 is off.",
      Api: "dynatemp_range"
    ),
    new(
      "dynatempExp",
      "Sampling",
      "Dynamic temperature curve",
      Kind.Number,
      "",
      "Shape of the temperature change. Default 1.",
      Api: "dynatemp_exponent"
    ),
    new(
      "adaptiveTarget",
      "Sampling",
      "Adaptive-P target",
      Kind.Number,
      "",
      "Prefers words near this probability. Empty is off.",
      Api: "adaptive_target"
    ),
    new(
      "adaptiveDecay",
      "Sampling",
      "Adaptive-P decay",
      Kind.Number,
      "",
      "How fast Adaptive-P adapts.",
      Api: "adaptive_decay"
    ),
    new(
      "logitBias",
      "Sampling",
      "Token bias",
      Kind.Text,
      "",
      "Makes chosen token numbers more or less likely, for example 123:-5, " + "456:2."
    ),
    new(
      "samplers",
      "Sampling",
      "Sampler order",
      Kind.Text,
      "",
      "Which samplers run and in what order, split by ; for example " + "top_k;top_p;temperature."
    ),
    new(
      "stop",
      "Replies and output",
      "Stop strings",
      Kind.Text,
      "",
      "The reply ends when one appears. Separate several with |."
    ),
    new(
      "ignoreEos",
      "Replies and output",
      "Ignore end of reply",
      Kind.Bool,
      "false",
      "Keeps writing past the natural end. Set a longest reply too.",
      Api: "ignore_eos"
    ),
    new(
      "reasoningBudget",
      "Replies and output",
      "Thinking budget (tokens)",
      Kind.Int,
      "",
      "Most tokens spent thinking. -1 is no limit.",
      Flag: "--reasoning-budget"
    ),
    new(
      "reasoningEffort",
      "Replies and output",
      "Thinking effort",
      Kind.Choice,
      "",
      "Passed to models that support levels.",
      Flag: "--reasoning-effort",
      Choices: new[] { "", "minimal", "low", "medium", "high", "xhigh", "max" }
    ),
    new(
      "templateName",
      "Replies and output",
      "Built-in chat template",
      Kind.Text,
      "",
      "Name of a template such as chatml. Empty uses the model's own.",
      Flag: "--chat-template"
    ),
    new(
      "templateArgs",
      "Replies and output",
      "Chat template values",
      Kind.Text,
      "",
      "Extra template settings as JSON.",
      Flag: "--chat-template-kwargs"
    ),
    new(
      "keep",
      "Context",
      "Tokens kept on context shift",
      Kind.Int,
      "",
      "Start of the chat that is never dropped. -1 keeps all.",
      Api: "n_keep"
    ),
    new(
      "ropeScaling",
      "Context",
      "RoPE scaling",
      Kind.Choice,
      "",
      "How context is stretched past the model's trained length.",
      Flag: "--rope-scaling",
      Choices: new[] { "", "none", "linear", "yarn" }
    ),
    new(
      "ropeScale",
      "Context",
      "RoPE context multiplier",
      Kind.Number,
      "",
      "Stretches context by this factor.",
      Flag: "--rope-scale"
    ),
    new(
      "ropeBase",
      "Context",
      "RoPE frequency base",
      Kind.Number,
      "",
      "Empty uses the model's value.",
      Flag: "--rope-freq-base"
    ),
    new(
      "ropeFreqScale",
      "Context",
      "RoPE frequency scale",
      Kind.Number,
      "",
      "Another way to stretch context: 0.5 doubles it.",
      Flag: "--rope-freq-scale"
    ),
    new(
      "yarnOrig",
      "Context",
      "YaRN trained context",
      Kind.Int,
      "",
      "Context the model was trained with. 0 reads it from the model.",
      Flag: "--yarn-orig-ctx"
    ),
    new(
      "yarnExt",
      "Context",
      "YaRN extrapolation mix",
      Kind.Number,
      "",
      "0 is full interpolation. -1 is the default.",
      Flag: "--yarn-ext-factor"
    ),
    new(
      "yarnAttn",
      "Context",
      "YaRN attention factor",
      Kind.Number,
      "",
      "Scales attention strength.",
      Flag: "--yarn-attn-factor"
    ),
    new(
      "yarnSlow",
      "Context",
      "YaRN beta slow",
      Kind.Number,
      "",
      "High-frequency correction.",
      Flag: "--yarn-beta-slow"
    ),
    new(
      "yarnFast",
      "Context",
      "YaRN beta fast",
      Kind.Number,
      "",
      "Low-frequency correction.",
      Flag: "--yarn-beta-fast"
    ),
    new(
      "swaFull",
      "Context",
      "Full sliding-window cache",
      Kind.Bool,
      "false",
      "Uses more memory so sliding-window models reuse more.",
      Flag: "--swa-full"
    ),
    new(
      "ctxCheckpoints",
      "Context",
      "Context checkpoints",
      Kind.Int,
      "",
      "Saved points that let an edited chat resume partway.",
      Flag: "--ctx-checkpoints"
    ),
    new(
      "checkpointStep",
      "Context",
      "Checkpoint spacing (tokens)",
      Kind.Int,
      "",
      "Least distance between checkpoints. Default 8192.",
      Flag: "--checkpoint-min-step"
    ),
    new(
      "noKvOffload",
      "Model and memory",
      "Keep chat memory in RAM",
      Kind.Bool,
      "false",
      "Saves graphics memory, much slower.",
      Flag: "--no-kv-offload"
    ),
    new(
      "cpuMoe",
      "Model and memory",
      "All experts in RAM",
      Kind.Bool,
      "false",
      "Keeps every expert layer in system memory.",
      Flag: "--cpu-moe"
    ),
    new(
      "ffnCpu",
      "Model and memory",
      "Dense layers kept in RAM",
      Kind.Int,
      "",
      "Feed-forward weights of the first N layers stay in system memory.",
      Flag: "--n-cpu-ffn"
    ),
    new(
      "noRepack",
      "Model and memory",
      "Disable weight repacking",
      Kind.Bool,
      "false",
      "Loads weights as stored. Processor work may be slower.",
      Flag: "--no-repack"
    ),
    new(
      "noOpOffload",
      "Model and memory",
      "Keep processor work on the processor",
      Kind.Bool,
      "false",
      "Stops big CPU-side calculations borrowing the graphics card.",
      Flag: "--no-op-offload"
    ),
    new(
      "checkTensors",
      "Model and memory",
      "Check the model file for bad values",
      Kind.Bool,
      "false",
      "Slower load. Useful after a bad download.",
      Flag: "--check-tensors"
    ),
    new(
      "noWarmup",
      "Model and memory",
      "Skip warm-up",
      Kind.Bool,
      "false",
      "Starts sooner, first reply is slower.",
      Flag: "--no-warmup"
    ),
    new(
      "overrideKv",
      "Model and memory",
      "Override model details",
      Kind.Text,
      "",
      "Changes values stored in the model, as key=type:value.",
      Flag: "--override-kv"
    ),
    new(
      "lora",
      "Model and memory",
      "LoRA adapter file",
      Kind.File,
      "",
      "A small add-on that changes the model's style or skills.",
      Flag: "--lora"
    ),
    new(
      "controlVector",
      "Model and memory",
      "Control vector file",
      Kind.File,
      "",
      "Nudges replies in a learned direction.",
      Flag: "--control-vector"
    ),
    new(
      "mainGpu",
      "Processor and speed",
      "Graphics card number",
      Kind.Int,
      "",
      "Which card to use when there are several. 0 is the first.",
      Flag: "--main-gpu"
    ),
    new(
      "device",
      "Processor and speed",
      "Devices to use",
      Kind.Text,
      "",
      "Names from llama-server --list-devices, for example Vulkan0.",
      Flag: "--device"
    ),
    new(
      "splitMode",
      "Processor and speed",
      "Split across cards",
      Kind.Choice,
      "",
      "How a model is divided between several cards.",
      Flag: "--split-mode",
      Choices: new[] { "", "none", "layer", "row", "tensor" }
    ),
    new(
      "tensorSplit",
      "Processor and speed",
      "Share per card",
      Kind.Text,
      "",
      "For example 3,1 gives the first card three quarters.",
      Flag: "--tensor-split"
    ),
    new(
      "numa",
      "Processor and speed",
      "NUMA mode",
      Kind.Choice,
      "",
      "For PCs with more than one processor group.",
      Flag: "--numa",
      Choices: new[] { "", "distribute", "isolate", "numactl" }
    ),
    new(
      "cpuMask",
      "Processor and speed",
      "CPU affinity mask",
      Kind.Text,
      "",
      "Hex mask of the cores the engine may use.",
      Flag: "--cpu-mask"
    ),
    new(
      "cpuRange",
      "Processor and speed",
      "CPU core range",
      Kind.Text,
      "",
      "For example 0-7.",
      Flag: "--cpu-range"
    ),
    new(
      "cpuStrict",
      "Processor and speed",
      "Pin threads to cores",
      Kind.Choice,
      "",
      "1 keeps each thread on its core.",
      Flag: "--cpu-strict",
      Choices: new[] { "", "0", "1" }
    ),
    new(
      "prio",
      "Processor and speed",
      "Engine priority",
      Kind.Choice,
      "",
      "-1 low, 0 normal, 1 medium, 2 high.",
      Flag: "--prio",
      Choices: new[] { "", "-1", "0", "1", "2" }
    ),
    new(
      "poll",
      "Processor and speed",
      "Waiting style (0-100)",
      Kind.Int,
      "",
      "Higher reacts faster and keeps the processor busier. Default 50.",
      Flag: "--poll"
    ),
    new(
      "draftSplit",
      "Speculative decoding",
      "Draft split probability",
      Kind.Number,
      "",
      "When guessing branches into alternatives.",
      Flag: "--spec-draft-p-split"
    ),
    new(
      "draftDevice",
      "Speculative decoding",
      "Draft device",
      Kind.Text,
      "",
      "Where the draft model runs.",
      Flag: "--spec-draft-device"
    ),
    new(
      "draftThreads",
      "Speculative decoding",
      "Draft CPU threads",
      Kind.Int,
      "",
      "Processor threads for the draft model.",
      Flag: "--spec-draft-threads"
    ),
    new(
      "ngramModMin",
      "Speculative decoding",
      "ngram-mod shortest draft",
      Kind.Int,
      "",
      "Fewest words guessed.",
      Flag: "--spec-ngram-mod-n-min"
    ),
    new(
      "ngramModMax",
      "Speculative decoding",
      "ngram-mod longest draft",
      Kind.Int,
      "",
      "Most words guessed.",
      Flag: "--spec-ngram-mod-n-max"
    ),
    new(
      "ngramModMatch",
      "Speculative decoding",
      "ngram-mod match length",
      Kind.Int,
      "",
      "Words that must match. Default 24.",
      Flag: "--spec-ngram-mod-n-match"
    ),
    new(
      "lookupStatic",
      "Speculative decoding",
      "Lookup cache (read only)",
      Kind.File,
      "",
      "Saved word patterns used for guessing.",
      Flag: "--lookup-cache-static"
    ),
    new(
      "lookupDynamic",
      "Speculative decoding",
      "Lookup cache (updated)",
      Kind.File,
      "",
      "Word patterns that grow as you chat.",
      Flag: "--lookup-cache-dynamic"
    ),
    new(
      "timeout",
      "Server and extras",
      "Request timeout (seconds)",
      Kind.Int,
      "7200",
      "How long a request may take.",
      Flag: "--timeout"
    ),
    new(
      "httpThreads",
      "Server and extras",
      "Web request threads",
      Kind.Int,
      "",
      "Empty lets the engine decide.",
      Flag: "--threads-http"
    ),
    new(
      "metrics",
      "Server and extras",
      "Metrics page",
      Kind.Bool,
      "false",
      "Publishes engine counters at /metrics.",
      Flag: "--metrics"
    ),
    new(
      "logLevel",
      "Server and extras",
      "Log detail",
      Kind.Int,
      "",
      "Higher writes more to the engine log.",
      Flag: "--log-verbosity"
    ),
    new(
      "unloadMinutes",
      "Server and extras",
      "Unload after idle (minutes)",
      Kind.Int,
      "",
      "Frees memory when this app has not chatted for a while. It cannot see "
        + "other programs using the API. Empty is off."
    ),
  };
  public static readonly (string Name, Dictionary<string, string> Values)[] BuiltIn = Build();
  const string _tile = @"^\d+(,\d+){10}$";

  public static void Request(Dictionary<string, string> v, JsonObject body) {
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    var family = Engines.Of(v);
    foreach (var s in All.Where(s => s.Api != null && Engines.Supports(s, family))) {
      string x = v.GetValueOrDefault(s.Key, s.Default).Trim();
      if (s.Kind == Kind.Bool) {
        if (x == "true") {
          body[s.Api] = true;
        }
      } else if (double.TryParse(x, inv, out double n)) {
        body[s.Api] = s.Kind == Kind.Number ? JsonValue.Create(n) : JsonValue.Create((long)n);
      }
    }
    string Get(string key) => v.GetValueOrDefault(key, "");
    if (Get("stop").Split('|', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } stops) {
      body["stop"] = new JsonArray(stops.Select(x => (JsonNode)x).ToArray());
    }
    string[] order = Get("samplers")
      .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    if (order.Length > 0) {
      body["samplers"] = new JsonArray(order.Select(x => (JsonNode)x).ToArray());
    }
    if (Bias(Get("logitBias")) is { Count: > 0 } bias) {
      body["logit_bias"] = bias;
    }
  }

  public static Dictionary<string, string> Defaults() =>
    All.ToDictionary(s => s.Key, s => s.Default);

  public static List<string> Validate(Dictionary<string, string> v) {
    var bad = new List<string>();
    var family = Engines.Of(v);
    bad.AddRange(HotSwitch.Validate(v));
    AddEmptyAndAddressProblems(v, bad, family);
    AddExtraArgProblems(v, bad);
    AddValueProblems(v, bad, family);
    AddFeatureProblems(v, bad, family);
    return bad;
  }

  static void AddEmptyAndAddressProblems(
    Dictionary<string, string> v,
    List<string> bad,
    Family family
  ) {
    foreach (
      string key in family == Family.External
        ? new[] { "ctx", "serverUrl" }
        : new[] { "ctx", "batch", "ubatch", "cacheRam", "port" }
    ) {
      if (v.GetValueOrDefault(key, "").Trim() == "") {
        bad.Add(
          $"{All.First(s => s.Key == key).Label}: cannot be empty."
            + (
              key == "ctx"
                ? " The engine's own default would load the model's full native context."
                : ""
            )
        );
      }
    }
    if (
      family == Family.External
      && v.GetValueOrDefault("serverUrl", "").Trim() != ""
      && !Uri.TryCreate(Engines.ServerUrl(v), UriKind.Absolute, out var url)
    ) {
      bad.Add("Server address: write it like http://127.0.0.1:11434.");
    }
    if (long.TryParse(v.GetValueOrDefault("ctx"), out long ctx) && ctx < 512) {
      bad.Add(
        "Context size must be at least 512 (0 would load the model's full " + "native context)."
      );
    }
  }

  static void AddExtraArgProblems(Dictionary<string, string> v, List<string> bad) {
    var reserved = Split(v.GetValueOrDefault("extraArgs", ""))
      .Select(a => a.Split('=')[0])
      .Intersect(
        new[] {
          "-c",
          "--ctx-size",
          "-m",
          "--model",
          "--host",
          "--port",
          "-np",
          "--parallel",
          "-cram",
          "--cache-ram",
          "--api-key",
          "--cors-origins",
        }
      )
      .ToList();
    if (reserved.Count > 0) {
      bad.Add(
        $"Extra engine options cannot set {string.Join(", ", reserved)}"
          + $": use the setting itself, so the safety checks can see it."
      );
    }
  }

  static void AddValueProblems(Dictionary<string, string> v, List<string> bad, Family family) {
    foreach (var s in All.Where(t => Engines.Supports(t, family))) {
      string x = v.GetValueOrDefault(s.Key, s.Default).Trim();
      if (x == "") {
        continue;
      }
      var inv = System.Globalization.CultureInfo.InvariantCulture;
      if (s.Kind == Kind.Int && !long.TryParse(x, out _)) {
        bad.Add($"{s.Label}: \"{x}\" is not a whole number.");
      }
      if (
        s.Kind == Kind.Number
        && !double.TryParse(x, System.Globalization.NumberStyles.Float, inv, out _)
      ) {
        bad.Add($"{s.Label}: \"{x}\" is not a number (use a dot for decimals).");
      }
      if (s.Pattern != null && !Regex.IsMatch(x, s.Pattern)) {
        bad.Add($"{s.Label}: wrong format. {s.Help}");
      }
    }
  }

  static void AddFeatureProblems(Dictionary<string, string> v, List<string> bad, Family family) {
    if (Bias(v.GetValueOrDefault("logitBias", "")) == null) {
      bad.Add("Token bias: write it as number:strength pairs, for example 123:-5, " + "456:2.");
    }
    if (
      family == Family.Crux
      && v.GetValueOrDefault("vkPinned") == "true"
      && v.GetValueOrDefault("vkLookup") != "true"
    ) {
      bad.Add("Pinned expert memory needs the Vulkan expert lookup turned on.");
    }
    if (v.GetValueOrDefault("jsonSchema", "").Trim() is { Length: > 0 } schema) {
      try {
        if (
          System.Text.Json.Nodes.JsonNode.Parse(schema) is not System.Text.Json.Nodes.JsonObject
        ) {
          bad.Add("The JSON schema must be a JSON object.");
        }
      } catch (JsonException) {
        bad.Add("The JSON schema is not valid JSON.");
      }
      if (v.GetValueOrDefault("grammar", "").Trim() != "") {
        bad.Add("Use a JSON schema or a grammar, not both.");
      }
    }
    if (family != Family.External && v.GetValueOrDefault("parallel", "1") != "1") {
      if (!int.TryParse(v.GetValueOrDefault("parallel"), out int np) || np < 1 || np > 8) {
        bad.Add("Requests at once must be 1 to 8.");
      }
      if (
        v.GetValueOrDefault("chatSnapshot") == "true"
        || v.GetValueOrDefault("resumeDocs") == "true"
        || v.GetValueOrDefault("chunk", "0") is not ("" or "0")
      ) {
        bad.Add("Snapshots need \"Requests at once\" set to 1.");
      }
    }
    if (v.GetValueOrDefault("tools") == "true" && v.GetValueOrDefault("toolsFolder", "") == "") {
      bad.Add("Pick the folder the tools may use.");
    }
    if (
      family != Family.External
      && v.GetValueOrDefault("apiLan") == "true"
      && v.GetValueOrDefault("apiKey", "").Trim().Length < 8
    ) {
      bad.Add("Network access needs an API key of at least 8 characters.");
    }
  }

  public static (List<string> Args, Dictionary<string, string> Env) Command(
    Dictionary<string, string> v,
    string snapshotDir
  ) {
    var args = new List<string>();
    var env = new Dictionary<string, string>();
    var family = Engines.Of(v);
    if (family == Family.External) {
      return (args, env);
    }
    if (family != Family.Crux) {
      Engines.Skipped.Clear();
    }
    AddSettingOptions(v, args, env, family);
    AddPowerOptions(v, args, family);
    AddServerOptions(v, snapshotDir, args, env, family);
    return (args, env);
  }

  static void AddSettingOptions(
    Dictionary<string, string> v,
    List<string> args,
    Dictionary<string, string> env,
    Family family
  ) {
    foreach (var s in All.Where(t => Engines.Supports(t, family))) {
      string x = v.GetValueOrDefault(s.Key, s.Default).Trim();
      if (
        family == Family.LlamaCpp
        && s.Flag != null
        && !(s.Kind == Kind.Bool ? x != "true" : x == "")
        && !Engines.Accepts(s.Flag)
      ) {
        if (!Engines.Skipped.Contains(s.Flag)) {
          Engines.Skipped.Add(s.Flag);
        }
        continue;
      }
      if (s.Kind == Kind.Bool) {
        if (x != "true") {
          continue;
        }
        if (s.Flag != null) {
          args.Add(s.Flag);
        }
        if (s.Env != null) {
          env[s.Env] = "1";
        }
      } else if (x != "") {
        if (s.Flag != null) {
          args.Add(s.Flag);
          args.Add(x);
        }
        if (s.Env != null) {
          env[s.Env] = x;
        }
      }
    }
  }

  static void AddPowerOptions(Dictionary<string, string> v, List<string> args, Family family) {
    if (v.GetValueOrDefault("parallel", "1") is not ("" or "0" or "1")) {
      args.Add("--kv-unified");
    }
    if (v.GetValueOrDefault("powerMode") == "quiet") {
      foreach (string flag in new[] { "-t", "-tb" }) {
        if (args.IndexOf(flag) is var at and >= 0 && int.TryParse(args[at + 1], out int n)) {
          args[at + 1] = "" + Math.Max(1, n / 2);
        }
      }
      if (!args.Contains("-t")) {
        args.AddRange(new[] { "-t", "" + Math.Max(1, Environment.ProcessorCount / 4) });
      }
    }
    if (family == Family.Crux) {
      args.AddRange(
        new[] { "--reasoning", v.GetValueOrDefault("thinking") == "true" ? "on" : "off" }
      );
    }
  }

  static void AddServerOptions(
    Dictionary<string, string> v,
    string snapshotDir,
    List<string> args,
    Dictionary<string, string> env,
    Family family
  ) {
    args.AddRange(
      new[] {
        "--host",
        v.GetValueOrDefault("apiLan") == "true" ? "0.0.0.0" : "127.0.0.1",
        "--port",
        v.GetValueOrDefault("port", "8177"),
        "--jinja",
      }
    );
    if (
      v.GetValueOrDefault("chatSnapshot") == "true"
      || v.GetValueOrDefault("resumeDocs") == "true"
      || (family == Family.Crux && v.GetValueOrDefault("chunk", "0") is not ("" or "0"))
    ) {
      args.AddRange(new[] { "--slot-save-path", snapshotDir });
    }
    if (family == Family.Crux && v.GetValueOrDefault("hs.active") == "true") {
      env.Remove("CRUXVK_NO_BORROW");
      env.Remove("GGML_VK_FA_TUNE");
      args.AddRange(HotSwitch.Args(v));
    }
    args.AddRange(Split(v.GetValueOrDefault("extraArgs", "")));
    foreach (
      string pair in v.GetValueOrDefault("extraEnv", "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries)
    ) {
      int i = pair.IndexOf('=');
      if (i > 0 && pair[..i].Trim() != "") {
        env[pair[..i].Trim()] = pair[(i + 1)..].Trim();
      }
    }
  }

  public static IEnumerable<string> Split(string line) =>
    Regex
      .Matches(line ?? "", "\"([^\"]*)\"|(\\S+)")
      .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);

  static JsonArray Bias(string text) {
    var list = new JsonArray();
    foreach (
      string pair in text.Split(
        ',',
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
      )
    ) {
      string[] half = pair.Split(':');
      if (
        half.Length != 2
        || !int.TryParse(half[0], out int token)
        || !double.TryParse(
          half[1],
          System.Globalization.CultureInfo.InvariantCulture,
          out double by
        )
      ) {
        return null;
      }
      list.Add(new JsonArray(token, by));
    }
    return list;
  }

  static (string, Dictionary<string, string>)[] Build() {
    Dictionary<string, string> P(int ctx, int cache, bool spec) {
      var d = Defaults();
      d["ctx"] = "" + ctx;
      d["moeCache"] = "" + cache;
      if (spec) {
        d["specType"] = "draft-mtp";
        d["draftMax"] = "1";
        d["ctvd"] = "q8_0";
        d["ctkd"] = d["ctvd"];
        d["draftUbatch"] = "8";
      }
      return d;
    }
    Dictionary<string, string> Vega() {
      var d = P(32768, 1536, false);
      d["ncmoe"] = "34";
      d["overrideTensor"] = "per_layer_token_embd=CPU";
      d["fit"] = "off";
      d["cacheRam"] = "0";
      d["threads"] = "8";
      d["threadsBatch"] = "12";
      d["minFreeStart"] = "6";
      d["maxVramIdle"] = "1";
      d["maxVram"] = "7.6";
      return d;
    }
    return new[] {
      ("32K balanced", P(32768, 1536, false)),
      ("16K small memory", P(16384, 1792, false)),
      ("64K", P(65536, 1536, false)),
      ("96K long documents", P(98304, 512, false)),
      ("CruxVK: 32K + speculation (model with a draft head)", P(32768, 1536, true)),
      ("CruxVK: RX Vega 56 8 GB, original tuning", Vega()),
    };
  }
}
