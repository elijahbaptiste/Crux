# CruxDesk 0.1.0

The first release of CruxDesk, a Windows app for running AI models on your own PC.

## Included

- Chat with markdown replies, editing, regenerating, branching and file attachments.
- Model search and download from Hugging Face, with checksum checks.
- The CruxVK engine. Other llama.cpp builds, Ollama, LM Studio, KoboldCpp and other OpenAI-compatible servers can be used instead.
- Memory checks before loading and a watchdog that stops the engine when memory runs low. With a server you started yourself, protection is more limited.
- Settings profiles, performance charts, tuning tools and an API for other programs.
- Updates from GitHub Releases.

## Known limitations

- **Not yet tested with a real model.** The automated checks use a stand-in engine.
- CruxVK has only been measured on an RX Vega 56 (8 GB). Other graphics cards are untested.
- Hot switch (one profile to read the prompt, another to write the reply) does not work yet: the engine part is not built.
- The Ollama and LM Studio controls were written from their documentation and have not been run against the real programs.
- The app is not code-signed, so Windows may warn you when you first open it.
- The source code of the CruxVK engine is not published yet.

## Install

Download `CruxDesk.zip` below and follow [the setup guide](https://github.com/elijahbaptiste/cruxvk/blob/main/app/SETUP.md). .NET is included.
