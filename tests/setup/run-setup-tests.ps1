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

# Static checks for Windows PowerShell 5.1 (the PC's default). Finds PowerShell 7-only syntax and parameters in the AST.
# Works on any PowerShell because it only reads the parse tree and compares names as text.
function Get-Ps51Problems {
    param([string]$Text)
    $banned = @('AsHashtable', 'SkipHttpErrorCheck', 'Parallel', 'AsByteStream', 'AdditionalChildPath')
    $tokens = $null; $errs = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseInput($Text, [ref]$tokens, [ref]$errs)
    $problems = @()
    foreach ($tok in $tokens) {
        $kind = $tok.Kind.ToString()
        if ($kind -eq 'AndAnd' -or $kind -eq 'OrOr') { $problems += 'pipeline chain (&& or ||)' }
        if ($kind -eq 'QuestionQuestion' -or $kind -eq 'QuestionDot') { $problems += 'null operator (?? or ?.)' }
    }
    foreach ($node in $ast.FindAll({ param($n) $true }, $true)) {
        $kind = $node.GetType().Name
        if ($kind -eq 'TernaryExpressionAst') { $problems += 'ternary operator (a ? b : c)' }
        if ($kind -eq 'PipelineChainAst') { $problems += 'pipeline chain (&& or ||)' }
        if ($node -is [System.Management.Automation.Language.VariableExpressionAst] -and $node.VariablePath.UserPath -eq 'PSStyle') { $problems += '$PSStyle' }
        if ($node -is [System.Management.Automation.Language.CommandParameterAst] -and ($banned -contains $node.ParameterName)) { $problems += ('parameter -' + $node.ParameterName) }
        if ($node -is [System.Management.Automation.Language.CommandAst]) {
            $name = $node.GetCommandName()
            $args2 = @($node.CommandElements | Select-Object -Skip 1 | Where-Object { $_ -isnot [System.Management.Automation.Language.CommandParameterAst] })
            if ($name -eq 'Join-Path' -and $args2.Count -gt 2) { $problems += 'Join-Path with more than two parts' }
            if ($name -eq 'Invoke-WebRequest' -or $name -eq 'iwr') {
                $names = @($node.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] } | ForEach-Object { $_.ParameterName })
                if ($names -notcontains 'UseBasicParsing') { $problems += 'Invoke-WebRequest without -UseBasicParsing' }
            }
        }
    }
    return @($problems | Select-Object -Unique)
}

Check 'PowerShell 5.1 check: a clean two-part Join-Path passes' (@(Get-Ps51Problems -Text 'Join-Path $a $b').Count -eq 0)
Check 'PowerShell 5.1 check: a three-part Join-Path is caught' (@(Get-Ps51Problems -Text 'Join-Path $a $b $c') -contains 'Join-Path with more than two parts')
Check 'PowerShell 5.1 check: ConvertFrom-Json -AsHashtable is caught' (@(Get-Ps51Problems -Text 'ConvertFrom-Json -AsHashtable') -contains 'parameter -AsHashtable')
Check 'PowerShell 5.1 check: Invoke-WebRequest without -UseBasicParsing is caught' (@(Get-Ps51Problems -Text 'Invoke-WebRequest https://example.invalid') -contains 'Invoke-WebRequest without -UseBasicParsing')
Check 'PowerShell 5.1 check: pipeline chain is caught' (@(Get-Ps51Problems -Text 'Get-Date && Get-Date') -contains 'pipeline chain (&& or ||)')

