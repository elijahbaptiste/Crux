<div align="center">

<img src="icon.svg" alt="" width="96">

<h1>CruxDesk</h1>

<p><strong>Chat with AI models that run on your own Windows PC.</strong></p>

<p>
  <a href="#what-you-can-do">Features</a> ·
  <a href="#what-you-need">Requirements</a> ·
  <a href="SETUP.md">Setup guide</a> ·
  <a href="#privacy">Privacy</a> ·
  <a href="#safety">Safety</a> ·
  <a href="https://github.com/elijahbaptiste/Crux#readme">Crux home</a>
</p>

<img src="https://raw.githubusercontent.com/elijahbaptiste/Crux/main/app/images/chat.png" alt="The CruxDesk window with a new, empty chat" width="820">

</div>

You download a model once, and your chats are processed on your computer instead of by an online service. CruxDesk comes with CruxVK, an engine built on llama.cpp for older AMD graphics cards. You can also use another llama.cpp build, Ollama, LM Studio or KoboldCpp.

> [!IMPORTANT]
> This is an early version. CruxDesk has not yet been tested with a real model. Expect problems, and please report them.

## What you can do

### Chat

- Edit your messages, try another answer and keep the branches.
- Attach text files, PDFs, Office documents and images. Images need a model that can see them.

### Pick the right model

- Search Hugging Face and download inside the app.
- Ask **Will it run?** before you load or download. The answer follows your settings and the memory that is free now, and suggests changes when a model does not fit. It is an estimate, and every number says where it came from.

### Stay in control of your PC

- Get a warning, or have the model stopped, before your PC runs out of memory.
- See speed, memory use and pauses for each reply.

### Tune and share

- Save settings as profiles and share them.
- Let the auto-tuner try settings one at a time.
- Find settings other people measured on the same graphics card, and share your own.
- Make a benchmark card with your hardware, speeds and answer check.

### Connect other programs

- Let other programs on your PC use your model through an OpenAI-style address.

## What you need

| You need | Details |
|---|---|
| **Windows** | 10 or 11, 64-bit |
| **Graphics card** | One with a current driver. The included engine uses Vulkan and has only been measured on an RX Vega 56 with 8 GB |
| **Disk space** | A single model is often several gigabytes and can be more than 20 GB |

## Get started

1. **Install** CruxDesk with the [setup guide](SETUP.md).
2. Press **Models** and pick one marked **Fits on the graphics card**.
3. Press **Load model**, then type your first message.

## If Windows warns you

CruxDesk is not code-signed, so Windows may warn you the first time you open it. If you downloaded it from this repository's releases page:

1. In the "Windows protected your PC" box, choose **More info**.
2. Check that the name is `CruxDesk.exe`, then choose **Run anyway**.

If Windows says **Smart App Control** blocked it, there is no **Run anyway** button. [The setup guide](SETUP.md#why-windows-may-warn-you) explains that case and how to check your download first.

## Privacy

CruxDesk has no accounts and no usage tracking. It goes online only to:

- check GitHub for a new version when it opens (turn off with **Check when I open the app**),
- search and download models from Hugging Face when you ask,
- read the start of a model file on Hugging Face when you press **Will it run?** for a model you have not downloaded,
- download an update when you agree to it,
- download settings other people measured, from this project on GitHub, when you ask or agree. Nothing about your PC is sent, but GitHub can see which files are asked for, and their names include the graphics card.

Sharing your own result is always your action. CruxDesk shows you the whole file, which names your hardware, driver, model file and speeds, and then opens GitHub in your browser for you to submit it.

If you connect it to a server on another computer, your chats are sent to that computer. Programs and tools you allow to act for you can also go online.

Your chats, profiles and settings are stored in the `data` folder next to the app. They are not encrypted.

## Safety

The model can use tools on your files only if you turn that on and choose a folder. It can read inside that folder without asking. It asks before writing a file or running a command. A command you allow can change anything your Windows account can, so read it first.

Models can give wrong answers. Check anything important.

## Help and source

Report problems at <https://github.com/elijahbaptiste/Crux/issues>. Include your graphics card, the model, and what the **Engine log** button shows. Remove anything private first.

To build from source or read how it works, see [DEVELOPING.md](DEVELOPING.md). Changes are listed in [the changelog](CHANGELOG.md).

## License

CruxDesk and CruxVK's own code are under the MIT + No Capture License (MITNC-1.1). It gives MIT-style rights to everyone except Excluded Parties: AI companies (and those acting for them) whose conduct meets the license's tests, such as restricting research with their public models or offering frontier models only to selected partners. It names no company. The code is source-available, not open source. See the `LICENSE` file for the exact terms. Software from others keeps its own licenses, listed in `THIRD-PARTY-NOTICES.txt`.
