# Pure helpers for scripts\setup.ps1 and the update script. No prompts, no installs and no downloads here,
# so every rule can be tested on any PowerShell (tests\setup\run-setup-tests.ps1).
# Written for Windows PowerShell 5.1 and PowerShell 7: no ?? operator, no ternary, no -AsHashtable.

function Get-HardwareTier {
    param([double]$RamGB, [double]$VramGB = 0)
    if ($RamGB -lt 12) {
        return [pscustomobject]@{
            Tier   = 'limited'
            Advice = 'This PC has less memory than JARVIS likes. It will run, but replies can be slow. Close other large apps while you use it.'
        }
    }
    if ($RamGB -lt 16 -and $VramGB -lt 8) {
        return [pscustomobject]@{
            Tier   = 'good'
            Advice = 'Good. The default model works well while other big apps are closed.'
        }
    }
    return [pscustomobject]@{
        Tier   = 'recommended'
        Advice = 'Recommended. There is enough memory for the default model and for games.'
    }
}

function Get-GraphicsNote {
    param([double]$VramGB = 0)
    if ($VramGB -le 0) {
        return 'No graphics memory found. The model will run on the processor, which is slower.'
    }
    if ($VramGB -lt 6) {
        return 'Little graphics memory. Part of the model runs on the processor, so replies are slower.'
    }
    return 'Graphics memory is enough for the model to run on the graphics card.'
}

function Test-SdkListHas10 {
    param([string[]]$SdkList)
    foreach ($line in $SdkList) {
        if ($line -match '^\s*10\.\d+\.\d+') { return $true }
    }
    return $false
}

function Test-OllamaModel {
    param([string]$ListOutput, [string]$Model)
    foreach ($line in ($ListOutput -split "`r?`n")) {
        if ($line -match '^\s*(\S+)') {
            $name = $Matches[1]
            if ($name -eq 'NAME') { continue }   # the column header line, not a model
            if ($name -eq $Model -or $name -eq ($Model + ':latest')) { return $true }
        }
    }
    return $false
}

function ConvertTo-Consent {
    param([string]$Answer, [bool]$Default)
    if ($null -eq $Answer) { return $Default }
    $a = $Answer.Trim().ToLowerInvariant()
    if ($a -eq 'y' -or $a -eq 'yes') { return $true }
    if ($a -eq 'n' -or $a -eq 'no') { return $false }
    return $Default
}

function Test-EnoughSpace {
    param([long]$FreeBytes, [double]$NeedGB)
    return ($FreeBytes -ge [long]($NeedGB * 1GB))
}

function Format-Size {
    param([long]$Bytes)
    if ($Bytes -ge 1GB) { return ('{0:0.0} GB' -f ($Bytes / 1GB)) }
    return ('{0:0} MB' -f ($Bytes / 1MB))
}

# The speech and voice files setup-speech.ps1 and setup-kokoro-wake.ps1 fetch, with their checked sizes (approximate).
function Get-SpeechDownloadNote {
    return 'Speech-to-text (whisper small.en, about 470 MB) and the voice and listening files (about 200 MB). Each file is checked against its SHA-256 before it is kept.'
}

# The files JARVIS hears and speaks with, and the script that fetches each one. Without a required one he can't hear
# or speak; the others (wake word, voiceprint, voice detector) he works without. Present: the file is on disk.
function Get-SoundParts {
    param([string]$Root)
    $parts = @(
        @('speech-to-text (whisper)', 'tools\whisper\whisper-server.exe', 'setup-speech.ps1', $true),
        @('speech-to-text model (small.en)', 'models\ggml-small.en.bin', 'setup-speech.ps1', $true),
        @('voice engine (sherpa-onnx)', 'tools\sherpa\sherpa-onnx-c-api.dll', 'setup-kokoro-wake.ps1', $true),
        @('voice (Kokoro)', 'models\kokoro\model.int8.onnx', 'setup-kokoro-wake.ps1', $true),
        @('wake word ("Jarvis")', 'models\kws\encoder-epoch-12-avg-2-chunk-16-left-64.int8.onnx', 'setup-kokoro-wake.ps1', $false),
        @('your voice only (voiceprint)', 'models\speaker\wespeaker_en_voxceleb_resnet34_LM.onnx', 'setup-kokoro-wake.ps1', $false),
        @('voice detector', 'models\vad\silero_vad.onnx', 'setup-kokoro-wake.ps1', $false)
    )
    foreach ($p in $parts) {
        [pscustomobject]@{
            Name     = $p[0]
            Path     = $p[1]
            Script   = $p[2]
            Required = $p[3]
            Present  = (Test-Path -LiteralPath (Join-Path $Root $p[1]))
        }
    }
}

