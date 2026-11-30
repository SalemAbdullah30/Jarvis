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

function Get-InstalledPrerequisites {
    param([string[]]$SdkList, [string]$OllamaListOutput, [bool]$OllamaInstalled)
    [pscustomobject]@{
        DotNetSdk10 = (Test-SdkListHas10 -SdkList $SdkList)
        Ollama      = $OllamaInstalled
        Model       = (Test-OllamaModel -ListOutput $OllamaListOutput -Model 'qwen3:8b')
    }
}
