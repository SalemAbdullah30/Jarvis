# Tests for the setup and update scripts. No Pester needed. Run:  powershell -ExecutionPolicy Bypass -File tests\setup\run-setup-tests.ps1
# Exit code 1 on any failure. Works on Windows PowerShell 5.1 and PowerShell 7.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
. (Join-Path $root 'scripts\lib\Setup.Lib.ps1')
. (Join-Path $root 'scripts\lib\Update.Lib.ps1')

$script:passed = 0
$script:failed = @()
function Check([string]$name, [bool]$condition, [string]$detail = '') {
    if ($condition) { $script:passed++; Write-Host ('PASS  ' + $name) }
    else { $script:failed += $name; Write-Host ('FAIL  ' + $name + $(if ($detail) { ' -- ' + $detail } else { '' })) }
}

# ---- hardware tiers and notes
Check 'hardware: 8 GB memory is limited' ((Get-HardwareTier -RamGB 8).Tier -eq 'limited')
Check 'hardware: 11.9 GB is still limited' ((Get-HardwareTier -RamGB 11.9).Tier -eq 'limited')
Check 'hardware: 12 GB with little graphics memory is good' ((Get-HardwareTier -RamGB 12 -VramGB 0).Tier -eq 'good')
Check 'hardware: 12 GB with 8 GB graphics memory is recommended' ((Get-HardwareTier -RamGB 12 -VramGB 8).Tier -eq 'recommended')
Check 'hardware: 32 GB is recommended' ((Get-HardwareTier -RamGB 32 -VramGB 0).Tier -eq 'recommended')
Check 'hardware: every tier gives advice text' (-not [string]::IsNullOrWhiteSpace((Get-HardwareTier -RamGB 4).Advice))
Check 'graphics: no graphics memory says the processor runs the model' ((Get-GraphicsNote -VramGB 0) -match 'processor')
Check 'graphics: 4 GB is a partial note' ((Get-GraphicsNote -VramGB 4) -match 'Little')
Check 'graphics: 8 GB is enough for the graphics card' ((Get-GraphicsNote -VramGB 8) -match 'enough')

# ---- .NET SDK detection
Check '.NET: 10.0.404 is found' (Test-SdkListHas10 -SdkList @('8.0.407 [C:\x]', '10.0.404 [C:\y]'))
Check '.NET: only 8 and 9 is not enough' (-not (Test-SdkListHas10 -SdkList @('8.0.407 [a]', '9.0.100 [b]')))
Check '.NET: 110.x is not 10.x' (-not (Test-SdkListHas10 -SdkList @('110.0.1 [a]')))
Check '.NET: nothing installed' (-not (Test-SdkListHas10 -SdkList @()))

# ---- Ollama model list parsing
$list = "NAME           ID              SIZE      MODIFIED`nqwen3:8b       abc123          5.2 GB    2 days ago`nnomic-embed:latest  def456  274 MB  1 week ago"
Check 'ollama: qwen3:8b is listed' (Test-OllamaModel -ListOutput $list -Model 'qwen3:8b')
Check 'ollama: a longer name does not count as qwen3:8b' (-not (Test-OllamaModel -ListOutput "qwen3:8b-instruct  x  4 GB" -Model 'qwen3:8b'))
Check 'ollama: the header line is not a model' (-not (Test-OllamaModel -ListOutput 'NAME ID SIZE MODIFIED' -Model 'NAME'))
Check 'ollama: qwen3-vl is not qwen3:8b' (-not (Test-OllamaModel -ListOutput "qwen3-vl:8b  x  6 GB" -Model 'qwen3:8b'))
Check 'ollama: :latest counts for a name without a tag' (Test-OllamaModel -ListOutput "nomic-embed:latest  x" -Model 'nomic-embed')
Check 'ollama: empty list has nothing' (-not (Test-OllamaModel -ListOutput '' -Model 'qwen3:8b'))

