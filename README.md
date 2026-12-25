<img src="app/icon.svg" alt="" width="96">

# Crux

Crux is a project for running AI models on your own PC. It has two parts, each in its own folder with its own page:

| Folder | What it is |
|---|---|
| [app](app/) | **CruxDesk**, a Windows app for chatting with models on your own PC |
| [engine](engine/) | **CruxVK**, an engine built to make older AMD graphics cards useful for them |

**This is early work.** CruxDesk has not yet been tested with a real model, and no release has been published.

## What CruxDesk looks like

![The CruxDesk window with a new, empty chat](app/images/chat.png)

| Settings | Auto-tuner |
|---|---|
| ![The settings panel open beside the chat](app/images/settings.png) | ![The auto-tuner window before a run](app/images/optimize.png) |

These are captures from the automated Windows test run, taken before any model is loaded.

## CruxDesk, the app

Chat with a model, download models, tune how they run and watch your PC's memory while they do. It works with the CruxVK engine, another llama.cpp build, or a server you already run such as Ollama or LM Studio.

- [About the app](app/README.md)
- [Changelog](app/CHANGELOG.md)
- [Setup guide](app/SETUP.md)
- [Building from source](app/DEVELOPING.md)
- [Release notes](app/RELEASE-NOTES.md)

## Download and open

Downloads will be on the [releases page](../../releases). No release has been published yet.

CruxDesk is not code-signed, so Windows may warn you the first time you open it. If you downloaded it from this repository's releases page:

1. In the "Windows protected your PC" box, choose **More info**.
2. Check that the name is `CruxDesk.exe`, then choose **Run anyway**.

If Windows says **Smart App Control** blocked it, there is no **Run anyway** button. [The setup guide](app/SETUP.md#why-windows-may-warn-you) explains that case and how to check your download first.

## CruxVK, the engine

A Vulkan build of llama.cpp aimed at older AMD cards, developed and measured on a Radeon RX Vega 56 with 8 GB. Its source code is not published yet.

- [Engine goals, test method and measured results](engine/README.md)

## Take part

- [Contributing](CONTRIBUTING.md)
- [Report a security problem](SECURITY.md)

## License

CruxDesk and CruxVK's own code are under the [MIT + No Capture License (MITNC-1.1)](LICENSE). It gives MIT-style rights to everyone except Excluded Parties: AI companies (and those acting for them) whose conduct meets the license's tests, such as restricting research with their public models or offering frontier models only to selected partners. It names no company. The code is source-available, not open source. llama.cpp and other third-party parts keep their own licenses, listed in the [third-party notices](app/THIRD-PARTY-NOTICES.txt).
