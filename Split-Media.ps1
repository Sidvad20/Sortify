<#
.SYNOPSIS
    Splits a folder of photos and videos into N sub-folders of roughly equal size,
    in date order.

.DESCRIPTION
    Looks at every file directly inside -Path, sorts them by date (the file's
    "Date modified"), and cuts that timeline into -Parts folders that each hold
    about the same number of gigabytes. Folders are named like:

        Part 1 (2024-01-05 to 2024-05-18)

    Files that share the same name but a different extension (for example an
    iPhone Live Photo: IMG_1234.HEIC + IMG_1234.MOV) are always kept together.

    By default the script only PREVIEWS the plan and changes nothing.
    Add -Move to actually move the files. Every move is written to
    _move-log.csv so it can be undone later with -Undo.

    Works in Windows PowerShell 5.1 (built into Windows 10/11) and PowerShell 7.

.PARAMETER Path
    The folder that holds the photos and videos.

.PARAMETER Parts
    How many folders to split into. Default: 6.

.PARAMETER Destination
    Where to create the Part folders. Default: inside -Path.

.PARAMETER Move
    Actually move the files. Without this the script only shows a preview.

.PARAMETER Undo
    Move every file listed in _move-log.csv back to where it came from.

.EXAMPLE
    .\Split-Media.ps1 -Path "D:\Photos"
    Preview a split into 6 parts.

.EXAMPLE
    .\Split-Media.ps1 -Path "D:\Photos" -Parts 4 -Move
    Split into 4 parts and move the files.

.EXAMPLE
    .\Split-Media.ps1 -Path "D:\Photos" -Undo
    Put everything back.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Path,

    [ValidateRange(1, 1000)]
    [int]$Parts = 6,

    [string]$Destination,

    [switch]$Move,

    [switch]$Undo
)

Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'

function Format-Size([double]$bytes) {
    if ($bytes -ge 1GB) { return ('{0:N2} GB' -f ($bytes / 1GB)) }
    if ($bytes -ge 1MB) { return ('{0:N1} MB' -f ($bytes / 1MB)) }
    return ('{0:N0} KB' -f ($bytes / 1KB))
}

function ConvertTo-CsvField([string]$s) {
    return '"' + $s.Replace('"', '""') + '"'
}

if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
    Write-Host "Folder not found: $Path" -ForegroundColor Red
    exit 1
}
$Path = (Resolve-Path -LiteralPath $Path).ProviderPath
if (-not $Destination) { $Destination = $Path }
$logPath = Join-Path $Path '_move-log.csv'

