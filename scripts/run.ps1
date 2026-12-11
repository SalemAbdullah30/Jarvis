# Starts JARVIS (the tray orb, and the HUD window so you can see him). Uses the built JARVIS.exe, or the portable
# JARVIS.exe in this folder. First it checks this PC has everything JARVIS needs (Ollama and its model, the Visual C++
# runtime, the speech and voice files, and for the source copy JARVIS built); if not, it asks once and runs the setup
# (11 Dec: friends who skipped or half-finished setup had no voice, no model and no wake word).
# -NoSetupCheck skips that (setup.ps1 has just done it).
param([switch]$NoSetupCheck, [switch]$NoSoundCheck)
$root = Split-Path -Parent $PSScriptRoot
$built = Join-Path $root 'src\Jarvis.App\bin\Release\net10.0\JARVIS.exe'
$portableExe = Join-Path $root 'JARVIS.exe'

if (-not ($NoSetupCheck -or $NoSoundCheck)) {
    . (Join-Path $PSScriptRoot 'lib\Setup.Lib.ps1')
    $ollamaExe = $null
    $cmd = Get-Command ollama -ErrorAction SilentlyContinue
    if ($cmd) { $ollamaExe = $cmd.Source }
    elseif (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Programs\Ollama\ollama.exe')) { $ollamaExe = Join-Path $env:LOCALAPPDATA 'Programs\Ollama\ollama.exe' }
    $modelsDir = if ($env:OLLAMA_MODELS) { $env:OLLAMA_MODELS } else { Join-Path $env:USERPROFILE '.ollama\models' }
    $isBuilt = (Test-Path -LiteralPath $built) -or (Test-Path -LiteralPath $portableExe)
    $gaps = Get-SetupGaps -Root $root -SystemDir (Join-Path $env:WINDIR 'System32') -OllamaExe $ollamaExe -ModelsDir $modelsDir -Built $isBuilt
    if ($gaps.Count -gt 0) {
        Write-Host ''
        Write-Host 'JARVIS is not fully set up on this PC yet. Missing:' -ForegroundColor Yellow
        foreach ($gap in $gaps) { Write-Host ('  - ' + $gap) -ForegroundColor Yellow }
        $answer = Read-Host 'Finish the setup now? [Y/n]'
        if (ConvertTo-Consent -Answer $answer -Default $true) {
            & (Join-Path $PSScriptRoot 'setup.ps1') -NoLaunch
        } else {
            Write-Host 'Skipped. JARVIS may not hear, speak or answer until it is done (double-click Setup JARVIS.cmd).'
        }
    }
}

$exe = $null
if (Test-Path -LiteralPath $built) { $exe = $built } elseif (Test-Path -LiteralPath $portableExe) { $exe = $portableExe }
if (-not $exe) {
    Write-Host 'JARVIS is not built yet. Double-click Setup JARVIS.cmd (it builds it).' -ForegroundColor Yellow
    exit 1
}
Start-Process -FilePath ([string]$exe) -ArgumentList '--hud' -WorkingDirectory $root
Write-Host 'JARVIS started. His window (the HUD) opens in a moment; when you close it he keeps running in the tray,'
Write-Host 'near the clock (click the ^ arrow if you do not see him).'
