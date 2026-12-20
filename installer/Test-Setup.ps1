#requires -Version 5.1
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module "$PSScriptRoot\Setup.psm1" -Force
Import-Module "$PSScriptRoot\Bundle.psm1" -Force
Import-Module "$PSScriptRoot\Plugins.psm1" -Force

function Assert($Passed, $Message) {
    if (!$Passed) { throw $Message }
}

$root = Join-Path ([IO.Path]::GetTempPath()) ('glazedesk-test-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($root)

$self = Get-Process -Id $PID
Assert ((Get-SetupProcessPath $self) -eq $self.Path) 'The running process matches its executable.'
Assert ((Get-SetupProcessPath ([pscustomobject] @{ Id = $PID; Path = $null })) -eq $self.Path) 'Limited query finds the image when PowerShell cannot read Path.'
Assert (!(Get-SetupProcessPath ([pscustomobject] @{ Id = 0; Path = $null }))) 'An inaccessible process must not match by name alone.'

$prefs = Join-Path $root 'clipboard-settings.json'
Assert (!(Get-ClipboardRestartWarning $prefs $false)) 'Default settings keep history'
Set-Content -LiteralPath $prefs -Value '{"clipboard":{"keepAfterRestart":false}}'
Assert ((Get-ClipboardRestartWarning $prefs $false) -like '*discard*') 'Session-only restart needs confirmation'
Set-Content -LiteralPath $prefs -Value '{"clipboard":{"keepAfterRestart":true}}'
Assert (!(Get-ClipboardRestartWarning $prefs $false)) 'Kept history survives restart'
Assert ((Get-ClipboardRestartWarning $prefs $true) -like '*discard*') 'Turning off needs confirmation'
Set-Content -LiteralPath $prefs -Value '{"search":{"providers":{"clipboard":false}},"clipboard":{"keepAfterRestart":false}}'
Assert (!(Get-ClipboardRestartWarning $prefs $false)) 'Disabled history has nothing to lose'
Set-Content -LiteralPath $prefs -Value '{'
Assert ((Get-ClipboardRestartWarning $prefs $false) -like '*verify*') 'Unreadable settings need confirmation'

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
Assert ((Update-GlazeConfig $glazeFile).Added.Count -eq $standard.Count) 'Planning must report the missing rules.'
Assert (!(Test-Path -LiteralPath "$glazeFile.out")) 'Planning must not write.'
$null = Update-GlazeConfig $glazeFile "$glazeFile.out"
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
$templatePath = Join-Path $repo 'zebar-cpu\zpack.json'
if (!(Test-Path -LiteralPath (Join-Path $build 'bar.html'))) {
    # A fresh checkout has no widget build: stand in with the files setup reads (the entries and shell-paths.json).
    $build = Join-Path $root 'unbuilt-dist'
    $null = [IO.Directory]::CreateDirectory($build)
    Copy-Item -LiteralPath (Join-Path $repo 'zebar-cpu\public\shell-paths.json') -Destination $build
    foreach ($entry in (Get-Content -LiteralPath $templatePath -Raw | ConvertFrom-Json).widgets) {
        Set-Content -LiteralPath (Join-Path $build ($entry.htmlPath -replace '^\./dist/', '')) -Value ''
    }
}
$widgetStage = New-ChangeStage (Join-Path $root 'staged-widgets') 'explorer' $build
$expectedExplorer = 'D:\Windows Install\explorer.exe'
Assert ((Get-WindowsExplorer) -eq (Join-Path ([Environment]::GetFolderPath('Windows')) 'explorer.exe')) 'Expected the Windows system directory.'
$explorer = Set-WidgetExplorerPath $widgetStage.Stage $expectedExplorer
Assert ((Set-WidgetExplorerPath $root 'C:\WINDOWS\explorer.exe') -ceq 'C:\Windows\explorer.exe') 'Legacy widgets require the original spelling.'
$shellPaths = Get-Content -LiteralPath (Join-Path $widgetStage.Stage 'shell-paths.json') -Raw | ConvertFrom-Json
Assert ($shellPaths.explorer -ceq $expectedExplorer) 'Expected the detected Explorer path in the staged JSON.'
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

# Simulate an image handle that outlives process shutdown. No processes are killed.
Add-Type -TypeDefinition @'
using System.IO;
using System.Threading;
public static class GlazeTestHandle {
    public static void Hold(string path) {
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(650); stream.Dispose(); });
    }
}
'@
$held = Join-Path $root 'held.txt'
$released = Join-Path $root 'released.txt'
Set-Content -LiteralPath $held -Value 'unchanged'
[GlazeTestHandle]::Hold($held)
Move-SetupItem $held $released
Assert ((Get-Content -LiteralPath $released) -eq 'unchanged') 'A transient file lock must not fail a swap.'
Assert-SetupRemovalPath $released
Assert-SetupRemovalPath $dist
try {
    Assert-SetupRemovalPath ([IO.Path]::GetPathRoot($root))
    throw 'Expected drive root rejection.'
} catch { if ($_.Exception.Message -ne 'Cannot remove a drive root.') { throw } }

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

# ---- browser extension ----
$extensionId = Get-BrowserExtensionId
Assert (@((Get-SetupOptions -Defaults).browserExtension).Count -eq 0) 'The browser extension must be opt-in.'

# What policies block (pure).
$blocks = Get-BrowserPolicyBlocks @{}
Assert (!$blocks.Extension -and !$blocks.Unpacked -and !$blocks.Host -and !$blocks.UserHost) 'No policy blocks nothing.'
Assert ((Get-BrowserPolicyBlocks @{ ExtensionInstallBlocklist = @('*') }).Unpacked) 'A blocklist of * blocks loading it unpacked.'
Assert (!(Get-BrowserPolicyBlocks @{ ExtensionInstallBlocklist = @('*'); ExtensionInstallAllowlist = @($extensionId) }).Unpacked) 'The allowlist wins over *.'
Assert ((Get-BrowserPolicyBlocks @{ ExtensionInstallBlocklist = @($extensionId) }).Unpacked) 'A blocklist naming it blocks it.'
Assert ((Get-BrowserPolicyBlocks @{ ExtensionAllowedTypes = @('theme') }).Extension) 'Allowed types without extensions block it.'
Assert (!(Get-BrowserPolicyBlocks @{ ExtensionAllowedTypes = @('extension', 'theme') }).Extension) 'Allowed types with extensions are fine.'
Assert ((Get-BrowserPolicyBlocks @{ ExtensionSettings = '{"*":{"installation_mode":"blocked"}}' }).Unpacked) 'ExtensionSettings * blocked blocks unlisted extensions.'
Assert (!(Get-BrowserPolicyBlocks @{ ExtensionSettings = "{`"*`":{`"installation_mode`":`"blocked`"},`"$extensionId`":{`"installation_mode`":`"allowed`"}}" }).Unpacked) 'Its own entry wins over *.'
Assert ((Get-BrowserPolicyBlocks @{ ExtensionSettings = "{`"$extensionId`":{`"installation_mode`":`"removed`"}}" }).Extension) 'ExtensionSettings can remove it.'
Assert (!(Get-BrowserPolicyBlocks @{ ExtensionSettings = '{not json' }).Extension) 'Unreadable ExtensionSettings is ignored.'
Assert ((Get-BrowserPolicyBlocks @{ ExtensionDeveloperModeSettings = 1 }).Unpacked) 'Developer mode off blocks loading it unpacked.'
Assert ((Get-BrowserPolicyBlocks @{ DeveloperToolsAvailability = 2 }).Unpacked) 'Developer tools off blocks developer mode.'
Assert (!(Get-BrowserPolicyBlocks @{ DeveloperToolsAvailability = 2; ExtensionDeveloperModeSettings = 0 }).Unpacked) 'ExtensionDeveloperModeSettings wins.'
Assert ((Get-BrowserPolicyBlocks @{ NativeMessagingBlocklist = @('*') }).Host) 'A host blocklist of * blocks the host.'
Assert (!(Get-BrowserPolicyBlocks @{ NativeMessagingBlocklist = @('*'); NativeMessagingAllowlist = @('com.glazelauncher.browser') }).Host) 'The host allowlist wins.'
Assert ((Get-BrowserPolicyBlocks @{ NativeMessagingUserLevelHosts = 0 }).UserHost) 'User-level hosts can be turned off.'

# The plan for each browser (pure).
$noJoin = [pscustomobject] @{ Domain = $false; DomainName = 'WORKGROUP'; Entra = $false; Mdm = $false }
$domain = [pscustomobject] @{ Domain = $true; DomainName = 'example.local'; Entra = $false; Mdm = $false }
$entra = [pscustomobject] @{ Domain = $false; DomainName = 'WORKGROUP'; Entra = $true; Mdm = $false }
function PlanFor($Join, [bool] $Admin, [hashtable] $Policies = @{}, [string[]] $Installed = @('Edge', 'Chrome')) {
    $result = @{}
    foreach ($p in Get-BrowserExtensionPlan @('Edge', 'Chrome') $Installed $Join $Admin $Policies) { $result[$p.Browser] = $p }
    $result
}
$p = PlanFor $noJoin $true
Assert ($p.Edge.Mode -eq 'unpacked' -and $p.Chrome.Mode -eq 'unpacked') 'An unmanaged PC loads it unpacked, administrator or not.'
Assert ($p.Edge.HostScope -eq 'user') 'The host is registered per user.'
$p = PlanFor $domain $true
Assert ($p.Edge.Mode -eq 'force' -and $p.Chrome.Mode -eq 'force') 'A domain-joined PC with administrator rights force-installs.'
$p = PlanFor $domain $false
Assert ($p.Edge.Mode -eq 'unpacked' -and ($p.Edge.Notes -join ' ') -like '*administrator*') 'Without administrator rights a domain PC loads it unpacked and says why.'
$p = PlanFor $entra $true
Assert ($p.Edge.Mode -eq 'unpacked' -and $p.Chrome.Mode -eq 'force') 'Entra alone is a policy candidate only for Chrome.'
$p = PlanFor ([pscustomobject] @{Domain=$false; Entra=$false; Mdm=$true}) $true
Assert ($p.Edge.Mode -eq 'unpacked' -and $p.Chrome.Mode -eq 'unpacked') 'Generic MDM alone does not establish off-store eligibility.'
$p = PlanFor $noJoin $false @{ Edge = @{ ExtensionDeveloperModeSettings = 1 } }
Assert ($p.Edge.Mode -eq 'blocked' -and $p.Chrome.Mode -eq 'unpacked') 'A policy blocks only its own browser.'
$p = PlanFor $domain $true @{ Edge = @{ ExtensionDeveloperModeSettings = 1 } }
Assert ($p.Edge.Mode -eq 'force') 'Force-installing works where developer mode is off.'
$p = PlanFor $noJoin $false @{ Chrome = @{ NativeMessagingUserLevelHosts = 0 } }
Assert ($p.Chrome.Mode -eq 'blocked') 'Without administrator rights a machine-only host policy blocks it.'
$p = PlanFor $noJoin $true @{ Chrome = @{ NativeMessagingUserLevelHosts = 0 } }
Assert ($p.Chrome.Mode -eq 'unpacked' -and $p.Chrome.HostScope -eq 'machine') 'As administrator the host is registered for the PC.'
$p = PlanFor $noJoin $false @{} @('Edge')
Assert (!$p.Chrome.Installed -and $p.Chrome.Mode -eq 'skipped') 'A browser that is not installed is skipped.'
Assert (((Format-BrowserExtensionPlan $p.Values) -join "`n") -like '*Chrome: not installed*') 'The plan says which browser is missing.'
Assert ((Get-DeviceJoinDescription $domain) -like '*domain example.local*') 'The join state names the domain.'
Assert ((Get-DeviceJoinDescription ([pscustomobject] @{ Domain = $false; DomainName = ''; Entra = $true; Mdm = $true })) -eq 'This PC is joined to Entra ID and enrolled in MDM.') 'Several join states read as a sentence.'
Assert ((Get-DeviceJoinDescription $noJoin) -like '*not joined*') 'An unmanaged PC says so.'
Assert (Test-EntraJoined "  AzureAdJoined : YES`n  DomainJoined : NO") 'dsregcmd output with Entra join.'
Assert (!(Test-EntraJoined "  AzureAdJoined : NO")) 'dsregcmd output without Entra join.'

