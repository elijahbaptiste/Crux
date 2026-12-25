# CruxDesk: technical notes and building from source

A desktop app for running local models on Windows. It works with the CruxVK engine (a Vulkan build of llama.cpp aimed at older AMD cards such as the RX Vega 56), with any other llama.cpp build, and with servers you already run such as Ollama or LM Studio.
C# and WPF: native Windows controls, no web view, no NuGet packages.

CruxDesk has not yet been run with a real model and this engine build. Its checks use a stand-in engine.

## Features

- **Chat:** markdown replies, edit, regenerate and branch. PDF, Office, text and image attachments, keyword folder search, and tools that ask before changing anything.
- **Models:** find the GGUF files on your PC or download them from Hugging Face.
- **Engines:** CruxVK, a llama.cpp build of your choice, or a server that is already running. The Settings page shows only the options the chosen engine understands (see below).
- **Will it run?:** reads the GGUF header (names and sizes of the tensors), adds up what your settings put on the card and in memory, and compares that with what is free. Speed comes from your own tuner and benchmark runs first, then shared results, then a rough range for known cards. It never changes the safety limits.
- **Settings:** the engine's options and optimizations, saved as named profiles. Grouped in drop-downs, with niche options under Advanced. Export and import share a profile; an imported one can only change speed and reply settings.
- **Safety:** RAM and video memory are checked before loading, and a watchdog stops the engine if memory runs low. The limits scale from your RAM and graphics card unless you set them.
- **Performance:** writing speed, memory use and pauses for each reply.
- **Optimize:**
  - Community: settings others measured on the same graphics card, read from `community/` in this repository.
  - Benchmark: three timed runs and the answer check, as a card image and a shareable file.
  - Auto-tuner: tries settings one at a time and saves a faster set that still answers correctly.
  - Hardware: which of your models fit this PC.
  - Quality guard: compares answers with a reference you saved.
  - Experts: which experts of a mixture-of-experts model your prompts use.
  - Quantize: makes a smaller copy of a model, with per-layer rules and an importance matrix built from your chats.
  - Timeline: how long each GPU kernel takes while the model writes.
- **API access:** an OpenAI-compatible server for other programs on this PC.
- **Updates:** from GitHub Releases.

## Requirements

- Windows 10 or 11, 64-bit.
- A graphics card the engine supports (CruxVK needs a Vulkan driver), or a CPU-only llama.cpp build. The app reads your card's memory from Windows and scales its limits to it.
- To build: the .NET 10 SDK. A release zip includes .NET and needs no install.
- For PDF attachments: `pdftotext`, which comes with Git for Windows.
- Model files (GGUF). None are included.

## Setup

