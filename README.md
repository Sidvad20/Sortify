# sortify

`Split-Media.ps1` splits a big folder of photos and videos into a few smaller folders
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
- **Safe by default.** Without `-Move` it only shows a preview and changes nothing.
- **Undo.** Every move is written to `_move-log.csv`, and `-Undo` puts everything back.
- Works with the PowerShell that comes with Windows 10 and 11 (5.1) and with PowerShell 7.
  It handles folders with tens of thousands of files quickly.

Only files sitting directly in the folder are moved. Subfolders are left alone.

## How to use it

1. Download `Split-Media.ps1` (click it above, then the **Download raw file** button)
   and save it somewhere, for example `C:\Scripts`.
2. Open **PowerShell** or **Command Prompt (CMD)** and use the commands below.
   Change the folder path to your own. Keep the quotes if the path has spaces.

### From PowerShell

```powershell
cd C:\Scripts

# 1. Preview (nothing is moved)
powershell -ExecutionPolicy Bypass -File .\Split-Media.ps1 -Path "D:\Photos"

# 2. Happy with the preview? Move the files
powershell -ExecutionPolicy Bypass -File .\Split-Media.ps1 -Path "D:\Photos" -Move

# Undo: put everything back where it was
powershell -ExecutionPolicy Bypass -File .\Split-Media.ps1 -Path "D:\Photos" -Undo
```

### From Command Prompt (CMD)

```bat
cd /d C:\Scripts

powershell -ExecutionPolicy Bypass -File Split-Media.ps1 -Path "D:\Photos"
powershell -ExecutionPolicy Bypass -File Split-Media.ps1 -Path "D:\Photos" -Move
powershell -ExecutionPolicy Bypass -File Split-Media.ps1 -Path "D:\Photos" -Undo
```

`-ExecutionPolicy Bypass` lets Windows run the script just this once without
changing any settings.

## Options

| Option | What it does |
| --- | --- |
| `-Path "<folder>"` | The folder with your photos and videos (required). |
| `-Parts <number>` | How many folders to make. Default is 6. Example: `-Parts 4`. |
| `-Destination "<folder>"` | Make the Part folders somewhere else. Default is inside `-Path`. |
| `-Move` | Actually move the files. Without it you only get a preview. |
| `-Undo` | Move everything listed in `_move-log.csv` back to where it was. |

## Good to know

- The split is by size, not by number of files, so a part with many videos
  may have fewer files than a part with mostly photos.
- If a file with the same name is already in the target folder, it is skipped and
  listed on screen. Nothing is ever overwritten.
- If you run `-Move` again later, the older log is renamed with a date
  (for example `_move-log.20250101-120000.csv`) so it is not lost.
