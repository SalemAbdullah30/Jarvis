# Builds JARVIS V3 in Release and runs the tests. Usage (from the Jarvis folder):
#   powershell -ExecutionPolicy Bypass -File scripts\build.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$sdks = & dotnet --list-sdks 2>$null
if (-not ($sdks -match '^10\.')) {
    Write-Host 'The .NET 10 SDK is not installed. Install it once with:' -ForegroundColor Yellow
    Write-Host '  winget install Microsoft.DotNet.SDK.10'
    exit 1
}

$running = Get-Process -Name JARVIS -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -like "$root\*" }
if ($running) {
    Write-Host 'JARVIS V3 is running. Quit it from the tray orb first, then build again.' -ForegroundColor Yellow
    exit 1
}

dotnet build Jarvis.slnx -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Through dotnet.exe (signed by Microsoft), not the freshly built Jarvis.Tests.exe: Windows 11's Smart App Control
# blocks unsigned programs it hasn't seen before ("An Application Control policy has blocked this file").
dotnet (Join-Path $root 'tests\Jarvis.Tests\bin\Release\net10.0\Jarvis.Tests.dll')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "`nBuilt: $root\src\Jarvis.App\bin\Release\net10.0\JARVIS.exe" -ForegroundColor Green
. (Join-Path $PSScriptRoot 'lib\Setup.Lib.ps1')
$missingSound = Get-MissingSoundParts -Root $root
if ($missingSound.Count -gt 0) {
    Write-Host ('Not here yet: ' + (($missingSound | ForEach-Object { $_.Name }) -join ', ') + '.') -ForegroundColor Yellow
    Write-Host 'scripts\run.ps1 offers to download them before JARVIS starts (or run Setup JARVIS.cmd).' -ForegroundColor Yellow
}
