#requires -Version 5.1
# A live smoke check of a running installation: drives the launcher over its pipe and reads it back with UI Automation,
# asks the bar's collector, GlazeIndex and GlazeWM (read-only), and checks the bar windows. It changes nothing of the
# user's: it opens the launcher (and closes it again), opens and closes its own test window, and creates and deletes
# one temp file. No clicks, no keys, no clipboard, no network, no admin. Prints PASS / FAIL / WARN / SKIP / INFO per
# check and exits 1 when a check failed. See installer/README.md (Smoke check).
[CmdletBinding()]
param(
    # Folders of a non-standard install; by default the running apps' own folders, then the installer's layout.
    [string] $LauncherDirectory,
    [string] $PackDirectory,
    [string] $IndexDirectory,
    [string] $GlazeWmCli,
    # Leave the launcher closed (no query, settings or snapshot checks).
    [switch] $NoLauncherUi,
    # Don't open the test window (GlazeWM tiles it next to the user's windows for a few seconds).
    [switch] $NoTestWindow,
    # Don't create the temp file that checks live file indexing.
    [switch] $NoIndexFile,
    [int] $TimeoutSeconds = 10
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$setupRoot = Split-Path -Parent $PSScriptRoot
Import-Module "$setupRoot\Setup.psm1" -Force
Import-Module "$setupRoot\Bundle.psm1" -Force

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class GlazeSmokeNative {
    public delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    public class Window { public IntPtr Handle; public uint Pid; public string Title; public string Class; public bool Visible; public RECT Rect; }

    // Physical pixels, like GlazeWM's coordinates.
    public static void BeDpiAware() {
        try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; } catch (EntryPointNotFoundException) { }
        SetProcessDPIAware();
    }

    public static List<Window> TopLevel() {
        var list = new List<Window>();
        EnumWindows((hwnd, l) => {
            uint pid; GetWindowThreadProcessId(hwnd, out pid);
            var title = new StringBuilder(512); GetWindowText(hwnd, title, title.Capacity);
            var cls = new StringBuilder(256); GetClassName(hwnd, cls, cls.Capacity);
            RECT rect; GetWindowRect(hwnd, out rect);
            list.Add(new Window { Handle = hwnd, Pid = pid, Title = title.ToString(), Class = cls.ToString(), Visible = IsWindowVisible(hwnd), Rect = rect });
            return true;
        }, IntPtr.Zero);
        return list;
    }
}
'@
[GlazeSmokeNative]::BeDpiAware()

$script:failures = 0
$script:warnings = 0
function Report([string] $Status, [string] $Text) {
    if ($Status -eq 'FAIL') { $script:failures++ }
    if ($Status -eq 'WARN') { $script:warnings++ }
    $color = switch ($Status) { 'PASS' { 'Green' } 'FAIL' { 'Red' } 'WARN' { 'Yellow' } 'SKIP' { 'DarkGray' } default { 'Gray' } }
    Write-Host ("[{0}] {1}" -f $Status, $Text) -ForegroundColor $color
}
function Check([bool] $Passed, [string] $Text, [string] $Detail = '') {
    if ($Passed) { Report 'PASS' $Text } else { Report 'FAIL' $(if ($Detail) { "$Text ($Detail)" } else { $Text }) }
}
function Section([string] $Name) { Write-Host ''; Write-Host "== $Name" -ForegroundColor Cyan }
function Wait-Until([scriptblock] $Condition, [int] $Milliseconds = $TimeoutSeconds * 1000) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        $value = & $Condition
        if ($value) { return $value }
        Start-Sleep -Milliseconds 150
    } while ($clock.ElapsedMilliseconds -lt $Milliseconds)
    return $null
}
function Short([string[]] $Names, [int] $Count = 3) {
    $shown = @($Names | Select-Object -First $Count | ForEach-Object { if ($_.Length -gt 70) { $_.Substring(0, 70) + '...' } else { $_ } })
    if (!$shown.Count) { return 'no rows' }
    return "rows: " + ($shown -join ' | ') + $(if ($Names.Count -gt $Count) { " (+$($Names.Count - $Count))" })
}

$sessionId = (Get-Process -Id $PID).SessionId
function Get-OwnProcess([string] $Name) {
    @(Get-Process -Name $Name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $sessionId }) | Select-Object -First 1
}
function Get-ProcessPath($Process) { if ($Process) { try { return $Process.Path } catch { return $null } } return $null }
function Resolve-Folder([string] $Given, $Process, [string] $Default) {
    if ($Given) { return $Given }
    $path = Get-ProcessPath $Process
    if ($path) { return (Split-Path -Parent $path) }
    return $Default
}

$launcherProcess = Get-OwnProcess 'GlazeLauncher'
$collectorProcess = Get-OwnProcess 'zebar-cpu-collector'
$indexProcess = Get-OwnProcess 'GlazeIndex'
$glazeProcess = Get-OwnProcess 'glazewm'
$zebarProcess = Get-OwnProcess 'zebar'
$supervisorProcess = Get-OwnProcess 'GlazeSupervisor'
$LauncherDirectory = Resolve-Folder $LauncherDirectory $launcherProcess (Join-Path $env:USERPROFILE '.glzr\launcher')
$PackDirectory = Resolve-Folder $PackDirectory $collectorProcess (Join-Path $env:USERPROFILE '.glzr\zebar\cpu-activity')
$IndexDirectory = Resolve-Folder $IndexDirectory $indexProcess (Join-Path $env:LOCALAPPDATA 'Programs\GlazeIndex')
if (!$GlazeWmCli) {
    $glazeDir = if (Get-ProcessPath $glazeProcess) { Split-Path -Parent (Get-ProcessPath $glazeProcess) } else { Join-Path $env:ProgramFiles 'glzr.io\GlazeWM' }
    # glazewm.exe itself asks for elevation; the CLI next to it doesn't.
    $GlazeWmCli = Join-Path $glazeDir 'cli\glazewm.exe'
}
$launcherData = Join-Path $env:LOCALAPPDATA 'GlazeLauncher'
$launcherLog = Join-Path $launcherData 'launcher.log'
$indexExe = Join-Path $IndexDirectory 'GlazeIndex.exe'
# launcher.log from the running launcher's start line on; $null when there is no such line.
function Get-LauncherLogSinceStart {
    if (!$launcherProcess -or !(Test-Path -LiteralPath $launcherLog)) { return $null }
    $lines = @(Get-Content -LiteralPath $launcherLog -Tail 4000)
    for ($i = $lines.Count - 1; $i -ge 0; $i--) {
        if ($lines[$i] -match "INFO starting \(pid $($launcherProcess.Id)(, supervised)?\)") { return , $lines[$i..($lines.Count - 1)] }
    }
    return $null
}
$runId = 'glaze-smoke-' + [guid]::NewGuid().ToString('N').Substring(0, 8)

