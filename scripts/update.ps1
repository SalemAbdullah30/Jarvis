# Updates JARVIS: waits for JARVIS to close, pulls the latest code from GitHub (only as a fast-forward),
# builds it in Release and starts JARVIS again. JARVIS starts this itself from Settings > Updates, or when
# the owner says "update yourself". The log is logs\update-<date>.log.
param([int]$WaitPid = 0, [switch]$Pull)
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $root 'logs'
New-Item -ItemType Directory -Force $logDir | Out-Null
$log = Join-Path $logDir ('update-' + (Get-Date -Format 'yyyy-MM-dd') + '.log')
function Write-UpdateLog([string]$text) {
    Add-Content -Path $log -Value ((Get-Date -Format 'HH:mm:ss') + '  ' + $text) -Encoding UTF8
}

Write-UpdateLog ('Update started (pull: ' + [bool]$Pull + ').')
if ($WaitPid -gt 0) {
    $old = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
    if ($old) { $null = $old.WaitForExit(60000) }
}
if ($Pull) {
    $env:GIT_TERMINAL_PROMPT = '0'
    $pullOut = & git -c "safe.directory=$root" -C $root pull --ff-only 2>&1
    Write-UpdateLog ('Pull exit ' + $LASTEXITCODE + ': ' + (($pullOut | ForEach-Object { "$_" }) -join ' | '))
}
$buildOut = & dotnet build (Join-Path $root 'Jarvis.slnx') -c Release 2>&1
$buildOk = ($LASTEXITCODE -eq 0)
if ($buildOk) {
    Write-UpdateLog 'Build ok.'
} else {
    Write-UpdateLog ('Build failed (exit ' + $LASTEXITCODE + '). Starting the last good build.')
    $buildOut | Select-Object -Last 15 | ForEach-Object { Write-UpdateLog ('  ' + "$_") }
}
$exe = Join-Path $root 'src\Jarvis.App\bin\Release\net10.0\JARVIS.exe'
if (Test-Path $exe) {
    $startArgs = if ($buildOk) { '--after-restart --updated' } else { '--after-restart' }
    Start-Process -FilePath $exe -ArgumentList $startArgs -WorkingDirectory $root
    Write-UpdateLog ('Started JARVIS (' + $startArgs + ').')
} else {
    Write-UpdateLog 'No JARVIS.exe to start.'
}
