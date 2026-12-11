#requires -Version 5.1
<#
.SYNOPSIS
    Beginner setup for JARVIS V3: checks this PC, asks before every install or download, then builds and starts JARVIS.
.DESCRIPTION
    Nothing is installed or downloaded without your yes. Each step says what it does and how big it is.
    Safe to run again: it skips what is already in place. Your settings (config\user-settings.json),
    downloaded models, tools, data and logs are never touched.
    The portable copy (JARVIS.exe, no source code) skips the .NET SDK and the build.
    Usage:  powershell -ExecutionPolicy Bypass -File scripts\setup.ps1
            (or double-click "Setup JARVIS.cmd" in the JARVIS folder)
    -CheckOnly   show this PC's specs and what is already installed, then stop. Changes nothing.
    -NoLaunch    build and finish setup without starting JARVIS.
#>
param([switch]$CheckOnly, [switch]$NoLaunch)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
. (Join-Path $PSScriptRoot 'lib\Setup.Lib.ps1')
. (Join-Path $PSScriptRoot 'lib\Install-Sound.ps1')
$portable = Test-PortableCopy -Root $root

$logDir = Join-Path $root 'logs'
New-Item -ItemType Directory -Force $logDir | Out-Null
$logFile = Join-Path $logDir ('setup-' + (Get-Date -Format 'yyyy-MM-dd') + '.log')

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host ('== ' + $text) -ForegroundColor Cyan
    Add-Content -Path $logFile -Value ((Get-Date -Format 'HH:mm:ss') + '  ' + $text) -Encoding UTF8
}
function Write-Info([string]$text) {
    Write-Host ('   ' + $text)
    Add-Content -Path $logFile -Value ((Get-Date -Format 'HH:mm:ss') + '     ' + $text) -Encoding UTF8
}
function Write-Problem([string]$text) {
    Write-Host ('   ' + $text) -ForegroundColor Yellow
    Add-Content -Path $logFile -Value ((Get-Date -Format 'HH:mm:ss') + '   ! ' + $text) -Encoding UTF8
}
function Ask([string]$question, [bool]$default) {
    if ($script:allYes) {
        Add-Content -Path $logFile -Value ((Get-Date -Format 'HH:mm:ss') + '     asked: ' + $question + ' -> ' + $(if ($default) { 'yes' } else { 'no' }) + ' (install everything)') -Encoding UTF8
        if (-not $default) { Write-Info ('Skipped (optional): ' + $question) }
        return $default
    }
    $hint = if ($default) { '[Y/n]' } else { '[y/N]' }
    $answer = Read-Host ('   ' + $question + ' ' + $hint)
    $yes = ConvertTo-Consent -Answer $answer -Default $default
    Add-Content -Path $logFile -Value ((Get-Date -Format 'HH:mm:ss') + '     asked: ' + $question + ' -> ' + $(if ($yes) { 'yes' } else { 'no' })) -Encoding UTF8
    return $yes
}
function Test-Command([string]$name) { [bool](Get-Command $name -ErrorAction SilentlyContinue) }

function Get-OllamaExe {
    $cmd = Get-Command ollama -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $local = Join-Path $env:LOCALAPPDATA 'Programs\Ollama\ollama.exe'
    if (Test-Path $local) { return $local }
    return $null
}

function Get-OllamaList([string]$exe) {
    if (-not $exe) { return '' }
    $out = & $exe list 2>$null
    if ($LASTEXITCODE -ne 0) { return '' }
    return (($out | ForEach-Object { "$_" }) -join "`n")
}

function Test-OllamaServer {
    try {
        $null = Invoke-RestMethod -Uri 'http://127.0.0.1:11434/api/version' -TimeoutSec 4
        return $true
    } catch { return $false }
}

function Install-WithWinget([string]$id, [string]$label) {
    if (-not (Test-Command 'winget')) {
        Write-Problem 'winget (the Windows package manager) is not on this PC.'
        Write-Info 'Install "App Installer" from the Microsoft Store (https://aka.ms/getwinget), then run setup again.'
        return $false
    }
    Write-Info ('Installing ' + $label + ' with winget. Windows may ask for permission (click Yes).')
    & winget install --id $id --exact --source winget --accept-package-agreements --accept-source-agreements
    return ($LASTEXITCODE -eq 0)
}

function Test-FreeSpaceHere([double]$needGB) {
    $drive = (Get-Item $root).PSDrive
    $free = (Get-PSDrive -Name $drive.Name).Free
    if (Test-EnoughSpace -FreeBytes $free -NeedGB $needGB) { return $true }
    Write-Problem ('Not enough free space here: about ' + $needGB + ' GB needed, ' + (Format-Size $free) + ' free.')
    return $false
}