# ---- scripts: parse, ASCII only (Windows PowerShell 5.1 reads BOM-less files as ANSI), no personal details
$files = @(Get-ChildItem -Path (Join-Path $root 'scripts') -Recurse -Filter '*.ps1') + @(Get-ChildItem -Path (Join-Path $root 'tests') -Recurse -Filter '*.ps1')
foreach ($f in $files) {
    $errors = $null; $tokens = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($f.FullName, [ref]$tokens, [ref]$errors)
    Check ('parses: ' + $f.Name) ($errors.Count -eq 0) (($errors | ForEach-Object { $_.Message }) -join '; ')
    $text = [IO.File]::ReadAllText($f.FullName)
    Check ('ASCII only: ' + $f.Name) (-not ($text.ToCharArray() | Where-Object { [int]$_ -gt 127 }))
    $p51 = @(Get-Ps51Problems -Text $text)
    Check ('PowerShell 5.1 safe: ' + $f.Name) ($p51.Count -eq 0) ($p51 -join '; ')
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

# ---- portable copy detection (setup skips the SDK and the build there)
$portRoot = Join-Path ([IO.Path]::GetTempPath()) ('jarvis-port-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Force -Path $portRoot | Out-Null
    Check 'portable: an empty folder is not a portable copy' (-not (Test-PortableCopy -Root $portRoot))
    [IO.File]::WriteAllText((Join-Path $portRoot 'JARVIS.exe'), 'exe', [Text.Encoding]::ASCII)
    Check 'portable: JARVIS.exe with no source is a portable copy' (Test-PortableCopy -Root $portRoot)
    [IO.File]::WriteAllText((Join-Path $portRoot 'Jarvis.slnx'), '<Solution />', [Text.Encoding]::ASCII)
    Check 'portable: a source checkout is never treated as portable' (-not (Test-PortableCopy -Root $portRoot))
} finally { Remove-Item -LiteralPath $portRoot -Recurse -Force -ErrorAction SilentlyContinue }

# ---- GitHub Actions: every action is pinned to a full commit SHA
$workflowUses = @(Get-ChildItem -LiteralPath (Join-Path $root '.github\workflows') -Filter '*.yml' | ForEach-Object { [IO.File]::ReadAllText($_.FullName) -split "`n" } | Where-Object { $_ -match '^\s*(-\s*)?uses:' })
$unpinned = @($workflowUses | Where-Object { $_ -notmatch 'uses:\s+[^\s@]+@[0-9a-f]{40}\b' })
Check 'actions: every uses line is pinned to a 40-character commit SHA' ($workflowUses.Count -gt 0 -and $unpinned.Count -eq 0) ($unpinned -join ' | ')

# ---- uninstall: what is removed, what is kept, and what is never touched
$unRoot = Join-Path ([IO.Path]::GetTempPath()) 'jarvis-un-root'
$unLocal = Join-Path ([IO.Path]::GetTempPath()) 'jarvis-un-local'
$unPlan = @(Get-UninstallPlan -Root $unRoot -LocalAppData $unLocal)
$unAll = @($unPlan | ForEach-Object { $_.Paths })
Check 'uninstall: conversation history and memory are removed by default' (($unPlan | Where-Object { $_.Paths -contains (Join-Path $unRoot 'data\history.jsonl') }).Default -eq $true)
Check 'uninstall: the Google sign-in token is removed by default' (($unPlan | Where-Object { $_.Paths -contains (Join-Path $unRoot 'data\google-token.bin') }).Default -eq $true)
Check 'uninstall: the Brave token folder is removed by default' (($unPlan | Where-Object { $_.Paths -contains (Join-Path $unLocal 'JARVIS\browser') }).Default -eq $true)
Check 'uninstall: settings are kept by default' (($unPlan | Where-Object { $_.Paths -contains (Join-Path $unRoot 'config\user-settings.json') }).Default -eq $false)
Check 'uninstall: downloaded models are kept by default' (($unPlan | Where-Object { $_.Paths -contains (Join-Path $unRoot 'models') }).Default -eq $false)
Check 'uninstall: every planned path is inside a JARVIS folder' (@($unAll | Where-Object { -not (Test-SafeToDelete -Path $_ -Roots @($unRoot, (Join-Path $unLocal 'JARVIS'), (Join-Path $unLocal 'SalemJarvis'))) }).Count -eq 0)
Check 'uninstall: the program folder itself is never removable' (-not (Test-SafeToDelete -Path $unRoot -Roots @($unRoot) -Protected @($unRoot)))
Check 'uninstall: the old SalemJarvis folder itself may be removed' (Test-SafeToDelete -Path (Join-Path $unLocal 'SalemJarvis') -Roots @((Join-Path $unLocal 'SalemJarvis')))
Check 'uninstall: a folder above JARVIS is refused' (-not (Test-SafeToDelete -Path (Split-Path -Parent $unRoot) -Roots @($unRoot)))
Check 'uninstall: a sibling folder that only shares a name prefix is refused' (-not (Test-SafeToDelete -Path ($unRoot + 'X\file.txt') -Roots @($unRoot)))
Check 'uninstall: a file inside the root is allowed' (Test-SafeToDelete -Path (Join-Path $unRoot 'data\history.jsonl') -Roots @($unRoot))

# ---- moving the old SalemJarvis folder to JARVIS (nothing is lost, nothing is overwritten)
$migRoot = Join-Path ([IO.Path]::GetTempPath()) ('jarvis-mig-' + [guid]::NewGuid().ToString('N'))
try {
    $oldA = Join-Path $migRoot 'SalemJarvis'
    $newA = Join-Path $migRoot 'JARVIS'
    New-Item -ItemType Directory -Force -Path (Join-Path $oldA 'browser\tokens') | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $oldA 'models\piper') | Out-Null
    [IO.File]::WriteAllText((Join-Path $oldA 'browser\tokens\brave'), 'token-from-old-jarvis', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $oldA 'models\piper\alan.onnx'), 'voice-from-old-jarvis', [Text.Encoding]::ASCII)
    $moveMsg = Move-LegacyFolder -OldPath $oldA -NewPath $newA
    $movedToken = (Get-Content -LiteralPath (Join-Path $newA 'browser\tokens\brave') -Raw)
    $movedVoice = (Get-Content -LiteralPath (Join-Path $newA 'models\piper\alan.onnx') -Raw)
    Check 'migrate: old folder is moved to JARVIS when JARVIS does not exist yet' ((-not (Test-Path -LiteralPath $oldA)) -and ($movedToken -eq 'token-from-old-jarvis') -and ($movedVoice -eq 'voice-from-old-jarvis') -and ($moveMsg -match 'Moved'))

    $oldB = Join-Path $migRoot 'SalemJarvis2'
    $newB = Join-Path $migRoot 'JARVIS2'
    New-Item -ItemType Directory -Force -Path (Join-Path $oldB 'models\piper') | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $newB 'models\piper') | Out-Null
    [IO.File]::WriteAllText((Join-Path $oldB 'models\piper\alan.onnx'), 'OLD', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $oldB 'settings.json'), 'old-settings', [Text.Encoding]::ASCII)
    [IO.File]::WriteAllText((Join-Path $newB 'models\piper\alan.onnx'), 'NEW', [Text.Encoding]::ASCII)
    $copyMsg = Move-LegacyFolder -OldPath $oldB -NewPath $newB
    $keptVoice = (Get-Content -LiteralPath (Join-Path $newB 'models\piper\alan.onnx') -Raw)
    $copiedSettings = (Get-Content -LiteralPath (Join-Path $newB 'settings.json') -Raw)
    Check 'migrate: files JARVIS already has are never overwritten' ($keptVoice -eq 'NEW')
    Check 'migrate: only missing files are copied and the old folder is kept' (($copiedSettings -eq 'old-settings') -and (Test-Path -LiteralPath $oldB) -and ($copyMsg -match 'Copied 1 missing'))

    Check 'migrate: a missing old folder gives an empty message' ((Move-LegacyFolder -OldPath (Join-Path $migRoot 'none') -NewPath $newA) -eq '')
} finally { Remove-Item -LiteralPath $migRoot -Recurse -Force -ErrorAction SilentlyContinue }

