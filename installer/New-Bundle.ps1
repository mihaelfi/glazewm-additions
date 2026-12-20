#requires -Version 5.1
# Makes a release folder from the built payloads: a full bundle (everything an offline PC needs) or a component update.
# See README.md ("Build a release"); Build-Release.ps1 builds the payloads and runs this.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [version] $ReleaseVersion,
    [Parameter(Mandatory)] [string] $OutputDirectory,
    [ValidateSet('Full', 'Launcher', 'Widgets', 'Collector', 'Index', 'Browser', 'VsCode')] [string[]] $Include = @('Full'),
    [string] $DependenciesDirectory,
    [string] $LauncherPublish,
    [version] $WebViewVersion,
    [version] $VcRuntimeVersion,
    [version] $CollectorVersion,
    [version] $ZebarVersion = '3.3.1',
    [switch] $WithWidgetManifest,
    # The plugins repository (default: glazelauncher-plugins next to this repository). The browser extension comes from
    # its browser\extension folder and the VS Code extension from its built vscode folder, unless the next two say otherwise.
    [string] $PluginsRepository,
    # The browser extension folder, and the PEM private key whose public half its manifest pins. Keep the key outside
    # every repository.
    [string] $BrowserExtension,
    [string] $ExtensionKey,
    [string] $SignedBrowserCrx,
    # The VS Code extension: a .vsix, or the built extension folder (packed here).
    [string] $VsCodeExtension
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\Bundle.psm1" -Force
Import-Module "$PSScriptRoot\Setup.psm1" -Force
Import-Module "$PSScriptRoot\Plugins.psm1" -Force
if (!$DependenciesDirectory) { $DependenciesDirectory = Join-Path $PSScriptRoot 'out\dependencies' }
if (!$LauncherPublish) { $LauncherPublish = Join-Path $PSScriptRoot 'out\launcher' }

$repo = Split-Path -Parent $PSScriptRoot
if (!$PluginsRepository) { $PluginsRepository = Join-Path (Split-Path -Parent $repo) 'glazelauncher-plugins' }
$full = 'Full' -in $Include
if ($full -and $Include.Count -ne 1) { throw 'Select Full or a list of update components.' }
if ($full -and (!$WebViewVersion -or !$VcRuntimeVersion)) {
    throw 'For a full bundle, specify the runtime versions of the WebView2 and VC++ offline installers.'
}
# A full bundle carries everything, the launcher's plugins included.
if ($full) { $Include = @('Launcher', 'Widgets', 'Collector', 'Index', 'Browser'); $WithWidgetManifest = $true }
$withBrowser = 'Browser' -in $Include
$withVsCode = 'VsCode' -in $Include
if ('Collector' -in $Include) { $CollectorVersion = $ReleaseVersion }
if ('Widgets' -in $Include -and !$CollectorVersion) {
    throw 'For a widget-only update specify the compatible -CollectorVersion, or include the collector.'
}
if ($withBrowser) {
    if (!$BrowserExtension) { $BrowserExtension = Join-Path $PluginsRepository 'browser\extension' }
    if ([bool]$ExtensionKey -eq [bool]$SignedBrowserCrx) { throw 'Specify exactly one of -ExtensionKey or -SignedBrowserCrx.' }
    if (!(Test-Path -LiteralPath (Join-Path $BrowserExtension 'manifest.json'))) { throw "No browser extension at '$BrowserExtension'. Pass -BrowserExtension or -PluginsRepository." }
}
if ($withVsCode) {
    if (!$VsCodeExtension) { $VsCodeExtension = Join-Path $PluginsRepository 'vscode' }
    if (!(Test-Path -LiteralPath $VsCodeExtension)) { throw "No VS Code extension at '$VsCodeExtension'. Pass -VsCodeExtension or -PluginsRepository." }
}

