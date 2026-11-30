# Starts JARVIS V3 in the background (tray orb). Uses the built JARVIS.exe, or the portable JARVIS.exe in this folder.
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
Start-Process -FilePath $exe -WorkingDirectory $root
Write-Host 'JARVIS V3 started. Look for the orb in the notification area (it may be under the ^ arrow).'
