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

# Updates add GlazeWM's standard ignore rules (Zebar first of all) to existing configs, and nothing else.
Assert (!(Add-GlazeIgnoreRules $config).Added.Count) 'The template must already contain every standard ignore rule.'
$standard = @('Zebar', 'browser picture-in-picture', 'PowerToys Quick Accent', 'Command Palette', 'PowerToys Peek',
    'Lively', 'Excel popups', 'Word popups', 'PowerPoint popups')
$older = "gaps:`r`n  inner_gap: '20px' # kept`r`nwindow_rules:`r`n  - commands: ['ignore']`r`n    match:`r`n" +
    "      - window_process: { equals: 'GlazeLauncher' }`r`n`r`nkeybindings:`r`n  - commands: ['close']`r`n"
$patched = Add-GlazeIgnoreRules $older
Assert (($patched.Added -join '|') -eq ($standard -join '|')) 'An older config must receive every standard ignore rule.'
Assert ($patched.Text.Contains("inner_gap: '20px' # kept`r`n")) 'Patching must keep comments.'
Assert (!($patched.Text -match '[^\r]\n')) 'Patching must keep CRLF line endings.'
$zebarAt = $patched.Text.IndexOf("- window_process: { equals: 'zebar' }")
Assert ($zebarAt -gt $patched.Text.IndexOf('window_rules:') -and $zebarAt -lt $patched.Text.IndexOf('keybindings:')) 'Zebar must be ignored inside window_rules.'
Assert ($patched.Text.Contains("window_class: { regex: 'HwndWrapper\[PowerToys\.PowerAccent.*?\]' }")) 'Regex values must stay literal.'
Assert ($patched.Text.EndsWith($older.Substring($older.IndexOf("  - commands: ['ignore']")))) 'Existing rules must stay unchanged.'
Assert (!(Add-GlazeIgnoreRules $patched.Text).Added.Count) 'A second update must not add the rules again.'
$appended = Add-GlazeIgnoreRules "gaps:`n  inner_gap: '20px'"
Assert ($appended.Text.StartsWith("gaps:`n  inner_gap: '20px'`nwindow_rules:`n  # Added by setup")) 'A config without window_rules gets the section.'
Assert (!(Add-GlazeIgnoreRules $appended.Text).Added.Count) 'An appended section must be recognised.'
$empty = Add-GlazeIgnoreRules "window_rules: [] # none`nkeybindings: []`n"
Assert ($empty.Text.StartsWith("window_rules:`n  #") -and $empty.Text.EndsWith("`nkeybindings: []`n")) 'An empty rule list is replaced.'
$block = "window_rules:`n- commands:`n    - `"ignore`"`n  match:`n    - window_process:`n        equals: `"zebar`"`n" +
    "    - window_title: { regex: `"[Pp]icture.in.[Pp]icture`" } # PiP`n      window_class:`n" +
    "        regex: 'Chrome_WidgetWin_1|MozillaDialogClass'`n"
Assert ((($standard | Select-Object -Skip 2) -join '|') -eq ((Add-GlazeIgnoreRules $block).Added -join '|')) 'Block style and other quoting must count.'
$narrower = "window_rules:`n  - commands: ['set-floating']`n    match:`n      - window_process: { equals: 'zebar' }`n" +
    "  - commands: ['ignore']`n    match:`n      - window_process: { equals: 'Zebar' }`n" +
    "      - window_process: { equals: 'zebar' }`n        window_title: { equals: 'bar' }`n"
Assert ((Add-GlazeIgnoreRules $narrower).Added -contains 'Zebar') 'Only an ignore entry at least as broad, with the exact value, counts.'
$broader = "window_rules:`n  - commands: ['ignore']`n    match:`n      - window_process: { equals: 'PowerToys' }`n"
Assert (@((Add-GlazeIgnoreRules $broader).Added | Where-Object { $_ -like 'PowerToys*' }).Count -eq 0) 'A broader entry covers the standard ones.'
$unknown = Add-GlazeIgnoreRules "window_rules: [{ commands: ['ignore'] }]`n"
Assert ($unknown.Warning -and !$unknown.Added.Count -and $unknown.Text -eq "window_rules: [{ commands: ['ignore'] }]`n") 'Unknown layouts stay unchanged.'
$glazeFile = Join-Path $root 'config.yaml'
[IO.File]::WriteAllText($glazeFile, $older, [Text.UTF8Encoding]::new($true))
Assert ((Update-GlazeIgnoreRules $glazeFile).Added.Count -eq $standard.Count) 'Planning must report the missing rules.'
Assert (!(Test-Path -LiteralPath "$glazeFile.out")) 'Planning must not write.'
$null = Update-GlazeIgnoreRules $glazeFile "$glazeFile.out"
$bytes = [IO.File]::ReadAllBytes("$glazeFile.out")
Assert ($bytes[0] -eq 0xEF -and $bytes[3] -eq [byte][char]'g') 'Patching must keep a UTF-8 BOM exactly once.'
Assert ([IO.File]::ReadAllText($glazeFile) -eq $older) 'Patching writes only the staged copy.'

# Administrators may install for themselves; setup refuses only another account than the desktop's owner.
$me = [pscustomobject] @{ Sid = 'S-1-5-21-1-1001'; Name = 'PC\user' }
$admin = [pscustomobject] @{ Sid = 'S-1-5-21-1-500'; Name = 'PC\admin' }
$decision = Get-SetupIdentityDecision $me @($me) $false $true
Assert ($decision.Allowed -and !$decision.Warning) 'A standard desktop user must be allowed without a warning.'
$decision = Get-SetupIdentityDecision $me @($me, $me) $true $false
Assert ($decision.Allowed -and !$decision.Warning) 'An administrator with UAC off must be allowed without a warning.'
$decision = Get-SetupIdentityDecision $me @($me) $true $true
Assert ($decision.Allowed -and $decision.Warning -like '*sign out*') 'An elevated desktop user must be allowed with a warning.'
$decision = Get-SetupIdentityDecision $admin @($me) $true $true
Assert (!$decision.Allowed -and $decision.Error -like '*runs as PC\admin*belongs to PC\user*') 'Another account must be refused.'
Assert (!(Get-SetupIdentityDecision $admin @($me) $false $true).Allowed) 'Another standard account must be refused too.'
Assert ((Get-SetupIdentityDecision $admin @($me, $admin) $true $true).Allowed) 'An account with its own Explorer in the session may install.'
Assert ((Get-SetupIdentityDecision $me @() $true $false).Allowed) 'Without Explorer, setup cannot compare and must not block.'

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
Write-Host 'Verified detached startup, setup configuration, GlazeWM ignore-rule updates, the installing account, widget entry points, rollback, preference preservation and hash rejection.'
