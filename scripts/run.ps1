# Starts JARVIS V3 in the background (tray orb). Uses the built JARVIS.exe, or the portable JARVIS.exe in this folder.
# Before that, if the speech and voice files aren't all here (built without Setup JARVIS.cmd, or a setup that stopped
# halfway), it asks once whether to download them. -NoSoundCheck skips that (setup.ps1 has just asked).
param([switch]$NoSoundCheck)
$root = Split-Path -Parent $PSScriptRoot
$built = Join-Path $root 'src\Jarvis.App\bin\Release\net10.0\JARVIS.exe'
$portableExe = Join-Path $root 'JARVIS.exe'
$exe = $null
if (Test-Path -LiteralPath $built) { $exe = $built } elseif (Test-Path -LiteralPath $portableExe) { $exe = $portableExe }
if (-not $exe) {
    Write-Host 'JARVIS.exe is not built yet. Run: powershell -ExecutionPolicy Bypass -File scripts\build.ps1' -ForegroundColor Yellow
    exit 1
}
$exe = [string]$exe
if (-not $NoSoundCheck) {
    . (Join-Path $PSScriptRoot 'lib\Setup.Lib.ps1')
    . (Join-Path $PSScriptRoot 'lib\Install-Sound.ps1')
    $missing = Get-MissingSoundParts -Root $root
    if ($missing.Count -gt 0) {
        Write-Host ('JARVIS is missing: ' + (($missing | ForEach-Object { $_.Name }) -join ', ') + '.') -ForegroundColor Yellow
        Write-Host (Get-SpeechDownloadNote)
        $answer = Read-Host 'Download them now? [Y/n]'
        if (ConvertTo-Consent -Answer $answer -Default $true) {
            foreach ($problem in (Install-SoundParts -Root $root -Missing $missing)) { Write-Host $problem -ForegroundColor Yellow }
            $still = Get-MissingSoundParts -Root $root
            if ($still.Count -gt 0) { Write-Host ('Still missing: ' + (($still | ForEach-Object { $_.Name }) -join ', ') + '. Run Setup JARVIS.cmd again later.') -ForegroundColor Yellow }
        } else {
            Write-Host 'Skipped. Run Setup JARVIS.cmd later to add them.'
        }
    }
}
Start-Process -FilePath $exe -WorkingDirectory $root
Write-Host 'JARVIS V3 started. Look for the orb in the notification area (it may be under the ^ arrow).'