# Manifests.
$hostManifest = Get-BrowserHostManifest 'C:\Users\a b\AppData\Local\GlazeLauncher\browser-host\GlazeBrowserHost.exe'
Assert ($hostManifest.path -eq 'C:\Users\a b\AppData\Local\GlazeLauncher\browser-host\GlazeBrowserHost.exe' -and $hostManifest.allowed_origins[0] -eq "chrome-extension://$extensionId/") 'The host manifest names the host''s copy and only the pinned extension.'
$hostCopy = Join-Path $root 'browser-host\GlazeBrowserHost.exe'
$hostSource = Join-Path $root 'GlazeBrowserHost.exe'
[IO.File]::WriteAllBytes($hostSource, [byte[]] @(1, 2))
Copy-BrowserHost $hostSource $hostCopy
[IO.File]::WriteAllBytes($hostSource, [byte[]] @(3))
Copy-BrowserHost $hostSource $hostCopy
Assert (([IO.File]::ReadAllBytes($hostCopy) -join ',') -eq '3' -and !(Test-Path -LiteralPath "$hostCopy.new")) 'The browser host is copied to its own folder and replaced on update.'
Assert ((ConvertTo-FileUrl 'C:\Program Data\G&L\updates.xml') -eq 'file:///C:/Program%20Data/G%26L/updates.xml') 'File URLs are escaped.'
$updatesXml = [xml] (Get-BrowserUpdateManifest 'C:\ProgramData\GlazeLauncher\browser\GlazeLauncher.crx' '0.2.0')
Assert ($updatesXml.gupdate.app.appid -eq $extensionId -and $updatesXml.gupdate.app.updatecheck.version -eq '0.2.0') 'The update manifest names the extension and version.'
Assert ($updatesXml.gupdate.app.updatecheck.codebase -eq 'file:///C:/ProgramData/GlazeLauncher/browser/GlazeLauncher.crx') 'The update manifest points at the local CRX.'

# Registry writes, on fake Software roots under a throwaway HKCU key.
$fake = "HKCU:\Software\GlazeDesktopTest-$([guid]::NewGuid().ToString('N'))"
$machine = "$fake\Machine"
$user = "$fake\User"
try {
    Set-BrowserHostKey $user 'Edge' 'C:\x\host.json'
    Assert ((Get-Item -LiteralPath "$user\Microsoft\Edge\NativeMessagingHosts\com.glazelauncher.browser").GetValue('') -eq 'C:\x\host.json') 'The Edge host key points at the manifest.'
    Assert (Remove-BrowserHostKey $user 'Edge') 'The host key is removed.'
    Assert (!(Remove-BrowserHostKey $user 'Chrome')) 'Removing a missing key reports nothing removed.'

    $forcelist = "$machine\Policies\Google\Chrome\ExtensionInstallForcelist"
    $null = New-Item -Path $forcelist -Force
    $null = New-ItemProperty -LiteralPath $forcelist -Name '1' -Value 'aaaabbbbccccddddeeeeffffgggghhhh;https://example.org/updates.xml'
    $null = New-ItemProperty -LiteralPath $forcelist -Name '2' -Value 'dbefjjpmfkaeoiojfjhlkgnhanbaijke;file:///C:/ProgramData/GlazeLauncher/browser/updates.xml'
    Set-BrowserForceInstall $machine 'Chrome' 'file:///C:/ProgramData/GlazeLauncher/browser/updates.xml'
    Assert ((Get-Item -LiteralPath $forcelist).GetValue('2') -eq "$extensionId;file:///C:/ProgramData/GlazeLauncher/browser/updates.xml") 'The previous local identity migrates in place.'
    Set-BrowserForceInstall $machine 'Chrome' 'file:///C:/ProgramData/GlazeLauncher/browser/updates2.xml'
    $item = Get-Item -LiteralPath $forcelist
    Assert (@($item.GetValueNames()).Count -eq 2) 'One entry of ours next to the organization''s.'
    Assert ($item.GetValue('2') -eq "$extensionId;file:///C:/ProgramData/GlazeLauncher/browser/updates2.xml") 'Our entry is updated in place.'
    Set-ItemProperty -LiteralPath "$machine\Policies\Google\Chrome" -Name 'NativeMessagingUserLevelHosts' -Value 0 -Type DWord
    $null = New-Item -Path "$user\Policies\Google\Chrome\ExtensionInstallBlocklist" -Force
    $null = New-ItemProperty -LiteralPath "$user\Policies\Google\Chrome\ExtensionInstallBlocklist" -Name '1' -Value '*'
    Set-ItemProperty -LiteralPath "$user\Policies\Google\Chrome" -Name 'NativeMessagingUserLevelHosts' -Value 1 -Type DWord
    $policy = Read-BrowserPolicy 'Chrome' @($machine, $user)
    Assert ($policy['NativeMessagingUserLevelHosts'] -eq 0) 'Machine policy wins over user policy.'
    Assert (@($policy['ExtensionInstallBlocklist']) -contains '*') 'List policies are read from their subkeys.'
    Assert (@($policy['ExtensionInstallForcelist']).Count -eq 2) 'The forcelist is read as a list.'
    Assert (Remove-BrowserForceInstall $machine 'Chrome') 'Our forcelist entry is removed.'
    Assert ((@((Get-Item -LiteralPath $forcelist).GetValueNames()) -join ',') -eq '1') 'The organization''s entry stays.'
    # A missing value (the sign-in entry when it's off) or key reads as nothing instead of stopping setup.
    Assert ((Get-RegistryValue $forcelist '1') -like 'aaaa*' -and $null -eq (Get-RegistryValue $forcelist 'GlazeDesktop') -and
        $null -eq (Get-RegistryValue "$fake\Missing" 'x')) 'Missing registry values and keys read as nothing.'
    $appPaths = "$user\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"
    $null = New-Item -Path $appPaths -Force
    Assert ($null -eq (Get-RegistryValue $appPaths '(default)') -and !@(Get-InstalledBrowsers @($user)).Count) 'An App Paths key without a default value is no browser.'
    Set-Item -LiteralPath $appPaths -Value $fixture
    Assert ((Get-RegistryValue $appPaths '(default)') -eq $fixture -and (@(Get-InstalledBrowsers @($user)) -join ',') -eq 'Edge') 'An App Paths entry whose exe exists is a browser.'

    $appPaths = "$user\Microsoft\Windows\CurrentVersion\App Paths"
    $null = New-Item -Path "$appPaths\chrome.exe" -Force -Value $fixture
    $null = New-Item -Path "$appPaths\msedge.exe" -Force -Value 'C:\missing\msedge.exe'
    Assert ((@(Get-InstalledBrowsers @($user)) -join ',') -eq 'Chrome') 'A browser counts as installed when its App Paths exe exists.'
} finally {
    Remove-Item -LiteralPath $fake -Recurse -ErrorAction SilentlyContinue
}

# CRX3 packages: a test key, a two-file extension, the key check, the id, reproducible bytes, a tampered package.
$cng = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::Rsa, [NullString]::Value,
    [Security.Cryptography.CngKeyCreationParameters] @{ ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowPlaintextExport })
