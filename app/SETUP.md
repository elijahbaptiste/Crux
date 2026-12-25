# Set up CruxDesk

## 1. Download

1. Open <https://github.com/elijahbaptiste/Crux/releases> and download `CruxDesk.zip` from the newest CruxDesk release. Do not download "Source code".
2. Right-click the zip, choose **Properties**, tick **Unblock** if you see it, and press **OK**.
3. Right-click the zip and choose **Extract All**.

## 2. Install

Open the extracted `CruxDesk` folder, right-click an empty space, choose **Open in Terminal**, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

This copies the app to your user folder and adds **CruxDesk** to the Start menu. It does not need administrator rights.

To try it without installing, double-click `CruxDesk.exe` in the extracted folder instead.

If Windows warns you or blocks the app, see the next section.

## Why Windows may warn you

CruxDesk is not code-signed. A code signature is a certificate that tells Windows who published a program and that the file has not changed since. CruxDesk does not have one yet, and it is new, so Windows has no record of it. The warning means Windows cannot vouch for the file. It does not mean that a virus was found, and it does not prove the file is safe.

Before you run it:

1. Download only from the releases address in step 1.
2. Check the file. In the folder with the zip, open a terminal and run `Get-FileHash .\CruxDesk.zip`. The result should match the value in the `CruxDesk.zip.sha256` file on the release page, and the `sha256` value GitHub shows next to `CruxDesk.zip`. Capital letters do not matter. If it differs, delete the file.
3. Optional: confirm the file was built by GitHub from this project. Install the [GitHub CLI](https://cli.github.com), sign in once with `gh auth login`, then run:

   ```powershell
   gh attestation verify .\CruxDesk.zip --repo elijahbaptiste/Crux --signer-workflow elijahbaptiste/Crux/.github/workflows/cruxdesk-release.yml
   ```

   It ends with `Verification succeeded`. If it does not, delete the file. This shows where the file was built. It does not replace a code signature, so Windows may still warn you.

Then:

| What Windows shows | What you can do |
|---|---|
| "Windows protected your PC" | Choose **More info**, check that the name is `CruxDesk.exe`, then choose **Run anyway**. |
| "Smart App Control blocked" the app | Windows 11 cannot allow one blocked app. You can wait for a signed release or [build from the source code yourself](DEVELOPING.md), though Smart App Control may block that too. Turning Smart App Control off lowers protection for every program, so we do not recommend it for this. |
| Your antivirus removes or quarantines a file | Do not switch the antivirus off. Check the file as above, and report it to us. |

On a work or school PC, ask whoever manages it. Do not try to get around their rules.

## 3. First start

If CruxDesk asks how much graphics memory you have, type the number in GB (for example `8`), or press **Skip** if you do not know.

## 4. Get a model

A model is the file that does the answering. CruxDesk uses files that end in `.gguf`. None are included.

1. Press **Models**.
2. If you already have `.gguf` files, add their folder on **On this PC**, press **Scan**, then press **Use**.
3. If not, open **Download**, search, pick a result and then a file.
4. Start small. Choose a file marked **Fits on the graphics card**. The mark is a rough guide based on file size.
5. Press **Download**. When it finishes, go to **On this PC** and press **Use**.

Only download from publishers you trust. Each model has its own license, shown on its Hugging Face page. Read it before using the model for work.

## 5. Chat

Press **Load model**, wait until it is ready, type a message and press **Enter**. The first load can take a few minutes for a large model.

## If something goes wrong

| What you see | What to try |
|---|---|
| "No engine was found" | Press **Yes** to look for engines, or open **Settings** and press **Find engines…**. |
| Loading is refused because of memory | Close games, video editors and browsers. Or choose a smaller model. |
| The model is stopped while running | Lower **Context size** in Settings, or choose a smaller model. |
| Loading seems stuck | Your antivirus may be scanning the engine. Add an exclusion for the app's `engine` folder only if you trust the download. |
| Anything else about loading | Press **Engine log** and read the last lines. |
| PDFs will not attach | Install Git for Windows, which includes the PDF reader CruxDesk uses. |

## Update or remove

**Check for updates** downloads and installs a new version. Your chats and profiles are kept.

To remove CruxDesk, delete `%LOCALAPPDATA%\Programs\CruxDesk` and the Start menu shortcut. **This also deletes your chats and any models saved in its `data` folder.** Copy what you want to keep first.
