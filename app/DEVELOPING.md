# CruxDesk: technical notes and building from source

A desktop app for running local models on Windows. It works with the CruxVK engine (a Vulkan build of llama.cpp aimed at older AMD cards such as the RX Vega 56), with any other llama.cpp build, and with servers you already run such as Ollama or LM Studio.
C# and WPF: native Windows controls, no web view, no NuGet packages.

CruxDesk has not yet been run with a real model and this engine build. Its checks use a stand-in engine.

## Features

- **Chat:** markdown replies, edit, regenerate and branch. PDF, Office, text and image attachments, keyword folder search, and tools that ask before changing anything.
- **Models:** find the GGUF files on your PC or download them from Hugging Face.
- **Engines:** CruxVK, a llama.cpp build of your choice, or a server that is already running. The Settings page shows only the options the chosen engine understands (see below).
- **Settings:** the engine's options and optimizations, saved as named profiles. Grouped in drop-downs, with niche options under Advanced. Export and import share a profile; an imported one can only change speed and reply settings.
- **Safety:** RAM and video memory are checked before loading, and a watchdog stops the engine if memory runs low. The limits scale from your RAM and graphics card unless you set them.
- **Performance:** writing speed, memory use and pauses for each reply.
- **Optimize:**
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

**Hot switch (CruxVK only).** Under Settings > Hot switch, pick a Preload profile and a Decode profile. The engine reads your prompt with the Preload settings, switches once, and writes the reply with the Decode settings. Only batch size, CPU threads, cache lending and the attention tile can differ between the two; the model, context, KV cache type and layer placement always come from the Decode profile, and the app lists any Preload values it ignores before loading. At the switch the expert cache is refilled from the last prompt tokens (setting "Fill the expert cache at the switch", on by default, not yet measured). The section is greyed out on other engines and on CruxVK builds whose `--help` lacks the options. A memory-fit line for each phase needs an engine report that does not exist yet; until then the engine itself refuses a Preload profile that does not fit.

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

`.\publish.ps1` builds `dist\CruxDesk.zip`. It needs `engine\` filled in, and Visual Studio 2022 for the Microsoft C++ runtime files.

| In the zip | Not in the zip |
|---|---|
| The app with .NET | Model files |
| `engine\`, and `engine-timeline\` if present | The Vulkan runtime (comes with the graphics driver) |
| Microsoft C++ runtime DLLs | `pdftotext` |
| `install.ps1` (Start menu shortcut) | |
| Setup guide, README, release notes, `LICENSE`, `THIRD-PARTY-NOTICES.txt` | |

To release version 0.2.0, run `.\release.ps1 0.2.0` and follow its link. It uses the tag `cruxdesk-v0.2.0` with `CruxDesk.zip` attached. Published copies update themselves from these releases; a source build only says a new version is out.

## Checks

`.github/workflows/cruxdesk-checks.yml` runs the build, the self-test and the UI test below on a GitHub-hosted Windows machine (by hand from the Actions tab, or on a pull request that changes `app/`). That machine has no graphics card, so it sets `CRUXDESK_CI=1`, which skips the two checks that read real graphics hardware.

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

GitHub runs the check on every push. `fix` handles layout, braces and C# comments. Names, long lines, long functions and comments in other files it only reports.

## Tests

GitHub runs all of these on Windows for every push to `cruxdesk-testing-main` and every pull request that changes `app/` (workflow `CruxDesk checks`). Any failure fails the run. None of them needs a graphics card, a model or a real engine: `tests\FakeEngine` and imitation servers stand in.

| What | Run it | Covers |
|---|---|---|
| Regression tests | `dotnet test tests\CruxDesk.Tests -c Release --filter Category=Regression` | Settings, command lines, profiles, safety limits, engine choice, hot switch, files. |
| System tests | `dotnet test tests\CruxDesk.Tests -c Release --filter Category=System` | Loading, streaming and stopping the engine, running servers, tools, downloads, updates, every screen drawn. |
| User tests | `dotnet test tests\CruxDesk.UserTests -c Release` | Stories driven through the app's window. Close CruxDesk first and leave the mouse and keyboard alone. |

`tests\CruxDesk.Tests\Golden` holds the expected default settings and built-in command lines. When you change one on purpose, set `CRUXDESK_WRITE_GOLDEN` to that folder, run the regression tests once, and commit the difference.

## Test types

| Type | Where | When |
| --- | --- | --- |
| Smoke | `Category=Smoke` | First on every push. Everything else waits for it. |
| Unit | `Category=Regression` | Every push |
| Integration | `Category=System` | Every push |
| Contract | `Category=Contract` | Every push, against live Hugging Face and GitHub too |
| User interface and lifecycle | `CruxDesk.UserTests` | Every push |
| Visual regression | `Category=Visual`, baselines in `Golden/screens.txt` | Every push |
| Network, security, accessibility | Categories of the same names | Every push |
| Stress and soak | `Category=Stress` | Every push for 1 minute, weekly for 30 |
| Compatibility | Windows Server 2022 and 2025 | Every push |

The nightly and weekly schedules start only once the workflow is on the default branch.
Usability and acceptance testing need people and are not automated.
