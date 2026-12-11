# Builds the distribution installer:
#   1. publishes the app (ReadyToRun, no test hooks, no .pdb) to installer\publish
#   2. compiles GeekomFanControl.iss with Inno Setup 6 -> installer\Output\GeekomFanControl-<version>-setup.exe
#   3. zips the same files                             -> installer\Output\GeekomFanControl-<version>.zip
#   4. writes their SHA-256                            -> installer\Output\SHA256SUMS-<version>.txt (publish as SHA256SUMS.txt)
#
# Usage (from any folder):  powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1

param([string]$PublishDir = 'publish')   # another folder name if 'publish' is in use (an app running from it)
$ErrorActionPreference = 'Stop'
$here    = $PSScriptRoot
$project = Split-Path $here -Parent
$publish = Join-Path $here $PublishDir

# version from <Version> in the csproj
[xml]$csproj = Get-Content (Join-Path $project 'FanControl.csproj')
$version = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
if (-not $version) { throw 'No <Version> in FanControl.csproj' }

# Inno Setup compiler (per-user or per-machine install)
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
          "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
          "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it: winget install JRSoftware.InnoSetup' }

Write-Host "Publishing FanControl $version ..."
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish (Join-Path $project 'FanControl.csproj') -c Release -r win-x64 --self-contained false `
    -p:PublishReadyToRun=true -o $publish -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

Write-Host "Compiling installer ..."
& $iscc "/DSourceDir=$publish" "/DAppVersion=$version" (Join-Path $here 'GeekomFanControl.iss')
if ($LASTEXITCODE -ne 0) { throw 'ISCC failed' }

# zip edition (same files, for people who prefer no installer)
$zip = Join-Path $here "Output\GeekomFanControl-$version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
# (not Compress-Archive: Windows PowerShell 5.1 stores sub-folder entries as "docs\images\..." with backslashes,
#  which other unzip tools treat as part of the file name)
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    $root = (Resolve-Path $publish).Path.TrimEnd('\') + '\'
    foreach ($file in Get-ChildItem $publish -Recurse -File) {
        $entry = $file.FullName.Substring($root.Length).Replace('\', '/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose() }

# SHA-256 of what gets published (the files are not code-signed; users can compare these)
$files = Get-ChildItem (Join-Path $here 'Output') -Filter "GeekomFanControl-$version*" | Where-Object { $_.Extension -in '.exe', '.zip' }
$sums = $files | ForEach-Object { "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
Set-Content (Join-Path $here "Output\SHA256SUMS-$version.txt") $sums -Encoding ascii

Get-ChildItem (Join-Path $here 'Output') -Filter "*$version*" | Select-Object Name, Length