$os = [Environment]::OSVersion.Version
Report 'INFO' "Windows build $($os.Build), user $env:USERNAME, session $sessionId, run $runId."
Report 'INFO' "Launcher $LauncherDirectory; bar pack $PackDirectory; GlazeIndex $IndexDirectory; GlazeWM CLI $GlazeWmCli."

# ---------------------------------------------------------------------------------------------------------------------
Section 'Processes'
Check ([bool] $glazeProcess) 'GlazeWM runs'
Check ([bool] $launcherProcess) "GlazeLauncher runs$(if ($launcherProcess) { " (pid $($launcherProcess.Id))" })"
if ($supervisorProcess) {
    $supervisorDir = Split-Path -Parent (Get-ProcessPath $supervisorProcess)
    Check ($supervisorDir -eq $LauncherDirectory) 'GlazeSupervisor runs from the launcher''s folder' "supervisor in $supervisorDir"
} else { Report 'WARN' 'GlazeSupervisor is not running, so a launcher crash is not restarted (GlazeWM''s startup_commands start it on an installed PC; the Start menu''s GlazeLauncher starts it too).' }
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'GlazeLauncher.lnk'
if (Test-Path -LiteralPath $shortcut) {
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($shortcut)
    $linkTarget = $link.TargetPath; $linkArgs = $link.Arguments
    $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    Check ($linkTarget -eq (Join-Path $LauncherDirectory 'GlazeSupervisor.exe') -and $linkArgs -eq '--open') 'The Start menu''s GlazeLauncher runs GlazeSupervisor.exe --open from the launcher''s folder' "$linkTarget $linkArgs"
} else { Report 'INFO' "No Start menu shortcut ($shortcut); setup creates it." }
$recordPath = Join-Path $env:LOCALAPPDATA 'GlazeDesktop\installation.json'
$managed = Test-Path -LiteralPath $recordPath
if ($managed) {
    $state = Read-SetupJson $recordPath
    $live = Get-EffectiveOptions $state.options (Join-Path $launcherData 'settings.json') (Join-Path $PackDirectory 'settings.json')
    $zebarInstalled = $live.zebar
    $indexInstalled = $live.index
    if ($zebarInstalled) {
        Check (Test-Path -LiteralPath (Join-Path $PackDirectory 'zebar-cpu-collector.exe')) 'The enabled bar has a collector executable'
        try {
            Assert-WidgetEntries (Read-SetupJson (Join-Path $PackDirectory 'zpack.json')) (Join-Path $PackDirectory 'dist')
            Report 'PASS' 'All required widgets include their entry page, including the window picker'
        } catch { Report 'FAIL' $_.Exception.Message }
    }
    if ($indexInstalled) { Check (Test-Path -LiteralPath $indexExe) 'The enabled indexer has its executable' }
} else {
    $zebarInstalled = Test-Path -LiteralPath (Join-Path $PackDirectory 'zebar-cpu-collector.exe')
    $indexInstalled = Test-Path -LiteralPath $indexExe
}
if ($zebarInstalled) {
    Check ([bool] $zebarProcess) 'Zebar runs'
    Check ([bool] $collectorProcess) 'The bar''s collector runs'
} else { Report 'SKIP' 'Bar is off or unavailable.' }
if ($indexInstalled) { Check ([bool] $indexProcess) 'GlazeIndex runs' } else { Report 'SKIP' 'File indexing is off or unavailable.' }

