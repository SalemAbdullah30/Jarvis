# Fetches the speech and voice files that are missing, by running scripts\setup-speech.ps1 and
# scripts\setup-kokoro-wake.ps1 (each one skips what is already there and checks every file's SHA-256).
# Only called after a yes from the person at the keyboard (setup.ps1 and run.ps1 ask first).
# Needs scripts\lib\Setup.Lib.ps1 loaded. Returns the problems as text; never stops the caller.
function Install-SoundParts {
    param([string]$Root, $Missing)
    $problems = @()
    foreach ($script in (Get-SoundScripts -Missing $Missing)) {
        try {
            & (Join-Path $Root ('scripts\' + $script))
        } catch {
            $problems += ($script + ': ' + $_.Exception.Message)
        }
    }
    return ,$problems
}
