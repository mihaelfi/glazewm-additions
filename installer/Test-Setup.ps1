#requires -Version 5.1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module "$PSScriptRoot\Setup.psm1" -Force
Import-Module "$PSScriptRoot\Bundle.psm1" -Force

function Assert($Passed, $Message) {
    if (!$Passed) { throw $Message }
}

$root = Join-Path ([IO.Path]::GetTempPath()) ('glazedesk-test-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($root)

# Setup must return while a resident process is up, and the child must not attach to the setup console.
$fixture = Join-Path $root 'test detached console.exe'
Add-Type -OutputAssembly $fixture -OutputType ConsoleApplication -TypeDefinition @'
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

public static class DetachedConsoleFixture {
    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList([Out] uint[] processes, uint count);

    public static void Main() {
        File.WriteAllText("console-count.tmp", GetConsoleProcessList(new uint[1], 1).ToString());
        File.Move("console-count.tmp", "console-count.txt");
        for (int i = 0; i < 150 && !File.Exists("finish"); i++) Thread.Sleep(100);
    }
}
'@
$child = [Diagnostics.Process]::GetProcessById((Start-SetupAppDetached $fixture))
try {
    $result = Join-Path $root 'console-count.txt'
    for ($i = 0; $i -lt 100 -and !(Test-Path -LiteralPath $result) -and !$child.HasExited; $i++) {
        Start-Sleep -Milliseconds 50
    }
    Assert (!$child.HasExited) 'The detached fixture must still run after setup proceeds.'
    Assert ((Get-Content -LiteralPath $result -Raw) -eq '0') 'The detached fixture must have no console.'
} finally {
    [IO.File]::WriteAllText((Join-Path $root 'finish'), '')
    if (!$child.WaitForExit(5000)) { $child.Kill() }
    $child.Dispose()
}

$options = Get-SetupOptions -Defaults
$options.barStyle = 'compact'
$options.barHeight = 42
$config = Get-GlazeConfig $options 'C:\Program Files\glzr.io\Zebar\zebar.exe'
Assert (([regex]::Matches($config, "(?m)^  - name: '[1-6][0-9]'\r?$")).Count -eq 60) 'Expected sixty workspaces.'
Assert (([regex]::Matches($config, '&group[1-6]_monitor 0')).Count -eq 6) 'Expected one anchor per monitor group.'
Assert ($config.Contains("top: '58px'")) 'The selected height must affect the GlazeWM gap.'
Assert ((Get-BarPreferences $options).metricDisplay.cpu -eq 'compact') 'The style must reach Zebar preferences.'
Assert (!(Get-LauncherPreferences $options).fileIndex.autoStart) 'Indexing must be opt-in.'
$options.zebar = $false
$config = Get-GlazeConfig $options ''
Assert (!$config.Contains('zebar.exe')) 'Disabled Zebar must stay out of GlazeWM startup.'
Assert ($config.Contains("top: '20px'")) 'Without the bar, use regular gaps.'

$repo = Split-Path -Parent $PSScriptRoot
$build = Join-Path $repo 'zebar-cpu\dist'
$widgetStage = New-ChangeStage (Join-Path $root 'staged-widgets') 'explorer' $build
$expectedExplorer = 'D:\Windows Install\explorer.exe'
Assert ((Get-WindowsExplorer) -eq (Join-Path ([Environment]::GetFolderPath('Windows')) 'explorer.exe')) 'Expected the Windows system directory.'
$explorer = Set-WidgetExplorerPath $widgetStage.Stage $expectedExplorer
Assert ((Set-WidgetExplorerPath $root 'C:\WINDOWS\explorer.exe') -ceq 'C:\Windows\explorer.exe') 'Legacy widgets require the original spelling.'
$shellPaths = Get-Content -LiteralPath (Join-Path $widgetStage.Stage 'shell-paths.json') -Raw | ConvertFrom-Json
Assert ($shellPaths.explorer -ceq $expectedExplorer) 'Expected the detected Explorer path in the staged JSON.'
$templatePath = Join-Path $repo 'zebar-cpu\zpack.json'
$widgets = Get-InstalledWidgetManifest $templatePath $root $explorer '1.0.7'
Assert-WidgetEntries $widgets $widgetStage.Stage
Assert ($widgets.version -eq '1.0.7') 'Expected the bundle version on the installed pack.'
Assert ($widgets.widgets[0].privileges.shellCommands[0].program -eq (Join-Path $root 'zebar-cpu-collector.exe')) 'Expected the local collector path.'
$originalWidgets = Get-Content -LiteralPath $templatePath -Raw | ConvertFrom-Json
foreach ($id in @('storage-activity', 'network-activity')) {
    $permission = ($widgets.widgets | Where-Object name -eq $id).privileges.shellCommands[0]
    $original = ($originalWidgets.widgets | Where-Object name -eq $id).privileges.shellCommands[0]
    Assert ($permission.program -ceq $shellPaths.explorer) "The $id permission must match the exact path requested by the widget."
    Assert ($permission.argsRegex -ceq $original.argsRegex) "The $id arguments must stay restricted."
}

# Replace a UI directory without removing its sibling preferences. Then inject a failed startup.
$prefs = Join-Path $root 'settings.json'
$dist = Join-Path $root 'dist'
$null = [IO.Directory]::CreateDirectory($dist)
Set-Content -LiteralPath $prefs -Value 'saved preferences'
Set-Content -LiteralPath (Join-Path $dist 'old.html') -Value 'old'
$swap = New-ChangeStage $dist 'test'
$null = [IO.Directory]::CreateDirectory($swap.Stage)
Set-Content -LiteralPath (Join-Path $swap.Stage 'new.html') -Value 'new'
try {
    Invoke-SetupSwap @($swap) {
        Assert (Test-Path -LiteralPath (Join-Path $dist 'new.html')) 'The replacement did not take effect.'
        Assert (!(Test-Path -LiteralPath (Join-Path $dist 'old.html'))) 'Old assets leaked into the new release.'
        throw 'startup failed'
    } {}
    throw 'Expected a rollback.'
} catch {
    if ($_.Exception.Message -ne 'startup failed') { throw }
}
Assert (Test-Path -LiteralPath (Join-Path $dist 'old.html')) 'Rollback did not restore dist.'
Assert ((Get-Content -LiteralPath $prefs) -eq 'saved preferences') 'Setup changed user preferences.'

$requirements = @([pscustomobject] @{ id = 'widgets'; requires = [pscustomobject] @{ collector = '1.0.0' } })
Assert-SetupDependencies $requirements @{ collector = '1.0.0' }
try {
    Assert-SetupDependencies $requirements @{ collector = '2.0.0' }
    throw 'Expected a compatibility error.'
} catch {
    if ($_.Exception.Message -notlike '*requires collector 1.0.0*') { throw }
}

$relative = 'payload/index/GlazeIndex.exe'
$package = Join-Path $root 'package'
$file = Join-Path $package $relative
$null = [IO.Directory]::CreateDirectory((Split-Path -Parent $file))
# Fixture for manifest verification only. This file is never executed.
Set-Content -LiteralPath $file -Value 'fixture'
$manifest = @{ format = 1; kind = 'update'; architecture = 'x64'; version = '1.0.1'; components = @(
    @{ id = 'index'; version = '1.0.1'; requires = @{}; files = @(
        @{ path = $relative; sha256 = (Get-FileHash -LiteralPath $file).Hash }
    ) }
) }
Write-SetupJson (Join-Path $package 'bundle.json') $manifest
$null = Read-SetupBundle $package
Add-Content -LiteralPath (Join-Path $package $relative) -Value 'changed'
try {
    $null = Read-SetupBundle $package
    throw 'Expected a digest error.'
} catch {
    if ($_.Exception.Message -notlike 'SHA-256 mismatch*') { throw }
}
Write-Host 'Verified detached startup, setup configuration, widget entry points, rollback, preference preservation and hash rejection.'
