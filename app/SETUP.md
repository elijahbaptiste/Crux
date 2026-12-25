# Set up CruxDesk

## 1. Download

1. Open <https://github.com/elijahbaptiste/cruxvk/releases> and download `CruxDesk.zip` from the newest CruxDesk release. Do not download "Source code".
2. Right-click the zip, choose **Properties**, tick **Unblock** if you see it, and press **OK**.
3. Right-click the zip and choose **Extract All**.

## 2. Install

Open the extracted `CruxDesk` folder, right-click an empty space, choose **Open in Terminal**, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

This copies the app to your user folder and adds **CruxDesk** to the Start menu. It does not need administrator rights.

To try it without installing, double-click `CruxDesk.exe` in the extracted folder instead.

The app is not code-signed. Windows may show "Windows protected your PC". If you downloaded it from the address above, choose **More info**, then **Run anyway**.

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