# ---------------------------------------------------------------------------------------------------------------------
Section 'GlazeWM (read-only queries)'
function Invoke-GlazeQuery([string] $What) {
    $ErrorActionPreference = 'Continue'
    $text = & $GlazeWmCli query $What 2>$null
    if ($LASTEXITCODE -ne 0 -or !$text) { return $null }
    try { return (($text -join "`n") | ConvertFrom-Json).data } catch { return $null }
}
function Invoke-Index([string[]] $Arguments) {
    $ErrorActionPreference = 'Continue'
    $text = & $indexExe @Arguments 2>$null
    try { return (($text -join "`n") | ConvertFrom-Json) } catch { return $null }
}
$monitors = @()
$managedWindows = @()
if (!(Test-Path -LiteralPath $GlazeWmCli)) { Report 'FAIL' "No GlazeWM CLI at $GlazeWmCli." }
elseif ($glazeProcess) {
    $monitorData = Invoke-GlazeQuery 'monitors'
    $windowData = Invoke-GlazeQuery 'windows'
    Check ($null -ne $monitorData -and $null -ne $windowData) 'GlazeWM answers queries over IPC'
    if ($monitorData) { $monitors = @($monitorData.monitors) }
    if ($windowData) { $managedWindows = @($windowData.windows) }
    Report 'INFO' "$($monitors.Count) monitor(s), $($managedWindows.Count) managed window(s)."

    $zebarManaged = @($managedWindows | Where-Object { $_.processName -in 'zebar', 'GlazeLauncher' })
    Check (!$zebarManaged.Count) 'GlazeWM manages no Zebar or launcher window' "$($zebarManaged.Count) managed"

    # Workspaces follow the monitors: each monitor holds only its own group's workspaces (docs/launcher.md, Workspace manager).
    $settingsPath = Join-Path $launcherData 'settings.json'
    $launcherSettings = if (Test-Path -LiteralPath $settingsPath) { Read-SetupJson $settingsPath } else { $null }
    $order = if ($launcherSettings -and $launcherSettings.PSObject.Properties['workspaceOrder']) { [string] $launcherSettings.workspaceOrder } else { 'primaryFirst' }
    $perScreen = !($launcherSettings -and $launcherSettings.PSObject.Properties['perScreenWorkspaces'] -and $launcherSettings.perScreenWorkspaces -eq $false)
    if ($monitors.Count -and $perScreen) {
        $sorted = @($monitors | Sort-Object @{ Expression = { if ($order -ne 'leftToRight' -and $_.x -eq 0 -and $_.y -eq 0) { 0 } else { 1 } } }, @{ Expression = { $_.x } }, @{ Expression = { $_.y } })
        $wrong = @()
        $count = 0
        for ($i = 0; $i -lt [Math]::Min($sorted.Count, 6); $i++) {
            foreach ($workspace in @($sorted[$i].children | Where-Object { $_.type -eq 'workspace' })) {
                $count++
                if ($workspace.name -notmatch '^[1-6][0-9]$') { $wrong += "$($workspace.name) (not a group name)"; continue }
                if ([int] [string] $workspace.name[0] -ne $i + 1) { $wrong += "$($workspace.name) on the monitor at x=$($sorted[$i].x) (group $($i + 1))" }
            }
        }
        Check (!$wrong.Count -and $count) "Each monitor holds only its own group's workspaces ($order, $count workspaces)" ($wrong -join '; ')
    } elseif (!$perScreen) { Report 'SKIP' 'Per-screen workspaces are off in the launcher''s settings.' }

    $config = Join-Path $env:USERPROFILE '.glzr\glazewm\config.yaml'
    if (Test-Path -LiteralPath $config) {
        # Commented-out lines don't count (a binding left out on purpose is commented out, docs/launcher.md).
        $text = (@(Get-Content -LiteralPath $config -Encoding UTF8) | Where-Object { $_ -notmatch '^\s*#' }) -join "`n"
        Check ($text -match "window_process:\s*\{\s*equals:\s*'zebar'") 'The GlazeWM config ignores Zebar''s windows'
        Check ($text -match "(?m)^\s*-\s*name:\s*'glazelauncher-open'") 'The GlazeWM config has the glazelauncher-open binding mode'
        if ($text -match "(?s)wm-enable-binding-mode --name glazelauncher-open.{0,400}--ensure.{0,200}bindings:\s*\[\s*'alt\+space'") {
            Report 'PASS' 'Alt+Space signals the launcher and runs --ensure'
        } elseif (@(Get-LauncherLogSinceStart | Where-Object { $_ -match 'hotkey Alt\+Space registered' }).Count) {
            Report 'WARN' 'The launcher''s own hotkey takes Alt+Space (no GlazeWM binding); Alt+Space can''t start a launcher that isn''t running.'
        } else { Report 'FAIL' 'Alt+Space neither signals the launcher through GlazeWM nor is the launcher''s registered hotkey' }
        if ($text -match '(?i)GlazeLauncher\.exe["'']?\s+--ensure') {
            Report 'INFO' 'Alt+Space starts GlazeLauncher.exe --ensure on every press (about 0.4 s of CPU); GlazeSupervisor.exe --ensure from the same folder checks in a few milliseconds (installer/README.md).'
        }
        $clash = @([regex]::Matches($text, "(?m)^\s*bindings:\s*\[[^\]]*'alt\+(shift\+)?[0-9]'") | ForEach-Object { $_.Value.Trim() })
        Check (!$clash.Count) 'No GlazeWM keybinding takes Alt+0...9 or Alt+Shift+0...9 (the launcher owns them)' ($clash -join '; ')
    } else { Report 'FAIL' "No GlazeWM config at $config." }
} else { Report 'SKIP' 'GlazeWM is not running.' }

# ---------------------------------------------------------------------------------------------------------------------
Section 'Launcher (log and files)'
$launcherStart = $null
if ($launcherProcess -and (Test-Path -LiteralPath $launcherLog)) {
    $since = Get-LauncherLogSinceStart
    if (!$since) { Report 'WARN' "launcher.log has no start line for pid $($launcherProcess.Id) (a launcher started from a packaged app's shell logs elsewhere)." }
    else {
        $launcherStart = [datetime]::ParseExact($since[0].Substring(0, 23), 'yyyy-MM-dd HH:mm:ss.fff', $null)
        Check (@($since -match 'quality of service: power throttling off').Count -gt 0) 'The launcher turned power throttling off at start'
        Check (@($since -match 'hotkey .+ registered').Count -gt 0 -and !@($since -match 'hotkey .+ (failed|taken|held)').Count) 'The launcher hotkey is registered'
        $held = @($since -match 'workspace hotkeys held by another program')
        Check (@($since -match 'workspace hotkeys registered').Count -gt 0 -and !$held.Count) 'The workspace keys (Alt+0...9, Alt+Shift+0...9, Ctrl+Alt+R) are registered' $(if ($held.Count) { $held[-1].Substring(24) })
        $errors = @($since | Where-Object { $_ -match '^\S+ \S+ ERROR ' })
        $distinct = @($errors | ForEach-Object { $_.Substring(30) } | Select-Object -Unique)
        if ($errors.Count) { Report 'WARN' "launcher.log has $($errors.Count) ERROR line(s) since this start; e.g. $(($distinct | Select-Object -First 3) -join ' | ')" }
        else { Report 'PASS' 'launcher.log has no ERROR line since this start' }
    }
} elseif ($launcherProcess) { Report 'WARN' "No launcher.log at $launcherLog." }

