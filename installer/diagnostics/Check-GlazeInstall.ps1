#requires -Version 5.1
# Checks an installation against the bundle next to it, after setup on a test PC: the installed files, the
# prerequisites, the running apps, the sign-in entry and the plugins. Read-only; run it as the desktop user.
[CmdletBinding()]
param([string] $BundleDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$setup = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $setup 'Setup.psm1') -Force
Import-Module (Join-Path $setup 'Bundle.psm1') -Force
Import-Module (Join-Path $setup 'Plugins.psm1') -Force
if (!$BundleDirectory) {
    $media = if ((Split-Path $setup -Leaf) -eq 'Tools') { Split-Path $setup -Parent } else { $setup }
    $BundleDirectory = Join-Path $media 'Bundle'
}

$script:failures = 0
function Report([string] $Status, [string] $Text) {
    if ($Status -eq 'FAIL') { $script:failures++ }
    $color = switch ($Status) { 'PASS' { 'Green' } 'FAIL' { 'Red' } default { 'Gray' } }
    Write-Host ("[{0}] {1}" -f $Status, $Text) -ForegroundColor $color
}
function Check([bool] $Passed, [string] $Text) { Report $(if ($Passed) { 'PASS' } else { 'FAIL' }) $Text }

$sessionId = (Get-Process -Id $PID).SessionId
function Test-Running([string] $Path) {
    $name = [IO.Path]::GetFileNameWithoutExtension($Path)
    [bool] @(Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $sessionId -and (Get-SetupProcessPath $_) -eq $Path }).Count
}

$glzr = Join-Path $env:USERPROFILE '.glzr'
$launcherDir = Join-Path $glzr 'launcher'
$packDir = Join-Path $glzr 'zebar\cpu-activity'
$indexDir = Join-Path $env:LOCALAPPDATA 'Programs\GlazeIndex'
$browserDir = Join-Path $env:LOCALAPPDATA 'GlazeLauncher\browser'
$glazeExe = Join-Path $env:ProgramFiles 'glzr.io\GlazeWM\glazewm.exe'
$zebarExe = Join-Path $env:ProgramFiles 'glzr.io\Zebar\zebar.exe'
$statePath = Join-Path $env:LOCALAPPDATA 'GlazeDesktop\installation.json'

$os = [Environment]::OSVersion.Version
Report 'INFO' "Windows build $($os.Build), $env:PROCESSOR_ARCHITECTURE, user $env:USERNAME, session $sessionId."
$release = Read-SetupBundle (Get-Item -LiteralPath $BundleDirectory).FullName
Report 'INFO' "Bundle $($release.Manifest.kind) $($release.Manifest.version) ($BundleDirectory)."
if (!(Test-Path -LiteralPath $statePath)) {
    Report 'FAIL' "No installation record at $statePath; setup has not finished for this user."
    exit 1
}
$state = Read-SetupJson $statePath
$options = Get-EffectiveOptions $state.options (Join-Path $env:LOCALAPPDATA 'GlazeLauncher\settings.json') (Join-Path $packDir 'settings.json')
$installed = @{}
foreach ($entry in $state.versions.PSObject.Properties) { $installed[$entry.Name] = [string] $entry.Value }
Report 'INFO' ('Recorded answers: ' + (($options.PSObject.Properties | ForEach-Object { "$($_.Name)=$($_.Value -join ',')" }) -join '; '))

# The installed files match the bundle's (when the record says this bundle's version is installed).
$targets = [ordered]@{
    launcher = @($launcherDir, '', @())
    index = @($indexDir, '', @())
    collector = @($packDir, '', @())
    # Setup writes the detected Explorer path into shell-paths.json.
    widgets = @((Join-Path $packDir 'dist'), 'dist/', @('shell-paths.json'))
    browser = @((Join-Path $browserDir 'extension'), 'extension/', @())
}
foreach ($id in $targets.Keys) {
    if (!$release.Components.ContainsKey($id)) { continue }
    $component = $release.Components[$id]
    if (!$installed.ContainsKey($id)) { Report 'INFO' "$id is not installed (not chosen)."; continue }
    if ($installed[$id] -ne $component.version) { Report 'FAIL' "$id $($installed[$id]) is installed; the bundle has $($component.version)."; continue }
    $target, $prefix, $skip = $targets[$id]
    $result = Compare-InstalledFiles $component $target $prefix $skip
    Check (!$result.Missing.Count -and !$result.Different.Count -and $result.Checked) ("$id $($component.version): $($result.Checked) files in $target" +
        $(if ($result.Missing.Count) { "; missing $($result.Missing.Count) (e.g. $($result.Missing[0]))" }) +
        $(if ($result.Different.Count) { "; different $($result.Different.Count) (e.g. $($result.Different[0]))" }))
}