# ---------------------------------------------------------------- 1. this PC
Write-Step 'Checking this PC'
if (-not [Environment]::Is64BitOperatingSystem) {
    Write-Problem 'JARVIS needs 64-bit Windows 10 or 11.'
    exit 1
}
$os = Get-CimInstance Win32_OperatingSystem
Write-Info ('Windows: ' + $os.Caption)
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
$threads = [int]$cpu.NumberOfLogicalProcessors
Write-Info ('Processor: ' + ($cpu.Name.Trim()) + ' (' + $threads + ' threads)')
$ramGB = [math]::Round(([double](Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory) / 1GB, 1)
Write-Info ('Memory: ' + $ramGB + ' GB')
$vramGB = 0
$gpuName = 'none found'
try {
    $gpu = Get-CimInstance Win32_VideoController | Where-Object { $_.Name -notmatch 'Basic|Remote' } | Select-Object -First 1
    if ($gpu) { $gpuName = $gpu.Name.Trim() }
} catch { }
$nvidia = Get-Command nvidia-smi -ErrorAction SilentlyContinue
if ($nvidia) {
    try {
        $mib = (& nvidia-smi --query-gpu=memory.total --format=csv,noheader,nounits 2>$null | Select-Object -First 1)
        if ($mib) { $vramGB = [math]::Round([double]$mib / 1024, 1) }
    } catch { }
}
Write-Info ('Graphics: ' + $gpuName + $(if ($vramGB -gt 0) { ' (' + $vramGB + ' GB memory)' } else { '' }))
$tier = Get-HardwareTier -RamGB $ramGB -VramGB $vramGB
Write-Info $tier.Advice
Write-Info (Get-GraphicsNote -VramGB $vramGB)

# ---------------------------------------------------------------- 2. what is already installed
$sdkList = if (Test-Command 'dotnet') { @(& dotnet --list-sdks 2>$null) } else { @() }
$ollamaExe = Get-OllamaExe
$ollamaList = Get-OllamaList -exe $ollamaExe
$have = Get-InstalledPrerequisites -SdkList $sdkList -OllamaListOutput $ollamaList -OllamaInstalled ([bool]$ollamaExe)
Write-Step 'What is already installed'
Write-Info ('.NET 10 SDK: ' + $(if ($portable) { 'not needed (portable copy)' } elseif ($have.DotNetSdk10) { 'yes' } else { 'no' }))
Write-Info ('Ollama (local AI server): ' + $(if ($have.Ollama) { 'yes' } else { 'no' }))
Write-Info ('Model qwen3:8b: ' + $(if ($have.Model) { 'yes' } else { 'no' }))
$soundNow = @(Get-SoundParts -Root $root)
Write-Info ('Speech and voice files: ' + $(if (@($soundNow | Where-Object { -not $_.Present }).Count -eq 0) { 'yes' } else { ('{0} of {1} here' -f @($soundNow | Where-Object { $_.Present }).Count, $soundNow.Count) }))
Write-Info ('Vision model qwen3-vl:8b (optional): ' + $(if (Test-OllamaModel -ListOutput $ollamaList -Model 'qwen3-vl:8b') { 'yes' } else { 'no' }))

if ($CheckOnly) {
    Write-Host ''
    Write-Host 'Check only: nothing was installed or downloaded.' -ForegroundColor Green
    exit 0
}

# One question for everything JARVIS needs (11 Dec: friends found a question per step too much). A yes here answers
# the needed steps; the optional extras (vision model, Brave extension) are skipped and can be added later.
$script:allYes = $false
Write-Step 'Install'
Write-Info 'JARVIS needs: Ollama and its AI model qwen3:8b (about 5 GB), the speech and voice files (about 700 MB),'
Write-Info 'the Microsoft Visual C++ runtime if it is missing, and the .NET SDK when this is the source copy.'
$script:allYes = Ask 'Install everything JARVIS needs now, without asking again for each one?' $true

# ---------------------------------------------------------------- 3. .NET 10 SDK (builds JARVIS)
if ($portable) {
    Write-Step 'Build tools'
    Write-Info 'Not needed: the portable JARVIS is already built.'
} else {
    Write-Step '.NET 10 SDK (needed to build JARVIS)'
    if ($have.DotNetSdk10) {
        Write-Info 'Already installed.'
    } else {
        Write-Info 'JARVIS is built on this PC, so it needs the .NET 10 SDK (about 250 MB).'
        if (Ask 'Install the .NET 10 SDK with winget now?' $true) {
            if (-not (Install-WithWinget 'Microsoft.DotNet.SDK.10' '.NET 10 SDK')) { Write-Problem 'The .NET 10 SDK did not install. Run setup again after fixing it.'; exit 1 }
            $sdkList = @(& dotnet --list-sdks 2>$null)
            if (-not (Test-SdkListHas10 -SdkList $sdkList)) { Write-Problem 'Open a new PowerShell window and run setup again (the new install needs a new window).'; exit 1 }
        } else {
            Write-Problem 'Setup stopped: JARVIS cannot be built without the .NET 10 SDK.'
            exit 1
        }
    }
}

# ---------------------------------------------------------------- 4. Ollama (runs the AI model)
Write-Step 'Ollama (runs the AI model on this PC)'
if (-not $ollamaExe) {
    Write-Info 'Ollama is a free local AI server. JARVIS talks to it on this PC only (127.0.0.1).'
    if (Ask 'Install Ollama now?' $true) {
        if (-not (Install-WithWinget 'Ollama.Ollama' 'Ollama')) {
            # No winget (or it failed): Ollama's own Windows installer, from ollama.com, run with its normal window.
            Write-Info 'Getting the installer from ollama.com instead (about 1 GB). Click through it when it opens.'
            $installer = Join-Path $env:TEMP 'OllamaSetup.exe'
            & curl.exe --fail --location --progress-bar --output $installer 'https://ollama.com/download/OllamaSetup.exe'
            if ($LASTEXITCODE -eq 0) { Start-Process -FilePath $installer -Wait }
            Remove-Item -LiteralPath $installer -Force -ErrorAction SilentlyContinue
        }
        $ollamaExe = Get-OllamaExe
        if (-not $ollamaExe) { Write-Problem 'Ollama did not install. Install it from https://ollama.com/download, then run setup again.'; exit 1 }
    } else {
        Write-Problem 'Setup stopped: JARVIS needs Ollama to answer.'
        exit 1
    }
} else {
    Write-Info 'Already installed.'
}

Write-Info 'Ollama must be running. Open "Ollama" from the Start menu if it is not.'
# Started here when it isn't running (it is right after winget installs it on most PCs, not all).
if (-not (Test-OllamaServer) -and $ollamaExe) {
    $ollamaApp = Join-Path (Split-Path -Parent $ollamaExe) 'ollama app.exe'
    try {
        if (Test-Path -LiteralPath $ollamaApp) { Start-Process -FilePath $ollamaApp } else { Start-Process -FilePath $ollamaExe -ArgumentList 'serve' -WindowStyle Hidden }
        for ($wait = 0; $wait -lt 15 -and -not (Test-OllamaServer); $wait++) { Start-Sleep -Seconds 1 }
    } catch { }
}
$tries = 0
while (-not (Test-OllamaServer) -and $tries -lt 3) {
    $tries++
    Read-Host '   Start Ollama, then press Enter here' | Out-Null
}
if (-not (Test-OllamaServer)) { Write-Problem 'Ollama is not answering on 127.0.0.1:11434. Start it and run setup again.'; exit 1 }
Write-Info 'Ollama is running.'

# ---------------------------------------------------------------- 5. AI model (needed to answer)
Write-Step 'AI model: qwen3:8b (the default model)'
$ollamaList = Get-OllamaList -exe $ollamaExe
if (Test-OllamaModel -ListOutput $ollamaList -Model 'qwen3:8b') {
    Write-Info 'Already downloaded.'
} else {
    Write-Info 'This is the model JARVIS answers with. It is a large download (roughly 5 GB, shown by Ollama while it runs).'
    if (Ask 'Download qwen3:8b now?' $true) {
        if (-not (Test-FreeSpaceHere 8)) { exit 1 }
        & $ollamaExe pull 'qwen3:8b'
        if ($LASTEXITCODE -ne 0) { Write-Problem 'The download did not finish. Check your connection and run setup again.'; exit 1 }
    } else {
        Write-Problem 'Setup stopped: JARVIS needs this model to answer.'
        exit 1
    }
}

# ---------------------------------------------------------------- 6. optional vision model
Write-Step 'Optional: vision model qwen3-vl:8b ("what is on my screen")'
Write-Info 'Only needed if you want JARVIS to look at your screen or point at buttons. It is a large download (roughly 6 GB).'
Write-Info 'JARVIS never downloads it by itself. Skip this now and you can add it later with: ollama pull qwen3-vl:8b'
if (Test-OllamaModel -ListOutput (Get-OllamaList -exe $ollamaExe) -Model 'qwen3-vl:8b') {
    Write-Info 'Already downloaded.'
} elseif (Ask 'Download the vision model now?' $false) {
    if (Test-FreeSpaceHere 9) { & $ollamaExe pull 'qwen3-vl:8b'; if ($LASTEXITCODE -ne 0) { Write-Problem 'The vision model did not download. JARVIS works without it.' } }
} else {
    Write-Info 'Skipped. JARVIS works without it; screen questions will say the vision model is missing.'
}

# ---------------------------------------------------------------- 7. speech and voice files
# Every part is checked, not just two of them: a run that stopped halfway (11 Dec: the voiceprint failed its checksum)
# used to count as "already downloaded", so the wake word, voiceprint and voice detector never came.
Write-Step 'Speech and voice files'
Write-Info (Get-SpeechDownloadNote)
$missingSound = Get-MissingSoundParts -Root $root
if ($missingSound.Count -eq 0) {
    Write-Info 'Already downloaded.'
} else {
    Write-Info ('Not here yet: ' + (($missingSound | ForEach-Object { $_.Name }) -join ', ') + '.')
    if (Ask 'Download the speech and voice files now?' $true) {
        if (-not (Test-FreeSpaceHere 2)) { exit 1 }
        $soundProblems = Install-SoundParts -Root $root -Missing $missingSound
        foreach ($problem in $soundProblems) { Write-Problem $problem }
        $stillMissing = Get-MissingSoundParts -Root $root
        $stillRequired = @($stillMissing | Where-Object { $_.Required })
        if ($stillRequired.Count -gt 0) {
            Write-Problem ('JARVIS cannot hear or speak without: ' + (($stillRequired | ForEach-Object { $_.Name }) -join ', ') + '. Check the internet connection and run setup again.')
            exit 1
        }
        if ($stillMissing.Count -gt 0) {
            Write-Problem ('Still missing (JARVIS works without these): ' + (($stillMissing | ForEach-Object { $_.Name }) -join ', ') + '. Run setup again later to add them.')
        } else {
            Write-Info 'Speech and voice files: all here.'
        }
    } elseif (@($missingSound | Where-Object { $_.Required }).Count -gt 0) {
        Write-Problem 'Setup stopped: JARVIS needs these files to hear and speak.'
        exit 1
    } else {
        Write-Info 'Skipped. JARVIS works without them; run setup again to add them.'
    }
}

# The voice and the wake word need the Visual C++ runtime; without it "Jarvis" silently never works.
if (-not (Test-VcRuntime -SystemDir (Join-Path $env:WINDIR 'System32'))) {
    Write-Step 'Microsoft Visual C++ runtime (the voice and the "Jarvis" wake word need it)'
    Write-Info 'A free Microsoft download (about 25 MB). Most PCs with games already have it; this one does not.'
    if (Ask 'Install it with winget now?' $true) {
        if (-not (Install-WithWinget 'Microsoft.VCRedist.2015+.x64' 'Visual C++ runtime')) {
            Write-Problem 'It did not install. Get it from https://aka.ms/vs/17/release/vc_redist.x64.exe, then restart JARVIS.'
        }
    } else {
        Write-Problem 'Skipped. Until it is installed, only push-to-talk works and JARVIS may not speak.'
    }
}

# ---------------------------------------------------------------- 8. optional Brave tab control
Write-Step 'Optional: Brave tab control'
Write-Info 'Lets JARVIS open, switch and read tabs in Brave through a small extension. It only talks to JARVIS on this PC.'
if (Ask 'Set up the Brave extension now? (needs Brave)' $false) {
    try { & (Join-Path $PSScriptRoot 'setup-browser.ps1') } catch { Write-Problem ('The Brave extension was not set up: ' + $_.Exception.Message) }
} else {
    Write-Info 'Skipped. You can set it up later with scripts\setup-browser.ps1.'
}

# ---------------------------------------------------------------- 9. build (runs the tests too)
if ($portable) {
    Write-Step 'Build'
    Write-Info 'Not needed in the portable copy.'
} else {
    Write-Step 'Building JARVIS (and running its tests)'
    $global:LASTEXITCODE = 0
    try { & (Join-Path $PSScriptRoot 'build.ps1') } catch { Write-Problem $_.Exception.Message; $global:LASTEXITCODE = 1 }
    if ($LASTEXITCODE -ne 0) {
        Write-Problem 'The build did not pass. Send the log file to the person helping you (see docs\BUG_REPORTS.md).'
        Write-Info $logFile
        exit 1
    }
}

# ---------------------------------------------------------------- 10. start
Write-Step 'Done'
Write-Info ('Setup log: ' + $logFile)
if ($NoLaunch) {
    Write-Info 'Start JARVIS later with scripts\run.ps1 (or "Start JARVIS.cmd" in the portable version).'
    exit 0
}
try { & (Join-Path $PSScriptRoot 'run.ps1') -NoSetupCheck } catch { Write-Problem ('JARVIS did not start: ' + $_.Exception.Message); exit 1 }
Write-Host ''
Write-Host 'JARVIS is starting. Click the orb in the notification area (it may be under the ^ arrow).' -ForegroundColor Green
Write-Host 'The first screen asks for your name, microphone, voice and talk button. You can skip it and change these later.'
exit 0