# The browser extension's host runs from a copy the launcher refreshes at start (docs/launcher.md).
$hostSource = Join-Path $LauncherDirectory 'GlazeBrowserHost.exe'
$hostCopy = Join-Path $launcherData 'browser-host\GlazeBrowserHost.exe'
$hostManifest = Join-Path $launcherData 'browser\com.glazelauncher.browser.json'
if (!(Test-Path -LiteralPath $hostManifest)) { Report 'SKIP' 'The browser extension host is not registered.' }
elseif ((Test-Path -LiteralPath $hostSource) -and (Test-Path -LiteralPath $hostCopy)) {
    Check ((Get-FileHash -LiteralPath $hostSource).Hash -eq (Get-FileHash -LiteralPath $hostCopy).Hash) 'The browser host copy matches the launcher''s'
    foreach ($browser in @(@('Edge', 'Microsoft\Edge'), @('Chrome', 'Google\Chrome'))) {
        $manifest = $null
        foreach ($root in @('HKCU:', 'HKLM:')) {
            $key = "$root\Software\$($browser[1])\NativeMessagingHosts\com.glazelauncher.browser"
            if (!$manifest -and (Test-Path -LiteralPath $key)) { $manifest = (Get-Item -LiteralPath $key).GetValue('') }
        }
        if (!$manifest) { Report 'SKIP' "$($browser[0]): the browser host is not registered."; continue }
        $hostPath = if (Test-Path -LiteralPath $manifest) { (Read-SetupJson $manifest).path } else { $null }
        Check ($hostPath -and ([IO.Path]::GetFullPath($hostPath) -eq [IO.Path]::GetFullPath($hostCopy))) "$($browser[0])'s host registration names the copy" "manifest $manifest names $hostPath"
    }
} elseif (Test-Path -LiteralPath $hostSource) { Report 'WARN' "The launcher has GlazeBrowserHost.exe but there is no copy at $hostCopy yet." }
else { Report 'SKIP' 'No browser host next to the launcher.' }

# ---------------------------------------------------------------------------------------------------------------------
# The launcher over its pipe (one command per connection; docs/launcher.md, Debug pipe commands), read back over UI Automation.
$UIA = [Windows.Automation.AutomationElement]
function Send-Launcher([string] $Command) {
    $pipe = New-Object IO.Pipes.NamedPipeClientStream('.', 'GlazeLauncher', [IO.Pipes.PipeDirection]::Out)
    try {
        $pipe.Connect(2000)
        $bytes = [Text.Encoding]::UTF8.GetBytes("$Command`n")
        $pipe.Write($bytes, 0, $bytes.Length)
        $pipe.Flush()
    } finally { $pipe.Dispose() }
    Start-Sleep -Milliseconds 120
}
function Get-LauncherWindow([string] $Title = 'GlazeLauncher') {
    if (!$launcherProcess) { return $null }
    $condition = New-Object Windows.Automation.AndCondition(
        (New-Object Windows.Automation.PropertyCondition($UIA::ProcessIdProperty, $launcherProcess.Id)),
        (New-Object Windows.Automation.PropertyCondition($UIA::NameProperty, $Title)))
    return $UIA::RootElement.FindFirst([Windows.Automation.TreeScope]::Children, $condition)
}
function Test-LauncherVisible {
    [bool] @([GlazeSmokeNative]::TopLevel() | Where-Object { $_.Pid -eq $launcherProcess.Id -and $_.Title -eq 'GlazeLauncher' -and $_.Visible }).Count
}
function Get-ListNames($Window, [string] $AutomationId) {
    if (!$Window) { return @() }
    try {
        $list = $Window.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($UIA::AutomationIdProperty, $AutomationId)))
        if (!$list -or $list.Current.IsOffscreen) { return @() }
        return @($list.FindAll([Windows.Automation.TreeScope]::Children, [Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name })
    } catch [Windows.Automation.ElementNotAvailableException] { return @() }
}
# Types a query and waits until the rows match (with -Settle: until they stop changing): returns the row names.
function Get-QueryRows([string] $Query, [scriptblock] $Ready = { $args[0].Count -gt 0 }, [switch] $Settle, [string] $List = 'Results') {
    # Leave an action list, then the scope chip a prefix left on (Backspace in an empty box goes back to All).
    Send-Launcher 'back'
    Send-Launcher 'query:'
    Send-Launcher 'key:back'
    Send-Launcher "query:$Query"
    $last = $null; $stable = 0; $rows = @()
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt $TimeoutSeconds * 1000) {
        $rows = @(Get-ListNames (Get-LauncherWindow) $List)
        if (!$Settle -and (& $Ready $rows)) { return , $rows }
        $joined = $rows -join "`n"
        if ($joined -eq $last) { $stable++ } else { $stable = 0; $last = $joined }
        if ($Settle -and $stable -ge 6) { return , $rows }
        Start-Sleep -Milliseconds 200
    }
    return , $rows
}
function Test-Picture([string] $Path, [datetime] $After) {
    if (!(Test-Path -LiteralPath $Path) -or (Get-Item -LiteralPath $Path).LastWriteTime -lt $After) { return $null }
    try { $bitmap = [Drawing.Bitmap]::FromFile($Path) } catch { return $null }
    try {
        $colors = New-Object 'Collections.Generic.HashSet[int]'
        for ($x = 0; $x -lt $bitmap.Width; $x += [Math]::Max(1, [int] ($bitmap.Width / 40))) {
            for ($y = 0; $y -lt $bitmap.Height; $y += [Math]::Max(1, [int] ($bitmap.Height / 40))) { $null = $colors.Add($bitmap.GetPixel($x, $y).ToArgb()) }
        }
        return [pscustomobject] @{ Width = $bitmap.Width; Height = $bitmap.Height; Colors = $colors.Count }
    } finally { $bitmap.Dispose() }
}

