# Makes the home server JARVIS's brain: the model (Ollama) and speech-to-text (whisper) run there, so they don't
# load on this PC. Window and app control, the mic, the HUD and the voice stay on this PC.
#
# 1. On the server, run:   jarvis pair          (a 6-digit code, good for 3 minutes)
# 2. Here, in the Jarvis folder:
#      powershell -ExecutionPolicy Bypass -File scripts\pair-server.ps1 -Server 192.168.1.50 -Code 123456
#    -Server can also be the server's Tailscale address or name (100.x.y.z, salem-1.tailnet.ts.net).
# 3. Restart JARVIS (tray orb > Quit JARVIS, then Start JARVIS.cmd).
#
# Back to this PC only: delete data\brain.json, or set "brain": { "enabled": false } in config\jarvis.json.
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [Parameter(Mandatory = $true)][string]$Code,
    [int]$Port = 47830
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$Server = $Server.Trim().TrimEnd('.')

# Local first: only the home network (10/8, 172.16/12, 192.168/16, IPv6 unique-local) or Tailscale (100.64/10, .ts.net),
# or a home-network name (.local, .lan, .home.arpa). JARVIS checks the same again on every connection.
function Test-HomeServer([string]$name) {
    $ip = $null
    if ([Net.IPAddress]::TryParse($name, [ref]$ip)) {
        $b = $ip.GetAddressBytes()
        if ($ip.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetworkV6) { return (($b[0] -band 0xFE) -eq 0xFC) }
        return ($b[0] -eq 10) -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) -or ($b[0] -eq 192 -and $b[1] -eq 168) -or
               ($b[0] -eq 100 -and $b[1] -ge 64 -and $b[1] -le 127)
    }
    return $name -match '^[A-Za-z0-9.-]+\.(local|lan|home\.arpa|ts\.net)$'
}
if (-not (Test-HomeServer $Server)) {
    Write-Host "$Server isn't on your home network or Tailscale. JARVIS only uses a brain at home (local first)." -ForegroundColor Red
    exit 1
}
if ($Code -notmatch '^\d{6}$') { Write-Host 'The code is the 6 digits "jarvis pair" shows on the server.' -ForegroundColor Red; exit 1 }

$hostPart = if ($Server.Contains(':')) { "[$Server]" } else { $Server }
$base = "http://${hostPart}:$Port"
$body = @{ code = $Code; name = $env:COMPUTERNAME; kind = 'pc' } | ConvertTo-Json -Compress
Write-Host "Pairing with the JARVIS server at $base ..."
try {
    $paired = Invoke-RestMethod -Method Post -Uri "$base/phone/pair" -Body $body -ContentType 'application/json' -TimeoutSec 15
} catch {
    $why = $_.ErrorDetails.Message
    try { $why = ($why | ConvertFrom-Json).error } catch { }
    if (-not $why) { $why = "the server didn't answer ($($_.Exception.Message)). Is it on, and is the address right? (on the server: jarvis status)" }
    Write-Host "Not paired: $why" -ForegroundColor Red
    exit 1
}
if (-not $paired.id -or -not $paired.token) { Write-Host 'Not paired: the server sent back no pairing.' -ForegroundColor Red; exit 1 }

# The secret is sealed for this Windows account (DPAPI), like the phone pairings; JARVIS opens it at start-up.
try { Add-Type -AssemblyName System.Security } catch { }
$sealed = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($paired.token), $null,
    [Security.Cryptography.DataProtectionScope]::CurrentUser)
$data = Join-Path $root 'data'
New-Item -ItemType Directory -Force $data | Out-Null
$file = Join-Path $data 'brain.json'
$json = [ordered]@{ server = $Server; port = $Port; id = $paired.id; token = [Convert]::ToBase64String($sealed) } | ConvertTo-Json
[IO.File]::WriteAllText($file, $json, (New-Object Text.UTF8Encoding $false))

# A signed test call, made the way JARVIS will make them: the list of models on the server.
$time = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds().ToString()
$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$nonceBytes = New-Object byte[] 12
$rng.GetBytes($nonceBytes)
$nonce = -join ($nonceBytes | ForEach-Object { $_.ToString('x2') })
$path = '/brain/model/api/tags'
$emptyHash = 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855'
$hmac = New-Object Security.Cryptography.HMACSHA256 (, [Text.Encoding]::UTF8.GetBytes($paired.token))
$sign = -join ($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes("GET`n$path`n$time`n$nonce`n$emptyHash")) | ForEach-Object { $_.ToString('x2') })
try {
    $tags = Invoke-RestMethod -Uri "$base$path" -TimeoutSec 15 -Headers @{
        'X-Jarvis-Phone' = $paired.id; 'X-Jarvis-Time' = $time; 'X-Jarvis-Nonce' = $nonce; 'X-Jarvis-Sign' = $sign
    }
    $models = @($tags.models | ForEach-Object { $_.name }) -join ', '
    Write-Host "Paired. The server's models: $(if ($models) { $models } else { 'none yet (on the server: ollama pull qwen3:8b)' })" -ForegroundColor Green
} catch {
    Write-Host "Paired, but the test call failed: $($_.Exception.Message). Check Ollama on the server (jarvis status there)." -ForegroundColor Yellow
}
Write-Host "Saved $file. Restart JARVIS (tray orb > Quit JARVIS, then Start JARVIS.cmd): its log will say 'Brain: the home server at $Server'." -ForegroundColor Green
