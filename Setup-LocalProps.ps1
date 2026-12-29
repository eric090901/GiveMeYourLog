param(
    [string[]]$SearchRoots = @()
)

$ErrorActionPreference = 'Stop'

$roots = New-Object System.Collections.Generic.List[string]
if ($env:APPDATA -and (Test-Path -LiteralPath $env:APPDATA)) { $roots.Add($env:APPDATA) }
if ($env:LOCALAPPDATA -and (Test-Path -LiteralPath $env:LOCALAPPDATA)) { $roots.Add($env:LOCALAPPDATA) }

foreach ($r in $SearchRoots) {
    if ($r -and (Test-Path -LiteralPath $r)) { $roots.Add($r) }
}

# Lightly check top-level matching launcher folders on fixed drives (catches portable installs)
$fixedDrives = Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Root -match '^[A-Z]:\\$' }
foreach ($d in $fixedDrives) {
    $topDirs = Get-ChildItem -LiteralPath $d.Root -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match 'XIVLauncher|Dalamud|FF14|FFXIV' }
    foreach ($dir in $topDirs) {
        $roots.Add($dir.FullName)
    }
}

$uniqueRoots = @($roots | Select-Object -Unique)

function Find-DalamudFolders {
    param([string[]]$ScanPaths)

    $list = @()
    foreach ($root in $ScanPaths) {
        Write-Host "Scanning: $root ..." -ForegroundColor Cyan
        $hits = Get-ChildItem -LiteralPath $root -Filter 'Dalamud.dll' -File -Recurse -Depth 6 -ErrorAction SilentlyContinue
        foreach ($h in $hits) {
            $dir = $h.DirectoryName
            $hasStructs = Test-Path -LiteralPath (Join-Path $dir 'FFXIVClientStructs.dll')
            $hasImGui = Test-Path -LiteralPath (Join-Path $dir 'Dalamud.Bindings.ImGui.dll')
            $list += [PSCustomObject]@{
                DirectoryName    = $dir
                HasClientStructs = $hasStructs
                HasImGui         = $hasImGui
                FileVersion      = $h.VersionInfo.FileVersion
                LastWriteTime    = $h.LastWriteTime
            }
        }
    }

    return $list |
        Group-Object { $_.DirectoryName.ToLowerInvariant() } |
        ForEach-Object { $_.Group[0] } |
        Sort-Object @{ Expression = 'HasClientStructs'; Descending = $true },
                    @{ Expression = 'HasImGui'; Descending = $true },
                    @{ Expression = 'LastWriteTime'; Descending = $true }
}

$candidates = @(Find-DalamudFolders -ScanPaths $uniqueRoots)

if ($candidates.Count -eq 0) {
    Write-Host "No Dalamud.dll found automatically." -ForegroundColor Yellow
    $manual = Read-Host "Enter your launcher or Dalamud directory path (Enter to cancel)"
    if ([string]::IsNullOrWhiteSpace($manual)) { exit 1 }

    $manual = $manual.Trim().Trim('"')
    if (Test-Path -LiteralPath $manual -PathType Leaf) {
        $manual = Split-Path -Path $manual -Parent
    }
    if (-not (Test-Path -LiteralPath $manual)) {
        Write-Host "Path does not exist: $manual" -ForegroundColor Red
        exit 1
    }

    $candidates = @(Find-DalamudFolders -ScanPaths @($manual))
}

if ($candidates.Count -eq 0) {
    Write-Host "Still could not find Dalamud.dll." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "Found Dalamud folders (choose your TC launcher folder if multiple appear):" -ForegroundColor Green
for ($i = 0; $i -lt $candidates.Count; $i++) {
    $c = $candidates[$i]
    $ver = if ($c.FileVersion) { $c.FileVersion } else { "unknown" }
    $csTag = if ($c.HasClientStructs) { "FFXIVClientStructs=OK" } else { "FFXIVClientStructs=MISSING" }
    $imTag = if ($c.HasImGui) { "ImGui=OK" } else { "ImGui=MISSING" }
    Write-Host ("[{0}] {1}" -f ($i + 1), $c.DirectoryName)
    Write-Host ("    Ver: {0} | {1:yyyy-MM-dd HH:mm} | {2} | {3}" -f $ver, $c.LastWriteTime, $csTag, $imTag) -ForegroundColor DarkGray
}

$pickIdx = 0
if ($candidates.Count -gt 1) {
    $pick = Read-Host ("Select [1-{0}] (Enter for 1)" -f $candidates.Count)
    if (-not [string]::IsNullOrWhiteSpace($pick)) {
        $parsed = 0
        if (-not [int]::TryParse($pick.Trim(), [ref]$parsed) -or $parsed -lt 1 -or $parsed -gt $candidates.Count) {
            Write-Host "Invalid selection." -ForegroundColor Red
            exit 1
        }
        $pickIdx = $parsed - 1
    }
}

$chosenDir = $candidates[$pickIdx].DirectoryName
if (-not $chosenDir.EndsWith('\')) { $chosenDir += '\' }

$escaped = [System.Security.SecurityElement]::Escape($chosenDir)
$xmlText = @"
<?xml version="1.0" encoding="utf-8"?>
<Project>
  <PropertyGroup>
    <DalamudLibPath>$escaped</DalamudLibPath>
  </PropertyGroup>
</Project>
"@

$outFile = Join-Path $PSScriptRoot 'Local.props'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($outFile, $xmlText + [Environment]::NewLine, $utf8NoBom)

# Validate written XML so an empty/broken file can never slip through
$null = [xml](Get-Content -Raw -LiteralPath $outFile)

Write-Host ""
Write-Host "OK: Generated and validated $outFile" -ForegroundColor Green
Write-Host "DalamudLibPath = $chosenDir"
Write-Host "Next: dotnet build -c Release"