$pkcs8 = $cng.Export([Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
$keyPath = Join-Path $root 'test-key.pem'
[IO.File]::WriteAllText($keyPath, "-----BEGIN PRIVATE KEY-----`n" + [Convert]::ToBase64String($pkcs8, 'InsertLineBreaks') + "`n-----END PRIVATE KEY-----`n")
$extension = Join-Path $root 'extension'
$null = [IO.Directory]::CreateDirectory((Join-Path $extension 'lib'))
if (Get-Command git -ErrorAction SilentlyContinue) {
    # Keep the fixture independent of any repository surrounding the temp directory.
    $previousGitDir = $env:GIT_DIR
    try {
        $env:GIT_DIR = Join-Path $extension 'missing-git-dir'
        Assert ($null -eq (Get-GitSource $extension)) 'An extracted extension has no source commit.'
    } finally { $env:GIT_DIR = $previousGitDir }
}
Set-Content -LiteralPath (Join-Path $extension 'lib\a.js') -Value 'export const a = 1;'
Write-SetupJson (Join-Path $extension 'manifest.json') @{ manifest_version = 3; name = 'Test'; version = '1.2.3' }
try {
    $null = New-ExtensionCrx $extension $keyPath (Join-Path $root 'x.crx')
    throw 'Expected a key mismatch.'
} catch {
    if ($_.Exception.Message -notlike '*pinned key*') { throw }
}
$rsa = [Security.Cryptography.RSACng]::new($cng)
$spki = [GlazeCrx]::PublicKeyInfo($rsa)
Write-SetupJson (Join-Path $extension 'manifest.json') @{ manifest_version = 3; name = 'Test'; version = '1.2.3'; key = [Convert]::ToBase64String($spki) }
$id = New-ExtensionCrx $extension $keyPath (Join-Path $root 'a.crx')
$null = New-ExtensionCrx $extension $keyPath (Join-Path $root 'b.crx')
Assert ($id -match '^[a-p]{32}$' -and $id -eq [GlazeCrx]::Id($spki)) 'The id comes from the public key.'
Assert ((Get-FileHash -LiteralPath (Join-Path $root 'a.crx')).Hash -eq (Get-FileHash -LiteralPath (Join-Path $root 'b.crx')).Hash) 'Packing is reproducible.'
$package = Read-ExtensionCrx (Join-Path $root 'a.crx')
Assert ($package.SignatureValid -and $package.Id -eq $id) 'The package verifies.'
$zipPath = Join-Path $root 'a.zip'
[IO.File]::WriteAllBytes($zipPath, $package.Zip)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
try { Assert ((@($zip.Entries.FullName) -join ',') -eq 'lib/a.js,manifest.json') 'The zip holds the files, sorted, with / separators.' } finally { $zip.Dispose() }
$bytes = [IO.File]::ReadAllBytes((Join-Path $root 'a.crx'))
$bytes[$bytes.Length - 30] = $bytes[$bytes.Length - 30] -bxor 0xFF
[IO.File]::WriteAllBytes((Join-Path $root 'tampered.crx'), $bytes)
Assert (!(Read-ExtensionCrx (Join-Path $root 'tampered.crx')).SignatureValid) 'A changed package does not verify.'
Assert ((Get-ExtensionSourceId $extension) -ceq $id) 'The unpacked identity matches the CRX.'
Assert-ExtensionCrx $extension (Join-Path $root 'a.crx') $id
foreach ($case in @(@('tampered.crx', $id), @('a.crx', 'wrong-id'))) {
    try {
        Assert-ExtensionCrx $extension (Join-Path $root $case[0]) $case[1]
        throw 'Expected signature or identity failure.'
    } catch { if ($_.Exception.Message -notlike '*Invalid browser extension signature*') { throw } }
}
Set-Content -LiteralPath (Join-Path $extension 'lib\a.js') -Value 'export const a = 2;'
try {
    Assert-ExtensionCrx $extension (Join-Path $root 'a.crx') $id
    throw 'Expected changed source rejection.'
} catch { if ($_.Exception.Message -notlike '*does not match the unpacked*') { throw } }
$rsa.Dispose()
$cng.Dispose()

# A bundle with the browser extension.
$package = Join-Path $root 'browser-package'
$files = @(
    @('payload/browser/extension/manifest.json', (Join-Path $extension 'manifest.json')),
    @('payload/browser/extension/lib/a.js', (Join-Path $extension 'lib\a.js')),
    @('payload/browser/GlazeLauncher.crx', (Join-Path $root 'a.crx'))
)
foreach ($f in $files) {
    $target = Join-Path $package $f[0]
    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $target))
    Copy-Item -LiteralPath $f[1] -Destination $target
}
Write-SetupJson (Join-Path $package 'bundle.json') @{ format = 1; kind = 'update'; architecture = 'x64'; version = '1.0.8'; components = @(
    @{ id = 'browser'; version = '1.2.3'; requires = @{}; files = @(foreach ($f in $files) {
        @{ path = $f[0]; sha256 = (Get-FileHash -LiteralPath (Join-Path $package $f[0])).Hash.ToLowerInvariant() }
    }) }
) }
Assert ((Read-SetupBundle $package).Components.ContainsKey('browser')) 'An update bundle can carry the browser extension.'
# ---- options, components and reconfiguring ----
$o = Get-SetupOptions -Defaults -VsCodeFound $true
Assert (!$o.vscodeExtension -and $o.indexInstalled -and !$o.index) 'Experimental VS Code integration stays off even when detected.'
Assert (!(Get-SetupOptions -Defaults).vscodeExtension) 'Without VS Code there is no VS Code extension.'
$saved = [pscustomobject] @{ zebar = $false; index = $true; clipboard = $true; browserTabs = $false; autostart = $false
    barStyle = 'compact'; barHeight = 40; browserExtension = @('Edge') }
$o = Get-SetupOptions -Defaults -Current $saved
Assert (!$o.zebar -and $o.index -and $o.barStyle -eq 'compact' -and (@($o.browserExtension) -join ',') -eq 'Edge' -and
    !$o.vscodeExtension -and $o.indexInstalled) 'Reconfiguring starts from the saved answers; older records get defaults for new options.'
# With its input redirected and ended, Read-Host returns nothing: the wizard then takes the defaults (the saved answers).
function global:Read-Host { }
try {
    $o = Get-SetupOptions -InstalledBrowsers @('Edge', 'Chrome') -VsCodeFound $true -Current $saved 6>$null
    Assert (!$o.zebar -and $o.index -and $o.clipboard -and !$o.browserTabs -and !$o.autostart -and
        (@($o.browserExtension) -join ',') -eq 'Edge' -and !$o.vscodeExtension) 'Ended input keeps the saved answers.'
    $o = Get-SetupOptions -VsCodeFound $true 6>$null
    Assert ($o.zebar -and $o.barStyle -eq 'graph' -and $o.barHeight -eq 38 -and !$o.index -and !$o.vscodeExtension) 'Ended input takes the defaults.'
} finally { Remove-Item -LiteralPath Function:\Read-Host }

$components = @('launcher', 'index', 'widgets', 'collector', 'zebar', 'webview2', 'browser', 'vscode') |
    ForEach-Object { [pscustomobject] @{ id = $_; version = '1.0.8'; requires = [pscustomobject] @{} } }
$o = Get-SetupOptions -Defaults
$selection = Select-SetupComponents $components $o @{} $true $false ([pscustomobject] @{})
Assert ((@($selection.Active.id) -join ',') -eq 'launcher,index,widgets,collector,zebar,webview2') 'GlazeIndex is installed with indexing off.'
Assert ((@($selection.Skipped.Id) -join ',') -eq 'browser,vscode') 'Plugins nobody chose are left out, with a reason.'
$o.zebar = $false; $o.vscodeExtension = $true; $o.browserExtension = @('Chrome')
$selection = Select-SetupComponents $components $o @{} $true $false ([pscustomobject] @{})
Assert ((@($selection.Active.id) -join ',') -eq 'launcher,index,browser,vscode') 'Without the bar: no Zebar parts; chosen plugins are installed.'
$o.indexInstalled = $false
try {
    $null = Select-SetupComponents @($components[1]) $o @{} $false $false ([pscustomobject] @{})
    throw 'Expected a refusal.'
} catch { if ($_.Exception.Message -notlike '*-Reconfigure*') { throw } }
Assert (!@((Select-SetupComponents @($components[1]) $o @{} $false $true ([pscustomobject] @{})).Active).Count) 'Planning shows an uninstalled part as left out.'
$o.browserExtension = @()
Assert (!@((Select-SetupComponents @($components[6]) $o @{} $false $false ([pscustomobject] @{})).Active).Count) 'An update with an unchosen plugin installs nothing and does not fail.'
try {
    $null = Select-SetupComponents @($components[0]) $o @{ launcher = '1.0.9' } $false $false ([pscustomobject] @{})
    throw 'Expected a downgrade error.'
} catch { if ($_.Exception.Message -notlike '*downgrade*') { throw } }

# Startup waits: done, an app that exits, a slow app that still runs, an app that never starts.
$script:polls = 0
$orphan=Join-Path $root 'Program files indexer'
$null=New-Item -ItemType Directory -Path $orphan
$saved=Join-Path $orphan 'GlazeIndex.exe.failed-install-123456-20261220-101859'
Set-Content -LiteralPath $saved -Value 'preserved'
$journal=[pscustomobject]@{phase='restored';operation='install';options=[pscustomobject]@{index=$true}
    changes=@([pscustomobject]@{Destination=(Join-Path $orphan 'GlazeIndex.exe');Failed=$saved})}
Assert (!(Test-UnmanagedIndexFolder $orphan $journal) -and (Test-UnmanagedIndexFolder $orphan $null)) 'Only a journaled rollback backup is safe.'
Set-Content -LiteralPath (Join-Path $orphan 'other.exe') -Value 'unmanaged'
Assert (Test-UnmanagedIndexFolder $orphan $journal) 'Still require adoption for unrelated files.'
$settingsPath=Join-Path $root 'index-retry.json'
Set-Content $settingsPath '{"drives":[]}'
Assert ((Test-NewIndexSettings $settingsPath $journal) -and !(Test-NewIndexSettings $settingsPath $null)) 'Retry drive setup only after an interrupted install.'
Set-Content $settingsPath '{"drives":[{"enabled":false}]}'
Assert (!(Test-NewIndexSettings $settingsPath $journal)) 'Respect an explicitly disabled drive.'
Wait-SetupCondition { ++$script:polls -ge 3 } 'a test' -TimeoutSeconds 2 -PollSeconds 0.01 *> $null
$clock = [Diagnostics.Stopwatch]::StartNew()
$script:polls = 0
try {
    Wait-SetupCondition { $false } 'a dying app' -TimeoutSeconds 30 -Alive { ++$script:polls -le 2 } -PollSeconds 0.01 *> $null
    throw 'Expected a failure.'
} catch { if ($_.Exception.Message -notlike '*exited*') { throw } }
Assert ($clock.Elapsed.TotalSeconds -lt 5) 'An app that exits ends the wait at once.'
$clock.Restart()
try {
    Wait-SetupCondition { $false } 'a slow app' -TimeoutSeconds 0.3 -Alive { $true } -PollSeconds 0.02 *> $null
    throw 'Expected a timeout.'
} catch { if ($_.Exception.Message -notlike 'Timed out*') { throw } }
Assert ($clock.Elapsed.TotalSeconds -ge 0.55) 'A slow app that still runs gets twice the time.'
$clock.Restart()
try {
    Wait-SetupCondition { $false } 'a missing app' -TimeoutSeconds 0.3 -Alive { $false } -PollSeconds 0.02 *> $null
    throw 'Expected a timeout.'
} catch { if ($_.Exception.Message -notlike 'Timed out*') { throw } }
Assert ($clock.Elapsed.TotalSeconds -lt 0.55) 'An app that never started gets the plain timeout.'

