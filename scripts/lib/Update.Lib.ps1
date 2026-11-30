# Helpers for packaging and updating JARVIS. Used by scripts\package.ps1, scripts\update-from-zip.ps1 and the tests.
# Written for Windows PowerShell 5.1 and PowerShell 7 (ASCII only).

# Turns a relative path written with backslashes into a path on this system.
function Join-Rel([string]$Base, [string]$Relative) {
    return (Join-Path $Base ($Relative -replace '\\', [IO.Path]::DirectorySeparatorChar))
}

# Things a ZIP update never overwrites: your settings, downloaded models, tools, data and logs.
# config\user-settings.json holds what you changed in the HUD; google-client.json and mcp.json hold your own secrets.
function Get-PreservedRelativePaths {
    return @(
        'config\user-settings.json',
        'config\google-client.json',
        'config\mcp.json',
        'models',
        'tools',
        'data',
        'logs',
        'patches'
    )
}

# True when a file must never go into a package (or be copied by an update): private settings, tokens,
# logs, downloaded models, build output and planning notes. Paths are relative to the folder being packaged.
function Test-PackageExcluded([string]$Relative) {
    $parts = @($Relative -split '[\\/]' | Where-Object { $_ -ne '' })
    if ($parts.Count -eq 0) { return $false }
    $folders = @('.git', 'logs', 'data', 'models', 'tools', 'patches', 'bin', 'obj', '.vs', 'dist', '.claude', '.qodo')
    for ($i = 0; $i -lt $parts.Count - 1; $i++) {
        if ($folders -contains $parts[$i]) { return $true }
    }
    $name = $parts[$parts.Count - 1]
    if ($name -like 'user-settings*') { return $true }
    if (@('google-client.json', 'mcp.json', '.env') -contains $name) { return $true }
    if ($name -like '*.bak' -or $name -like '*.user' -or $name -like '*.log' -or $name -like '*.tmp') { return $true }
    if ($name -like 'NEXT_STEPS*') { return $true }
    return $false
}

# The files to copy from a newer ZIP's folder, as objects with Relative, Source and Destination.
# Anything under a preserved path is left out; so is any Git folder.
function Get-UpdateCopyPlan {
    param([string]$SourceRoot, [string]$DestinationRoot, [string[]]$Exclude = @())
    $preserved = @(Get-PreservedRelativePaths) + @($Exclude)
    $source = (Resolve-Path -LiteralPath $SourceRoot).ProviderPath.TrimEnd('\', '/')
    $plan = @()
    foreach ($file in (Get-ChildItem -LiteralPath $source -Recurse -File -Force)) {
        $relative = ($file.FullName.Substring($source.Length).TrimStart('\', '/')) -replace '/', '\'
        if ($relative -match '(^|\\)\.git(\\|$)') { continue }
        $skip = $false
        foreach ($keep in $preserved) {
            $k = ($keep.TrimEnd('\', '/')) -replace '/', '\'
            if ($relative -ieq $k -or $relative.StartsWith($k + '\', [StringComparison]::OrdinalIgnoreCase)) { $skip = $true; break }
        }
        if ($skip) { continue }
        $plan += [pscustomobject]@{
            Relative    = $relative
            Source      = $file.FullName
            Destination = (Join-Rel $DestinationRoot $relative)
        }
    }
    return $plan
}