# ---- yes / no answers
Check 'consent: y is yes' (ConvertTo-Consent -Answer 'y' -Default $false)
Check 'consent: YES is yes' (ConvertTo-Consent -Answer 'YES' -Default $false)
Check 'consent: n is no' (-not (ConvertTo-Consent -Answer 'n' -Default $true))
Check 'consent: empty takes the default (yes)' (ConvertTo-Consent -Answer '' -Default $true)
Check 'consent: empty takes the default (no)' (-not (ConvertTo-Consent -Answer '   ' -Default $false))
Check 'consent: unclear answer takes the default' (-not (ConvertTo-Consent -Answer 'maybe' -Default $false))
Check 'consent: null takes the default' (ConvertTo-Consent -Answer $null -Default $true)

# ---- space and sizes
Check 'space: 10 GB free is enough for 8 GB' (Test-EnoughSpace -FreeBytes (10GB) -NeedGB 8)
Check 'space: 1 GB free is not enough for 2 GB' (-not (Test-EnoughSpace -FreeBytes (1GB) -NeedGB 2))
Check 'size: 5 GB is shown in GB' ((Format-Size (5GB)) -eq '5.0 GB')
Check 'size: 470 MB is shown in MB' ((Format-Size (470MB)) -eq '470 MB')

# ---- prerequisites together
$have = Get-InstalledPrerequisites -SdkList @('10.0.404 [x]') -OllamaListOutput $list -OllamaInstalled $true
Check 'prerequisites: all present' ($have.DotNetSdk10 -and $have.Ollama -and $have.Model)
$none = Get-InstalledPrerequisites -SdkList @() -OllamaListOutput '' -OllamaInstalled $false
Check 'prerequisites: nothing present' (-not ($none.DotNetSdk10 -or $none.Ollama -or $none.Model))

# ---- the update helper (copy plan keeps the owner's files)
$plan = Get-UpdateCopyPlan -SourceRoot (Join-Path $root 'tests') -DestinationRoot (Join-Path ([IO.Path]::GetTempPath()) 'jarvis-dest') -Exclude @('config\user-settings.json')
Check 'update: the plan never includes preserved settings' (-not ($plan | Where-Object { $_.Relative -match 'user-settings' }))
$keep = Get-PreservedRelativePaths
$missing = @('models', 'tools', 'data', 'logs') | Where-Object { $keep -notcontains $_ }
Check 'update: models, tools, data and logs are preserved' (-not $missing) ($missing -join ', ')
Check 'update: user settings are preserved' ($keep -contains 'config\user-settings.json')

# ---- scripts: parse, ASCII only (Windows PowerShell 5.1 reads BOM-less files as ANSI), no personal details
$files = @(Get-ChildItem -Path (Join-Path $root 'scripts') -Recurse -Filter '*.ps1') + @(Get-ChildItem -Path (Join-Path $root 'tests') -Recurse -Filter '*.ps1')
foreach ($f in $files) {
    $errors = $null; $tokens = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($f.FullName, [ref]$tokens, [ref]$errors)
    Check ('parses: ' + $f.Name) ($errors.Count -eq 0) (($errors | ForEach-Object { $_.Message }) -join '; ')
    $text = [IO.File]::ReadAllText($f.FullName)
    Check ('ASCII only: ' + $f.Name) (-not ($text.ToCharArray() | Where-Object { [int]$_ -gt 127 }))
    if ($f.FullName -ne $PSCommandPath) {   # this file lists the words on purpose
        Check ('no personal names: ' + $f.Name) (($text -notmatch 'Arctis') -and ($text -notmatch 'Kuwait') -and ($text -notmatch 'Corvallis'))
    }
}
$cmd = Join-Path $root 'Setup JARVIS.cmd'
Check 'launcher: Setup JARVIS.cmd runs scripts\setup.ps1' ((Test-Path $cmd) -and ((Get-Content $cmd -Raw) -match 'scripts\\setup\.ps1'))

# ---- packaging: what may ship, the copy plan, and a real package layout (no publish, so no JARVIS.exe)
$excludeCases = [ordered]@{
    'config\user-settings.json' = $true; 'config\user-settings.before-beta.json' = $true
    'config\jarvis.json' = $false; 'config\google-client.json' = $true; 'config\mcp.json' = $true
    'data\google-token.bin' = $true; 'logs\setup-2026-11-30.log' = $true; 'models\ggml-small.en.bin' = $true
    'docs\NEXT_STEPS.md' = $true; 'hud\index.html' = $false; 'scripts\lib\Setup.Lib.ps1' = $false
}
foreach ($k in $excludeCases.Keys) { Check ('package excludes: ' + $k) ((Test-PackageExcluded $k) -eq $excludeCases[$k]) }

