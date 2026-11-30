# Brave tab control: sets up the "JARVIS Tab Control" extension (same one the old JARVIS used).
# - If it's already set up (%LOCALAPPDATA%\JARVIS\browser), it keeps its token and only updates its files.
# - An older SalemJarvis folder is moved to JARVIS first, so the token and extension keep working.
# - Otherwise it creates a new secret token, writes the extension folder, and opens Brave's extensions page.
# The extension talks only to JARVIS on 127.0.0.1, with the token, and only answers JARVIS's requests.
#   powershell -ExecutionPolicy Bypass -File scripts\setup-browser.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'browser-extension'
. (Join-Path $root 'scripts\lib\Setup.Lib.ps1')
$moved = Move-LegacyFolder -OldPath (Join-Path $env:LOCALAPPDATA 'SalemJarvis') -NewPath (Join-Path $env:LOCALAPPDATA 'JARVIS')
if ($moved) { Write-Host $moved }
$base = Join-Path $env:LOCALAPPDATA 'JARVIS\browser'
$tokenFile = Join-Path $base 'tokens\brave'
$target = Join-Path $base 'brave-extension'
$port = 47801

New-Item -ItemType Directory -Force (Split-Path $tokenFile) | Out-Null
$token = if (Test-Path $tokenFile) { (Get-Content $tokenFile -Raw).Trim() } else { '' }
$isNew = $token.Length -lt 32
if ($isNew) {
    $bytes = New-Object byte[] 24
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $token = -join ($bytes | ForEach-Object { $_.ToString('x2') })
    [IO.File]::WriteAllText($tokenFile, $token, [Text.Encoding]::ASCII)
    Write-Host 'Created a new secret token for the extension.'
}

New-Item -ItemType Directory -Force $target | Out-Null
foreach ($name in 'background.js', 'manifest.json', 'popup.html', 'popup.js', 'icon128.png') {
    Copy-Item (Join-Path $source $name) (Join-Path $target $name) -Force
}
$config = "// Written by JARVIS. Local connection settings; keep this folder private.`r`nconst JARVIS = { port: $port, token: `"$token`" };`r`n"
[IO.File]::WriteAllText((Join-Path $target 'config.js'), $config, (New-Object Text.UTF8Encoding $false))

if ($isNew) {
    Write-Host "`nOne-time step in Brave:" -ForegroundColor Yellow
    Write-Host '  1. On the extensions page that opens, turn on "Developer mode" (top right).'
    Write-Host '  2. Click "Load unpacked" and choose this folder:'
    Write-Host "     $target"
    Start-Process explorer.exe $target
    $brave = Join-Path ${env:ProgramFiles} 'BraveSoftware\Brave-Browser\Application\brave.exe'
    if (Test-Path $brave) { Start-Process $brave 'brave://extensions' }
} else {
    Write-Host "Extension files updated in $target (same token, so nothing to redo in Brave)." -ForegroundColor Green
    Write-Host 'In Brave, open brave://extensions and click the reload arrow on "JARVIS Tab Control" to load the update.'
}
Write-Host "`nThen restart JARVIS: tray orb > Quit JARVIS, then scripts\run.ps1" -ForegroundColor Green
