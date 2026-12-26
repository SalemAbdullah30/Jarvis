#requires -Version 5.1
<#
.SYNOPSIS
    Removes JARVIS's personal data from this PC. Asks before every item.
.DESCRIPTION
    Personal data is removed by default: conversation history and memory, voice print, recordings and screenshots,
    the Google sign-in token, the Brave token, and logs. Settings and downloaded speech and voice files are kept by default.
    Also removes JARVIS's Windows startup entry and stops JARVIS if it is running.
    Not removed: the program folder (delete it by hand; this script cannot delete the folder it runs from),
    Ollama and its AI model (separate programs). The steps at the end tell you what to revoke or delete.
    Usage:  powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1
    -WhatIf          list what would be removed. Changes nothing.
    -AcceptDefaults  answer every question with its default, without asking.
#>
param([switch]$WhatIf, [switch]$AcceptDefaults)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'lib\Setup.Lib.ps1')

function Confirm-Item([string]$question, [bool]$default) {
    if ($AcceptDefaults) { return $default }
    $hint = $(if ($default) { '[Y/n]' } else { '[y/N]' })
    $answer = Read-Host ('   ' + $question + ' ' + $hint)
    return (ConvertTo-Consent -Answer $answer -Default $default)
}

$localRoot = Join-Path $env:LOCALAPPDATA 'JARVIS'
$oldRoot = Join-Path $env:LOCALAPPDATA 'SalemJarvis'
$roots = @($root, $localRoot, $oldRoot)

Write-Host 'JARVIS uninstall' -ForegroundColor Cyan
Write-Host 'Each question says what it removes. Press Enter to take the default shown in brackets.'

# 1. Stop JARVIS: it keeps files open.
$running = @(Get-Process -Name 'JARVIS' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    if ($WhatIf) {
        Write-Host 'JARVIS is running. It would be stopped first.'
    } elseif (Confirm-Item 'JARVIS is running. Quit it now?' $true) {
        $running | Stop-Process -Force
        Write-Host '   JARVIS was stopped.'
    } else {
        Write-Host '   JARVIS is still running, so files it has open cannot be removed.' -ForegroundColor Yellow
    }
}

# 2. Personal data and optional items, one question each.
foreach ($item in (Get-UninstallPlan -Root $root -LocalAppData $env:LOCALAPPDATA)) {
    $paths = @($item.Paths | Where-Object { Test-Path -LiteralPath $_ })
    if ($paths.Count -eq 0) { continue }
    Write-Host ''
    Write-Host ('== ' + $item.Short) -ForegroundColor Cyan
    foreach ($p in $paths) { Write-Host ('   ' + $p) }
    if ($WhatIf) {
        Write-Host ('   would ask; default: ' + $(if ($item.Default) { 'remove' } else { 'keep' }))
        continue
    }
    if (-not (Confirm-Item ('Remove ' + $item.Short + '?') $item.Default)) {
        Write-Host '   Kept.'
        continue
    }
    foreach ($p in $paths) {
        if (-not (Test-SafeToDelete -Path $p -Roots $roots -Protected @($root))) {
            Write-Host ('   Skipped (not a JARVIS location): ' + $p) -ForegroundColor Yellow
            continue
        }
        try {
            Remove-Item -LiteralPath $p -Recurse -Force -ErrorAction Stop
            Write-Host ('   Removed ' + $p)
        } catch {
            Write-Host ('   Could not remove ' + $p + ': ' + $_.Exception.Message) -ForegroundColor Yellow
        }
    }
}

# 3. Windows startup entries that JARVIS created (the names used by older and current versions).
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
foreach ($name in 'SalemJarvisV3', 'JARVIS') {
    $entry = Get-ItemProperty -Path $runKey -Name $name -ErrorAction SilentlyContinue
    if ($entry) {
        Write-Host ''
        Write-Host ('== Startup entry ' + $name) -ForegroundColor Cyan
        if ($WhatIf) { Write-Host '   would be removed'; continue }
        Remove-ItemProperty -Path $runKey -Name $name -ErrorAction SilentlyContinue
        Write-Host '   Removed. JARVIS no longer starts with Windows.'
    }
}

# 4. Steps only you can do.
Write-Host ''
Write-Host 'To finish, by hand:' -ForegroundColor Green
Write-Host '   - If you connected Google: open https://myaccount.google.com/permissions, choose JARVIS, and click Remove access.'
Write-Host '   - If you set up Brave: in Brave, open brave://extensions and remove "JARVIS Tab Control".'
Write-Host ('   - Delete the JARVIS program folder: ' + $root)
Write-Host '   - Ollama and its AI model (qwen3:8b) were not removed. They are separate programs; remove them in Windows Settings > Apps if you want.'
Write-Host ''
if ($WhatIf) { Write-Host 'Check only: nothing was removed.' -ForegroundColor Green }
exit 0
