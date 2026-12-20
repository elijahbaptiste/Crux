# CruxDesk

Desktop chat app for the CruxVK engine. C# and WPF: native Windows controls, no web view, no NuGet packages.

Model manager with Hugging Face download, OpenAI-compatible API, markdown chat with edit/regenerate/branch, profiles,
RAM and VRAM watchdog, PDF/Office/text/image attachments, keyword folder search, and tools that ask before changing anything.

Build and run (needs the .NET 10 SDK):

    dotnet build -c Release
    .\bin\Release\net10.0-windows\CruxDesk.exe

`engine\` holds a copy of the `llama-server` build from `cruxvk-next` (c45bf0d). It is not in git.
Chats, profiles and snapshots are saved in `data\`.

Self-check (no model, no GPU work):

    dotnet build tests\FakeEngine -c Release
    Start-Process .\bin\Release\net10.0-windows\CruxDesk.exe -Wait -ArgumentList '--selftest','report.txt','README.md',"$PWD\tests\FakeEngine\bin\Release\net10.0"

Crash check (the engine must die with the app): run the same exe with `--selftest-orphan <FakeEngine folder>`, then confirm no `llama-server` process is left.

UI check against the stand-in (uses a scratch data folder, so real chats are untouched):

    $env:CRUXDESK_DATA = "$env:TEMP\cruxdesk-uitest"
    Start-Process .\bin\Release\net10.0-windows\CruxDesk.exe -Wait -ArgumentList '--uitest',"$PWD\tests\FakeEngine\bin\Release\net10.0",'ui.txt'
    Remove-Item Env:CRUXDESK_DATA

Updates come from GitHub Releases tagged `cruxdesk-vX.Y.Z` with `CruxDesk.zip` attached. To make one: `.\release.ps1 0.2.0`.
Only a published copy (unzipped or installed) replaces itself. A source build just says a new version is out.

**Optimize** (sidebar): the auto-tuner tries settings one at a time and saves a faster, still-accurate set as a profile; the hardware tab says which models fit; the quality tab compares answers with a saved reference; the experts tab records which MoE experts your prompts use.

**Performance** shows writing speed, memory use and pauses for each reply. **Export / Import** share a profile; an imported file can only change speed and reply settings.

The **Quantize** tab wraps `llama-quantize` and `llama-imatrix`. Build them from `cruxvk-next\src` in their own folder (CPU only) and copy the two exe files into `engine\`.

The **Timeline** tab needs a timing build of the engine in `engine-timeline\` (a patched copy of the engine source, one env var: `CRUXVK_TIMELINE`).

Portable build for another PC: `.\publish.ps1`. Unzip it, then optionally run `install.ps1` from inside for a Start menu shortcut.
Publishing needs Visual Studio 2022: the Microsoft C++ runtime files are copied from its redistributable folder. For UI checks and screenshots, set `CRUXDESK_DATA` to a scratch folder.

## Not tried yet
- Loading a real model. This engine build has never run one.
- If a server started from a new folder stalls while loading weights, add an antivirus exclusion for `engine\`.
