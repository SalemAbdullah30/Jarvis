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

# The screen for when no monitor is connected: the open source Virtual Display Driver (MIT; Microsoft's Indirect Display Driver model, signed by SignPath Foundation), this exact file.
$screen = 'JarvisScreen'; $vdd = 'C:\VirtualDisplayDriver'; $vddMark = Join-Path $vdd 'put here by JARVIS.txt'
$vddUrl = 'https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDisplayDriver-x64.Driver.Only.zip'
$vddHash = '9238068C6288E05445381E7BFB111D71E1A554D44F5F9293D5156D181C83C066'
function Get-ScreenDriver { Get-WindowsDriver -Online | Where-Object { $_.OriginalFileName -like '*\mttvdd.inf' } }
function Remove-Screen {
    if (Get-Service $screen -ErrorAction SilentlyContinue) { Stop-Service $screen -Force -ErrorAction SilentlyContinue; & sc.exe delete $screen | Out-Null; Start-Sleep 2 }
    if (Test-Path -LiteralPath $vddMark) {
        Get-ScreenDriver | ForEach-Object { & pnputil.exe /delete-driver $_.Driver /uninstall | Out-Null }
        Remove-Item -LiteralPath $vdd -Recurse -Force
    }
}
function Install-Screen {
    if ((Test-Path -LiteralPath $vdd) -and -not (Test-Path -LiteralPath $vddMark)) { Write-Host "  $vdd is already there and not from JARVIS, so it is left alone. Remove that Virtual Display Driver first if JARVIS should look after it." -ForegroundColor Yellow; return }
    $t = Join-Path $env:TEMP "jarvis-screen-$PID"; New-Item -ItemType Directory -Force $t | Out-Null
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing $vddUrl -OutFile "$t\d.zip"
        if ((Get-FileHash "$t\d.zip" -Algorithm SHA256).Hash -ne $vddHash) { throw 'the download is not the file it should be' }
        Expand-Archive "$t\d.zip" "$t\d"
        $sign = Get-AuthenticodeSignature "$t\d\MttVDD.cat"
        if ($sign.Status -ne 'Valid' -or $sign.SignerCertificate.Subject -notmatch 'O=SignPath Foundation') { throw "Windows does not accept its signature ($($sign.Status))" }
        # Only administrators may change what the driver reads.
        New-Item -ItemType Directory -Force $vdd | Out-Null
        & icacls.exe $vdd /inheritance:r /grant '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' '*S-1-5-19:(OI)(CI)RX' '*S-1-5-32-545:(OI)(CI)RX' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'its folder could not be protected' }
        Set-Content -LiteralPath $vddMark 'JARVIS put this driver here for when no monitor is connected; its uninstaller removes it.'
        # One screen of 1920x1080, 60 Hz, and nothing else.
        $x = New-Object Xml.XmlDocument; $x.Load("$t\d\vdd_settings.xml"); $v = $x.vdd_settings
        $v.logging.SendLogsThroughPipe = 'false'
        @($v.global.SelectNodes('g_refresh_rate')) | Where-Object { $_.InnerText -ne '60' } | ForEach-Object { [void]$v.global.RemoveChild($_) }
        @($v.resolutions.SelectNodes('resolution')) | Where-Object { $_.width -ne '1920' -or $_.height -ne '1080' } | ForEach-Object { [void]$v.resolutions.RemoveChild($_) }
        $x.Save("$vdd\vdd_settings.xml")
        Write-Host '  Windows may ask whether to trust "SignPath Foundation": that is the signature on this driver.'
        & pnputil.exe /add-driver "$t\d\MttVDD.inf" | Out-Null
        if (-not (Get-ScreenDriver)) { throw 'Windows did not take the driver' }
        if (-not (Get-Service $screen -ErrorAction SilentlyContinue)) { New-Service -Name $screen -BinaryPathName "`"$exe`" screen" -DisplayName 'JARVIS Screen' -Description 'Gives Windows a virtual screen while no monitor is connected.' -StartupType Automatic | Out-Null }
        & sc.exe failure $screen reset= 86400 actions= restart/10000/restart/60000/restart/300000 | Out-Null
        Start-Service $screen
        Write-Host '  On. It appears by itself when no monitor is connected, and goes when one is.'
    }
    catch { Write-Host "  Not installed: $($_.Exception.Message). Everything else works; without a monitor there is no live screen." -ForegroundColor Yellow; Remove-Screen }
    finally { Remove-Item -LiteralPath $t -Recurse -Force -ErrorAction SilentlyContinue }
}

function Stop-Agent {
    if (Get-Service $screen -ErrorAction SilentlyContinue) { Stop-Service $screen -Force -ErrorAction SilentlyContinue }
    if (Get-Service $name -ErrorAction SilentlyContinue) { Stop-Service $name -Force -ErrorAction SilentlyContinue }
    Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 700
}
if ($Uninstall) {
    Remove-Screen; Stop-Agent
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

Write-Host "`nA screen without a monitor:"
if (Get-Service $screen -ErrorAction SilentlyContinue) { Start-Service $screen -ErrorAction Continue; Write-Host "  Already installed; the service is $((Get-Service $screen).Status)." }
else {
    Write-Host '  For seeing and controlling this PC with no monitor connected, Windows needs a virtual display driver (open source, about 0.2 MB, downloaded from GitHub).'
    Write-Host '  It is added beside the graphics driver, which stays as it is.'
    if ((Read-Host '  Install it? [Y/n]') -notmatch '^[nN]') { Install-Screen }
}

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