$pkgOut = Join-Path ([IO.Path]::GetTempPath()) ('jarvis-pkg-' + [guid]::NewGuid().ToString('N'))
try {
    & (Join-Path $root 'scripts\package.ps1') -SkipPublish -SkipSourceZip -OutputDir $pkgOut | Out-Null
    $version = [regex]::Match((Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw), '<Version>([^<]+)</Version>').Groups[1].Value
    $stage = Join-Rel $pkgOut 'JARVIS'
    $zip = Join-Path $pkgOut 'JARVIS.zip'
    Check 'package: folder and ZIP are made' ((Test-Path -LiteralPath $stage) -and (Test-Path -LiteralPath $zip))
    $shipped = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object { ($_.FullName.Substring($stage.Length).TrimStart('\', '/')) -replace '/', '\' })
    $bad = @($shipped | Where-Object { Test-PackageExcluded $_ })
    Check 'package: no private, secret or model file is shipped' ($bad.Count -eq 0) ($bad -join ', ')
    Check 'package: the start file is there' (Test-Path -LiteralPath (Join-Rel $stage 'Start JARVIS.cmd'))
    Check 'package: the setup script ships and the build script does not' ((Test-Path -LiteralPath (Join-Rel $stage 'scripts\setup.ps1')) -and (-not (Test-Path -LiteralPath (Join-Rel $stage 'scripts\build.ps1'))))
    Check 'package: the Setup JARVIS.cmd launcher is there' (Test-Path -LiteralPath (Join-Rel $stage 'Setup JARVIS.cmd'))
    Check 'package: the app config ships without user settings' ((Test-Path -LiteralPath (Join-Rel $stage 'config\jarvis.json')) -and (-not (Test-Path -LiteralPath (Join-Rel $stage 'config\user-settings.json'))))
    $sumFile = Join-Path $pkgOut 'SHA256SUMS.txt'
    $sumLine = @(Get-Content -LiteralPath $sumFile | Where-Object { $_ -like ('*' + (Split-Path -Leaf $zip)) }) | Select-Object -First 1
    $expected = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Check 'package: SHA-256 in SHA256SUMS.txt matches the ZIP' ([bool]$sumLine -and ($sumLine.Split(' ')[0] -eq $expected))
    # The self-update path: JARVIS passes -WaitPid and -Restart; a dry run with them reads the ZIP and changes nothing.
    $dry = & (Get-Process -Id $PID).Path -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'scripts\update-from-zip.ps1') -ZipPath $zip -DryRun -WaitPid 0 -Restart 2>&1
    Check 'update from ZIP: the self-update options are accepted (dry run, nothing started)' (($LASTEXITCODE -eq 0) -and (($dry -join ' ') -notmatch 'Started JARVIS')) ($dry -join ' | ')
} finally { Remove-Item -LiteralPath $pkgOut -Recurse -Force -ErrorAction SilentlyContinue }

# ---- speech and voice files: every part counted, not just two (11 Dec: a stopped run counted as downloaded)
$soundRoot = Join-Path ([IO.Path]::GetTempPath()) ('jarvis-sound-' + [guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Force $soundRoot | Out-Null
    Check 'sound: an empty folder misses all 7 parts' (@(Get-MissingSoundParts -Root $soundRoot).Count -eq 7)
    Check 'sound: both scripts are needed then, each once' ((@(Get-SoundScripts -Missing (Get-MissingSoundParts -Root $soundRoot)) -join ',') -eq 'setup-speech.ps1,setup-kokoro-wake.ps1')
    foreach ($part in (Get-SoundParts -Root $soundRoot)) {
        if ($part.Path -notlike '*speaker*') {
            $file = Join-Path $soundRoot $part.Path
            New-Item -ItemType Directory -Force (Split-Path -Parent $file) | Out-Null
            Set-Content -LiteralPath $file -Value 'x'
        }
    }
    $left = @(Get-MissingSoundParts -Root $soundRoot)
    Check 'sound: the Kokoro voice there but no voiceprint is still missing something' (($left.Count -eq 1) -and ($left[0].Name -like '*voiceprint*'))
    Check 'sound: the voiceprint is an extra, not required' (-not $left[0].Required)
    Check 'sound: only the voice script runs for it' ((@(Get-SoundScripts -Missing $left) -join ',') -eq 'setup-kokoro-wake.ps1')
    Check 'sound: whisper and Kokoro are required' (@(Get-SoundParts -Root $soundRoot | Where-Object { $_.Required }).Count -eq 4)
    $speakerFile = Join-Path $soundRoot 'models\speaker\wespeaker_en_voxceleb_resnet34_LM.onnx'
    New-Item -ItemType Directory -Force (Split-Path -Parent $speakerFile) | Out-Null
    Set-Content -LiteralPath $speakerFile -Value 'x'
    Check 'sound: all here, nothing missing' (@(Get-MissingSoundParts -Root $soundRoot).Count -eq 0)
    $sys = Join-Path $soundRoot 'sys'
    New-Item -ItemType Directory -Force $sys | Out-Null
    Check 'vc runtime: an empty system folder has none' (-not (Test-VcRuntime -SystemDir $sys))
    Set-Content -LiteralPath (Join-Path $sys 'msvcp140.dll') -Value 'x'
    Check 'vc runtime: one of the two DLLs is not enough' (-not (Test-VcRuntime -SystemDir $sys))
    Set-Content -LiteralPath (Join-Path $sys 'vcruntime140_1.dll') -Value 'x'
    Check 'vc runtime: both DLLs is installed' (Test-VcRuntime -SystemDir $sys)
    # what run.ps1 checks before starting JARVIS (11 Dec: friends started him without a model, voices or the runtime)
    $models = Join-Path $soundRoot 'ollama-models'
    Check 'gaps: the model manifest path' ((Get-OllamaManifestPath -ModelsDir 'C:\m' -Model 'qwen3:8b') -eq 'C:\m\manifests\registry.ollama.ai\library\qwen3\8b')
    Check 'gaps: a name without a tag is latest' ((Get-OllamaManifestPath -ModelsDir 'C:\m' -Model 'nomic-embed') -like '*\nomic-embed\latest')
    $gaps = (Get-SetupGaps -Root $soundRoot -SystemDir $sys -OllamaExe '' -ModelsDir $models -Built $false)
    Check 'gaps: not built and no Ollama are both listed' ((($gaps -join '|') -match 'not built') -and (($gaps -join '|') -match 'Ollama'))
    $gaps = (Get-SetupGaps -Root $soundRoot -SystemDir $sys -OllamaExe 'C:\ollama.exe' -ModelsDir $models -Built $true)
    Check 'gaps: Ollama there but no model lists the model only' (($gaps.Count -eq 1) -and ($gaps[0] -match 'qwen3:8b'))
    $manifest = Get-OllamaManifestPath -ModelsDir $models -Model 'qwen3:8b'
    New-Item -ItemType Directory -Force (Split-Path -Parent $manifest) | Out-Null
    Set-Content -LiteralPath $manifest -Value '{}'
    Check 'gaps: everything there, nothing missing' ((Get-SetupGaps -Root $soundRoot -SystemDir $sys -OllamaExe 'C:\ollama.exe' -ModelsDir $models -Built $true).Count -eq 0)
} finally { Remove-Item -LiteralPath $soundRoot -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host ''
if ($script:failed.Count -eq 0) {
    Write-Host ('{0} passed, 0 failed.' -f $script:passed) -ForegroundColor Green
    exit 0
}
Write-Host ('{0} passed, {1} failed: {2}' -f $script:passed, $script:failed.Count, ($script:failed -join ' | ')) -ForegroundColor Red
exit 1
