#requires -Version 5.1
# JARVIS's agent for this Windows PC: the JARVIS on Server 2 can then work on it. Double-click "Install JARVIS Agent.cmd".
# Two parts: the desktop part runs as you, when you sign in (windows, mouse, keyboard, screen, sound, files). The other is a small Windows service that runs before anybody
# signs in, as LocalService, and only knows how the PC is doing, restart and shut down. Nothing here listens on the network; both call JARVIS through Tailscale.
# Run it again to update.  -Pair pairs again.  -Uninstall takes everything away.
param([string]$Server = '', [switch]$Pair, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$name = 'JarvisAgent'; $program = Join-Path $env:ProgramFiles 'JARVIS Agent'; $exe = Join-Path $program 'JarvisAgent.exe'
$shared = Join-Path $env:ProgramData 'JARVIS Agent'
$mine = Join-Path $env:LOCALAPPDATA 'JARVIS\Agent'; $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# A service needs an administrator. The desktop part and the pairing belong to whoever is signed in, so that must be the same account.
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $again = @('-NoProfile', '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""); if ($Uninstall) { $again += '-Uninstall' }; if ($Pair) { $again += '-Pair' }; if ($Server) { $again += '-Server', $Server }
    Write-Host 'Windows asks for permission now: the part before signing in is a Windows service.'
    Start-Process powershell.exe -Verb RunAs -ArgumentList $again; exit 0
}
$signedIn = (Get-CimInstance Win32_ComputerSystem).UserName
if ($signedIn -and $signedIn -ne [Security.Principal.WindowsIdentity]::GetCurrent().Name) { Write-Host "Windows is signed in as $signedIn, but this runs as another account. Make $signedIn an administrator, or install from there." -ForegroundColor Red; exit 1 }

function Stop-Agent {
    if (Get-Service $name -ErrorAction SilentlyContinue) { Stop-Service $name -Force -ErrorAction SilentlyContinue }
    Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 700
}
if ($Uninstall) {
    Stop-Agent
    if (Get-Service $name -ErrorAction SilentlyContinue) { & sc.exe delete $name | Out-Null }
    Remove-ItemProperty -Path $runKey -Name $name -ErrorAction SilentlyContinue
    foreach ($f in $program, $shared, $mine) { if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Recurse -Force } }
    Write-Host 'Removed. Remove this PC in the JARVIS app as well.' -ForegroundColor Green; exit 0
}

$source = Join-Path $PSScriptRoot 'JarvisAgent.exe'
if (-not (Test-Path -LiteralPath $source)) { Write-Host 'JarvisAgent.exe is missing: unpack the whole zip first.' -ForegroundColor Red; exit 1 }
if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne (Get-Content -LiteralPath "$source.sha256" -TotalCount 1).Trim()) { Write-Host 'JarvisAgent.exe is damaged (its checksum is wrong). Download the zip again.' -ForegroundColor Red; exit 1 }
if (-not $Server) { $Server = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'server.txt') -TotalCount 1).Trim() }
if ($Server -notmatch '^[A-Za-z0-9.-]+\.ts\.net$' -and $Server -notmatch '^100\.\d+\.\d+\.\d+$') { Write-Host "$Server isn't a Tailscale name or address." -ForegroundColor Red; exit 1 }
Write-Host 'Looking for JARVIS ...'
$client = New-Object Net.Sockets.TcpClient
try { if (-not $client.ConnectAsync($Server, 47830).Wait(8000)) { throw 'no answer' } }
catch { Write-Host 'JARVIS does not answer. Is Tailscale on and signed in here, and is Server 2 on?' -ForegroundColor Red; exit 1 }
finally { $client.Close() }

Stop-Agent
New-Item -ItemType Directory -Force $program, $shared, $mine | Out-Null
Copy-Item -LiteralPath $source -Destination $exe -Force; Unblock-File -LiteralPath $exe
Copy-Item -LiteralPath $PSCommandPath, (Join-Path $PSScriptRoot 'Uninstall JARVIS Agent.cmd') -Destination $program -Force
# The service's key: for administrators, Windows itself and the service. By number, since the names differ in every language of Windows.
& icacls.exe $shared /inheritance:r /grant '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-19:(OI)(CI)M' | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host 'The folder for the service could not be protected; stopped.' -ForegroundColor Red; exit 1 }

if ($Pair -or -not (Test-Path -LiteralPath (Join-Path $mine 'agent.json'))) {
    $called = Read-Host 'What should JARVIS call this PC? [Main PC]'; if (-not $called) { $called = 'Main PC' }
    $code = (Read-Host 'The code from the JARVIS app, or from Server 2 with  jarvis pair-agent').Trim()
    if ($code -notmatch '^\d{6}$') { Write-Host 'That is not a 6-digit code.' -ForegroundColor Red; exit 1 }
    $p = Start-Process -FilePath $exe -ArgumentList 'pair', $Server, $code, "`"$called`"", '--service' -NoNewWindow -Wait -PassThru
    if ($p.ExitCode -ne 0) { Write-Host 'Not paired. Get a new code and run this again with -Pair.' -ForegroundColor Red; exit 1 }
}

if (-not (Get-Service $name -ErrorAction SilentlyContinue)) { New-Service -Name $name -BinaryPathName "`"$exe`" service" -DisplayName 'JARVIS Agent' -Description 'Tells JARVIS on Server 2 how this PC is doing before anybody signs in, and restarts or shuts it down when he says yes.' -StartupType Automatic | Out-Null }
& sc.exe config $name obj= 'NT AUTHORITY\LocalService' password= '""' start= delayed-auto depend= Tailscale | Out-Null
& sc.exe privs $name SeShutdownPrivilege/SeChangeNotifyPrivilege | Out-Null
& sc.exe failure $name reset= 86400 actions= restart/10000/restart/60000/restart/300000 | Out-Null
Start-Service $name -ErrorAction Continue
New-ItemProperty -Path $runKey -Name $name -Value "`"$exe`"" -PropertyType String -Force | Out-Null
# Started through Explorer, so it runs as you normally do and not as administrator.
Start-Process explorer.exe -ArgumentList "`"$exe`""

Write-Host "`nWhat works on this PC:"
Start-Process -FilePath $exe -ArgumentList 'check' -NoNewWindow -Wait
Write-Host "`nService: $((Get-Service $name).Status)"

# Waking it from off: Windows' side is set here; the BIOS side can only be done by hand.
Write-Host "`nWaking this PC over the network:"
foreach ($card in Get-NetAdapter -Physical | Where-Object { $_.Status -eq 'Up' -and $_.MediaType -eq '802.3' }) {
    try { Set-NetAdapterPowerManagement -Name $card.Name -WakeOnMagicPacket Enabled -ErrorAction Stop; Write-Host "  $($card.Name) ($($card.MacAddress)): Windows lets it wake the PC." }
    catch { Write-Host "  $($card.Name): turn on `"Wake on Magic Packet`" in Device Manager by hand." -ForegroundColor Yellow }
}
$fast = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -ErrorAction SilentlyContinue).HiberbootEnabled
if ($fast -eq 1) {
    $a = Read-Host '  Windows'' "fast startup" often stops a PC that is off from waking. Turn fast startup off? [Y/n]'
    if ($a -notmatch '^[nN]') { Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -Value 0; Write-Host '  Off.' }
}
Write-Host '  In the BIOS, turn on "Wake on LAN" (also called "Power on by PCI-E") and turn off "ErP". It only works with a network cable, and with Server 2 on the same home network.'
Write-Host "`nDone. Ask JARVIS: `"open Notepad on my PC`"." -ForegroundColor Green