$temporary = [Collections.Generic.List[string]]::new()
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$createdOutput = $false
try {
    $repositorySource = Get-GitSource $repo
    $pluginSource = $null
    $warnings = [Collections.Generic.List[string]]::new()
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
            $sources[$id] = @{ Version = $version; Inputs = [ordered]@{ $destinationName = $source }; Requires = @{}; Source = $null }
        }
    }
    if ('Launcher' -in $Include) {
        $inputs = [ordered]@{}
        $publishRoot = (Get-Item -LiteralPath $LauncherPublish).FullName.TrimEnd('\')
        foreach ($file in Get-PlainFiles $publishRoot) {
            if ($file.Extension -ne '.pdb') { $inputs[$file.FullName.Substring($publishRoot.Length + 1)] = $file.FullName }
        }
        $inputs['GlazeSupervisor.exe'] = Join-Path $repo 'supervisor\target\release\GlazeSupervisor.exe'
        $inputs['GlazeBrowserHost.exe'] = Join-Path $repo 'browser-host\target\release\GlazeBrowserHost.exe'
        $sources['launcher'] = @{ Version = $ReleaseVersion; Inputs = $inputs; Requires = @{}; Source = $repositorySource }
        $warnings.Add((Get-StalePayloadWarning 'The launcher publish' @(Join-Path $publishRoot 'GlazeLauncher.exe') (Join-Path $repo 'launcher')))
        $warnings.Add((Get-StalePayloadWarning 'GlazeSupervisor.exe' @($inputs['GlazeSupervisor.exe']) (Join-Path $repo 'supervisor')))
        $warnings.Add((Get-StalePayloadWarning 'GlazeBrowserHost.exe' @($inputs['GlazeBrowserHost.exe']) (Join-Path $repo 'browser-host')))
        $launcherVersion = Get-FileProductVersion (Join-Path $publishRoot 'GlazeLauncher.exe')
        if (!$launcherVersion.StartsWith($ReleaseVersion.ToString())) {
            $warnings.Add("GlazeLauncher.exe reports version '$launcherVersion'. Build it with -p:Version=$ReleaseVersion (Build-Release.ps1 does).")
        }
    }
    if ('Index' -in $Include) {
        $exe = Join-Path $repo 'indexer\target\release\GlazeIndex.exe'
        $sources['index'] = @{ Version = $ReleaseVersion; Inputs = @{ 'GlazeIndex.exe' = $exe }; Requires = @{}; Source = $repositorySource }
        $warnings.Add((Get-StalePayloadWarning 'GlazeIndex.exe' @($exe) (Join-Path $repo 'indexer')))
    }
    if ('Collector' -in $Include) {
        $exe = Join-Path $repo 'zebar-cpu\target\release\zebar-cpu-collector.exe'
        $sources['collector'] = @{ Version = $CollectorVersion; Inputs = @{ 'zebar-cpu-collector.exe' = $exe }; Requires = @{}; Source = $repositorySource }
        $warnings.Add((Get-StalePayloadWarning 'The collector' @($exe) (Join-Path $repo 'zebar-cpu\native')))
    }
    if ('Widgets' -in $Include) {
        $inputs = [ordered]@{}
        $dist = Join-Path $repo 'zebar-cpu\dist'
        foreach ($file in Get-PlainFiles $dist) {
            $inputs['dist\' + $file.FullName.Substring($dist.Length + 1)] = $file.FullName
        }
        $inputs['zpack.json'] = Join-Path $repo 'zebar-cpu\zpack.json'
        Assert-WidgetEntries (Read-SetupJson $inputs['zpack.json']) $dist
        $sources['widgets'] = @{ Version = $ReleaseVersion; Inputs = $inputs; Requires = @{
            zebar = $ZebarVersion.ToString(); collector = $CollectorVersion.ToString()
        }; Source = $repositorySource }
        $warnings.Add((Get-StalePayloadWarning 'The widget build' @(Join-Path $dist 'bar.html') (Join-Path $repo 'zebar-cpu\src')))
    }
    if ($withBrowser) {
        $extensionRoot = (Get-Item -LiteralPath $BrowserExtension).FullName.TrimEnd('\')
        $pluginSource = Get-GitSource $extensionRoot
        $extensionVersion = [version] (Read-SetupJson (Join-Path $extensionRoot 'manifest.json')).version
        $inputs = [ordered]@{}
        if ($ExtensionKey) { $ExtensionKey = (Get-Item -LiteralPath $ExtensionKey).FullName }
        foreach ($file in Get-PlainFiles $extensionRoot) {
            if ($file.FullName -eq $ExtensionKey -or $file.Extension -in '.pem','.key','.pfx','.p12','.dpapi','.crx') {
                throw 'Keep keys, backups and packages outside the browser extension folder.'
            }
            $inputs['extension\' + $file.FullName.Substring($extensionRoot.Length + 1)] = $file.FullName
        }
        if ($SignedBrowserCrx) {
            $crxPath = (Get-Item -LiteralPath $SignedBrowserCrx).FullName
        } else {
            $crxPath = Join-Path ([IO.Path]::GetTempPath()) ('GlazeLauncher-' + [guid]::NewGuid().ToString('N') + '.crx')
            $temporary.Add($crxPath)
            $null = New-ExtensionCrx $extensionRoot $ExtensionKey $crxPath
        }
        Assert-ExtensionCrx $extensionRoot $crxPath (Get-BrowserExtensionId)
        $inputs['GlazeLauncher.crx'] = $crxPath
        $sources['browser'] = @{ Version = $extensionVersion; Inputs = $inputs; Requires = @{}; Source = $pluginSource }
    }
    if ($withVsCode) {
        $item = Get-Item -LiteralPath $VsCodeExtension
        if ($item.PSIsContainer) {
            $vsixPath = Join-Path ([IO.Path]::GetTempPath()) ('glazelauncher-' + [guid]::NewGuid().ToString('N') + '.vsix')
            $temporary.Add($vsixPath)
            $vsix = New-VsCodeVsix $item.FullName $vsixPath
            $warnings.Add((Get-StalePayloadWarning 'The VS Code extension build' @(Get-ChildItem -LiteralPath (Join-Path $item.FullName 'out') -Recurse -File | ForEach-Object FullName) (Join-Path $item.FullName 'src')))
        } else {
            $vsixPath = $item.FullName
            $vsix = Read-VsCodeVsix $vsixPath
        }
        if ($vsix.Id -ne (Get-VsCodeExtensionId)) { throw "The VS Code extension is $($vsix.Id); setup expects $(Get-VsCodeExtensionId)." }
        $vsCodeSource = Get-GitSource $item.FullName
        if (!$pluginSource) { $pluginSource = $vsCodeSource }
        $sources['vscode'] = @{ Version = [version] $vsix.Version; Inputs = @{ 'glazelauncher.vsix' = $vsixPath }; Requires = @{}; Source = $vsCodeSource }
    }
    foreach ($item in $sources.Values) {
        foreach ($source in $item.Inputs.Values) {
            $file = Get-Item -LiteralPath $source
            if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Not a regular release file '$source'."
            }
        }
    }
    # Our own payloads must not carry this PC's paths (its user name and folders); Build-Release.ps1 maps them away.
    $buildPaths = @(
        foreach ($path in @($repo, $PluginsRepository, $env:USERPROFILE, $env:CARGO_HOME)) {
            if (!$path) { continue }
            $fullPath = [IO.Path]::GetFullPath($path).TrimEnd('\')
            if ($fullPath.Length -gt 3) { $fullPath; $fullPath.Replace('\', '/') }
        }
    )
    foreach ($id in $sources.Keys) {
        if ($id -in @('glazewm', 'zebar', 'vcredist', 'webview2')) { continue }
        $inputs = $sources[$id].Inputs
        $leaks = @(foreach ($name in $inputs.Keys) { if (@(Find-BuildPaths $inputs[$name] $buildPaths).Count) { $name } })
        if ($leaks.Count) {
            $warnings.Add("The $id payload contains this PC's build paths (user name and folders) in $(($leaks | Select-Object -First 5) -join ', ')$(if ($leaks.Count -gt 5) { ' and more' }). Build with Build-Release.ps1, which maps them away.")
        }
    }
    foreach ($named in @(@('glazewm-additions', $repositorySource), @('glazelauncher-plugins', $pluginSource))) {
        if ($named[1] -and $named[1].dirty) { $warnings.Add("$($named[0]) has uncommitted changes; the bundle records commit $($named[1].commit) with them.") }
    }

    if (Test-Path -LiteralPath $output) { throw "Choose a new output directory. '$output' already exists." }
    $null = [IO.Directory]::CreateDirectory($output)
    $createdOutput = $true
    $bundle = Join-Path $output 'Bundle'
    $components = @(
        foreach ($id in $sources.Keys) {
            $item = $sources[$id]
            $fileVersions = [ordered]@{}
            $files = @(
                foreach ($name in $item.Inputs.Keys) {
                    $relative = "payload/$id/" + $name.Replace('\', '/')
                    $target = Join-Path $bundle $relative
                    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $target))
                    Copy-Item -LiteralPath $item.Inputs[$name] -Destination $target
                    # Programs with a version resource (the launcher's) record it; setup checks it again.
                    if ($id -notin @('glazewm', 'zebar', 'vcredist', 'webview2') -and $name -like '*.exe' -and !$name.Contains('\')) {
                        $version = Get-FileProductVersion $target
                        if ($version) { $fileVersions[$name] = $version }
                    }
                    @{ path = $relative; sha256 = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash.ToLowerInvariant() }
                }
            )
            $component = [ordered]@{ id = $id; version = $item.Version.ToString(); requires = $item.Requires; files = $files }
            if ($item.Source -or $fileVersions.Count) {
                $component.build = [ordered]@{
                    commit = $(if ($item.Source) { $item.Source.commit } else { $null })
                    dirty = $(if ($item.Source) { $item.Source.dirty } else { $null })
                    fileVersions = $fileVersions
                }
            }
            $component
        }
    )
    $kind = if ($full) { 'full' } else { 'update' }
    $manifest = [ordered]@{ format = 1; kind = $kind; architecture = 'x64'; version = $ReleaseVersion.ToString() }
    $manifest.source = [ordered]@{ repository = $repositorySource; plugins = $pluginSource }
    $manifest.components = $components
    Write-SetupJson (Join-Path $bundle 'bundle.json') $manifest
    $null = Read-SetupBundle $bundle
    # Keep PowerShell scripts away from the two launchers in Explorer, including
    # when Windows hides file extensions. Retain Tools\Install.cmd for automation.
    $tools = (New-Item -Path (Join-Path $output 'Tools') -ItemType Directory).FullName
    foreach ($file in @('Install.ps1','Install.cmd','Uninstall.cmd','Wizard.ps1','Wizard.xaml','BrowserGuide.ps1','BrowserGuide.xaml','Bundle.psm1','Setup.psm1','Plugins.psm1','glazewm.yaml')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $tools
    }
    foreach ($file in 'CLI Installer.cmd','README.md') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $output
    }
    $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $gui = Join-Path $output 'GUI Installer.exe'
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /reference:System.Windows.Forms.dll "/out:$gui" (Join-Path $PSScriptRoot 'GuiInstaller.cs')
    if ($LASTEXITCODE -or !(Test-Path -LiteralPath $gui)) { throw 'Could not build the graphical installer.' }
    if ($full) {
        Copy-Item -LiteralPath $trustDirectory -Destination $tools -Recurse
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'diagnostics') -Destination $tools -Recurse
    }
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $output
    foreach ($warning in $warnings) { if ($warning) { Write-Warning $warning } }
    Write-Host "Verified $kind bundle $ReleaseVersion in $output ($(@($sources.Keys) -join ', '))."
    $createdOutput = $false
} finally {
    foreach ($path in $temporary) { Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue }
    # A failed run leaves no half-made release behind.
    if ($createdOutput) { Remove-Item -LiteralPath $output -Recurse -Force -ErrorAction SilentlyContinue }
}