# Exercise the production startup sequence without running the installer. Simulate
# the launcher winning the process race before GlazeIndex has opened its pipe.
& {
    $ast=[Management.Automation.Language.Parser]::ParseFile("$PSScriptRoot\Install.ps1",[ref]$null,[ref]$null)
    foreach($fn in $ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $n.Name -in 'Wait-Setup','Start-SetupApps','Start-DesktopApps','Start-SetupIndex','Complete-WizardSetup'},$false)) {
        . ([scriptblock]::Create($fn.Extent.Text))
    }
    $isFull=$reloadGlaze=$updateLauncher=$restartLauncher=$restartBar=$false
    $startIndex=$enableSystemDrive=$true
    $StartupTimeout=2
    $indexExe='Invoke-FakeIndex'
    $events=[Collections.Generic.List[string]]::new()
    function Get-AppProcess { return $true }
    function Invoke-SetupCommand($Path,$Arguments,$Timeout) {
        $events.Add($Arguments)
        if ($events.Count -eq 1) { return 1 }
        if ($events.Count -eq 2) { throw 'Timed out waiting for the pipe' }
        return 0
    }
    function Invoke-FakeIndex {
        $events.Add($args[0])
        '{"ok":true}'
    }
    $LASTEXITCODE=0
    Start-SetupApps 6>$null
    Assert (($events -join ',') -eq '--status,--status,--status,--enable') 'Enable the drive once after status succeeds.'
    function Start-DesktopApps { $events.Add('tile') }
    function Start-SetupIndex { $events.Add('index') }
    function Set-FinalStartup($value) { $events.Add("login=$value") }
    function Save-Phase($value) { $events.Add($value) }
    $events.Clear()
    Start-SetupApps -IndexOnly
    Assert (($events -join ',') -eq 'index') 'Core setup must not start the desktop.'
    $wizardRun=$deferDesktop=$defaultSignIn=$true
    $options=[pscustomobject]@{zebar=$true}
    foreach($pair in @(@($false,$false),@($true,$false),@($false,$true),@($true,$true))){
        $events.Clear()
        $report=[ordered]@{status='partial';browserStepsOnly=$true;issues=@()}
        $FinishPrompt=[hashtable]::Synchronized(@{Reply=[Threading.Tasks.TaskCompletionSource[object]]::new()})
        $FinishPrompt.Reply.SetResult(@{SignIn=$pair[0];StartNow=$pair[1]})
        Complete-WizardSetup
        Assert ($events[0] -eq "login=$($pair[0])" -and $events[1] -eq 'partial' -and $events.Contains('tile') -eq $pair[1] -and !$events.Contains('index')) 'Startup answers are independent and indexing is never repeated.'
    }
    $events.Clear()
    $report.browserStepsOnly=$false
    Complete-WizardSetup
    Assert (!$events.Count) 'No startup after a real warning or failed registration.'
}

# The bar's commands in an existing GlazeWM config.
$zebarPath = 'C:\Program Files\glzr.io\Zebar\zebar.exe'
$o = Get-SetupOptions -Defaults
$withBar = Get-GlazeConfig $o $zebarPath
$o.zebar = $false
$noBar = Get-GlazeConfig $o $zebarPath
$zebarLines = { param($text) @($text -split "`r?`n" | Where-Object { $_ -match 'zebar\.exe' }) -join '|' }
$on = Set-GlazeZebarCommands $noBar $true $zebarPath
Assert ($on.Changed -and !$on.Warnings.Count -and (& $zebarLines $on.Text) -eq (& $zebarLines $withBar)) 'Turning the bar on writes the generated profile''s lines.'
Assert (!(Set-GlazeZebarCommands $on.Text $true $zebarPath).Changed) 'Turning it on twice changes nothing.'
$off = Set-GlazeZebarCommands $withBar $false $zebarPath
Assert ($off.Changed -and !(& $zebarLines $off.Text) -and $off.Text.Contains('GlazeSupervisor.exe') -and $off.Text -match "shutdown_commands: \[\]\r?\n") 'Turning the bar off removes only its lines.'
$block = "general:`n  startup_commands:`n    - 'shell-exec %USERPROFILE%/x.exe'`n    - 'shell-exec C:/Program Files/glzr.io/Zebar/zebar.exe' # bar`n" +
    "  shutdown_commands: # stop`n    - 'shell-exec --hide-window taskkill /IM zebar.exe /F'`ngaps: {}`n"
Assert ((Set-GlazeZebarCommands $block $false $zebarPath).Text -eq "general:`n  startup_commands:`n    - 'shell-exec %USERPROFILE%/x.exe'`n  shutdown_commands: [] # stop`ngaps: {}`n") 'Block lists keep LF endings, comments and other entries.'
Assert ((Set-GlazeZebarCommands "gaps: {}`n" $true $zebarPath).Warnings.Count) 'A config without general is left alone with a warning.'
$byName = "general:`n  startup_commands:`n    - 'shell-exec zebar'`n  shutdown_commands: ['shell-exec taskkill /IM zebar.exe /F /T']`n"
Assert (!(Set-GlazeZebarCommands $byName $true $zebarPath).Changed) 'Zebar started by name counts as started.'
Assert ((Set-GlazeZebarCommands $byName $false $zebarPath).Text -eq "general:`n  startup_commands: []`n  shutdown_commands: []`n") 'Removing Zebar started by name empties both lists.'
Assert ((Set-GlazeZebarCommands "general:`n  startup_commands:`n    - 'shell-exec C:/zebar-tools/x.exe'`n" $true $zebarPath).Changed) 'A path that only contains zebar is not Zebar.'
$glazeFile2 = Join-Path $root 'config-bar.yaml'
[IO.File]::WriteAllText($glazeFile2, $withBar, [Text.UTF8Encoding]::new($false))
$plan = Update-GlazeConfig $glazeFile2 '' $false $zebarPath -SkipIgnoreRules
Assert ($plan.ZebarChanged -and !$plan.Added.Count -and [IO.File]::ReadAllText($glazeFile2) -eq $withBar) 'Planning the bar''s removal writes nothing.'

# Alt+Space's --ensure moves from the launcher to GlazeSupervisor (no .NET start per press).
Assert ($withBar -match "'shell-exec %USERPROFILE%/\.glzr/launcher/GlazeSupervisor\.exe --ensure'" -and $withBar -notmatch 'GlazeLauncher\.exe --ensure') 'The generated config runs GlazeSupervisor.exe --ensure on Alt+Space.'
$oldEnsure = $withBar.Replace('GlazeSupervisor.exe --ensure', 'GlazeLauncher.exe --ensure')
$moved = Set-GlazeEnsureCommand $oldEnsure
Assert ($moved.Changed -and $moved.Text -eq $withBar) 'An installed config''s --ensure line moves to the supervisor and nothing else changes.'
Assert (!(Set-GlazeEnsureCommand $withBar).Changed) 'Moving it twice changes nothing.'
$elsewhere = "keybindings:`n  - commands:`n      - 'shell-exec C:\tools\GlazeLauncher\dist\GlazeLauncher.exe --ensure'`n      - shell-exec C:/Users/someone/.glzr/launcher/GlazeLauncher.exe --toggle`n"
Assert (!(Set-GlazeEnsureCommand $elsewhere).Changed) 'A launcher outside the installed folder, and other commands, stay as they are.'
$expanded = "      - ""shell-exec C:\Users\someone\.glzr\launcher\GlazeLauncher.exe --ensure""`r`n"
Assert ((Set-GlazeEnsureCommand $expanded).Text -eq "      - ""shell-exec C:\Users\someone\.glzr\launcher\GlazeSupervisor.exe --ensure""`r`n") 'An expanded profile path in double quotes moves too, keeping CRLF.'
$glazeFile3 = Join-Path $root 'config-ensure.yaml'
[IO.File]::WriteAllText($glazeFile3, $oldEnsure, [Text.UTF8Encoding]::new($true))
Assert (!(Update-GlazeConfig $glazeFile3 '' -SkipIgnoreRules).Changed) 'Without the launcher component the binding stays (the old supervisor has no --ensure).'
$ensurePlan = Update-GlazeConfig $glazeFile3 "$glazeFile3.out" -SkipIgnoreRules -EnsureViaSupervisor
$written = [IO.File]::ReadAllBytes("$glazeFile3.out")
Assert ($ensurePlan.EnsureChanged -and $ensurePlan.Changed -and $written[0] -eq 0xEF -and [Text.Encoding]::UTF8.GetString($written, 3, $written.Length - 3) -eq $withBar) 'With the launcher component the update moves it and keeps the BOM.'

