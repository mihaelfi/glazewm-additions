#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [version] $ReleaseVersion,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [ValidateSet('Full', 'Launcher', 'Widgets', 'Collector', 'Index')] [string[]] $Include = @('Full'),
    [string] $DependenciesDirectory,
    [string] $LauncherPublish,
    [version] $WebViewVersion,
    [version] $VcRuntimeVersion,
    [version] $CollectorVersion,
    [version] $ZebarVersion = '3.3.1',
    [switch] $WithWidgetManifest
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\Bundle.psm1" -Force
if (!$DependenciesDirectory) { $DependenciesDirectory = Join-Path $PSScriptRoot 'out\dependencies' }
if (!$LauncherPublish) { $LauncherPublish = Join-Path $PSScriptRoot 'out\launcher' }

$repo = Split-Path -Parent $PSScriptRoot
$full = 'Full' -in $Include
if ($full -and $Include.Count -ne 1) { throw 'Select Full or a list of update components.' }
if ($full -and (!$WebViewVersion -or !$VcRuntimeVersion)) {
    throw 'For a full bundle, specify the runtime versions of the WebView2 and VC++ offline installers.'
}
if ($full) { $Include = @('Launcher', 'Widgets', 'Collector', 'Index'); $WithWidgetManifest = $true }
if ('Collector' -in $Include) { $CollectorVersion = $ReleaseVersion }
if ('Widgets' -in $Include -and !$CollectorVersion) {
    throw 'For a widget-only update specify the compatible -CollectorVersion, or include the collector.'
}

$sources = [ordered]@{}
if ($full) {
    $trustDirectory = Join-Path $PSScriptRoot 'trust'
    & (Join-Path $trustDirectory 'Repair-GlazeTrust.ps1') -CheckOnly
    if ($ZebarVersion -ne [version] '3.3.1') { throw 'This full-bundle recipe pins Zebar 3.3.1.' }
    $vendors = [ordered]@{
        glazewm = @('standalone-glazewm-v3.10.1-x64.msi', 'setup.msi', [version] '3.10.1')
        zebar = @('zebar-v3.3.1-opt1-x64.msi', 'setup.msi', $ZebarVersion)
        vcredist = @('vc_redist.x64.exe', 'setup.exe', $VcRuntimeVersion)
        webview2 = @('MicrosoftEdgeWebView2RuntimeInstallerX64.exe', 'setup.exe', $WebViewVersion)
    }
    $pinnedHashes = @{
        glazewm = 'ad4122dd4420690e502e7df3ce8d1e4772bf1246cc815db0dd2aaac0e4dc583f'
        zebar = '1d5584be8def58f828d55ed09cee52fe80fdd60ea118141f37963aa80e902c28'
    }
    foreach ($id in $vendors.Keys) {
        $name, $destinationName, $version = $vendors[$id]
        $source = Join-Path $DependenciesDirectory $name
        if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing offline prerequisite '$source'." }
        if ($pinnedHashes.ContainsKey($id) -and
            (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $pinnedHashes[$id]) {
            throw "The '$name' checksum differs from the pinned upstream release."
        }
        $sources[$id] = @{ Version = $version; Inputs = [ordered]@{ $destinationName = $source }; Requires = @{} }
    }
}
if ('Launcher' -in $Include) {
    $inputs = [ordered]@{}
    $publishRoot = (Get-Item -LiteralPath $LauncherPublish).FullName.TrimEnd('\')
    foreach ($file in Get-PlainFiles $publishRoot) {
        if ($file.Extension -ne '.pdb') { $inputs[$file.FullName.Substring($publishRoot.Length + 1)] = $file.FullName }
    }
    $inputs['GlazeSupervisor.exe'] = Join-Path $repo 'supervisor\target\release\GlazeSupervisor.exe'
    $sources['launcher'] = @{ Version = $ReleaseVersion; Inputs = $inputs; Requires = @{} }
}
if ('Index' -in $Include) {
    $sources['index'] = @{ Version = $ReleaseVersion; Inputs = @{
        'GlazeIndex.exe' = Join-Path $repo 'indexer\target\release\GlazeIndex.exe'
    }; Requires = @{} }
}
if ('Collector' -in $Include) {
    $sources['collector'] = @{ Version = $CollectorVersion; Inputs = @{
        'zebar-cpu-collector.exe' = Join-Path $repo 'zebar-cpu\target\release\zebar-cpu-collector.exe'
    }; Requires = @{} }
}
if ('Widgets' -in $Include) {
    $inputs = [ordered]@{}
    $dist = Join-Path $repo 'zebar-cpu\dist'
    foreach ($file in Get-PlainFiles $dist) {
        $inputs['dist\' + $file.FullName.Substring($dist.Length + 1)] = $file.FullName
    }
    if ($WithWidgetManifest) { $inputs['zpack.json'] = Join-Path $repo 'zebar-cpu\zpack.json' }
    $sources['widgets'] = @{ Version = $ReleaseVersion; Inputs = $inputs; Requires = @{
        zebar = $ZebarVersion.ToString(); collector = $CollectorVersion.ToString()
    } }
}
foreach ($item in $sources.Values) {
    foreach ($source in $item.Inputs.Values) {
        $file = Get-Item -LiteralPath $source
        if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Not a regular release file '$source'."
        }
    }
}

$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory. '$output' already exists." }
$null = [IO.Directory]::CreateDirectory($output)
$bundle = Join-Path $output 'Bundle'
$components = @(
    foreach ($id in $sources.Keys) {
        $item = $sources[$id]
        $files = @(
            foreach ($name in $item.Inputs.Keys) {
                $relative = "payload/$id/" + $name.Replace('\', '/')
                $target = Join-Path $bundle $relative
                $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $target))
                Copy-Item -LiteralPath $item.Inputs[$name] -Destination $target
                @{ path = $relative; sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() }
            }
        )
        @{ id = $id; version = $item.Version.ToString(); requires = $item.Requires; files = $files }
    }
)
$kind = if ($full) { 'full' } else { 'update' }
Write-SetupJson (Join-Path $bundle 'bundle.json') @{
    format = 1; kind = $kind; architecture = 'x64'; version = $ReleaseVersion.ToString(); components = $components
}
$null = Read-SetupBundle $bundle
foreach ($file in @('Install.ps1', 'Bundle.psm1', 'Setup.psm1', 'Install.cmd', 'glazewm.yaml', 'README.md')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $output
}
if ($full) {
    Copy-Item -LiteralPath $trustDirectory -Destination $output -Recurse
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'diagnostics') -Destination $output -Recurse
}
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $output
Write-Host "Verified $kind bundle $ReleaseVersion in $output."
