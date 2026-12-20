# CruxDesk

A desktop app for running local models with the CruxVK engine, a Vulkan build of llama.cpp aimed at older AMD cards such as the RX Vega 56.
C# and WPF: native Windows controls, no web view, no NuGet packages.

CruxDesk has not yet been run with a real model and this engine build. Its checks use a stand-in engine.

## Features

- **Chat:** markdown replies, edit, regenerate and branch. PDF, Office, text and image attachments, keyword folder search, and tools that ask before changing anything.
- **Models:** find the GGUF files on your PC or download them from Hugging Face.
- **Settings:** the engine's options and optimizations, saved as named profiles. Grouped in drop-downs, with niche options under Advanced. Export and import share a profile; an imported one can only change speed and reply settings.
- **Safety:** RAM and video memory are checked before loading, and a watchdog stops the engine if memory runs low.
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
- A graphics card with a Vulkan driver. The memory limits and readouts assume 8 GB of video memory.
- To build: the .NET 10 SDK. A release zip includes .NET and needs no install.
- For PDF attachments: `pdftotext`, which comes with Git for Windows.
- Model files (GGUF). None are included.

## Setup

The engine is not in this repository. Put a `llama-server` build and its DLLs in `app\engine\` (or choose a folder under Settings > Engine folder). The app is written for the CruxVK build, whose source is not published here yet; other builds may reject some settings.

Optional, for two Optimize tabs:

- **Quantize:** `llama-quantize.exe` and `llama-imatrix.exe` in `app\engine\`.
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

To release version 0.2.0, run `.\release.ps1 0.2.0` and follow its link. It uses the tag `cruxdesk-v0.2.0` with `CruxDesk.zip` attached. Published copies update themselves from these releases; a source build only says a new version is out.

## Checks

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
