Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Write-SetupJson($Path, $Value) {
    $json = ConvertTo-Json -InputObject $Value -Depth 15
    [IO.File]::WriteAllText($Path, "$json`r`n", [Text.UTF8Encoding]::new($false))
}

function Get-PlainFiles([string] $Root) {
    $directory = Get-Item -LiteralPath $Root -Force
    if (!$directory.PSIsContainer -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular directory at $Root."
    }
    foreach ($entry in Get-ChildItem -LiteralPath $Root -Force) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Package files must be regular files or directories. Found $($entry.FullName)."
        }
        if ($entry.PSIsContainer) { Get-PlainFiles $entry.FullName }
        else { $entry }
    }
}

function Get-BundleFileIndex([string] $Root) {
    $rootPath = (Get-Item -LiteralPath $Root).FullName.TrimEnd('\')
    $index = @{}
    foreach ($file in Get-PlainFiles $rootPath) {
        $relative = $file.FullName.Substring($rootPath.Length + 1).Replace('\', '/')
        if ($relative -ne 'bundle.json') { $index.Add($relative, $file.FullName) }
    }
    return $index
}

function Read-SetupBundle([string] $Root) {
    $index = Get-BundleFileIndex $Root
    $manifest = Get-Content -LiteralPath (Join-Path $Root 'bundle.json') -Raw | ConvertFrom-Json
    if ($manifest.format -ne 1 -or $manifest.architecture -ne 'x64' -or $manifest.kind -notin @('full', 'update')) {
        throw 'This installer requires a format 1 x64 bundle.'
    }
    if (!($manifest.version -as [version])) { throw 'Invalid bundle version.' }

    $required = @{
        glazewm = 'setup.msi'; zebar = 'setup.msi'; webview2 = 'setup.exe'; vcredist = 'setup.exe'
        launcher = 'GlazeLauncher.exe', 'GlazeLauncher.runtimeconfig.json', 'GlazeSupervisor.exe', 'coreclr.dll', 'e_sqlite3.dll'
        index = 'GlazeIndex.exe'; collector = 'zebar-cpu-collector.exe'; widgets = 'dist/bar.html'
    }
    $components = @{}
    $seen = @{}
    foreach ($component in $manifest.components) {
        $id = [string] $component.id
        if (!$required.ContainsKey($id) -or $components.ContainsKey($id) -or !($component.version -as [version])) {
            throw "Invalid or duplicate component '$id'."
        }
        if ($manifest.kind -eq 'update' -and $id -in @('glazewm', 'zebar', 'webview2', 'vcredist')) {
            throw "Vendor package '$id' belongs in a full bundle."
        }
        foreach ($file in $component.files) {
            $key = [string] $file.path
            if (!$key.StartsWith("payload/$id/", [StringComparison]::OrdinalIgnoreCase) -or
                $seen.ContainsKey($key) -or !$index.ContainsKey($key) -or $file.sha256 -notmatch '^[a-f0-9]{64}$') {
                throw "Invalid, duplicate, or missing bundle file '$key'."
            }
            if ((Get-FileHash -LiteralPath $index[$key] -Algorithm SHA256).Hash -ne $file.sha256) {
                throw "SHA-256 mismatch for '$key'."
            }
            $seen[$key] = $true
        }
        foreach ($name in $required[$id]) {
            if (!$seen.ContainsKey("payload/$id/$name")) { throw "Component '$id' is missing '$name'." }
        }
        if ($id -eq 'launcher') {
            $runtime = Get-Content -LiteralPath $index['payload/launcher/GlazeLauncher.runtimeconfig.json'] -Raw | ConvertFrom-Json
            if ('Microsoft.WindowsDesktop.App' -notin @($runtime.runtimeOptions.includedFrameworks.name)) {
                throw 'GlazeLauncher must be a self-contained Windows Desktop publish.'
            }
        }
        $components.Add($id, $component)
    }
    if ($components.Count -eq 0 -or $seen.Count -ne $index.Count) { throw 'The manifest must list every payload file.' }
    if ($manifest.kind -eq 'full') {
        foreach ($id in $required.Keys) {
            if (!$components.ContainsKey($id)) { throw "The full bundle is missing '$id'." }
        }
        if (!$seen.ContainsKey('payload/widgets/zpack.json')) { throw 'The full bundle must include the widget manifest.' }
    }
    return [pscustomobject]@{ Manifest = $manifest; Components = $components }
}

function Assert-SetupDependencies($Components, [hashtable] $Versions) {
    foreach ($component in $Components) {
        foreach ($dependency in $component.requires.PSObject.Properties) {
            $actual = $Versions[$dependency.Name]
            if (!$actual -or [version] $actual -ne [version] $dependency.Value) {
                throw "Component '$($component.id)' requires $($dependency.Name) $($dependency.Value). Bundle matching components together."
            }
        }
    }
}

Export-ModuleMember -Function Write-SetupJson, Get-PlainFiles, Get-BundleFileIndex, Read-SetupBundle, Assert-SetupDependencies
