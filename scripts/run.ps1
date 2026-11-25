# Starts JARVIS V3 in the background (tray orb). Build first with scripts\build.ps1.
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'src\Jarvis.App\bin\Release\net10.0\JARVIS.exe'
if (-not (Test-Path $exe)) {
    Write-Host 'JARVIS.exe is not built yet. Run: powershell -ExecutionPolicy Bypass -File scripts\build.ps1' -ForegroundColor Yellow
    exit 1
}
Start-Process -FilePath $exe -WorkingDirectory $root
Write-Host 'JARVIS V3 started. Look for the orb in the notification area (it may be under the ^ arrow).'
