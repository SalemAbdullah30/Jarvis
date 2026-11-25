# One-time setup for speech-to-text. Downloads the Whisper "small.en" model (about 466 MB) from
# Hugging Face into models\, and checks its SHA-256 against Hugging Face's own file listing.
# Also fetches whisper.cpp (CPU build) into tools\whisper if it's missing, checked against GitHub's digest.
#   powershell -ExecutionPolicy Bypass -File scripts\setup-speech.ps1
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot

function Get-Sha256($path) { (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Get-Verified($url, $dest, $expected, $label) {
    if ((Test-Path $dest) -and ((Get-Sha256 $dest) -eq $expected)) {
        Write-Host "$label is already downloaded and checks out."
        return
    }
    $partial = "$dest.download"
    Write-Host "Downloading $label ..."
    & curl.exe --fail --location --progress-bar --output $partial $url
    if ($LASTEXITCODE -ne 0) { throw "Download failed: $url" }
    $actual = Get-Sha256 $partial
    if ($actual -ne $expected) {
        Remove-Item $partial -Force
        throw "$label failed its checksum (expected $expected, got $actual). Nothing was kept."
    }
    Move-Item $partial $dest -Force
    Write-Host "$label downloaded and verified." -ForegroundColor Green
}

# 1. whisper.cpp, CPU build (normally already in tools\whisper)
$whisperDir = Join-Path $root 'tools\whisper'
if (-not (Test-Path (Join-Path $whisperDir 'whisper-server.exe'))) {
    $release = Invoke-RestMethod 'https://api.github.com/repos/ggml-org/whisper.cpp/releases/tags/b5454'
    $asset = $release.assets | Where-Object { $_.name -eq 'whisper-bin-x64.zip' }
    $zip = Join-Path $env:TEMP 'whisper-bin-x64.zip'
    Get-Verified $asset.browser_download_url $zip ($asset.digest -replace '^sha256:', '') 'whisper.cpp b5454 (CPU)'
    $unpack = Join-Path $env:TEMP 'whisper-b5454'
    Expand-Archive -Path $zip -DestinationPath $unpack -Force
    New-Item -ItemType Directory -Force $whisperDir | Out-Null
    Copy-Item (Join-Path $unpack 'Release\*') $whisperDir -Force
    Remove-Item $unpack -Recurse -Force
    Remove-Item $zip -Force
}

# 2. The small.en model
$name = 'ggml-small.en.bin'
$models = Join-Path $root 'models'
New-Item -ItemType Directory -Force $models | Out-Null
$listing = Invoke-RestMethod 'https://huggingface.co/api/models/ggerganov/whisper.cpp/tree/main'
$entry = $listing | Where-Object { $_.path -eq $name }
if (-not $entry -or -not $entry.lfs.oid) { throw "Hugging Face's file list has no checksum for $name; not downloading." }
Get-Verified "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/$name" (Join-Path $models $name) $entry.lfs.oid "Whisper model $name"

Write-Host "`nSpeech-to-text is set up. Restart JARVIS: tray orb > Quit JARVIS, then scripts\run.ps1" -ForegroundColor Green