$fake = Join-Path ([IO.Path]::GetTempPath()) ('jarvis-plan-' + [guid]::NewGuid().ToString('N'))
try {
    function Put([string]$rel, [string]$text) {
        $p = Join-Rel $fake $rel
        New-Item -ItemType Directory -Force (Split-Path -Parent $p) | Out-Null
        Set-Content -LiteralPath $p -Value $text -Encoding ASCII
    }
    Put 'config\jarvis.json' '{}'; Put 'config\user-settings.json' '{}'; Put 'models\a.bin' 'x'; Put 'hud\index.html' '<html>'
    $planRels = @(Get-UpdateCopyPlan -SourceRoot $fake -DestinationRoot (Join-Path $fake 'dest') | ForEach-Object { $_.Relative })
    Check 'copy plan: includes the app files' (($planRels -contains 'hud\index.html') -and ($planRels -contains 'config\jarvis.json'))
    Check 'copy plan: keeps settings and models out' ((-not ($planRels -contains 'config\user-settings.json')) -and (-not ($planRels -contains 'models\a.bin')))
} finally { Remove-Item -LiteralPath $fake -Recurse -Force -ErrorAction SilentlyContinue }

$pkgOut = Join-Path ([IO.Path]::GetTempPath()) ('jarvis-pkg-' + [guid]::NewGuid().ToString('N'))
try {
    & (Join-Path $root 'scripts\package.ps1') -SkipPublish -SkipSourceZip -OutputDir $pkgOut | Out-Null
    $version = [regex]::Match((Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw), '<Version>([^<]+)</Version>').Groups[1].Value
    $stage = Join-Rel $pkgOut ('JARVIS-' + $version + '-win-x64')
    $zip = Join-Path $pkgOut ('JARVIS-' + $version + '-win-x64.zip')
    Check 'package: folder and ZIP are made' ((Test-Path -LiteralPath $stage) -and (Test-Path -LiteralPath $zip))
    $shipped = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { ($_.FullName.Substring($stage.Length).TrimStart('\', '/')) -replace '/', '\' })
    $bad = @($shipped | Where-Object { Test-PackageExcluded $_ })
    Check 'package: no private, secret or model file is shipped' ($bad.Count -eq 0) ($bad -join ', ')
    Check 'package: the start file is there' (Test-Path -LiteralPath (Join-Rel $stage 'Start JARVIS.cmd'))
    Check 'package: setup and build scripts are left out' ((-not (Test-Path -LiteralPath (Join-Rel $stage 'scripts\setup.ps1'))) -and (-not (Test-Path -LiteralPath (Join-Rel $stage 'scripts\build.ps1'))))
    Check 'package: the app config ships without user settings' ((Test-Path -LiteralPath (Join-Rel $stage 'config\jarvis.json')) -and (-not (Test-Path -LiteralPath (Join-Rel $stage 'config\user-settings.json'))))
    $sumFile = Join-Path $pkgOut 'SHA256SUMS.txt'
    $sumLine = @(Get-Content -LiteralPath $sumFile | Where-Object { $_ -like ('*' + (Split-Path -Leaf $zip)) }) | Select-Object -First 1
    $expected = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Check 'package: SHA-256 in SHA256SUMS.txt matches the ZIP' ([bool]$sumLine -and ($sumLine.Split(' ')[0] -eq $expected))
} finally { Remove-Item -LiteralPath $pkgOut -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host ''
if ($script:failed.Count -eq 0) {
    Write-Host ('{0} passed, 0 failed.' -f $script:passed) -ForegroundColor Green
    exit 0
}
Write-Host ('{0} passed, {1} failed: {2}' -f $script:passed, $script:failed.Count, ($script:failed -join ' | ')) -ForegroundColor Red
exit 1
