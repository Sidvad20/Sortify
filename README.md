# Sortify

Sortify splits a big folder of photos and videos into a few smaller folders
(6 by default) that each hold about the same amount of data, in date order.
The folders get names like:

```
Part 1 (2024-01-05 to 2024-05-18)
Part 2 (2024-05-18 to 2024-09-30)
...
```

- **Date order** uses each file's "Date modified".
- **Live Photos stay together.** Files with the same name but a different extension
  (for example `IMG_1234.HEIC` and `IMG_1234.MOV`) always go into the same folder.
- **Safe.** You always see a preview first, and nothing moves until you click **Move files**.
- **Undo.** Every move is written to `_move-log.csv`, and **Undo last move** puts everything back.
- Fast, even for folders with tens of thousands of files.

Only files sitting directly in the folder are moved. Subfolders are left alone.

## Using the app (Sortify.exe)

1. Download **Sortify.exe** from the [Releases page](../../releases/latest).
2. Double-click it. Nothing needs to be installed; it runs on Windows 10 and 11.
   - If Windows shows "Windows protected your PC", click **More info**, then **Run anyway**.
     This appears because the app is new and not signed, not because anything is wrong.
3. Click **Choose folder...** and pick the folder with your photos and videos.
4. Pick how many folders you want next to **Split into**.
5. Click **Preview** to see the folders that will be made, with the number of files and size of each.
6. If it looks right, click **Move files**.

Changed your mind? Choose the same folder again and click **Undo last move**.

## Good to know

- The split is by size, not by number of files, so a part with many videos
  may have fewer files than a part with mostly photos.
- If a file with the same name is already in the target folder, it is skipped and
  listed at the end. Nothing is ever overwritten.

## PowerShell version

`Split-Media.ps1` does the same thing from the command line, for anyone who prefers that.

```powershell
# Preview (nothing is moved)
powershell -ExecutionPolicy Bypass -File .\Split-Media.ps1 -Path "D:\Photos"

# Move the files (add -Parts 4 for 4 folders)
powershell -ExecutionPolicy Bypass -File .\Split-Media.ps1 -Path "D:\Photos" -Move

# Put everything back
powershell -ExecutionPolicy Bypass -File .\Split-Media.ps1 -Path "D:\Photos" -Undo
```

The same commands work in Command Prompt (CMD); use `cd /d` to go to the folder with the script.

## For developers

- App code: `src/Sortify` (C# WinForms, .NET Framework 4.8, so the .exe is a single small file).
- Tests for the splitting logic run on any OS: `dotnet run --project tests/Sortify.Tests`
- GitHub Actions builds `Sortify.exe` on every push. Pushing a tag like `v1.0.0`
  publishes it on the Releases page.