# Prerequisites.
$vc = Get-RegistryValue 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64' 'Version'
$webView = @(foreach ($key in @('HKLM:\SOFTWARE\WOW6432Node', 'HKCU:\SOFTWARE')) {
    Get-RegistryValue "$key\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" 'pv'
}) | Where-Object { $_ -as [version] } | Sort-Object { [version] $_ } -Descending | Select-Object -First 1
foreach ($pair in @(@('vcredist', $(if ($vc) { ([string] $vc).TrimStart('v') })), @('webview2', $webView))) {
    $id, $version = $pair
    if (!$release.Components.ContainsKey($id)) { continue }
    if ($id -eq 'webview2' -and !$options.zebar) { Report 'INFO' 'The bar is off. WebView2 is optional.'; continue }
    $needed = [version] $release.Components[$id].version
    Check ([bool] ($version -and [version] $version -ge $needed)) "$id $(if ($version) { $version } else { 'missing' }) (bundle $needed)"
}
Check (Test-Path -LiteralPath $glazeExe) "GlazeWM at $glazeExe"
if (Test-Path -LiteralPath $glazeExe) {
    $signature = Get-AuthenticodeSignature -LiteralPath $glazeExe
    Check ($signature.Status -eq 'Valid') "GlazeWM's signature is trusted ($($signature.Status); Tools\trust\Repair-GlazeTrust.cmd repairs it)"
}
if ($options.zebar) { Check (Test-Path -LiteralPath $zebarExe) "Zebar at $zebarExe" }

if ($options.zebar) {
    try {
        Assert-WidgetEntries (Read-SetupJson (Join-Path $packDir 'zpack.json')) (Join-Path $packDir 'dist')
        Report 'PASS' 'All required widget entries are installed'
    } catch { Report 'FAIL' $_.Exception.Message }
}
$link = Get-LauncherShortcut (Get-LauncherShortcutPath)
Check ($link -and $link.TargetPath -eq (Join-Path $launcherDir 'GlazeSupervisor.exe') -and $link.Arguments -eq '--open') 'The launcher shortcut targets the supervisor'

# The apps run in this session.
$apps = [ordered]@{ GlazeWM = $glazeExe; GlazeSupervisor = (Join-Path $launcherDir 'GlazeSupervisor.exe'); GlazeLauncher = (Join-Path $launcherDir 'GlazeLauncher.exe') }
if ($options.zebar) { $apps.Zebar = $zebarExe; $apps['the bar''s collector'] = Join-Path $packDir 'zebar-cpu-collector.exe' }
if ($options.index) { $apps.GlazeIndex = Join-Path $indexDir 'GlazeIndex.exe' }
foreach ($name in $apps.Keys) { Check (Test-Running $apps[$name]) "$name runs ($($apps[$name]))" }
if ($options.index) { Check (Test-Path -LiteralPath '\\.\pipe\GlazeIndex') 'GlazeIndex answers on its pipe' }

# Configuration and the sign-in entry.
$config = Join-Path $glzr 'glazewm\config.yaml'
Check ((Test-Path -LiteralPath $config) -and (Get-Content -LiteralPath $config -Raw -Encoding UTF8) -match "window_process:\s*\{\s*equals:\s*'zebar'") "The GlazeWM config ignores Zebar's windows ($config)"
$run = Get-RegistryValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' 'GlazeDesktop'
Check ([bool] $run -eq [bool] $options.autostart) "Sign-in entry $(if ($run) { 'present' } else { 'absent' }) (chosen: $(if ($options.autostart) { 'on' } else { 'off' }))"

# The plugins.
foreach ($browser in @($options.browserExtension | Where-Object { $_ })) {
    $keyPath = Join-Path 'Software' $(if ($browser -eq 'Edge') { 'Microsoft\Edge' } else { 'Google\Chrome' })
    $manifest = @(foreach ($root in @('HKCU:\', 'HKLM:\')) {
        Get-RegistryValue (Join-Path $root "$keyPath\NativeMessagingHosts\com.glazelauncher.browser") '(default)'
    }) | Select-Object -First 1
    $hostExe = if ($manifest -and (Test-Path -LiteralPath $manifest)) { (Read-SetupJson $manifest).path } else { $null }
    Check ([bool] ($hostExe -and (Test-Path -LiteralPath $hostExe))) "$browser's native messaging host is registered ($(if ($hostExe) { $hostExe } else { 'missing' }))"
    Report 'INFO' "$browser`: check by hand that GlazeLauncher is on in $(if ($browser -eq 'Edge') { 'edge://extensions' } else { 'chrome://extensions' })."
}
if ($options.vscodeExtension) {
    $vsCode = Find-VsCode
    if (!$vsCode) { Report 'FAIL' 'VS Code extension chosen, but VS Code is not found.' }
    else {
        $list = Invoke-VsCodeCli $vsCode.Cli @('--list-extensions', '--show-versions') 60
        $expected = if ($release.Components.ContainsKey('vscode')) { "$(Get-VsCodeExtensionId)@$($release.Components['vscode'].version)" } else { Get-VsCodeExtensionId }
        Check ($list.Output -match [regex]::Escape($expected)) "VS Code $($vsCode.Version) lists $expected"
    }
}

Write-Host ''
if ($script:failures) { Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'All checks passed.' -ForegroundColor Green