# Alt+Enter goes back to apps: the template has the cmd binding commented out, and updates comment out the old lines.
Assert ($withBar -notmatch "(?m)^\s*- commands: \['shell-exec cmd'\]" -and $withBar -match "(?m)^  #   bindings: \['alt\+enter'\]") 'The generated config has Alt+Enter''s cmd binding commented out.'
$commentedAltEnter = [regex]::Match($withBar, "(?m)^  # Alt\+Enter stays with apps.*\r?\n.*\r?\n.*\r?\n  #   bindings: \['alt\+enter'\]").Value
Assert ($commentedAltEnter) 'The template''s Alt+Enter note and commented lines are found.'
$nl = if ($withBar.Contains("`r`n")) { "`r`n" } else { "`n" }
$oldAltEnter = $withBar.Replace($commentedAltEnter, "  - commands: ['shell-exec cmd']$nl    bindings: ['alt+enter']")
$disabled = Set-GlazeAltEnterCommand $oldAltEnter
Assert ($disabled.Changed -and $disabled.Text -eq $withBar) 'An installed config''s Alt+Enter cmd binding is commented out like the template and nothing else changes.'
Assert (!(Set-GlazeAltEnterCommand $withBar).Changed) 'Commenting it out twice changes nothing.'
$glazeDefault = "keybindings:`r`n  # Launch CMD terminal.`r`n  - commands: ['shell-exec cmd']`r`n    bindings: ['alt+enter']`r`n  - commands: ['wm-redraw']`r`n"
$crlf = (Set-GlazeAltEnterCommand $glazeDefault).Text
Assert ($crlf -match "(?m)^  # Launch CMD terminal\.\r\n  # Alt\+Enter stays" -and $crlf -match "  #   bindings: \['alt\+enter'\]\r\n  - commands: \['wm-redraw'\]\r\n" -and $crlf -notmatch "[^\r]\n") 'GlazeWM''s default lines are commented out too, keeping CRLF and the other bindings.'
foreach ($own in @("  - commands: ['shell-exec wt']`n    bindings: ['alt+enter']`n",
        "  - commands: ['shell-exec cmd']`n    bindings: ['alt+shift+enter']`n",
        "  - commands: [""shell-exec cmd""]`n    bindings: [""alt+enter""]`n",
        "  - commands: ['shell-exec cmd']`n    bindings: ['alt+enter', 'alt+t']`n")) {
    Assert (!(Set-GlazeAltEnterCommand $own).Changed) "A binding the user changed stays: $($own.Split("`n")[0].Trim())"
}
$glazeFile4 = Join-Path $root 'config-alt-enter.yaml'
[IO.File]::WriteAllText($glazeFile4, $oldAltEnter, [Text.UTF8Encoding]::new($false))
Assert (!(Update-GlazeConfig $glazeFile4 '' -SkipIgnoreRules).Changed) 'Without -DisableAltEnterCmd (uninstall) the binding stays.'
$altEnterPlan = Update-GlazeConfig $glazeFile4 '' -SkipIgnoreRules -DisableAltEnterCmd
Assert ($altEnterPlan.AltEnterChanged -and $altEnterPlan.Changed -and [IO.File]::ReadAllText($glazeFile4) -eq $oldAltEnter) 'Planning the Alt+Enter change writes nothing.'
$null = Update-GlazeConfig $glazeFile4 "$glazeFile4.out" -SkipIgnoreRules -DisableAltEnterCmd
Assert ([IO.File]::ReadAllText("$glazeFile4.out") -eq $withBar) 'The update writes the commented-out binding.'

$zebarJson = [pscustomobject] @{ startupConfigs = @(
    [pscustomobject] @{ pack = 'glzr-io.starter'; widget = 'vanilla'; preset = 'default' }
    [pscustomobject] @{ pack = 'other'; widget = 'w'; preset = 'p' }) }
$zebarJson = Set-ZebarStartupConfig $zebarJson $true
Assert ((@($zebarJson.startupConfigs.pack) -join ',') -eq 'cpu-activity,other') 'The bar starts first and replaces the starter bar.'
Assert ((@((Set-ZebarStartupConfig $zebarJson $false).startupConfigs.pack) -join ',') -eq 'other') 'Removing the bar keeps other packs.'
Assert (@((Set-ZebarStartupConfig $null $true).startupConfigs).Count -eq 1) 'A missing settings file gets the bar.'

$launcherJson = [pscustomobject] @{ hotkey = 'Alt+Space'; search = [pscustomobject] @{ providers = [pscustomobject] @{ files = $false; plugins = $true } } }
$o = Get-SetupOptions -Defaults
$o.index = $true; $o.clipboard = $true; $o.browserTabs = $false
$launcherJson = Update-LauncherPreferences $launcherJson $o
Assert ($launcherJson.hotkey -eq 'Alt+Space' -and $launcherJson.fileIndex.autoStart -and $launcherJson.search.providers.files -and
    $launcherJson.search.providers.clipboard -and !$launcherJson.search.providers.tabs -and $launcherJson.search.providers.plugins) 'Reconfiguring changes only the wizard''s launcher settings.'

# ---- uninstall ----
Assert ((Resolve-UninstallComponents @('All')) -join ',' -eq 'Startup,Browser,VsCode,Bar,Index,Launcher') 'All removes every part, the launcher last.'
Assert ((Resolve-UninstallComponents @('index,bar')) -join ',' -eq 'Bar,Index') 'Parts come in removal order.'
try { $null = Resolve-UninstallComponents @('Launcher'); throw 'Expected a refusal.' } catch { if ($_.Exception.Message -notlike '*-Component takes*') { throw } }
$uninstallPaths = @{ BrowserDir = 'B'; BrowserHostDir = 'BH'; PackDir = 'P'; IndexDir = 'I'; IndexData = 'ID'; LauncherDir = 'L'; LauncherData = 'LD'; StartMenuShortcut = 'S.lnk' }
$keepData = Get-UninstallTargets (Resolve-UninstallComponents 'All') $uninstallPaths $false
Assert (@(@('L', 'I', 'B', 'BH', 'S.lnk', (Join-Path 'P' 'dist')) | Where-Object { $_ -notin $keepData.Remove }).Count -eq 0) 'Uninstall removes the installed files and the Start menu shortcut.'
Assert ('S.lnk' -notin (Get-UninstallTargets (Resolve-UninstallComponents 'Bar,Index,Browser') $uninstallPaths $true).Remove) 'Only uninstalling everything removes the Start menu shortcut.'
Assert (@(@('LD', 'ID', 'P') | Where-Object { $_ -in $keepData.Remove }).Count -eq 0 -and 'LD' -in $keepData.Keep -and (Join-Path 'P' 'settings.json') -in $keepData.Keep) 'User data stays by default.'
$dropData = Get-UninstallTargets (Resolve-UninstallComponents 'All') $uninstallPaths $true
Assert ('LD' -in $dropData.Remove -and 'ID' -in $dropData.Remove -and 'P' -in $dropData.Remove -and !$dropData.Keep.Count) '-RemoveUserData removes it too.'

# ---- Start menu shortcut ----
Assert ((Split-Path -Leaf (Get-LauncherShortcutPath)) -eq 'GlazeLauncher.lnk' -and
    (Split-Path -Parent (Get-LauncherShortcutPath)) -eq [Environment]::GetFolderPath('Programs')) 'The shortcut goes in this user''s Start menu Programs folder.'
$shortcutDir = Join-Path $root 'launcher dir'
$null = [IO.Directory]::CreateDirectory($shortcutDir)
foreach ($name in @('GlazeSupervisor.exe', 'GlazeLauncher.exe')) { [IO.File]::WriteAllBytes((Join-Path $shortcutDir $name), [byte[]] @(0)) }
$shortcutPath = Join-Path $root 'Start Menu\Programs\GlazeLauncher.lnk'
Assert ($null -eq (Get-LauncherShortcut $shortcutPath)) 'No shortcut reads as none.'
Set-LauncherShortcut $shortcutPath $shortcutDir
$link = Get-LauncherShortcut $shortcutPath
Assert ($link.TargetPath -eq (Join-Path $shortcutDir 'GlazeSupervisor.exe') -and $link.Arguments -eq '--open' -and
    $link.WorkingDirectory -eq $shortcutDir -and $link.IconLocation -eq ((Join-Path $shortcutDir 'GlazeLauncher.exe') + ',0') -and
    $link.Description -like 'Open GlazeLauncher*') 'The shortcut runs GlazeSupervisor.exe --open from the launcher folder, with the launcher''s icon.'
$otherDir = Join-Path $root 'other launcher'
$null = [IO.Directory]::CreateDirectory($otherDir)
Set-LauncherShortcut $shortcutPath $otherDir
Assert ((Get-LauncherShortcut $shortcutPath).TargetPath -eq (Join-Path $otherDir 'GlazeSupervisor.exe') -and
    @(Get-ChildItem -LiteralPath (Split-Path -Parent $shortcutPath)).Count -eq 1) 'Writing it again replaces the shortcut.'

# ---- plugins: browser selection, VS Code ----
$change = Get-BrowserSelectionChange @('Edge', 'Chrome') @('Chrome')
Assert ((@($change.Dropped) -join ',') -eq 'Edge' -and !$change.Added.Count) 'A browser left out of the selection is dropped.'
Assert ((@((Get-BrowserSelectionChange @('Edge') @()).Dropped) -join ',') -eq 'Edge') 'None drops every browser.'
Assert ((@((Get-BrowserSelectionChange @() @('Edge')).Added) -join ',') -eq 'Edge') 'A new browser is added.'
$fakeHosts = "HKCU:\Software\GlazeDesktopTest-$([guid]::NewGuid().ToString('N'))"
try {
    Set-BrowserHostKey $fakeHosts 'Chrome' 'C:\x\host.json'
    Assert (Test-BrowserHostKey $fakeHosts 'Chrome') 'A registered host is found.'
    $null = Remove-BrowserHostKey $fakeHosts 'Chrome'
    Assert (!(Test-BrowserHostKey $fakeHosts 'Chrome')) 'A removed host is gone.'
} finally { Remove-Item -LiteralPath $fakeHosts -Recurse -ErrorAction SilentlyContinue }

Assert ((Get-VsCodeEngineMinimum '^1.80.0') -eq [version] '1.80.0' -and $null -eq (Get-VsCodeEngineMinimum '*')) 'Engine ranges give their lowest version.'
Assert ((Test-VsCodeEngine '^1.80.0' ([version] '1.146.0')) -and !(Test-VsCodeEngine '^1.80.0' ([version] '1.79.2')) -and (Test-VsCodeEngine '^1.80.0' $null)) 'An older VS Code is refused; an unknown one passes.'
$vsCodeRoot = Join-Path $root 'VS Code'
$null = [IO.Directory]::CreateDirectory((Join-Path $vsCodeRoot 'bin'))
Set-Content -LiteralPath (Join-Path $vsCodeRoot 'bin\code.cmd') -Value '@echo off'
Copy-Item -LiteralPath $fixture -Destination (Join-Path $vsCodeRoot 'Code.exe')
$found = Find-VsCode @((Join-Path $root 'missing\bin\code.cmd'), (Join-Path $vsCodeRoot 'bin\code.cmd'))
Assert ($found.Cli -eq (Join-Path $vsCodeRoot 'bin\code.cmd') -and $found.Exe -eq (Join-Path $vsCodeRoot 'Code.exe')) 'VS Code is found by its command line next to Code.exe.'
Assert ($null -eq (Find-VsCode @((Join-Path $root 'missing\bin\code.cmd')))) 'No VS Code, nothing found.'

$vsCodeExtension = Join-Path $root 'vscode-extension'
foreach ($dir in @('out\src', 'out\test')) { $null = [IO.Directory]::CreateDirectory((Join-Path $vsCodeExtension $dir)) }
$vsCodePackage = [ordered]@{ name = 'glazelauncher'; publisher = 'mihaelfi'; version = '0.2.0'; main = './out/src/extension.js'
    engines = @{ vscode = '^1.80.0' }; extensionKind = @('ui'); devDependencies = @{ typescript = '5.9.3' } }
Write-SetupJson (Join-Path $vsCodeExtension 'package.json') $vsCodePackage
foreach ($name in @('out\src\extension.js', 'out\src\extension.js.map', 'out\test\a.test.js', 'README.md', 'LICENSE')) {
    Set-Content -LiteralPath (Join-Path $vsCodeExtension $name) -Value $name
}
$vsix = New-VsCodeVsix $vsCodeExtension (Join-Path $root 'a.vsix')
$null = New-VsCodeVsix $vsCodeExtension (Join-Path $root 'b.vsix')
Assert ($vsix.Id -eq (Get-VsCodeExtensionId) -and $vsix.Version -eq '0.2.0' -and $vsix.Engine -eq '^1.80.0') 'The VSIX names the extension, its version and engine.'
Assert ((Get-FileHash -LiteralPath (Join-Path $root 'a.vsix')).Hash -eq (Get-FileHash -LiteralPath (Join-Path $root 'b.vsix')).Hash) 'VSIX packing is reproducible.'
$zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $root 'a.vsix'))
try {
    Assert ((@($zip.Entries.FullName) -join ',') -eq '[Content_Types].xml,extension.vsixmanifest,extension/LICENSE.txt,extension/README.md,extension/out/src/extension.js,extension/package.json') 'The VSIX leaves out tests and source maps.'
    $reader = [IO.StreamReader]::new($zip.GetEntry('extension.vsixmanifest').Open())
    try { $vsixManifest = [xml] $reader.ReadToEnd() } finally { $reader.Dispose() }
    Assert ($vsixManifest.PackageManifest.Metadata.Identity.Version -eq '0.2.0' -and $vsixManifest.PackageManifest.Metadata.Identity.Publisher -eq 'mihaelfi') 'The VSIX manifest is valid XML with the identity.'
} finally { $zip.Dispose() }
$vsCodePackage.dependencies = @{ ws = '8.0.0' }
Write-SetupJson (Join-Path $vsCodeExtension 'package.json') $vsCodePackage
try { $null = New-VsCodeVsix $vsCodeExtension (Join-Path $root 'c.vsix'); throw 'Expected a refusal.' } catch { if ($_.Exception.Message -notlike '*vsce*') { throw } }
$vsCodePackage.Remove('dependencies')
Write-SetupJson (Join-Path $vsCodeExtension 'package.json') $vsCodePackage
Remove-Item -LiteralPath (Join-Path $vsCodeExtension 'out\src\extension.js')
try { $null = New-VsCodeVsix $vsCodeExtension (Join-Path $root 'c.vsix'); throw 'Expected a refusal.' } catch { if ($_.Exception.Message -notlike "*isn't built*") { throw } }

# A bundle with the VS Code extension, and the program versions New-Bundle.ps1 records.
$package = Join-Path $root 'plugin-package'
$vsixTarget = Join-Path $package 'payload\vscode\glazelauncher.vsix'
$indexTarget = Join-Path $package 'payload\index\GlazeIndex.exe'
foreach ($target in @($vsixTarget, $indexTarget)) { $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) }
Copy-Item -LiteralPath (Join-Path $root 'a.vsix') -Destination $vsixTarget
Copy-Item -LiteralPath $fixture -Destination $indexTarget
$recorded = Get-FileProductVersion $indexTarget
$writeBundle = {
    param($version)
    Write-SetupJson (Join-Path $package 'bundle.json') @{ format = 1; kind = 'update'; architecture = 'x64'; version = '1.0.8'
        source = @{ repository = @{ commit = 'abc'; dirty = $false } }
        components = @(
            @{ id = 'vscode'; version = '0.2.0'; requires = @{}; files = @(@{ path = 'payload/vscode/glazelauncher.vsix'; sha256 = (Get-FileHash -LiteralPath $vsixTarget).Hash.ToLowerInvariant() }) }
            @{ id = 'index'; version = '1.0.8'; requires = @{}; build = @{ commit = 'abc'; fileVersions = @{ 'GlazeIndex.exe' = $version } }
                files = @(@{ path = 'payload/index/GlazeIndex.exe'; sha256 = (Get-FileHash -LiteralPath $indexTarget).Hash.ToLowerInvariant() }) }
        ) }
}
& $writeBundle $recorded
Assert ((Read-SetupBundle $package).Components.ContainsKey('vscode')) 'An update bundle can carry the VS Code extension.'
& $writeBundle "$recorded-other"
try { $null = Read-SetupBundle $package; throw 'Expected a version error.' } catch { if ($_.Exception.Message -notlike '*manifest says*') { throw } }

# New-Bundle.ps1 warns about payloads that carry the build PC's paths, in either text encoding and any letter case.
$leaky = Join-Path $root 'leaky.bin'
$buildPaths = @('C:\Users\builder', 'C:/Users/builder', 'D:\src\glazewm-additions')
[IO.File]::WriteAllBytes($leaky, [byte[]] (@(0, 1) + [Text.Encoding]::UTF8.GetBytes('panic at c:\users\BUILDER\.cargo\x.rs') + @(0) +
    [Text.Encoding]::Unicode.GetBytes('D:\src\glazewm-additions\obj\a.pdb')))
Assert ((@(Find-BuildPaths $leaky $buildPaths) -join '|') -eq 'C:\Users\builder|D:\src\glazewm-additions') 'Both encodings must be found.'
[IO.File]::WriteAllBytes($leaky, [Text.Encoding]::UTF8.GetBytes('/cargo/registry/src/serde/x.rs C:\Users\builder2'))
Assert ((@(Find-BuildPaths $leaky $buildPaths) -join '|') -eq 'C:\Users\builder') 'A mapped path is clean; a prefix still counts.'
[IO.File]::WriteAllBytes($leaky, [Text.Encoding]::UTF8.GetBytes('/cargo/registry/src/serde/x.rs'))
Assert (!@(Find-BuildPaths $leaky $buildPaths).Count) 'A mapped build must pass.'

# The installation check compares installed files with the bundle's, leaving out the files setup rewrites.
$installedRoot = Join-Path $root 'installed-widgets'
$null = [IO.Directory]::CreateDirectory((Join-Path $installedRoot 'assets'))
Set-Content -LiteralPath (Join-Path $installedRoot 'bar.html') -Value 'bar'
Set-Content -LiteralPath (Join-Path $installedRoot 'shell-paths.json') -Value 'rewritten'
$hashOf = { param($text) $file = Join-Path $root 'hash.tmp'; Set-Content -LiteralPath $file -Value $text; (Get-FileHash -LiteralPath $file).Hash.ToLowerInvariant() }
$widgetComponent = [pscustomobject] @{ id = 'widgets'; files = @(
    [pscustomobject] @{ path = 'payload/widgets/dist/bar.html'; sha256 = (& $hashOf 'bar') }
    [pscustomobject] @{ path = 'payload/widgets/dist/shell-paths.json'; sha256 = (& $hashOf 'original') }
    [pscustomobject] @{ path = 'payload/widgets/dist/assets/a.js'; sha256 = (& $hashOf 'a') }
    [pscustomobject] @{ path = 'payload/widgets/zpack.json'; sha256 = (& $hashOf 'z') }
) }
$compared = Compare-InstalledFiles $widgetComponent $installedRoot 'dist/' @('shell-paths.json')
Assert ($compared.Checked -eq 2 -and (@($compared.Missing) -join ',') -eq 'assets/a.js' -and !$compared.Different.Count) 'Missing files are found; rewritten and other files are left out.'
Set-Content -LiteralPath (Join-Path $installedRoot 'assets\a.js') -Value 'changed'
Set-Content -LiteralPath (Join-Path $installedRoot 'bar.html') -Value 'changed'
$compared = Compare-InstalledFiles $widgetComponent $installedRoot 'dist/' @('shell-paths.json')
Assert ((@($compared.Different) -join ',') -eq 'bar.html,assets/a.js' -and !$compared.Missing.Count) 'Changed files are found.'

# The release ZIP (Build-Release.ps1) keeps every file the bundle's hashes name, and extracts with Expand-Archive.
$zipSource = Join-Path $root 'zip-source'
$null = New-Item -ItemType Directory -Force -Path (Join-Path $zipSource 'payload\launcher\runtimes\win-x64\native'), (Join-Path $zipSource 'payload\empty')
[IO.File]::WriteAllText((Join-Path $zipSource 'bundle.json'), '{}')
[IO.File]::WriteAllText((Join-Path $zipSource 'payload\launcher\runtimes\win-x64\native\e_sqlite3.dll'), 'native')
[IO.File]::WriteAllText((Join-Path $zipSource 'payload\.dotfile'), 'dot')
[IO.File]::WriteAllText((Join-Path $zipSource "payload\na$([char] 0xEF)ve $([char] 0x5D0).txt"), 'unicode')
$hiddenFile = Join-Path $zipSource 'payload\hidden.txt'
[IO.File]::WriteAllText($hiddenFile, 'hidden')
(Get-Item -LiteralPath $hiddenFile -Force).Attributes = 'Hidden'
$releaseZip = Join-Path $root 'release.zip'
$expected = @((Get-BundleFileIndex $zipSource).Keys) + 'bundle.json' | Sort-Object -CaseSensitive
Assert ((New-ReleaseZip $zipSource $releaseZip) -eq 5) 'The release ZIP counts every file.'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($releaseZip)
try { $names = @($zip.Entries | ForEach-Object { $_.FullName }) } finally { $zip.Dispose() }
Assert (($names -join '|') -ceq ($expected -join '|')) "The release ZIP holds every bundle file, hidden and non-ASCII ones too, sorted, with / separators (got $($names -join ', '))."
$unzipped = Join-Path $root 'zip-extracted'
Expand-Archive -LiteralPath $releaseZip -DestinationPath $unzipped
foreach ($name in $expected) {
    Assert ((Get-FileHash -LiteralPath (Join-Path $unzipped $name)).Hash -eq (Get-FileHash -LiteralPath (Join-Path $zipSource $name)).Hash) "$name must survive the ZIP round trip."
}
$failedTwice = $false
try { $null = New-ReleaseZip $zipSource $releaseZip } catch { $failedTwice = $true }
Assert $failedTwice 'The release ZIP never overwrites an existing file.'

# Read-only plans never remove the download mark. Exercise the actual .cmd on a component with no registration.
foreach ($cmd in 'Install.cmd','Uninstall.cmd','diagnostics\Check-GlazeInstall.cmd','diagnostics\Smoke-Check.cmd') {
    Assert (!(Select-String -LiteralPath (Join-Path $PSScriptRoot $cmd) -SimpleMatch 'Unblock-File' -Quiet)) 'Wrappers must not recursively unblock files.'
}
$settingsFixture = Join-Path $root 'preferences.json'
$sample = ConvertFrom-Json '{"alias":"\u05e9\u05dc\u05d5\u05dd caf\u00e9 \u6771\u4eac \ud83c\udf0e a''b","search":{"providers":{"clipboard":true,"tabs":false,"files":false}},"fileIndex":{"autoStart":false},"clipboard":{"keepAfterRestart":true}}'
Write-SetupJson $settingsFixture $sample
$live = Get-EffectiveOptions (Get-SetupOptions -Defaults) $settingsFixture "$root\absent.json"
Assert ($live.clipboard -and !$live.browserTabs -and !$live.index) 'Use live preferences instead of stale setup answers.'
Set-SetupChoices $live ([pscustomobject]@{index=$true})
$patch = Update-LauncherPreferences (Read-SetupJson $settingsFixture) $live @('index')
Write-SetupJson $settingsFixture $patch
$again = Read-SetupJson $settingsFixture
Assert ($again.alias -ceq $sample.alias -and $again.search.providers.clipboard -and !$again.search.providers.tabs -and $again.fileIndex.autoStart) 'UTF8 and untouched providers survive an indexing change.'
Assert (Get-ClipboardRestartWarning $settingsFixture $true) 'Turning off retained clipboard needs consent, even before starting a stopped launcher.'
[IO.File]::WriteAllBytes($settingsFixture,[byte[]](0x7b,0xff,0x7d))
try { $null = Read-SetupJson $settingsFixture; throw 'Expected invalid UTF8 rejection' } catch { if ($_.Exception.Message -notlike 'Cannot read UTF-8*') {throw} }
$orphan = ConvertFrom-Json '{"options":{"zebar":false},"versions":{},"widgetRequires":{"collector":"1.0.5"},"builds":{"widgets":{},"collector":{}}}'
Repair-WidgetRecord $orphan
Assert (!$orphan.widgetRequires.PSObject.Properties['collector'] -and !$orphan.builds.PSObject.Properties['widgets']) 'Removed widgets cannot block future updates.'
$orphan.versions | Add-Member widgets '1.0.5'
$orphan.widgetRequires | Add-Member collector '1.0.5'
Repair-WidgetRecord $orphan
Assert ($orphan.widgetRequires.collector -eq '1.0.5') 'A hidden bar retains its dependencies.'
$gapFile = Join-Path $root 'managed.yaml'
$noBar = Get-SetupOptions -Defaults
$noBar.zebar=$false
[IO.File]::WriteAllText($gapFile,(Get-GlazeConfig $noBar 'C:\zebar.exe'))
foreach ($h in 34,38,52) {
    $next = Update-GlazeConfig $gapFile '' -ManagedGap 20 -TargetGap ($h+16)
    Assert ((Get-TopGapMatch $next.Text).Value -eq [string]($h+16)) 'Managed gap follows bar height.'
}
Assert ((Get-TopGapMatch (Update-GlazeConfig $gapFile '' -ManagedGap 52 -TargetGap 54).Text).Value -eq '20') 'Do not overwrite a customized gap.'
$old = Read-SetupJson $templatePath
$old.widgets = @($old.widgets | Where-Object name -ne 'windows')
try { Assert-WidgetEntries $old $build; throw 'Expected missing picker rejection' } catch { if ($_.Exception.Message -notlike '*incompatible widget*') {throw} }

$badPermission = Read-SetupJson $templatePath
$badPermission.widgets[0].privileges.shellCommands[0].program = 'C:\other\collector.exe'
Write-SetupJson "$root\bad-permission.json" $badPermission
try {
    $null = Get-InstalledWidgetManifest "$root\bad-permission.json" $root $explorer '1.0.9'
    throw 'Expected invalid collector permission rejection.'
} catch { if ($_.Exception.Message -notlike 'Missing local shell permission*') {throw} }
foreach ($invalid in '{"clipboard":"false"}','{"allowClipboardLoss":true}','{"barHeight":80}','{"browserExtension":["Other"]}') {
    try { Set-SetupChoices $live (ConvertFrom-Json $invalid); throw 'Invalid option accepted.' }
    catch { if ($_.Exception.Message -notlike 'Invalid setup option*') { throw } }
}
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
# Dot-source the real wizard in a child scope. Exercise controls without showing a
# window, invoking setup or touching a browser, policy or clipboard.
& {
    . "$PSScriptRoot\Wizard.ps1" -Preview
    foreach ($control in 'Welcome','Check','Choose','Review','Run','Finish','Recommended','All','None','Undo','Loss','Trust','ConfirmRemove','Next','ManualNote','Extensions','InstalledGuides','CopyFolder','TrustPanel','StartupYes','StartupNo','BarAdvice','FinishChrome','FinishEdge') {
        Assert ($null -ne $window.FindName($control)) "Missing wizard element $control."
    }
    function Invoke-TestGuideButton($Button) {
        $Button.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    }
    $fixtureFolder=(New-Item -ItemType Directory -Path "$root\installed extension").FullName
    Assert (!(Test-GuideFolder $fixtureFolder)) 'A directory without the installed manifest is not usable.'
    Set-Content -LiteralPath (Join-Path $fixtureFolder 'manifest.json') -Value '{}'
    foreach ($browser in 'Chrome','Edge') {
        $guide=New-ExtensionGuide $browser -Folder $fixtureFolder -ReducedMotion
        Assert ($guide.UI.Play.Visibility -eq 'Collapsed' -and $guide.Steps.Count -eq 5) 'Static guide must contain all five steps.'
        Assert ($guide.UI.Value.Text -ceq ($browser.ToLowerInvariant()+'://extensions')) 'Wrong browser URL.'
        Invoke-TestGuideButton $guide.UI.Advance
        Assert ($guide.Index -eq 1 -and $guide.UI.Toggle.Visibility -eq 'Visible') 'Missing Developer mode switch.'
        Invoke-TestGuideButton $guide.UI.Advance
        Assert ($guide.UI.Tools.Visibility -eq 'Visible') 'Missing Load unpacked diagram.'
        Invoke-TestGuideButton $guide.UI.Advance
        Assert ($guide.UI.Value.Text -ceq $fixtureFolder) 'Wrong extension folder.'
        Invoke-TestGuideButton $guide.UI.Advance
        Assert ($guide.UI.SearchArt.Visibility -eq 'Visible' -and $guide.UI.CopyRow.Visibility -eq 'Collapsed') 'Missing final example.'
        $guide.Motion=$true
        Invoke-TestGuideButton $guide.UI.Play
        Assert ($guide.Timer.IsEnabled -and $guide.Index -eq 0) 'Replay must restart the guide.'
        Invoke-TestGuideButton $guide.UI.Play
        Assert (!$guide.Timer.IsEnabled) 'Pause must stop playback.'
        Set-GuideStep $guide 3 -Play
        Invoke-TestGuideButton $guide.UI.Previous
        Assert (!$guide.Timer.IsEnabled -and $guide.Index -eq 2) 'Manual navigation should pause.'
        $guide.Window.Close()
        $guide=New-ExtensionGuide $browser -Managed
        Assert (($guide.Steps.Kind -join ',') -eq 'address,search') 'Managed profiles only need verification.'
        $guide.Window.Close()
    }
    $manual=[pscustomobject]@{Browser='Chrome';Installed=$true;Selected=$true;Mode='unpacked'}
    $policy=[pscustomobject]@{Browser='Edge';Installed=$true;Selected=$true;Mode='force'}
    $plan=[pscustomobject]@{status='partial';operation='install';browsers=@($manual,$policy)
        extensionFolder=$fixtureFolder; browserStepsOnly=$true; components=[ordered]@{Chrome='pending';Edge='pending'}
        full=$true; version='1.0.9'; mediaVerified=$true; availableMB=40520; payloadMB=529
        existingConfig=$false; unmanaged=$false; barPreferences=$false; reason=''; recovery=''
        current=(Get-SetupOptions -Defaults); prerequisites=@(
            [pscustomobject]@{name='Visual C++ runtime';version='14.52';installed=$true}
            [pscustomobject]@{name='WebView2';version='158';installed=$false}
            [pscustomobject]@{name='GlazeWM';version='3.10';installed=$false}
            [pscustomobject]@{name='Zebar';version='3.2';installed=$false}
        )}
    Show-Detection $plan
    Assert ($ui.Machine.Children.Count -eq 9 -and $ui.Machine.Children[0].Children[0].Text.Length -eq 1) 'One icon per PC check.'
    Assert ($ui.ManualNote.Text -like 'Chrome requires manual*' -and $boxes.Edge.Content -match 'automatic' -and !$ui.ContainsKey('ManualChrome')) 'Explain manual setup without offering an early link.'
    Assert ($ui.Machine.Children[0].Children[0].Text -eq [char]0xE73E -and $ui.Machine.Children[4].Children[0].Text -eq [char]0xE7BA) 'Show success and caution icons.'
    Add-CheckRow blocked 'Blocked'
    Assert ($ui.Machine.Children[9].Children[0].Text -eq [char]0xEA39) 'Show an error symbol for blocked checks.'
    Assert (!$boxes.Contains('vscodeExtension') -and !$ui.ContainsKey('PreviewChrome')) 'Hide experimental integration and move guides off Welcome.'
    Assert ((Get-BarRecommendation 1024 768).Height -eq 34 -and (Get-BarRecommendation 1366 768).Style -eq 'Compact' -and
        (Get-BarRecommendation 1920 1080).Height -eq 38 -and (Get-BarRecommendation 2560 1440).Height -eq 42) 'Screen recommendations.'
    Show-Page 2
    Assert ($ui.Machine.Children[4].Children[0].ToolTip -match 'administrator' -and $ui.Machine.Children[7].ToolTip -match 'guide' -and $ui.Machine.Children[9].ToolTip -match 'Blocked') 'Attention and error icons need useful tips.'
    $ui.HeightBox.SelectedIndex=16
    Assert ($ui.Steps.Children[0].IsEnabled -and !$ui.Steps.Children[3].IsEnabled) 'Only previously visited stages available.'
    Invoke-TestGuideButton $ui.Steps.Children[0]
    Assert ($state.page -eq 0) 'Jump directly to Welcome.'
    Invoke-TestGuideButton $ui.Steps.Children[2]
    Assert ($state.page -eq 2) 'Jump back to visited Features.'
    $state.busy=$true
    Update-Stages
    Invoke-TestGuideButton $ui.Steps.Children[0]
    Assert ($state.page -eq 2 -and !$ui.Steps.Children[0].IsEnabled) 'Busy wizard blocks stage navigation.'
    $state.busy=$false
    Assert (!(Collect-Choices).PSObject.Properties['autostart'] -and (Collect-Choices).barHeight -eq 50) 'Leave sign-in for Finish.'
    Apply-Preset Recommended
    Assert ((Collect-Choices).barHeight -eq $state.bar.Height) 'Recommended restores display choices.'
    Apply-Preset Undo
    Assert ((Collect-Choices).barHeight -eq 50) 'Undo must restore manual choices.'
    Apply-Preset All
    Assert ((Collect-Choices).browserExtension.Count -eq 2) 'All selects both eligible browsers.'
    Apply-Preset None
    Assert (!(Collect-Choices).browserExtension.Count) 'None disables extensions.'
    $plan.barPreferences=$true
    $plan.current.barHeight=47
    Show-Detection $plan
    Apply-Preset Recommended
    Assert (!$ui.BarControls.IsEnabled -and (Collect-Choices).barHeight -eq 47) 'Keep existing appearance.'
    Set-ResultGuides $plan
    Assert ($ui.FinishChrome.Visibility -eq 'Visible' -and $ui.FinishEdge.Visibility -eq 'Collapsed') 'Only manual profiles need finish actions.'
    Show-Result $plan
    Assert ($state.page -eq 5 -and $ui.ExtensionPath.Text -ceq $fixtureFolder -and !$ui.Steps.Children[4].IsEnabled) 'Show the real installed folder after core setup.'
    Invoke-TestGuideButton $ui.Next
    Assert (!$state.failed -and $ui.Next.Content -eq '_Done' -and $state.page -eq 6) 'Manual browser steps are not a failure.'
    Invoke-TestGuideButton $ui.Steps.Children[5]
    Assert ($state.page -eq 5) 'Reopen guides from Finish without rerunning setup.'
    $state.finish=[hashtable]::Synchronized(@{Report=$plan;SignIn=$true;CanStart=$true;Reply=[Threading.Tasks.TaskCompletionSource[object]]::new()})
    Show-StartupChoices
    Assert ($state.page -eq 5 -and !$state.finish.Reply.Task.IsCompleted) 'Extensions must come before startup choices.'
    Invoke-TestGuideButton $ui.Next
    Assert ($ui.StartupCard.Visibility -eq 'Visible' -and $ui.StartupYes.IsChecked -and !$ui.Next.IsEnabled) 'Require an explicit start now decision.'
    $ui.NowNo.IsChecked=$true
    Update-StartupChoices
    Assert ($ui.Next.IsEnabled -and $ui.Next.Content -eq '_Done') 'Choosing later must keep Windows as it is.'
    $ui.NowYes.IsChecked=$true
    Update-StartupChoices
    Assert ($ui.Next.Content -match 'Start GlazeWM' -and !$state.finish.Reply.Task.IsCompleted) 'Selecting now still requires confirmation.'
    $state.awaitingStartup=$false
    $state.finish=$null
    $plan.operation='update'
    Show-Detection $plan
    Assert ($ui.InstalledGuides.Visibility -eq 'Visible') 'Reopen existing extension guides from maintenance.'
    Invoke-TestGuideButton $ui.InstalledGuides
    Invoke-TestGuideButton $ui.Back
    Assert ($state.page -eq 1 -and !$state.revisit) 'Return to maintenance without applying changes.'
    $plan.operation='install'
    $plan.extensionFolder="$root\missing browser"
    Show-Result $plan
    Assert ($state.page -eq 6 -and !$state.hasGuides) 'Skip guides with no installed folder.'
    $plan.extensionFolder=$fixtureFolder
    $plan.browserStepsOnly=$false
    Show-Result $plan
    Invoke-TestGuideButton $ui.Next
    Assert ($state.failed -and $ui.Next.Content -eq '_Check again') 'Additional warnings must stay visible.'
    $manual.Mode='blocked'
    $policy.Selected=$false
    Set-ResultGuides $plan
    Assert ($ui.GuideLinks.Visibility -eq 'Collapsed') 'Blocked and unselected browsers should have no setup link.'
    $plan.browsers=@()
    $plan.operation='remove'
    Set-ResultGuides $plan
    Assert ($ui.GuideLinks.Visibility -eq 'Collapsed') 'Removal should have no guide.'
    # Only a verified, repairable signature may ask for approval. Simulate trust
    # states in the same kind of worker used by the wizard, without elevation.
    $testScript={
        param($repair,$prompt,$status)
        $ErrorActionPreference='Stop'
        function Test-Path { return $true }
        function Get-AuthenticodeSignature { [pscustomobject]@{Status=$status;StatusMessage='fixture'} }
        function Get-FileHash([string]$LiteralPath,[string]$Algorithm) {
            if($LiteralPath -like '*glazewm.exe'){
                return [pscustomobject]@{Hash='F5AE12FB6EADDD70E3D1575229A345C255FD0A5083DF67FA8D36EC9B1D2D8F77'}
            }
            $sha=[Security.Cryptography.SHA256]::Create()
            try{[pscustomobject]@{Hash=([BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($LiteralPath)))).Replace('-','')}}
            finally{$sha.Dispose()}
        }
        function Start-Process { throw 'Unexpected elevation' }
        try { & $repair -TrustPrompt $prompt 6>$null; 'trusted' }
        catch { $_.Exception.Message }
    }
    foreach($status in 'Valid','HashMismatch','NotTrusted') {
        $state.trust=[hashtable]::Synchronized(@{Requested=$false;Reply=[Threading.Tasks.TaskCompletionSource[bool]]::new()})
        $worker=[PowerShell]::Create()
        try{
            $null=$worker.AddScript($testScript.ToString()).AddArgument("$PSScriptRoot\trust\Repair-GlazeTrust.ps1").AddArgument($state.trust).AddArgument($status)
            $task=$worker.BeginInvoke()
            $timeout=[Diagnostics.Stopwatch]::StartNew()
            while(!$state.trust.Requested -and !$task.IsCompleted -and $timeout.Elapsed.TotalSeconds -lt 10){Start-Sleep -Milliseconds 20}
            Update-TrustPrompt
            if($status -eq 'NotTrusted'){
                Assert ($ui.TrustPanel.Visibility -eq 'Visible' -and !$ui.TrustContinue.IsEnabled) 'Repair must wait for explicit consent.'
                Complete-TrustPrompt $true
                Assert (!$state.trust.Reply.Task.IsCompleted) 'An unchecked repair cannot be approved.'
                Invoke-TestGuideButton $ui.TrustStop
            }else{Assert (!$state.trust.Requested) 'Trusted and non-repairable executables must not trigger the prompt.'}
            Assert ($task.AsyncWaitHandle.WaitOne(5000)) 'Trust worker did not finish.'
            $reply=$worker.EndInvoke($task) -join ' '
            switch($status){
                Valid {Assert ($reply -eq 'trusted') "Trusted signature: $reply"}
                HashMismatch {Assert ($reply -like '*did not match*') "Wrong signature: $reply"}
                NotTrusted {Assert ($reply -like '*stopped before adding*') "Trust decline: $reply"}
            }
        } finally {
            $null=$state.trust.Reply.TrySetResult($false)
            $worker.Dispose()
        }
    }
    $state.trust=[hashtable]::Synchronized(@{Requested=$true;Reply=[Threading.Tasks.TaskCompletionSource[bool]]::new()})
    Update-TrustPrompt
    $ui.Trust.IsChecked=$true
    Invoke-TestGuideButton $ui.Trust
    Assert $ui.TrustContinue.IsEnabled 'Checking the consent enables approval.'
    Invoke-TestGuideButton $ui.TrustContinue
    Assert ($state.trust.Reply.Task.IsCompleted -and $state.trust.Reply.Task.Result) 'Approval should release the waiting worker.'
    $state.trust=$null

    $window.Close()
}
# The scripts shipped in the bundle parse in Windows PowerShell 5.1, which reads a file without a BOM as ANSI: keep their
# code ASCII (comments may use other characters).
foreach ($script in Get-ChildItem -Path $PSScriptRoot -Recurse -File -Include *.ps1, *.psm1, *.cmd | Where-Object { $_.FullName -notlike "$PSScriptRoot\out\*" }) {
    $nonAscii = @([IO.File]::ReadAllLines($script.FullName, [Text.Encoding]::UTF8) | Where-Object { $_ -match '[^\x00-\x7F]' -and $_.Trim() -notmatch '^(#|rem )' })
    Assert (!$nonAscii.Count) "$($script.Name) must keep code ASCII: $($nonAscii | Select-Object -First 1)"
    if ($script.Extension -ne '.cmd') {
        $parseErrors = $null
        $null = [Management.Automation.Language.Parser]::ParseFile($script.FullName, [ref] $null, [ref] $parseErrors)
        Assert (!@($parseErrors).Count) "$($script.Name) must parse: $(@($parseErrors) | Select-Object -First 1)"
    }
}
Write-Host 'Verified detached startup, setup configuration, GlazeWM ignore-rule and bar edits, the installing account, widget entry points, rollback, preference preservation, hash and version checks, build-path and installation checks, registry reads, options, components, startup waits, uninstall targets, the Start menu shortcut, the plugins (browser policies, plans, registry, CRX and VSIX packages, bundles), the release ZIP, illustrated browser guides, read-only wrappers and upgrade safety, and that the shipped scripts parse in Windows PowerShell 5.1.'
Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
