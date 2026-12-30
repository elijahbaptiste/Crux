<div align="center">

<img src="app/icon.svg" alt="" width="112">

<h1>Crux</h1>

<p><strong>Run AI models on your own PC, including on graphics cards that others have left behind.</strong></p>

<p>
  <a href="https://github.com/elijahbaptiste/Crux/actions/workflows/cruxdesk-checks.yml"><img src="https://github.com/elijahbaptiste/Crux/actions/workflows/cruxdesk-checks.yml/badge.svg?branch=main" alt="Checks"></a>
  <img src="https://img.shields.io/badge/status-pre--release-F0A73A" alt="Status: pre-release">
  <img src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4" alt="Windows 10 and 11">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MITNC--1.1%20(source--available)-555" alt="License: MITNC-1.1, source-available"></a>
</p>

<p>
  <a href="#cruxdesk">CruxDesk</a> ·
  <a href="#cruxvk">CruxVK</a> ·
  <a href="#get-started">Get started</a> ·
  <a href="#questions">Questions</a> ·
  <a href="app/SETUP.md">Setup guide</a> ·
  <a href="CONTRIBUTING.md">Contributing</a>
</p>

<img src="app/images/settings.png" alt="CruxDesk with its settings panel open beside a new chat" width="820">

</div>

> [!IMPORTANT]
> Crux is early work. CruxDesk has not yet been tested with a real model, and no release has been published.

## Two parts, one goal

<table>
<tr>
<td width="50%" valign="top">

### <a href="app/README.md">CruxDesk</a>

**The Windows app.** Find a model, check whether it will fit, chat with it and watch what it does to your PC.

[Read about the app →](app/README.md)

</td>
<td width="50%" valign="top">

### <a href="engine/README.md">CruxVK</a>

**The engine.** A Vulkan build of [llama.cpp](https://github.com/ggml-org/llama.cpp) aimed at older AMD cards, starting with the Radeon RX Vega 56.

[See the measurements →](engine/README.md)

</td>
</tr>
</table>

## CruxDesk

| Feature | What you get |
|---|---|
| **Chat** | Markdown replies, editing, branching, and text, PDF, Office and image attachments |
| **Models** | Search Hugging Face, download with checksum checks, or use the files you already have |
| **Will it run?** | An estimate of memory and speed before you download or load a model |
| **Memory safety** | Checks before loading, and a watchdog that stops the engine when memory runs low |
| **Tuning** | Profiles, an auto-tuner, performance charts and settings other people measured |
| **Your choice of engine** | CruxVK, another llama.cpp build, or a server such as Ollama or LM Studio |
| **API** | An OpenAI-style address for other programs on your PC |

```mermaid
flowchart LR
    you([You]) --> desk[CruxDesk]
    programs([Other programs]) --> server
    desk --> server[CruxVK or llama.cpp server]
    server --> gpu[(Graphics card)]
    server --> ram[(System memory)]
    desk -.-> other[Ollama, LM Studio and others]
```

## CruxVK

The question behind the engine: can an 8 GB card from 2017 run a modern 35-billion-parameter model at a speed you would use?

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="engine/images/reading-time-dark.svg">
  <img alt="Time to read a long prompt: 32K tokens fell from 1,052 to 218 seconds, and a 130,752-token document from 1,424 to 453 seconds" src="engine/images/reading-time-light.svg" width="760">
</picture>

<sub>Single runs on one PC with a Radeon RX Vega 56, December 2026. Several settings and builds changed between the bars. The engine's source is not published yet. <a href="engine/README.md">Settings and limits</a>.</sub>

## Get started

There is no download yet. When there is, it will be on the [releases page](../../releases), and the [setup guide](app/SETUP.md) walks through it.

<details>
<summary><strong>Build it from source today</strong></summary>

<br>

You need Windows 10 or 11 and the .NET 10 SDK.

```powershell
git clone https://github.com/elijahbaptiste/Crux.git
cd Crux\app
dotnet build CruxDesk.csproj -c Release
.\bin\Release\net10.0-windows\CruxDesk.exe
```

The engine is not in this repository. Point the app at a llama.cpp build or a server you already run. [The technical notes](app/DEVELOPING.md) explain how.

</details>

### Opening an unsigned app

CruxDesk is not code-signed, so Windows may warn you the first time you open it. If you downloaded it from this repository's releases page:

1. In the "Windows protected your PC" box, choose **More info**.
2. Check that the name is `CruxDesk.exe`, then choose **Run anyway**.

If Windows says **Smart App Control** blocked it, there is no **Run anyway** button. [The setup guide](app/SETUP.md#why-windows-may-warn-you) explains that case and how to check your download first.

## Questions

<details>
<summary><strong>Do I need a Radeon RX Vega 56?</strong></summary>

<br>

No. CruxDesk also works with other llama.cpp builds and with servers you already run. CruxVK itself has only been measured on a Vega 56.

</details>

<details>
<summary><strong>Do my chats leave my PC?</strong></summary>

<br>

Not with a model running on your PC. CruxDesk has no accounts and no usage tracking. [Privacy](app/README.md#privacy) lists every reason it goes online.

</details>

<details>
<summary><strong>Is it open source?</strong></summary>

<br>

It is source-available, not open source. See [License](#license).

</details>

## Documentation

| Page | What is in it |
|---|---|
| [Setup guide](app/SETUP.md) | Install, first start, getting a model, fixing problems |
| [CruxDesk](app/README.md) | Features, requirements, privacy and safety |
| [Technical notes](app/DEVELOPING.md) | Building, engines, tests and releases |
| [CruxVK](engine/README.md) | Test system, results and benchmarking plan |
| [Shared results](community/README.md) | Tested settings from real hardware |
| [Changelog](app/CHANGELOG.md) · [Release notes](app/RELEASE-NOTES.md) | What changed |

## Take part

Bug reports and results from older AMD cards are especially useful. See [Contributing](CONTRIBUTING.md), and report security problems [privately](SECURITY.md).

## License

CruxDesk and CruxVK's own code are under the [MIT + No Capture License (MITNC-1.1)](LICENSE). It gives MIT-style rights to everyone except Excluded Parties: AI companies (and those acting for them) whose conduct meets the license's tests, such as restricting research with their public models or offering frontier models only to selected partners. It names no company. The code is source-available, not open source. llama.cpp and other third-party parts keep their own licenses, listed in the [third-party notices](app/THIRD-PARTY-NOTICES.txt).
