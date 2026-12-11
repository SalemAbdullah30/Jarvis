# One-time setup for the Kokoro "Fable" voice and the "Jarvis" wake word (sherpa-onnx, CPU only).
# Skips anything already installed. Downloads come from the sherpa-onnx GitHub releases; the two
# with published checksums are kept only if their SHA-256 matches.
#   tools\sherpa    sherpa-onnx v2.0.3 DLLs (about 22 MB)
#   models\kokoro   kokoro-int8-multi-lang-v1_0, English parts only (about 145 MB)
#   models\kws      keyword spotter, gigaspeech 3.3M int8 (about 5 MB)
#   models\speaker  voice recognition for "your voice only" (about 26 MB)
#   models\vad      Silero voice detector: a turn ends when you stop talking (about 2 MB)
#   powershell -ExecutionPolicy Bypass -File scripts\setup-kokoro-wake.ps1
#   add -Full for the full-precision Kokoro model (clearer voice, about 350 MB download, kept only at its exact size)
param([switch]$Full)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root 'tools\_download'
$base = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'

function Get-Sha256($path) { (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant() }

function Get-Archive($url, $name, $expected) {
    New-Item -ItemType Directory -Force $work | Out-Null
    $file = Join-Path $work $name
    if (-not (Test-Path $file)) {
        Write-Host "Downloading $name ..."
        & curl.exe --fail --location --progress-bar --output "$file.download" $url
        if ($LASTEXITCODE -ne 0) { throw "Download failed: $url" }
        Move-Item "$file.download" $file -Force
    }
    if ($expected -and (Get-Sha256 $file) -ne $expected) { Remove-Item $file -Force; throw "$name failed its checksum. Nothing was kept." }
    Write-Host "Unpacking $name ..."
    & tar.exe -xjf $file -C $work
    if ($LASTEXITCODE -ne 0) { throw "Couldn't unpack $name." }
    return $work
}

# sherpa-onnx DLLs
$sherpa = Join-Path $root 'tools\sherpa'
if (-not (Test-Path (Join-Path $sherpa 'sherpa-onnx-c-api.dll'))) {
    $dir = Get-Archive "$base/v2.0.3/sherpa-onnx-v2.0.3-win-x64-shared-MD-Release.tar.bz2" 'sherpa.tar.bz2' 'dd1eea0b1f88733aefebd8397412b7f17d00fa1d44140f4c69d11f060c0156d5'
    New-Item -ItemType Directory -Force $sherpa | Out-Null
    $lib = Join-Path $dir 'sherpa-onnx-v2.0.3-win-x64-shared-MD-Release\lib'
    foreach ($f in 'sherpa-onnx-c-api.dll', 'onnxruntime.dll', 'onnxruntime_providers_shared.dll') { Copy-Item (Join-Path $lib $f) $sherpa -Force }
}
Write-Host 'sherpa-onnx: ready.' -ForegroundColor Green

# Kokoro voice
$kokoro = Join-Path $root 'models\kokoro'
if (-not (Test-Path (Join-Path $kokoro 'model.int8.onnx'))) {
    $dir = Get-Archive "$base/tts-models/kokoro-int8-multi-lang-v1_0.tar.bz2" 'kokoro.tar.bz2' '72c347230107ef8a31098ec4d468a605244beef5f1ed00db97efa13518800653'
    New-Item -ItemType Directory -Force $kokoro | Out-Null
    $src = Join-Path $dir 'kokoro-int8-multi-lang-v1_0'
    foreach ($f in 'model.int8.onnx', 'voices.bin', 'tokens.txt', 'lexicon-gb-en.txt', 'LICENSE', 'README.md') { Copy-Item (Join-Path $src $f) $kokoro -Force }
    # Words the British list lacks, from the American list (so Kokoro skips fewer words).
    $gb = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($line in [IO.File]::ReadLines((Join-Path $src 'lexicon-gb-en.txt'))) { [void]$gb.Add($line.Split(' ')[0]) }
    $extra = [IO.File]::ReadLines((Join-Path $src 'lexicon-us-en.txt')) | Where-Object { -not $gb.Contains($_.Split(' ')[0]) }
    [IO.File]::WriteAllLines((Join-Path $kokoro 'lexicon-us-extra.txt'), [string[]]$extra, (New-Object Text.UTF8Encoding $false))
}
Write-Host 'Kokoro voice: ready (bm_fable).' -ForegroundColor Green

# Optional: the full-precision Kokoro model. JARVIS uses models\kokoro\model.onnx whenever it's there.
if ($Full -and -not (Test-Path (Join-Path $kokoro 'model.onnx'))) {
    New-Item -ItemType Directory -Force $work | Out-Null
    $file = Join-Path $work 'kokoro-full.tar.bz2'
    if (-not (Test-Path $file)) {
        Write-Host 'Downloading kokoro-multi-lang-v1_0 (about 350 MB) ...'
        & curl.exe --fail --location --progress-bar --output "$file.download" "$base/tts-models/kokoro-multi-lang-v1_0.tar.bz2"
        if ($LASTEXITCODE -ne 0) { throw 'Download failed: kokoro-multi-lang-v1_0' }
        Move-Item "$file.download" $file -Force
    }
    if ((Get-Item $file).Length -ne 349886476) { Remove-Item $file -Force; throw 'kokoro-multi-lang-v1_0 is not the expected size. Nothing was kept.' }
    if ((Get-Sha256 $file) -ne '60703707bc05ccd48d60e1eb723f38b07d6e474795a0b6a588d7220400e0f7a4') { Remove-Item $file -Force; throw 'kokoro-multi-lang-v1_0 failed its checksum. Nothing was kept.' }
    & tar.exe -xjf $file -C $work 'kokoro-multi-lang-v1_0/model.onnx'
    if ($LASTEXITCODE -ne 0) { throw "Couldn't unpack the full Kokoro model." }
    Move-Item (Join-Path $work 'kokoro-multi-lang-v1_0\model.onnx') (Join-Path $kokoro 'model.onnx') -Force
    Write-Host 'Kokoro full model: ready. Restart JARVIS to use it.' -ForegroundColor Green
}

# The wake word, voiceprint and voice detector are extras: one that fails is reported, and the others still come.
$extrasFailed = @()

# Wake word
try {
    $kws = Join-Path $root 'models\kws'
    if (-not (Test-Path (Join-Path $kws 'encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx'))) {
        $dir = Get-Archive "$base/kws-models/sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01.tar.bz2" 'kws.tar.bz2' 'f170013b4716e41b62b9bfd809687c207cef798ef9bc6534d524e17af9b6561a'
        New-Item -ItemType Directory -Force $kws | Out-Null
        $src = Join-Path $dir 'sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01'
        foreach ($f in 'encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx', 'decoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx',
                       'joiner-epoch-12-avg-2-chunk-16-left-64.int8.onnx', 'tokens.txt', 'README.md') { Copy-Item (Join-Path $src $f) $kws -Force }
    }
    Write-Host 'Wake word: ready ("Jarvis").' -ForegroundColor Green
} catch {
    Write-Host ('Not set up: the wake word. ' + $_.Exception.Message) -ForegroundColor Yellow
    $extrasFailed += $_.Exception.Message
}

# "Your voice only": speaker embeddings (wespeaker ResNet34, about 26 MB)
try {
    $speaker = Join-Path $root 'models\speaker'
    $speakerFile = Join-Path $speaker 'wespeaker_en_voxceleb_resnet34_LM.onnx'
    $speakerSha = 'e9848563da86f263117134dfd7ad63c92355b37de492b55e325400c9d9c39012'
    if (-not ((Test-Path $speakerFile) -and (Get-Sha256 $speakerFile) -eq $speakerSha)) {
        New-Item -ItemType Directory -Force $speaker | Out-Null
        Write-Host 'Downloading the voice recognition model ...'
        & curl.exe --fail --location --progress-bar --output "$speakerFile.download" "$base/speaker-recongition-models/wespeaker_en_voxceleb_resnet34_LM.onnx"
        if ($LASTEXITCODE -ne 0) { throw 'Download failed: voice recognition model' }
        # Since Dec 2026 sherpa-onnx serves the same file with one setting added at the end ("feature_normalize_type",
        # 39 bytes). The first 26,530,550 bytes are the file checked above, so the newer download is cut back to them
        # and then has to match $speakerSha exactly, like before.
        if ((Get-Sha256 "$speakerFile.download") -eq 'ce2c5db3fb2c438f1d58de35577c951bc27ea0d41ef74968de4a480a1a59e39b') {
            $fs = [IO.File]::Open("$speakerFile.download", 'Open', 'ReadWrite')
            try { $fs.SetLength(26530550) } finally { $fs.Close() }
        }
        if ((Get-Sha256 "$speakerFile.download") -ne $speakerSha) { Remove-Item "$speakerFile.download" -Force; throw 'The voice recognition model failed its checksum. Nothing was kept.' }
        Move-Item "$speakerFile.download" $speakerFile -Force
    }
    Write-Host 'Your voice only: model ready (record your voice in HUD > Settings > Voice check).' -ForegroundColor Green
} catch {
    Write-Host ('Not set up: the voice recognition model. ' + $_.Exception.Message) -ForegroundColor Yellow
    $extrasFailed += $_.Exception.Message
}

# Voice detector (Silero VAD): tells speech from noise, so turns end when you stop talking
try {
    $vad = Join-Path $root 'models\vad'
    $vadFile = Join-Path $vad 'silero_vad.onnx'
    $vadSha = '9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6'
    if (-not ((Test-Path $vadFile) -and (Get-Sha256 $vadFile) -eq $vadSha)) {
        New-Item -ItemType Directory -Force $vad | Out-Null
        Write-Host 'Downloading the voice detector ...'
        & curl.exe --fail --location --progress-bar --output "$vadFile.download" "$base/asr-models/silero_vad.onnx"
        if ($LASTEXITCODE -ne 0) { throw 'Download failed: voice detector' }
        if ((Get-Sha256 "$vadFile.download") -ne $vadSha) { Remove-Item "$vadFile.download" -Force; throw 'The voice detector failed its checksum. Nothing was kept.' }
        Move-Item "$vadFile.download" $vadFile -Force
    }
    Write-Host 'Voice detector: ready.' -ForegroundColor Green
} catch {
    Write-Host ('Not set up: the voice detector. ' + $_.Exception.Message) -ForegroundColor Yellow
    $extrasFailed += $_.Exception.Message
}

if (Test-Path $work) { Remove-Item $work -Recurse -Force }

# sherpa-onnx needs the Microsoft Visual C++ 2015-2022 runtime (most PCs with games already have it).
$sys = Join-Path $env:WINDIR 'System32'
if (-not ((Test-Path (Join-Path $sys 'msvcp140.dll')) -and (Test-Path (Join-Path $sys 'vcruntime140_1.dll')))) {
    Write-Host 'The Microsoft Visual C++ runtime looks missing. Install "VC_redist.x64.exe" from https://aka.ms/vs/17/release/vc_redist.x64.exe' -ForegroundColor Yellow
} else {
    Write-Host 'Visual C++ runtime: present.' -ForegroundColor Green
}
if ($extrasFailed.Count -gt 0) { throw ('Not everything was set up: ' + ($extrasFailed -join ' ')) }
Write-Host 'Done. Restart JARVIS (tray > Restart JARVIS).'