# ---------------------------------------------------------------- Undo
if ($Undo) {
    if (-not (Test-Path -LiteralPath $logPath)) {
        Write-Host "No _move-log.csv found in $Path - nothing to undo." -ForegroundColor Yellow
        exit 1
    }
    $rows = @(Import-Csv -LiteralPath $logPath)
    Write-Host "Moving $($rows.Count) files back..." -ForegroundColor Cyan
    $done = 0; $failed = 0; $i = 0
    $emptyDirs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($r in $rows) {
        $i++
        if ($i % 200 -eq 0) {
            Write-Progress -Activity 'Undoing moves' -Status "$i of $($rows.Count)" -PercentComplete ($i * 100 / $rows.Count)
        }
        try {
            if (-not (Test-Path -LiteralPath $r.NewPath)) { throw 'file is no longer there' }
            if (Test-Path -LiteralPath $r.OriginalPath) { throw 'a file with that name already exists in the original place' }
            Move-Item -LiteralPath $r.NewPath -Destination $r.OriginalPath
            [void]$emptyDirs.Add((Split-Path -Parent $r.NewPath))
            $done++
        } catch {
            $failed++
            Write-Host "  Could not move back $($r.NewPath): $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }
    Write-Progress -Activity 'Undoing moves' -Completed
    foreach ($d in $emptyDirs) {
        if ((Test-Path -LiteralPath $d) -and -not (Get-ChildItem -LiteralPath $d -Force | Select-Object -First 1)) {
            Remove-Item -LiteralPath $d
        }
    }
    if ($failed -eq 0) {
        Rename-Item -LiteralPath $logPath -NewName ('_move-log.undone-{0:yyyyMMdd-HHmmss}.csv' -f (Get-Date))
    }
    Write-Host "Done. Moved back: $done. Problems: $failed." -ForegroundColor Green
    exit 0
}

# ---------------------------------------------------------------- Scan
Write-Host "Scanning $Path ..." -ForegroundColor Cyan
$files = [System.IO.DirectoryInfo]::new($Path).GetFiles()
$files = @($files | Where-Object { $_.Name -notlike '_move-log*.csv' -and $_.Name -ne 'desktop.ini' -and $_.Name -ne 'Thumbs.db' })
if ($files.Count -eq 0) {
    Write-Host 'No files found directly inside that folder.' -ForegroundColor Yellow
    exit 0
}
Write-Host "Found $($files.Count) files." -ForegroundColor Cyan

# ---------------------------------------------------------------- Group by base name
# A plain Dictionary is used instead of Group-Object, which is very slow
# on tens of thousands of files in Windows PowerShell 5.1.
$groups = New-Object 'System.Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
$i = 0
foreach ($f in $files) {
    $i++
    if ($i % 500 -eq 0) {
        Write-Progress -Activity 'Reading files' -Status "$i of $($files.Count)" -PercentComplete ($i * 100 / $files.Count)
    }
    $key = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
    $g = $null
    if (-not $groups.TryGetValue($key, [ref]$g)) {
        $g = [pscustomobject]@{
            Files = New-Object 'System.Collections.Generic.List[System.IO.FileInfo]'
            Size  = [long]0
            Date  = $f.LastWriteTime
        }
        $groups.Add($key, $g)
    }
    $g.Files.Add($f)
    $g.Size += $f.Length
    if ($f.LastWriteTime -lt $g.Date) { $g.Date = $f.LastWriteTime }
}
Write-Progress -Activity 'Reading files' -Completed

# ---------------------------------------------------------------- Sort by date
$groupArr = @($groups.Values | Sort-Object -Property Date)

# ---------------------------------------------------------------- Split into parts
$totalSize = [long]0
foreach ($g in $groupArr) { $totalSize += $g.Size }
if ($Parts -gt $groupArr.Length) { $Parts = $groupArr.Length }
# Each group also counts as 1 byte so empty files still spread out evenly.
$target = ([double]$totalSize + $groupArr.Length) / $Parts

$plan = @()
for ($p = 0; $p -lt $Parts; $p++) {
    $plan += [pscustomobject]@{
        Number = $p + 1
        Groups = New-Object 'System.Collections.Generic.List[object]'
        Files  = 0
        Size   = [long]0
        First  = $null
        Last   = $null
        Folder = $null
    }
}

$running = [long]0
$current = 0
for ($k = 0; $k -lt $groupArr.Length; $k++) {
    $g = $groupArr[$k]
    # Put the group in the part where its "middle" falls on the size timeline.
    $want = [int][Math]::Floor(($running + ($g.Size + 1) / 2.0) / $target)
    # Never go backwards, never leave a part empty, move on one part at a time.
    if ($want -lt $current) { $want = $current }
    if ($plan[$current].Groups.Count -eq 0) { $want = $current }
    if ($want -gt $current + 1) { $want = $current + 1 }
    if ($want -gt $Parts - 1) { $want = $Parts - 1 }
    # Make sure every later part can still get at least one group.
    $minPart = $Parts - ($groupArr.Length - $k)
    if ($want -lt $minPart) { $want = $minPart }
    $current = $want

    $part = $plan[$current]
    $part.Groups.Add($g)
    $part.Files += $g.Files.Count
    $part.Size += $g.Size
    if ($null -eq $part.First) { $part.First = $g.Date }
    $part.Last = $g.Date
    $running += $g.Size + 1
}

foreach ($part in $plan) {
    if ($part.Groups.Count -eq 0) { continue }
    $part.Folder = 'Part {0} ({1:yyyy-MM-dd} to {2:yyyy-MM-dd})' -f $part.Number, $part.First, $part.Last
}

# ---------------------------------------------------------------- Show plan
Write-Host ''
Write-Host ("Total: {0} files, {1}, split into {2} parts (about {3} each)" -f `
    $files.Count, (Format-Size $totalSize), $Parts, (Format-Size ($totalSize / $Parts))) -ForegroundColor Cyan
Write-Host ''
$plan | Where-Object { $_.Folder } | ForEach-Object {
    [pscustomobject]@{
        Folder = $_.Folder
        Files  = $_.Files
        Size   = Format-Size $_.Size
    }
} | Format-Table -AutoSize | Out-String -Width 200 | Write-Host

if (-not $Move) {
    Write-Host 'PREVIEW ONLY - nothing was moved.' -ForegroundColor Yellow
    Write-Host 'Run again with -Move at the end to actually move the files.' -ForegroundColor Yellow
    exit 0
}

# ---------------------------------------------------------------- Move
if (Test-Path -LiteralPath $logPath) {
    $old = '_move-log.{0:yyyyMMdd-HHmmss}.csv' -f (Get-Date)
    Rename-Item -LiteralPath $logPath -NewName $old
    Write-Host "An older _move-log.csv was renamed to $old" -ForegroundColor Yellow
}

$log = New-Object System.IO.StreamWriter($logPath, $false, [System.Text.Encoding]::UTF8)
$log.WriteLine('OriginalPath,NewPath')
$moved = 0; $skipped = 0; $i = 0
try {
    foreach ($part in $plan) {
        if (-not $part.Folder) { continue }
        $dir = Join-Path $Destination $part.Folder
        if (-not (Test-Path -LiteralPath $dir)) { [void](New-Item -ItemType Directory -Path $dir) }
        foreach ($g in $part.Groups) {
            foreach ($f in $g.Files) {
                $i++
                if ($i % 100 -eq 0) {
                    Write-Progress -Activity 'Moving files' -Status "$i of $($files.Count)  ($($part.Folder))" -PercentComplete ($i * 100 / $files.Count)
                }
                $to = Join-Path $dir $f.Name
                if (Test-Path -LiteralPath $to) {
                    Write-Host "  Skipped (already exists): $to" -ForegroundColor Yellow
                    $skipped++
                    continue
                }
                try {
                    Move-Item -LiteralPath $f.FullName -Destination $to
                    $log.WriteLine((ConvertTo-CsvField $f.FullName) + ',' + (ConvertTo-CsvField $to))
                    $log.Flush()
                    $moved++
                } catch {
                    Write-Host "  Could not move $($f.FullName): $($_.Exception.Message)" -ForegroundColor Yellow
                    $skipped++
                }
            }
        }
    }
} finally {
    $log.Close()
    Write-Progress -Activity 'Moving files' -Completed
}

Write-Host ''
Write-Host "Done. Moved: $moved. Skipped: $skipped." -ForegroundColor Green
Write-Host "A list of every move is in $logPath" -ForegroundColor Green
Write-Host "To put everything back, run the script again with -Undo." -ForegroundColor Green