# What is not on disk yet (an empty list when everything is there).
function Get-MissingSoundParts {
    param([string]$Root)
    return @(Get-SoundParts -Root $Root | Where-Object { -not $_.Present })
}

# The setup scripts to run for those parts, each once, in order.
function Get-SoundScripts {
    param($Missing)
    return @($Missing | ForEach-Object { $_.Script } | Select-Object -Unique)
}

# The voice and the wake word (sherpa-onnx) need the Microsoft Visual C++ 2015-2022 runtime. Without it the wake
# word silently doesn't start and only push-to-talk works (11 Dec, friends' PCs).
function Test-VcRuntime {
    param([string]$SystemDir)
    return ((Test-Path -LiteralPath (Join-Path $SystemDir 'msvcp140.dll')) -and (Test-Path -LiteralPath (Join-Path $SystemDir 'vcruntime140_1.dll')))
}

# Where Ollama keeps a downloaded model's manifest (no server needed to check): <models>\manifests\registry.ollama.ai\library\<name>\<tag>.
function Get-OllamaManifestPath {
    param([string]$ModelsDir, [string]$Model)
    $parts = $Model.Split(':')
    $tag = if ($parts.Count -gt 1) { $parts[1] } else { 'latest' }
    return (Join-Path $ModelsDir ('manifests\registry.ollama.ai\library\' + $parts[0] + '\' + $tag))
}

# What this PC still needs before JARVIS can work, in plain words (empty when it's all there). Only checks files:
# nothing is started, installed or downloaded here.
function Get-SetupGaps {
    param([string]$Root, [string]$SystemDir, [string]$OllamaExe, [string]$ModelsDir, [bool]$Built)
    $gaps = @()
    if (-not $Built) { $gaps += 'JARVIS itself (not built yet)' }
    if (-not $OllamaExe) { $gaps += 'Ollama (runs the AI model)' }
    elseif (-not (Test-Path -LiteralPath (Get-OllamaManifestPath -ModelsDir $ModelsDir -Model 'qwen3:8b'))) { $gaps += 'the AI model qwen3:8b' }
    if (-not (Test-VcRuntime -SystemDir $SystemDir)) { $gaps += 'the Microsoft Visual C++ runtime' }
    foreach ($part in (Get-MissingSoundParts -Root $Root)) { $gaps += $part.Name }
    return ,$gaps
}

function Get-InstalledPrerequisites {
    param([string[]]$SdkList, [string]$OllamaListOutput, [bool]$OllamaInstalled)
    [pscustomobject]@{
        DotNetSdk10 = (Test-SdkListHas10 -SdkList $SdkList)
        Ollama      = $OllamaInstalled
        Model       = (Test-OllamaModel -ListOutput $OllamaListOutput -Model 'qwen3:8b')
    }
}

# Moves the old SalemJarvis folder to JARVIS without losing anything and never overwrites a file.
# Same rules as LocalFolders.Migrate in the app: nothing to do when the old folder is missing;
# rename it when JARVIS does not exist yet; otherwise copy only the files JARVIS does not have
# and keep the old folder. Returns a message, or an empty string when there was nothing to do.
function Copy-MissingFiles {
    param([string]$From, [string]$To)
    $count = 0
    $prefix = $From.TrimEnd('\', '/').Length + 1
    foreach ($item in @(Get-ChildItem -LiteralPath $From -Recurse -Force -File)) {
        $target = Join-Path $To $item.FullName.Substring($prefix)
        if (Test-Path -LiteralPath $target) { continue }
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
        Copy-Item -LiteralPath $item.FullName -Destination $target
        $count++
    }
    return $count
}

function Move-LegacyFolder {
    param([string]$OldPath, [string]$NewPath)
    try {
        if (-not (Test-Path -LiteralPath $OldPath)) { return '' }
        if (-not (Test-Path -LiteralPath $NewPath)) {
            try {
                Move-Item -LiteralPath $OldPath -Destination $NewPath -ErrorAction Stop
                return 'Moved your JARVIS settings, models and tokens from the old SalemJarvis folder to JARVIS.'
            } catch {
                # The move failed (for example a file is open in another program). Copy instead, below.
            }
        }
        $copied = Copy-MissingFiles -From $OldPath -To $NewPath
        return ('Copied {0} missing file(s) from the old SalemJarvis folder to JARVIS. The old folder is kept.' -f $copied)
    } catch {
        return ('Could not move the old SalemJarvis folder: {0}. Nothing was deleted.' -f $_.Exception.Message)
    }
}

# A portable copy is a folder with JARVIS.exe and no source code (no Jarvis.slnx). Setup skips the SDK and the build there.
function Test-PortableCopy {
    param([string]$Root)
    return ((Test-Path -LiteralPath (Join-Path $Root 'JARVIS.exe')) -and (-not (Test-Path -LiteralPath (Join-Path $Root 'Jarvis.slnx'))))
}

# What JARVIS keeps about you, grouped for the uninstall questions. Default is the answer when you press Enter:
# true = remove, false = keep. Personal data is removed by default; settings and big downloads are kept.
function Get-UninstallPlan {
    param([string]$Root, [string]$LocalAppData)
    $data = Join-Path $Root 'data'
    $jarvisLocal = Join-Path $LocalAppData 'JARVIS'
    return @(
        [pscustomobject]@{ Short = 'your conversation history and memory'; Default = $true; Paths = @(
            (Join-Path $data 'history.jsonl'), (Join-Path $data 'memory.json'), (Join-Path $data 'memory-vectors.json'),
            (Join-Path $data 'learned.json'), (Join-Path $data 'routines.json'), (Join-Path $data 'timers.json'),
            (Join-Path $data 'last-folder.txt')) }
        [pscustomobject]@{ Short = 'your voice print, recordings and screenshots'; Default = $true; Paths = @(
            (Join-Path $data 'voiceprint.json'), (Join-Path $data 'recordings'), (Join-Path $data 'screenshots'), (Join-Path $data 'speech')) }
        [pscustomobject]@{ Short = 'the Google sign-in token'; Default = $true; Paths = @((Join-Path $data 'google-token.bin')) }
        [pscustomobject]@{ Short = 'the Brave tab-control token and extension copy'; Default = $true; Paths = @((Join-Path $jarvisLocal 'browser')) }
        [pscustomobject]@{ Short = 'the logs'; Default = $true; Paths = @((Join-Path $Root 'logs')) }
        [pscustomobject]@{ Short = 'the old SalemJarvis folder (from before the rename)'; Default = $true; Paths = @((Join-Path $LocalAppData 'SalemJarvis')) }
        [pscustomobject]@{ Short = 'your settings (name, microphone, voice)'; Default = $false; Paths = @((Join-Path $Root 'config\user-settings.json')) }
        [pscustomobject]@{ Short = 'the downloaded speech, voice and Piper files'; Default = $false; Paths = @((Join-Path $Root 'models'), (Join-Path $Root 'tools')) }
    )
}

# True when the path is one of the roots or inside one. Protected paths are never removable, even inside a root.
function Test-SafeToDelete {
    param([string]$Path, [string[]]$Roots, [string[]]$Protected = @())
    # Both sides use forward slashes so the same test works on any separator style.
    $full = ([IO.Path]::GetFullPath($Path) -replace '\\', '/').TrimEnd('/')
    foreach ($p in $Protected) {
        if ($full -eq (([IO.Path]::GetFullPath($p) -replace '\\', '/').TrimEnd('/'))) { return $false }
    }
    foreach ($r in $Roots) {
        $base = ([IO.Path]::GetFullPath($r) -replace '\\', '/').TrimEnd('/')
        if ($full -eq $base) { return $true }
        if ($full.StartsWith($base + '/', [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}
