# One-time setup for JARVIS's voice (Piper).
# 1. Moves an older SalemJarvis folder to %LOCALAPPDATA%\JARVIS (never overwriting a file), then copies the
#    Piper voices from %LOCALAPPDATA%\JARVIS\models\piper into models\piper. The source files are only read.
# 2. Only if no voice was found: downloads "Alan" (en_GB-alan-medium, about 63 MB) from Hugging Face
#    and keeps it only if its SHA-256 matches Hugging Face's own listing.
# 3. Installs Piper into tools\piper if it's missing (normally it's already there).
#   powershell -ExecutionPolicy Bypass -File scripts\setup-voice.ps1
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts\lib\Setup.Lib.ps1')
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'models\piper'
New-Item -ItemType Directory -Force $dest | Out-Null

function Get-Sha256($path) { (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Get-Verified($url, $file, $expected, $label) {
    if ((Test-Path $file) -and ((Get-Sha256 $file) -eq $expected)) { Write-Host "$label already here and checks out."; return }
    $partial = "$file.download"
    Write-Host "Downloading $label ..."
    & curl.exe --fail --location --progress-bar --output $partial $url
    if ($LASTEXITCODE -ne 0) { throw "Download failed: $url" }
    $actual = Get-Sha256 $partial
    if ($actual -ne $expected) { Remove-Item $partial -Force; throw "$label failed its checksum (expected $expected, got $actual). Nothing was kept." }
    Move-Item $partial $file -Force
    Write-Host "$label downloaded and verified." -ForegroundColor Green
}

# 1. Voices from the old JARVIS (the folder is moved to JARVIS first, nothing is overwritten)
$moved = Move-LegacyFolder -OldPath (Join-Path $env:LOCALAPPDATA 'SalemJarvis') -NewPath (Join-Path $env:LOCALAPPDATA 'JARVIS')
if ($moved) { Write-Host $moved }
$old = Join-Path $env:LOCALAPPDATA 'JARVIS\models\piper'
$copied = 0
if (Test-Path $old) {
    Get-ChildItem -Path $old -Filter '*.onnx' -Recurse | ForEach-Object {
        $json = "$($_.FullName).json"
        if (Test-Path $json) {
            Copy-Item $_.FullName (Join-Path $dest $_.Name) -Force
            Copy-Item $json (Join-Path $dest "$($_.Name).json") -Force
            Write-Host "Copied voice $($_.BaseName) from the old JARVIS."
            $copied++
        }
    }
}

# 2. Alan from Hugging Face, only if no voice is here yet
if (-not (Get-ChildItem -Path $dest -Filter '*.onnx' -ErrorAction SilentlyContinue)) {
    Write-Host 'No Piper voice found from the old JARVIS; getting Alan (British, medium quality).'
    $folder = 'en/en_GB/alan/medium'
    $listing = Invoke-RestMethod "https://huggingface.co/api/models/rhasspy/piper-voices/tree/main/$folder"
    foreach ($name in 'en_GB-alan-medium.onnx', 'en_GB-alan-medium.onnx.json') {
        $entry = $listing | Where-Object { $_.path -eq "$folder/$name" }
        if (-not $entry) { throw "Hugging Face's list has no $name." }
        $hash = if ($entry.lfs.oid) { $entry.lfs.oid } else { $null }
        $file = Join-Path $dest $name
        $url = "https://huggingface.co/rhasspy/piper-voices/resolve/main/$folder/$name"
        if ($hash) { Get-Verified $url $file $hash "voice file $name" }
        else {
            # Small text files are stored without an LFS checksum; fetch them directly.
            & curl.exe --fail --location --silent --output $file $url
            if ($LASTEXITCODE -ne 0) { throw "Download failed: $url" }
            Write-Host "Downloaded $name."
        }
    }
}

# 3. Piper itself
$piper = Join-Path $root 'tools\piper\piper.exe'
if (-not (Test-Path $piper)) {
    $zip = Join-Path $env:TEMP 'piper_windows_amd64.zip'
    Get-Verified 'https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip' $zip `
        'f3c58906402b24f3a96d92145f58acba6d86c9b5db896d207f78dc80811efcea' 'Piper 2023.11.14-2'
    $unpack = Join-Path $env:TEMP 'piper-unpack'
    Expand-Archive -Path $zip -DestinationPath $unpack -Force
    New-Item -ItemType Directory -Force (Split-Path $piper) | Out-Null
    Copy-Item (Join-Path $unpack 'piper\*') (Split-Path $piper) -Recurse -Force
    Remove-Item $unpack -Recurse -Force
    Remove-Item $zip -Force
}

Write-Host "`nVoices in models\piper:" -ForegroundColor Green
Get-ChildItem -Path $dest -Filter '*.onnx' | ForEach-Object { Write-Host "  $($_.BaseName)" }
Write-Host 'JARVIS uses the first one listed under "voice.voices" in config\jarvis.json that exists.'
Write-Host 'Restart JARVIS: tray orb > Quit JARVIS, then scripts\run.ps1' -ForegroundColor Green