The engine is not in this repository. Put a `llama-server` build and its DLLs in `app\engine\` (or choose a folder under Settings > Engine folder), then pick the matching **Engine** under Settings > Model and memory.

| Engine setting | What it is | What the app does |
|---|---|---|
| CruxVK | The build this app was made for. Its source is not published here yet. | Every setting, plus the Auto-tuner, Experts and Timeline tools. |
| llama.cpp or a fork | A `llama-server.exe` you downloaded: the official Vulkan, CUDA, HIP or CPU builds, or a fork such as ik_llama.cpp. | Starts and watches it, with the options stock llama.cpp has. CruxVK-only options (expert cache, Vulkan kernel tuning, adaptive speculation, document checkpoints) are hidden. Anything else goes in Extra engine options. Chat snapshots, Quantize and Quality guard work. |
| A server that is already running | Ollama, LM Studio, KoboldCpp, vLLM, or anything with an OpenAI-compatible `/v1` API. | Only chats with it. Enter its address and the model name; load the model in that program first. No memory watchdog, snapshots, token counts or load options: the app estimates length from text, and the server decides how the model is loaded. |

What is protected and tunable for each engine:

| | Low-memory protection | Auto-tuner |
|---|---|---|
| CruxVK | The app starts the engine, watches RAM and video memory, and stops it. | All settings. |
| llama.cpp | Same: the app can stop the process. | Batch sizes and threads. Options the build does not list in `--help` are left off the command line and reported. |
| LM Studio | The app ends its reply and asks LM Studio to unload the model. This can take seconds, so a sudden spike may still get through. | Batch size, flash attention and KV cache placement, by reloading the model through LM Studio's API. Context size and expert count are left alone. |
| Ollama | The app ends its reply and asks Ollama to unload the model. Same delay. | Batch size and GPU layers, sent as options with test requests. The result is a recommendation (for a Modelfile): Ollama does not keep them for chats. Flash attention and KV cache type are set when Ollama starts. |
| Other servers | The app ends its reply and warns you. It cannot free the server's memory. | Speed measurement only. |

The Ollama and LM Studio calls come from their documentation and have not been run against the real programs yet.

**Finding engines.** Settings > Engine > "Find engines…" (also offered when no engine is found at load) lists CruxVK, llama.cpp builds, Ollama, LM Studio and KoboldCpp as Ready, Installed or Not found, with buttons: Use this, Start it, open the official download page, Add a folder, Add a server by address. It looks in the usual places (the app's engine folder, PATH, Downloads, Desktop, Documents, top-level folders named like llama or crux, the standard Ollama and LM Studio install folders) and checks the usual local ports (Ollama 11434, LM Studio 1234, KoboldCpp 5001). Scanning only reads folders and asks those ports who they are; a program is started only when you press Start it, or when you choose a build (then it is run once with `--help` to tell CruxVK from stock llama.cpp). It does not download engines.

Defaults are generic: threads, expert placement and the prompt cache are left to the engine, and the safety limits are worked out from your hardware. Under Profiles, "CruxVK: RX Vega 56 8 GB, original tuning" has the values the developer's own PC uses.
Ollama and the other servers listen on their own ports, so the Server address setting replaces the app's port. Different llama.cpp releases drop and rename flags; if a build refuses to start, "Show command" under Settings shows what the app ran.

Optional, for two Optimize tabs:

- **Quantize:** `llama-quantize.exe` and `llama-imatrix.exe` in the engine folder.
- **Timeline:** an engine build with timing hooks in `app\engine-timeline\`. It writes its timings to the file named by `CRUXVK_TIMELINE`.

Then, from the `app` folder:

```powershell
dotnet build CruxDesk.csproj -c Release
```

```powershell
.\bin\Release\net10.0-windows\CruxDesk.exe
```

Choose your model under **Models**, then press **Load model**. Chats, profiles and snapshots are saved in `app\data\`, which git ignores.

If loading stalls with an engine in a new folder, add an antivirus exclusion for that folder.

## Releases

No release has been published yet.

A release is built on GitHub from a version tag (workflow `CruxDesk release`). It runs every check, builds `CruxDesk.zip` and its checksum, starts, installs and updates from that zip, records where it was built, and saves a **draft**. Nothing is public until you press **Publish release**.

### The engine files

The engine is not in the repository, so it is supplied as a separate package and pinned by its SHA-256 in `engine-package.json`. Until a package is pinned, a release stops and says so. On the PC that has the engine in `app\engine\`:

1. Run `.\tools\pack-engine.ps1 engine-1`. It writes `dist\engine.zip` and updates `engine-package.json`.
2. On GitHub, create a release with the tag `engine-1`, tick **Set as a pre-release**, attach `engine.zip` and publish it. The app's updater ignores it.
3. Commit `engine-package.json` through a pull request. Use a new tag (`engine-2`, …) whenever the engine changes.

The engine package is public, as is every release download.

### Releasing a version

1. Update `RELEASE-NOTES.md` and `CHANGELOG.md` and merge them.
2. On an up-to-date `main`, run `.\release.ps1 0.2.0`. It pushes the tag `cruxdesk-v0.2.0`.
3. When the workflow finishes, open the draft under Releases and do the checks below.
4. Press **Publish release**. Published copies update themselves from these releases; a source build only says a new version is out.

### Before you publish

GitHub's machines have no graphics card, and connecting your own PC to a public repository would let strangers run code on it. So check these by hand, with the draft's `CruxDesk.zip`:

- [ ] Extract it and run `install.ps1`.
- [ ] Load a real model with the CruxVK engine and get a sensible reply.
- [ ] Graphics memory use stays under your limit and drops after unloading.
- [ ] A long reply finishes without the watchdog stopping the engine by mistake.

### What is in the zip

`.\publish.ps1` builds the same zip on your own PC in `dist\`. It needs `engine\` filled in, and Visual Studio for the Microsoft C++ runtime files.

| In the zip | Not in the zip |
|---|---|
| The app with .NET | Model files |
| `engine\`, and `engine-timeline\` if present | The Vulkan runtime (comes with the graphics driver) |
| Microsoft C++ runtime DLLs | `pdftotext` |
| `install.ps1` (Start menu shortcut) | |
| Setup guide, README, release notes, `LICENSE`, `THIRD-PARTY-NOTICES.txt` | |

## Checks

`.github/workflows/cruxdesk-checks.yml` runs on every pull request, on every push to `main`, nightly and weekly, on GitHub-hosted machines. They have no graphics card, so `CRUXDESK_CI=1` skips the two checks that read real graphics hardware.

The job **All checks passed** succeeds only when every other job did. It is the one check to require in the branch rule for `main`. A new job must be added to its `needs` list.

The workflow also scans the C# code and the workflows with CodeQL. Dependabot proposes updates to the actions, NuGet packages and .NET SDK each week. Actions are pinned to commit hashes, and the SDK version is in `ci/global.json`.

No model is loaded and the GPU is not used. Run one check at a time.

```powershell
dotnet build tests\FakeEngine -c Release
```

```powershell
Start-Process .\bin\Release\net10.0-windows\CruxDesk.exe -Wait -ArgumentList '--selftest','report.txt','README.md',"$PWD\tests\FakeEngine\bin\Release\net10.0"
```

UI check, with a scratch data folder so your chats are not touched:

```powershell
$env:CRUXDESK_DATA = "$env:TEMP\cruxdesk-uitest"
Start-Process .\bin\Release\net10.0-windows\CruxDesk.exe -Wait -ArgumentList '--uitest',"$PWD\tests\FakeEngine\bin\Release\net10.0",'ui.txt'
Remove-Item Env:CRUXDESK_DATA
```

To check that the engine closes with the app, run the exe with `--selftest-orphan <FakeEngine folder>` and confirm no `llama-server` process is left.

## Code style

The C# code follows the [Google C# style guide](https://google.github.io/styleguide/csharp-style.html): 2-space indents, 100 columns, functions of at most 80 lines, braces everywhere, `_camelCase` for non-public fields and properties. The code, scripts and project files carry no comments.

| What | Run it |
|---|---|
| Check | `dotnet run --project tools\Style -- check .` |
| Reformat | `dotnet run --project tools\Style -- fix .` |

GitHub runs the check on every pull request. `fix` handles layout, braces and C# comments. Names, long lines, long functions and comments in other files it only reports.

## Tests

GitHub runs all of these on Windows (workflow `CruxDesk checks`). Any failure fails the run. None of them needs a graphics card, a model or a real engine: `tests\FakeEngine` and imitation servers stand in.

The line coverage of the regression tests may not drop below `MINIMUM_LINES` in the workflow.

| What | Run it | Covers |
|---|---|---|
| Regression tests | `dotnet test tests\CruxDesk.Tests -c Release --filter Category=Regression` | Settings, command lines, profiles, safety limits, engine choice, hot switch, files. |
| System tests | `dotnet test tests\CruxDesk.Tests -c Release --filter Category=System` | Loading, streaming and stopping the engine, running servers, tools, downloads, updates, every screen drawn. |
| User tests | `dotnet test tests\CruxDesk.UserTests -c Release` | Stories driven through the app's window. Close CruxDesk first and leave the mouse and keyboard alone. |

`tests\CruxDesk.Tests\Golden` holds the expected default settings and built-in command lines. When you change one on purpose, set `CRUXDESK_WRITE_GOLDEN` to that folder, run the regression tests once, and commit the difference.

## Test types

| Type | Where | When |
| --- | --- | --- |
| Smoke | `Category=Smoke` | First on every run. Everything else waits for it. |
| Unit | `Category=Regression` | Every pull request and push to `main` |
| Integration | `Category=System` | Every pull request and push to `main` |
| Contract | `Category=Contract` | Every run, against live Hugging Face and GitHub too. Outages are retried. |
| Packaged download | `Category=Package` | Every run, with a test-only zip; every release, with the real one |
| User interface and lifecycle | `CruxDesk.UserTests` | Every pull request and push to `main` |
| Visual regression | `Category=Visual`, baselines in `Golden/screens.txt` | Every pull request and push to `main` |
| Network, security, accessibility | Categories of the same names | Every pull request and push to `main` |
| Stress and soak | `Category=Stress` | Every run for 1 minute, weekly for 30 |
| Compatibility | Windows Server 2022 and 2025 | Every pull request and push to `main` |

The package tests need `CRUXDESK_PACKAGE`, `CRUXDESK_OLD_PACKAGE` and `CRUXDESK_PACKAGE_VERSION`; the workflow shows how to set them.
Usability and acceptance testing need people and are not automated.
