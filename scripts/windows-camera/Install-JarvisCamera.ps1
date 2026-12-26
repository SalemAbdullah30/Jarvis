#requires -Version 5.1
# This PC's webcams for the JARVIS on the home server, through Tailscale. Double-click "Install JARVIS Camera.cmd".
# For this Windows account only, no administrator rights: the program goes to %LOCALAPPDATA%\JARVIS\Camera and starts at each login.
# Nothing here listens on the network. Run it again to change the cameras or pair again.  -Uninstall takes everything away.
param([string]$Server = '', [string]$Code = '', [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$folder = Join-Path $env:LOCALAPPDATA 'JARVIS\Camera'
$exe = Join-Path $folder 'JarvisCamera.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Stop-Camera { Get-Process -Name 'JarvisCamera' -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 500 }

if ($Uninstall) {
    Stop-Camera
    Remove-ItemProperty -Path $runKey -Name 'JarvisCamera' -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
    Write-Host 'Removed. On the server, also run: jarvis devices, then jarvis forget ID for this PC.' -ForegroundColor Green
    exit 0
}

$source = Join-Path $PSScriptRoot 'JarvisCamera.exe'
if (-not (Test-Path -LiteralPath $source)) { Write-Host 'JarvisCamera.exe is missing: unpack the whole zip first.' -ForegroundColor Red; exit 1 }
$sum = Join-Path $PSScriptRoot 'JarvisCamera.exe.sha256'
if ((Test-Path -LiteralPath $sum) -and (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne (Get-Content -LiteralPath $sum -TotalCount 1).Trim()) {
    Write-Host 'JarvisCamera.exe is damaged (its checksum is wrong). Copy the zip again.' -ForegroundColor Red; exit 1
}
if (-not $Server) {
    $known = Join-Path $PSScriptRoot 'server.txt'
    $Server = $(if (Test-Path -LiteralPath $known) { (Get-Content -LiteralPath $known -TotalCount 1).Trim() } else { Read-Host "The server's Tailscale name (like jarvis.something.ts.net)" })
}
if ($Server -notmatch '^[A-Za-z0-9.-]+\.ts\.net$' -and $Server -notmatch '^100\.\d+\.\d+\.\d+$') { Write-Host "$Server isn't a Tailscale name or address." -ForegroundColor Red; exit 1 }

Write-Host "Looking for JARVIS at $Server ..."
$client = New-Object Net.Sockets.TcpClient
try { if (-not $client.ConnectAsync($Server, 47830).Wait(8000)) { throw 'no answer' } }
catch { Write-Host 'The server does not answer. Is Tailscale on and signed in here, and is the server on?' -ForegroundColor Red; exit 1 }
finally { $client.Close() }

Stop-Camera
New-Item -ItemType Directory -Force $folder | Out-Null
Copy-Item -LiteralPath $source -Destination $exe -Force
Unblock-File -LiteralPath $exe

$cameras = @((& $exe list | Out-String) | ConvertFrom-Json | ForEach-Object { $_ })
if ($cameras.Count -eq 0) { Write-Host 'No USB webcam found. Plug one in and run this again.' -ForegroundColor Red; exit 1 }
Write-Host "`nCameras on this PC:"
for ($i = 0; $i -lt $cameras.Count; $i++) { Write-Host ("  {0}. {1}  ({2})" -f ($i + 1), $cameras[$i].name, $cameras[$i].usb) }
function Select-Camera([string]$what, [string]$maker) {
    $guess = 0
    for ($i = 0; $i -lt $cameras.Count; $i++) { if ($cameras[$i].usb.StartsWith($maker)) { $guess = $i + 1; break } }
    $answer = Read-Host ("Which one looks at {0}? A number, or 0 for none [{1}]" -f $what, $guess)
    if ($answer -eq '') { $answer = $guess }
    $n = 0
    if ([int]::TryParse("$answer", [ref]$n) -and $n -ge 1 -and $n -le $cameras.Count) { return $cameras[$n - 1].usb }
    return $null
}
$user = Select-Camera 'you' '046d'
$desk = Select-Camera 'your desk' '045e'
$chosen = @()
if ($user) { $chosen += '--user', $user }
if ($desk -and $desk -ne $user) { $chosen += '--desk', $desk }
if ($chosen.Count -eq 0) { Write-Host 'No camera chosen; stopped.' -ForegroundColor Red; exit 1 }

if (-not $Code) { $Code = Read-Host "`nOn the server, run  jarvis pair  and type the 6-digit code here" }
if ($Code.Trim() -notmatch '^\d{6}$') { Write-Host 'That is not a 6-digit code.' -ForegroundColor Red; exit 1 }
& $exe pair $Server $Code.Trim() @chosen | Out-Host
if ($LASTEXITCODE -ne 0) { exit 1 }

Write-Host "`nTaking one test picture with each camera (they are not kept) ..."
& $exe test | Out-Host
$worked = $LASTEXITCODE -eq 0
New-ItemProperty -Path $runKey -Name 'JarvisCamera' -Value ('"{0}"' -f $exe) -PropertyType String -Force | Out-Null
Start-Process -FilePath $exe
if ($worked) { Write-Host "`nDone. It is running, and starts at every login. Ask JARVIS: `"look at me on my PC`"." -ForegroundColor Green }
else { Write-Host "`nInstalled and running, but a test failed (see above). It keeps trying by itself. Log: $folder\camera.log" -ForegroundColor Yellow }