$testWindow = $null
$testFile = $null
$launcherOpened = $false
$settingsOpened = $null
try {
    # ---- a test window of our own, for the window, front-window and focus-border checks ----
    if (!$NoTestWindow -and $glazeProcess -and $launcherProcess) {
        Section 'Test window'
        $title = "GlazeSmoke $runId"
        $runspace = [runspacefactory]::CreateRunspace()
        $runspace.ApartmentState = 'STA'
        $runspace.Open()
        $shell = [powershell]::Create()
        $shell.Runspace = $runspace
        $null = $shell.AddScript({
            param($Title)
            Add-Type -AssemblyName System.Windows.Forms
            $form = New-Object Windows.Forms.Form
            $form.Text = $Title
            $form.Width = 520; $form.Height = 320
            $label = New-Object Windows.Forms.Label
            $label.Text = 'GlazeDesktop smoke check: this window closes by itself.'
            $label.Dock = 'Fill'; $label.TextAlign = 'MiddleCenter'
            $form.Controls.Add($label)
            [Windows.Forms.Application]::Run($form)
        }).AddArgument($title)
        $testWindow = [pscustomobject] @{ Shell = $shell; Runspace = $runspace; Async = $shell.BeginInvoke(); Handle = [IntPtr]::Zero; Title = $title }
        $own = Wait-Until { @([GlazeSmokeNative]::TopLevel() | Where-Object { $_.Pid -eq $PID -and $_.Title -eq $title -and $_.Visible }) | Select-Object -First 1 }
        if (!$own) { Report 'FAIL' 'The test window did not appear.' }
        else {
            $testWindow.Handle = $own.Handle
            $managed = Wait-Until { @((Invoke-GlazeQuery 'windows').windows | Where-Object { $_.title -eq $title }) | Select-Object -First 1 }
            Check ([bool] $managed) 'GlazeWM manages a new window'
            $null = [GlazeSmokeNative]::SetForegroundWindow($own.Handle)
            $front = Wait-Until { [GlazeSmokeNative]::GetForegroundWindow() -eq $own.Handle } 4000
            if (!$front) { Report 'SKIP' 'The test window did not come to the front (Windows'' focus rules); front-window and border checks skipped.' }
            else {
                $settingsPath = Join-Path $launcherData 'settings.json'
                $border = $true
                if (Test-Path -LiteralPath $settingsPath) {
                    $s = Read-SetupJson $settingsPath
                    if ($s.PSObject.Properties['focusBorder'] -and $s.focusBorder.PSObject.Properties['enabled']) { $border = [bool] $s.focusBorder.enabled }
                }
                if ($border -and $launcherProcess) {
                    $around = Wait-Until {
                        $r = New-Object GlazeSmokeNative+RECT; $null = [GlazeSmokeNative]::GetWindowRect($own.Handle, [ref] $r)
                        $edges = @([GlazeSmokeNative]::TopLevel() | Where-Object { $_.Pid -eq $launcherProcess.Id -and $_.Class -eq 'GlazeLauncher.FocusBorder' -and $_.Visible })
                        if ($edges.Count -lt 4) { return $null }
                        $left = ($edges | ForEach-Object { $_.Rect.Left } | Measure-Object -Minimum).Minimum
                        $top = ($edges | ForEach-Object { $_.Rect.Top } | Measure-Object -Minimum).Minimum
                        $right = ($edges | ForEach-Object { $_.Rect.Right } | Measure-Object -Maximum).Maximum
                        $bottom = ($edges | ForEach-Object { $_.Rect.Bottom } | Measure-Object -Maximum).Maximum
                        # The border hugs the window's visible frame, which may sit a few pixels inside GetWindowRect.
                        $slack = 24
                        if ([Math]::Abs($left - $r.Left) -le $slack -and [Math]::Abs($top - $r.Top) -le $slack -and
                            [Math]::Abs($right - $r.Right) -le $slack -and [Math]::Abs($bottom - $r.Bottom) -le $slack) { return $true }
                        return $null
                    } 4000
                    Check ([bool] $around) 'The focus border surrounds the focused window'
                } elseif (!$border) { Report 'SKIP' 'The focus border is off in the launcher''s settings.' }
            }
        }
    }

    # ---- the launcher's own window ----
    if ($launcherProcess -and !$NoLauncherUi) {
        Section 'Launcher (pipe and UI Automation)'
        $pipeUp = Test-Path -LiteralPath '\\.\pipe\GlazeLauncher'
        Check $pipeUp 'The launcher''s pipe is up'
        if (!$pipeUp) { throw [OperationCanceledException] 'no pipe' }
        if (Test-LauncherVisible) { Report 'SKIP' 'The launcher is open; leaving it alone (close it and run again for these checks).'; throw [OperationCanceledException] 'launcher open' }
        $testFront = $testWindow -and $testWindow.Handle -ne [IntPtr]::Zero -and [GlazeSmokeNative]::GetForegroundWindow() -eq $testWindow.Handle

        Send-Launcher 'show'
        $launcherOpened = $true
        $window = Wait-Until { Get-LauncherWindow }
        Check ([bool] $window) 'show opens the launcher (found over UI Automation)'
        if (!$window) { throw [OperationCanceledException] 'no window' }
        $box = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, (New-Object Windows.Automation.PropertyCondition($UIA::NameProperty, 'Search')))
        Check ($box -and $box.Current.ControlType -eq [Windows.Automation.ControlType]::Edit) 'The search box is named for screen readers'

        $homeRows = Get-QueryRows ''
        Check ($homeRows.Count -gt 0) 'The home screen lists rows' "$($homeRows.Count) rows"

        $checks = @(
            @{ Query = '=12*7'; Text = 'Calculator scope: =12*7 gives 84'; Test = { param($r) $r.Count -and $r[0] -like '84,*' } }
            @{ Query = '12*7'; Text = 'Math in All gets the pinned result first'; Test = { param($r) $r.Count -and $r[0] -like '84,*' } }
            @{ Query = '??smoke check words'; Text = '?? gives the web search row (not run)'; Test = { param($r) @($r | Where-Object { $_ -like '*Search the web for*smoke check words*' }).Count } }
            @{ Query = '>lock'; Text = 'Windows actions: Lock is offered (not run)'; Test = { param($r) @($r | Where-Object { $_ -match '^Lock' }).Count } }
            @{ Query = '>recycle'; Text = 'Windows actions: the Recycle Bin rows (not run)'; Test = { param($r) @($r | Where-Object { $_ -match 'Recycle Bin' }).Count } }
            @{ Query = '>uefi'; Text = 'Windows actions: UEFI firmware settings (not run)'; Test = { param($r) @($r | Where-Object { $_ -match 'UEFI|firmware' }).Count } }
            @{ Query = '$display'; Text = 'Windows Settings pages: $display'; Test = { param($r) @($r | Where-Object { $_ -match 'display' -and $_ -notmatch ' section' }).Count } }
            @{ Query = '%temp'; Text = 'Environment variables: %temp'; Test = { param($r) @($r | Where-Object { $_ -match '(?i)temp' -and $_ -notmatch ' section' }).Count } }
            @{ Query = "$($env:SystemDrive.ToLowerInvariant())\win"; Text = 'Typed paths: C:\Win completes to the Windows folder'; Test = { param($r) @($r | Where-Object { $_ -match "^Windows, .*$([regex]::Escape($env:SystemDrive))\\" }).Count } }
            @{ Query = '!'; Text = 'Keys cheat sheet: ! lists the keybindings'; Test = { param($r) @($r | Where-Object { $_ -notmatch ' section' }).Count -ge 3 } }
            @{ Query = '>'; Text = 'Commands: > lists the launcher''s commands'; Test = { param($r) @($r | Where-Object { $_ -notmatch ' section' }).Count -ge 3 } }
        )
        $unnamed = 0
        foreach ($c in $checks) {
            $rows = Get-QueryRows $c.Query { param($r) [bool] (& $c.Test $r) }
            $unnamed += @($rows | Where-Object { !$_ -or !$_.Trim() }).Count
            Check ([bool] (& $c.Test $rows)) $c.Text (Short $rows)
        }
        Check ($unnamed -eq 0) 'Every result row has a name for screen readers' "$unnamed unnamed"

        $clipRows = Get-QueryRows '"' -Settle
        Report 'INFO' "Clipboard history (`"): $($clipRows.Count) row(s) shown (not listed: they are your copies)."

        $since = Get-Date
        Send-Launcher 'query:'
        Send-Launcher 'snapshot'
        $picture = Wait-Until { Test-Picture (Join-Path $launcherData 'snapshot.png') $since.AddSeconds(-1) } 5000
        $screen = [Windows.Forms.Screen]::AllScreens | Sort-Object { $_.Bounds.Width } -Descending | Select-Object -First 1
        Check ($picture -and $picture.Colors -gt 4 -and $picture.Width -gt 200 -and $picture.Width -le $screen.Bounds.Width -and $picture.Height -le $screen.Bounds.Height) `
            'snapshot renders the launcher (not blank, fits a screen)' $(if ($picture) { "$($picture.Width)x$($picture.Height), $($picture.Colors) colours" } else { 'no new snapshot.png' })

        # The window in front (#) while our test window was in front when the launcher opened.
        if ($testFront) {
            $rows = Get-QueryRows '#' { param($r) @($r | Where-Object { $_ -match 'Move to workspace' }).Count } -List 'ActionList'
            Check (@($rows | Where-Object { $_ -match 'Move to workspace' }).Count -gt 0) '# opens the action list of the window that was in front' (Short $rows 6)
        }
        if ($testWindow -and $testWindow.Handle -ne [IntPtr]::Zero) {
            $rows = Get-QueryRows ("<" + $testWindow.Title.ToLowerInvariant()) { param($r) @($r | Where-Object { $_ -like "*$($testWindow.Title)*" }).Count }
            $row = @($rows | Where-Object { $_ -like "*$($testWindow.Title)*" })
            Check ([bool] $row.Count) 'A new window shows as a window row' (Short $rows)
            if ($row.Count) {
                Check ($row[0] -match 'workspace') 'The window row names its workspace' $row[0]
                Send-Launcher 'actions'
                $actions = Wait-Until { $a = @(Get-ListNames (Get-LauncherWindow) 'ActionList'); if ($a.Count -ge 3) { , $a } } 4000
                Check ($actions -and $actions.Count -ge 3) 'Ctrl+K lists the window''s actions' $(if ($actions) { Short $actions 6 } else { 'none' })
                if ($actions) { Check (@($actions | Where-Object { $_ -match 'Move to workspace' }).Count -gt 0) 'The window actions offer Move to workspace' (Short $actions 8) }
                Send-Launcher 'back'
            }
        }

        # Plugins: their state goes to launcher.log.
        $mark = (Get-Item -LiteralPath $launcherLog).Length
        Send-Launcher 'plugins'
        Start-Sleep -Milliseconds 500
        $stream = [IO.File]::Open($launcherLog, 'Open', 'Read', 'ReadWrite')
        try { $null = $stream.Seek($mark, 'Begin'); $tail = (New-Object IO.StreamReader($stream)).ReadToEnd() } finally { $stream.Dispose() }
        $pluginLines = @($tail -split "`r?`n" | Where-Object { $_ -match 'plugin' -and $_ -notmatch 'command: plugins' } | ForEach-Object { $_.Substring([Math]::Min(29, $_.Length)) })
        Report 'INFO' $(if ($pluginLines.Count) { 'Plugins: ' + (($pluginLines | Select-Object -First 4) -join ' | ') } else { 'Plugins: nothing logged.' })

        Send-Launcher 'query:'
        Send-Launcher 'hide'
        $launcherOpened = $false
        Check ([bool] (Wait-Until { !(Test-LauncherVisible) } 3000)) 'hide closes the launcher'

        # The settings window, unless it's already open.
        if (Get-LauncherWindow 'Launcher settings') { Report 'SKIP' 'The settings window is open; leaving it alone.' }
        else {
            Send-Launcher 'settings'
            $settingsOpened = Wait-Until { Get-LauncherWindow 'Launcher settings' }
            Check ([bool] $settingsOpened) 'settings opens the settings window'
            if ($settingsOpened) {
                $pages = @(Get-ListNames $settingsOpened 'Pages')
                $wanted = 'General', 'Home screen', 'Appearance', 'Keys', 'Search & ranking', 'Windows & preview', 'Browser & tabs',
                    'Files & folders', 'Open with', 'File index', 'Clipboard', 'Plugins', 'Aliases', 'Accessibility', 'Present mode'
                $missing = @($wanted | Where-Object { $pages -notcontains $_ })
                Check (!$missing.Count) 'The settings pages are listed by name' "missing $($missing -join ', '); got $($pages -join ', ')"
                $since = Get-Date
                Send-Launcher 'snapshot:settings'
                $picture = Wait-Until { Test-Picture (Join-Path $launcherData 'settings-snapshot.png') $since.AddSeconds(-1) } 5000
                Check ($picture -and $picture.Colors -gt 4) 'snapshot:settings renders the settings window' $(if ($picture) { "$($picture.Width)x$($picture.Height)" } else { 'no new picture' })
                ($settingsOpened.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)).Close()
                $settingsOpened = $null
            }
        }
    } elseif ($NoLauncherUi) { Report 'SKIP' 'Launcher UI checks skipped (-NoLauncherUi).' }
} catch [OperationCanceledException] {
} finally {
    if ($launcherOpened) { try { Send-Launcher 'query:'; Send-Launcher 'hide' } catch { } }
    if ($settingsOpened) { try { ($settingsOpened.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)).Close() } catch { } }
    if ($testWindow) {
        if ($testWindow.Handle -ne [IntPtr]::Zero) { $null = [GlazeSmokeNative]::PostMessage($testWindow.Handle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) }
        if (!$testWindow.Async.AsyncWaitHandle.WaitOne(5000)) { $testWindow.Shell.Stop() }
        $testWindow.Shell.Dispose(); $testWindow.Runspace.Dispose()
        if ($glazeProcess) {
            $gone = Wait-Until { !@((Invoke-GlazeQuery 'windows').windows | Where-Object { $_.title -eq $testWindow.Title }).Count } 5000
            Check ([bool] $gone) 'The test window closed and GlazeWM let it go'
        }
    }
}

# ---------------------------------------------------------------------------------------------------------------------
Section 'GlazeIndex'
if ($indexInstalled -and $indexProcess) {
    $status = Invoke-Index @('--status')
    Check ($status -and $status.ok) "GlazeIndex answers --status$(if ($status) { " (version $($status.version))" })"
    $enabled = @($status.drives | Where-Object { $_.enabled })
    $notReady = @($enabled | Where-Object { $_.state -ne 'ready' })
    Check ($enabled.Count -and !$notReady.Count) "Every indexed drive is ready ($(($enabled | ForEach-Object { "$($_.drive) $($_.entries) entries" }) -join ', '))" (($notReady | ForEach-Object { "$($_.drive) $($_.state)" }) -join ', ')
    $tempDrive = [IO.Path]::GetPathRoot([IO.Path]::GetTempPath()).TrimEnd('\')
    if ($NoIndexFile) { Report 'SKIP' 'Live indexing check skipped (-NoIndexFile).' }
    elseif (!@($enabled | Where-Object { $_.drive -eq $tempDrive }).Count) { Report 'SKIP' "The temp folder's drive $tempDrive isn't indexed." }
    else {
        $testFile = Join-Path ([IO.Path]::GetTempPath()) "$runId.txt"
        try {
            [IO.File]::WriteAllText($testFile, 'GlazeDesktop smoke check; deleted when the check ends.')
            $found = Wait-Until { $r = Invoke-Index @('--search', $runId); $r -and @($r.results | Where-Object { $_.path -eq $testFile }).Count }
            Check ([bool] $found) 'A file created now is found by GlazeIndex (change journal)'
            if ($found -and $launcherProcess -and !$NoLauncherUi -and !(Test-LauncherVisible)) {
                Send-Launcher 'show'
                $launcherOpened = $true
                try {
                    $rows = Get-QueryRows $runId { param($r) @($r | Where-Object { $_ -like "*$runId*" }).Count }
                    Check (@($rows | Where-Object { $_ -like "*$runId*" }).Count -gt 0) 'The launcher shows it in file results' (Short $rows)
                } finally { Send-Launcher 'query:'; Send-Launcher 'hide'; $launcherOpened = $false }
            }
        } finally { Remove-Item -LiteralPath $testFile -Force -ErrorAction SilentlyContinue }
        $gone = Wait-Until { $r = Invoke-Index @('--search', $runId); $r -and !@($r.results | Where-Object { $_.path -eq $testFile }).Count }
        Check ([bool] $gone) 'A deleted file leaves the index'
    }
}

# ---------------------------------------------------------------------------------------------------------------------
Section 'Bar collector (http://127.0.0.1:6128, local only)'
function Invoke-Collector([string] $Path, [string] $Origin = 'http://127.0.0.1:6124') {
    $request = [Net.HttpWebRequest]::Create("http://127.0.0.1:6128$Path")
    $request.Method = 'POST'
    $request.Proxy = $null
    $request.Timeout = 4000
    $request.ContentLength = 0
    $request.Headers.Add('Origin', $Origin)
    try {
        $response = $request.GetResponse()
        try { $body = (New-Object IO.StreamReader($response.GetResponseStream())).ReadToEnd() } finally { $response.Dispose() }
        return [pscustomobject] @{ Status = 200; Json = ($body | ConvertFrom-Json) }
    } catch [Net.WebException] {
        if ($_.Exception.Response) { $code = [int] $_.Exception.Response.StatusCode; $_.Exception.Response.Dispose(); return [pscustomobject] @{ Status = $code; Json = $null } }
        return [pscustomobject] @{ Status = 0; Json = $null; Error = $_.Exception.Message }
    }
}
if ($zebarInstalled -and $collectorProcess) {
    $history = Invoke-Collector '/history?view=bar&limit=5'
    Check ($history.Status -eq 200 -and $history.Json.PSObject.Properties['session'] -and @($history.Json.samples).Count -gt 0) '/history (bar view) returns samples' "status $($history.Status)"
    foreach ($kind in 'cpu', 'memory', 'io', 'gpu') {
        $result = Invoke-Collector "/$kind/processes?window=60"
        # An if statement unrolls its output. Keep even zero GPU rows or a single process as an array.
        $list = @()
        $shape = $result.Json -and $result.Json.PSObject.Properties['processes'] -and $result.Json.processes -is [array]
        if ($shape) { $list = $result.Json.processes }
        if ($list.Count) {
            $fields = $list[0].PSObject.Properties
            $shape = $fields['name'] -and $fields['pid'] -and $fields['average'] -and $fields['peak']
        }
        $needsRows = $kind -ne 'gpu'
        Check ($result.Status -eq 200 -and $shape -and (!$needsRows -or $list.Count)) "/$kind/processes lists processes ($($list.Count))" "status $($result.Status)"
    }
    $settings = Invoke-Collector '/settings'
    $profileOk = $settings.Json -and (!$settings.Json.profile -or @($settings.Json.profiles | Where-Object { $_.key -eq $settings.Json.profile.key }).Count)
    Check ($settings.Status -eq 200 -and $settings.Json.PSObject.Properties['version'] -and $profileOk) "/settings returns the settings and the active screen profile ($(if ($settings.Json -and $settings.Json.profile) { $settings.Json.profile.name } else { 'none' }))"
    $timer = Invoke-Collector '/timer'
    Check ($timer.Status -eq 200) '/timer answers'
    Check ((Invoke-Collector '/settings' 'http://example.invalid').Status -eq 403) 'A request from another origin is refused (403)'
    Check ((Invoke-Collector '/no-such-endpoint').Status -eq 404) 'An unknown endpoint is 404'
    $collectorLog = Join-Path $PackDirectory 'collector.log'
    if (Test-Path -LiteralPath $collectorLog) {
        $started = $collectorProcess.StartTime.ToUniversalTime()
        $damage = @(Get-Content -LiteralPath $collectorLog -Tail 2000 | Where-Object {
            $_ -match '(?i)damag' -and $_ -match '^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)Z' -and [datetime]::ParseExact($Matches[1], 'yyyy-MM-dd HH:mm:ss', $null) -ge $started.AddSeconds(-1) })
        Check (!$damage.Count) 'collector.log reports no damaged process list since the collector started' ($damage | Select-Object -Last 1)
    }
} elseif ($zebarInstalled) { Report 'FAIL' 'The collector is not running (Zebar''s bar starts it).' }

# ---------------------------------------------------------------------------------------------------------------------
Section 'Bar windows'
if ($zebarInstalled -and $zebarProcess) {
    $bars = @([GlazeSmokeNative]::TopLevel() | Where-Object { $_.Pid -eq $zebarProcess.Id -and $_.Visible -and $_.Title -like 'Zebar - * / bar' })
    $screens = if ($monitors.Count) { @($monitors | ForEach-Object { [pscustomobject] @{ X = [int] $_.x; Y = [int] $_.y; Width = [int] $_.width } }) }
        else { @([Windows.Forms.Screen]::AllScreens | ForEach-Object { [pscustomobject] @{ X = $_.Bounds.X; Y = $_.Bounds.Y; Width = $_.Bounds.Width } }) }
    foreach ($screen in $screens) {
        $bar = @($bars | Where-Object { $_.Rect.Left -ge $screen.X - 2 -and $_.Rect.Right -le $screen.X + $screen.Width + 2 })
        $atTop = @($bar | Where-Object { [Math]::Abs($_.Rect.Top - $screen.Y) -le 2 -and ($_.Rect.Right - $_.Rect.Left) -ge $screen.Width / 2 })
        Check ([bool] $atTop.Count) "The monitor at x=$($screen.X) has a bar at its top edge" $(if ($bar.Count) { "bar at $($bar[0].Rect.Left),$($bar[0].Rect.Top)" } else { 'no bar window' })
    }
} elseif ($zebarInstalled) { Report 'SKIP' 'Zebar is not running.' }

Write-Host ''
$summary = if ($script:warnings) { " ($($script:warnings) warning(s))" } else { '' }
if ($script:failures) { Write-Host "$($script:failures) check(s) failed$summary." -ForegroundColor Red; exit 1 }
Write-Host "All checks passed$summary." -ForegroundColor Green
exit 0
