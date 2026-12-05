# Updates a JARVIS ZIP install without Git: a portable ZIP or a source ZIP downloaded from GitHub.
# Kept as they are: config\user-settings.json, config\google-client.json, config\mcp.json, models, tools, data, logs.
# Before anything is copied, your settings are backed up to data\backups\update-<time>\.
# Close JARVIS first, then run:
#   powershell -ExecutionPolicy Bypass -File scripts\update-from-zip.ps1 -ZipPath "C:\Downloads\JARVIS-3.2.0-win-x64.zip"
# -DryRun lists the files without copying anything. -Build rebuilds from source (needs the .NET 10 SDK).
# JARVIS runs this itself for "update yourself" (or a click on its update notification) with -WaitPid (wait for it to
# close) and -Restart (start it again afterwards: the new copy when everything worked, the old one otherwise).
param([Parameter(Mandatory = $true)][string]$ZipPath, [switch]$DryRun, [switch]$Build, [int]$WaitPid = 0, [switch]$Restart)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root 'scripts\lib\Update.Lib.ps1')

$logDir = Join-Path $root 'logs'
New-Item -ItemType Directory -Force $logDir | Out-Null
$log = Join-Path $logDir ('update-zip-' + (Get-Date -Format 'yyyy-MM-dd') + '.log')
function Write-Log([string]$text) {
    Add-Content -LiteralPath $log -Value ((Get-Date -Format 'HH:mm:ss') + '  ' + $text) -Encoding UTF8
    Write-Host $text
}
function Get-VersionOf([string]$dir) {
    $v = Join-Path $dir 'VERSION.txt'
    if (Test-Path -LiteralPath $v) { return ((Get-Content -LiteralPath $v -Raw).Trim()) }
    $p = Join-Path $dir 'Directory.Build.props'
    if (Test-Path -LiteralPath $p) {
        $t = Get-Content -LiteralPath $p -Raw
        if ($t -match '<Version>([^<]+)</Version>') { return $Matches[1] }
    }
    return 'unknown'
}

function Start-Jarvis([bool]$updated) {
    if (-not $Restart -or $DryRun) { return }
    $exe = Join-Path $root 'JARVIS.exe'
    if (-not (Test-Path -LiteralPath $exe)) { $exe = Join-Path $root 'src\Jarvis.App\bin\Release\net10.0\JARVIS.exe' }
    if (-not (Test-Path -LiteralPath $exe)) { Write-Log 'No JARVIS.exe to start.'; return }
    $startArgs = if ($updated) { '--after-restart --updated' } else { '--after-restart' }
    Start-Process -FilePath $exe -ArgumentList $startArgs -WorkingDirectory $root
    Write-Log ('Started JARVIS (' + $startArgs + ').')
}

Write-Log ('Update from ZIP: ' + $ZipPath + $(if ($DryRun) { ' (dry run)' } else { '' }))
if ($WaitPid -gt 0 -and -not $DryRun) {
    $old = Get-Process -Id $WaitPid -ErrorAction SilentlyContinue
    if ($old) { $null = $old.WaitForExit(60000) }
}
if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) { Write-Log 'That ZIP file was not found.'; Start-Jarvis $false; exit 1 }
if (-not $DryRun) {
    $running = Get-Process -Name JARVIS -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\*" }
    if ($running) { Write-Log 'JARVIS is running. Quit it from the tray orb, then run this again.'; exit 1 }  # still running: nothing to restart
}

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path ([IO.Path]::GetTempPath()) ('jarvis-update-' + $stamp)
New-Item -ItemType Directory -Force $work | Out-Null
try {
    Expand-Archive -LiteralPath $ZipPath -DestinationPath $work
    $marker = Get-ChildItem -LiteralPath $work -Recurse -File -Filter 'jarvis.json' | Where-Object { $_.Directory.Name -eq 'config' } | Select-Object -First 1
    if (-not $marker) { Write-Log 'That ZIP does not look like JARVIS (no config\jarvis.json inside).'; Start-Jarvis $false; exit 1 }
    $src = $marker.Directory.Parent.FullName
    $plan = @(Get-UpdateCopyPlan -SourceRoot $src -DestinationRoot $root)
    Write-Log ('Version ' + (Get-VersionOf $root) + ' -> ' + (Get-VersionOf $src) + '. Files to copy: ' + $plan.Count + '.')
    Write-Log 'Kept as they are: your settings, models, tools, data and logs.'
    if ($DryRun) {
        $plan | ForEach-Object { Write-Log ('  would copy ' + $_.Relative) }
        exit 0
    }
    $backup = Join-Path $root ('data\backups\update-' + $stamp)
    foreach ($keep in @('config\user-settings.json', 'config\google-client.json', 'config\mcp.json')) {
        $from = Join-Rel $root $keep
        if (Test-Path -LiteralPath $from) {
            $to = Join-Rel $backup $keep
            New-Item -ItemType Directory -Force (Split-Path -Parent $to) | Out-Null
            Copy-Item -LiteralPath $from -Destination $to -Force
        }
    }
    Write-Log ('Backed up your settings to ' + $backup)
    foreach ($item in $plan) {
        New-Item -ItemType Directory -Force (Split-Path -Parent $item.Destination) | Out-Null
        Copy-Item -LiteralPath $item.Source -Destination $item.Destination -Force
    }
    Write-Log ('Copied ' + $plan.Count + ' files.')
    if ($Build) {
        $buildScript = Join-Path $root 'scripts\build.ps1'
        if (-not (Test-Path -LiteralPath $buildScript)) {
            Write-Log 'No build script here (this is a portable folder), so nothing was built.'
        } else {
            & $buildScript
            if ($LASTEXITCODE -ne 0) {
                Write-Log 'Build failed. The files were copied and your settings are in data\backups. Run scripts\build.ps1 to see the errors.'
                Start-Jarvis $false
                exit 1
            }
            Write-Log 'Build ok.'
        }
    }
    if ($Restart) { Start-Jarvis $true } else { Write-Log 'Done. Start JARVIS with Start JARVIS.cmd (portable) or scripts\run.ps1 (source).' }
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
