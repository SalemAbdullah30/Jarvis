# Builds the release files in dist\JARVIS-<version>: JARVIS.zip, the portable Windows x64 copy (JARVIS.exe, no .NET
# install needed, a JARVIS folder inside), a source ZIP from Git (for copies that build themselves), and SHA256SUMS.txt.
# Upload all three to the GitHub release; friends download https://github.com/<owner>/<repo>/releases/latest/download/JARVIS.zip Run from the Jarvis folder:
#   powershell -ExecutionPolicy Bypass -File scripts\package.ps1
# -SkipPublish makes the folder without JARVIS.exe (layout check only). -SkipSourceZip leaves out the source ZIP.
# Settings, tokens, logs, data and models are never copied (see Test-PackageExcluded in lib\Update.Lib.ps1).
param([string]$OutputDir = '', [switch]$SkipPublish, [switch]$SkipSourceZip)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts\lib\Update.Lib.ps1')

$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw
if ($props -notmatch '<Version>([^<]+)</Version>') { throw 'The version was not found in Directory.Build.props.' }
$version = $Matches[1]
# What friends download is just JARVIS.zip, with a JARVIS folder inside (no version in either name). Each version's
# files go in their own folder, dist\JARVIS-<version>, so an older release is never mixed in.
$dist = if ($OutputDir) { $OutputDir } else { Join-Path (Join-Path $root 'dist') ('JARVIS-' + $version) }
# A full path: the checks below cut each file's path down by the folder's length (a relative -OutputDir like
# dist/release counted the folder itself as part of every file, and "dist" is never shipped).
$dist = (New-Item -ItemType Directory -Force $dist).FullName
$stage = Join-Path $dist 'JARVIS'
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

function Copy-Shippable([string]$FromDir, [string]$ToDir) {
    $from = (Resolve-Path -LiteralPath $FromDir).ProviderPath.TrimEnd('\', '/')
    foreach ($file in (Get-ChildItem -LiteralPath $from -Recurse -File -Force)) {
        $relative = ($file.FullName.Substring($from.Length).TrimStart('\', '/')) -replace '/', '\'
        if (Test-PackageExcluded $relative) { continue }
        $dest = Join-Rel $ToDir $relative
        New-Item -ItemType Directory -Force (Split-Path -Parent $dest) | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $dest -Force
    }
}

if (-not $SkipPublish) {
    $pub = Join-Path $dist 'publish-tmp'
    if (Test-Path -LiteralPath $pub) { Remove-Item -LiteralPath $pub -Recurse -Force }
    & dotnet publish (Join-Path $root 'src\Jarvis.App') -c Release -r win-x64 --self-contained true -o $pub
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed. No package was made.' }
    Copy-Shippable $pub $stage
    Remove-Item -LiteralPath $pub -Recurse -Force
    if (-not (Test-Path -LiteralPath (Join-Rel $stage 'JARVIS.exe'))) { throw 'JARVIS.exe is missing from the publish output.' }
} else {
    Write-Host 'Publish skipped: this folder has no JARVIS.exe (layout check only).' -ForegroundColor Yellow
}

foreach ($folder in @('config', 'hud', 'browser-extension', 'docs', 'scripts')) {
    Copy-Shippable (Join-Path $root $folder) (Join-Path $stage $folder)
}
# The build script needs the source code, so the portable package leaves it out. setup.ps1 runs without it (portable mode).
foreach ($left in @('scripts\build.ps1')) {
    Remove-Item -LiteralPath (Join-Rel $stage $left) -Force -ErrorAction SilentlyContinue
}
foreach ($file in @('LICENSE', 'README.md', 'SECURITY.md', 'CHANGELOG.md', 'Setup JARVIS.cmd')) {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $stage -Force
}
Set-Content -LiteralPath (Join-Path $stage 'VERSION.txt') -Encoding ASCII -Value $version
# Starts JARVIS.exe (with his HUD window) straight away when the voice files, Ollama and the Visual C++ runtime are all
# here; otherwise scripts\run.ps1 lists what's missing and offers to finish the setup first (11 Dec: friends had to set
# the voice files up by hand).
$soundCheck = 'if exist "tools\whisper\whisper-server.exe" if exist "models\ggml-small.en.bin" if exist "tools\sherpa\sherpa-onnx-c-api.dll" ' +
    'if exist "models\kokoro\model.int8.onnx" if exist "models\kws\encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx" ' +
    'if exist "models\speaker\wespeaker_en_voxceleb_resnet34_LM.onnx" if exist "models\vad\silero_vad.onnx" ' +
    'if exist "%LOCALAPPDATA%\Programs\Ollama\ollama.exe" if exist "%WINDIR%\System32\vcruntime140_1.dll" (start "" "%~dp0JARVIS.exe" --hud & exit /b 0)'
Set-Content -LiteralPath (Join-Path $stage 'Start JARVIS.cmd') -Encoding ASCII -Value @('@echo off', 'cd /d "%~dp0"', $soundCheck,
    'powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\run.ps1"', 'if errorlevel 1 pause')

# Last check: refuse to package anything private, and make sure the essentials are there.
$shipped = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { ($_.FullName.Substring($stage.Length).TrimStart('\', '/')) -replace '/', '\' })
$leaks = @($shipped | Where-Object { Test-PackageExcluded $_ })
if ($leaks.Count -gt 0) { throw ('Refusing to package private files: ' + ($leaks -join ', ')) }
$required = @('config\jarvis.json', 'hud\index.html', 'hud\hud.js', 'hud\hud.css', 'browser-extension\manifest.json', 'scripts\run.ps1', 'scripts\setup.ps1', 'scripts\uninstall.ps1', 'Setup JARVIS.cmd', 'Start JARVIS.cmd', 'README.md', 'LICENSE')
if (-not $SkipPublish) { $required += 'JARVIS.exe' }
$missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Rel $stage $_)) })
if ($missing.Count -gt 0) { throw ('Missing from the package: ' + ($missing -join ', ')) }

$zip = Join-Path $dist 'JARVIS.zip'
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -LiteralPath $stage -DestinationPath $zip

if (-not $SkipSourceZip) {
    if (Test-Path -LiteralPath (Join-Path $root '.git')) {
        $srcZip = Join-Path $dist ('JARVIS-' + $version + '-source.zip')
        if (Test-Path -LiteralPath $srcZip) { Remove-Item -LiteralPath $srcZip -Force }
        & git -c "safe.directory=$root" -C $root archive --format=zip "--prefix=JARVIS-$version-source/" -o $srcZip HEAD
        if ($LASTEXITCODE -ne 0) { throw 'git archive failed. The source ZIP was not made.' }
    } else {
        Write-Host 'No Git history here, so no source ZIP was made.' -ForegroundColor Yellow
    }
}

$sums = @()
foreach ($item in @(Get-ChildItem -LiteralPath $dist -File -Filter '*.zip')) {
    $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $sums += ($hash + '  ' + $item.Name)
}
Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Value $sums -Encoding ASCII
Write-Host ''
Write-Host ('Packaged in ' + $dist) -ForegroundColor Green
$sums | ForEach-Object { Write-Host $_ }
