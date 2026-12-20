Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\Bundle.psm1" -Force

# Return a warning only when stopping the running launcher could discard history.
# Defaults match SearchProviders and ClipboardSettings. Never read clipboard contents.
function Get-ClipboardRestartWarning([string] $SettingsPath, [bool] $TurningOff) {
    try {
        $settings = if (Test-Path -LiteralPath $SettingsPath) {
            Read-SetupJson $SettingsPath
        } else { [pscustomobject] @{} }
        $enabled = $true
        $keep = $true
        if ($settings.PSObject.Properties['search'] -and $settings.search.PSObject.Properties['providers'] -and
            $settings.search.providers.PSObject.Properties['clipboard']) {
            $enabled = $settings.search.providers.clipboard
        }
        if ($settings.PSObject.Properties['clipboard'] -and $settings.clipboard.PSObject.Properties['keepAfterRestart']) {
            $keep = $settings.clipboard.keepAfterRestart
        }
        if ($enabled -isnot [bool] -or $keep -isnot [bool]) { throw 'Invalid clipboard settings' }
        if ($enabled -and ($TurningOff -or !$keep)) {
            return 'The launcher will discard clipboard history. Save any entries you need before continuing.'
        }
    } catch {
        return 'Setup could not verify clipboard retention. Restarting the launcher may discard clipboard history.'
    }
}

function Start-SetupAppDetached([string] $Path) {
    if (!('GlazeSetupProcess' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class GlazeSetupProcess {
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo {
        public uint Size;
        public IntPtr Reserved, Desktop, Title;
        public uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public ushort ShowWindow, ReservedSize;
        public IntPtr ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo {
        public IntPtr ProcessHandle, ThreadHandle;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string path, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    public static int Start(string path) {
        const uint DetachedProcess = 0x00000008;
        var startup = new StartupInfo { Size = (uint)Marshal.SizeOf(typeof(StartupInfo)) };
        var commandLine = new StringBuilder("\"" + path + "\"");
        ProcessInfo process;
        if (!CreateProcess(path, commandLine, IntPtr.Zero, IntPtr.Zero, false, DetachedProcess,
            IntPtr.Zero, Path.GetDirectoryName(path), ref startup, out process)) {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        CloseHandle(process.ThreadHandle);
        CloseHandle(process.ProcessHandle);
        return process.ProcessId;
    }
}
'@
    }
    [GlazeSetupProcess]::Start($Path)
}

function Read-SetupChoice([string] $Label, [string[]] $Choices, [string] $Default) {
    do {
        # Read-Host returns nothing when input has ended (setup run with its input redirected): take the default.
        $answer = "$(Read-Host ("$Label (" + ($Choices -join '/') + ") [$Default]"))".Trim()
        if (!$answer) { return $Default }
        if ($answer -in $Choices) { return $Choices.Where({ $_ -eq $answer })[0] }
        Write-Host ("Type one of: $($Choices -join ', '). Or press Enter for [$Default].")
    } while ($true)
}

# The browsers that get the GlazeLauncher extension, offering only installed ones (none: no question). $Current is the
# saved choice, offered as the default when setup runs again.
function Read-BrowserExtensionChoice([string[]] $InstalledBrowsers, [string[]] $Current = @()) {
    $installed = @($InstalledBrowsers | Where-Object { $_ })
    if ($installed.Count -eq 0) { return }
    $choices = @($installed | ForEach-Object { $_.ToLowerInvariant() })
    if ($installed.Count -gt 1) { $choices += 'both' }
    $choices += 'no'
    $kept = @($Current | Where-Object { $_ -in $installed })
    $default = if ($kept.Count -gt 1) { 'both' } elseif ($kept.Count) { $kept[0].ToLowerInvariant() } else { 'no' }
    $answer = Read-SetupChoice 'Enable the GlazeLauncher browser extension (all open tabs and tab pictures in the launcher)' $choices $default
    if ($answer -eq 'no') { return }
    if ($answer -eq 'both') { return $installed }
    return $installed | Where-Object { $_ -eq $answer }
}

# Fills in the options that installations from older releases didn't save.
function Complete-SetupOptions($Options) {
    $defaults = [ordered]@{ browserExtension = @(); vscodeExtension = $false; indexInstalled = $true }
    foreach ($name in $defaults.Keys) {
        if (!$Options.PSObject.Properties[$name]) { $Options | Add-Member -NotePropertyName $name -NotePropertyValue $defaults[$name] }
    }
    return $Options
}

# The wizard's answers. -Defaults answers nothing and takes the defaults (or $Current, the saved answers, when setup runs
# again with -Reconfigure). GlazeIndex is always installed; "index" only says whether it indexes the system drive and starts
# with the launcher. The bar's style and height are asked only when the bar is new: afterwards the bar's Settings own them.
function Get-SetupOptions([switch] $Defaults, [string[]] $InstalledBrowsers = @(), [bool] $VsCodeFound = $false, $Current, [switch] $NewBar) {
    $options = [ordered]@{
        zebar = $true; index = $false; clipboard = $false; browserTabs = $true
        autostart = $true; barStyle = 'graph'; barHeight = 38; browserExtension = @(); vscodeExtension = $false
        indexInstalled = $true
    }
    if ($Current) {
        foreach ($property in (Complete-SetupOptions $Current).PSObject.Properties) { $options[$property.Name] = $property.Value }
    }
    if ($Defaults) { return [pscustomobject] $options }
    $yesNo = { param($value) if ($value) { 'yes' } else { 'no' } }
    Write-Host 'Glaze desktop setup'
    Write-Host 'Press Enter on a question to keep the answer in [brackets].'
    $hadBar = !$NewBar -and $Current -and $Current.zebar
    $options.zebar = (Read-SetupChoice 'Enable the Zebar status bar' @('yes', 'no') (& $yesNo $options.zebar)) -eq 'yes'
    if ($options.zebar -and !$hadBar) {
        $options.barStyle = Read-SetupChoice 'Bar metric style' @('graph', 'compact') $options.barStyle
        do {
            $height = "$(Read-Host "Bar height in pixels (34-52) [$($options.barHeight)]")".Trim()
            if (!$height) { $height = [string] $options.barHeight }
        } until ($height -match '^(3[4-9]|4[0-9]|5[0-2])$')
        $options.barHeight = [int] $height
    }
    $options.index = (Read-SetupChoice 'Index files on the Windows system drive for file search' @('yes', 'no') (& $yesNo $options.index)) -eq 'yes'
    if ($options.index) { $options.indexInstalled = $true }
    $options.clipboard = (Read-SetupChoice 'Enable clipboard history (kept on this PC, up to 1 GB)' @('yes', 'no') (& $yesNo $options.clipboard)) -eq 'yes'
    $options.browserTabs = (Read-SetupChoice 'Show local browser tabs in launcher search' @('yes', 'no') (& $yesNo $options.browserTabs)) -eq 'yes'
    $options.browserExtension = @(Read-BrowserExtensionChoice $InstalledBrowsers @($options.browserExtension))
    if ($VsCodeFound) {
        $options.vscodeExtension = (Read-SetupChoice 'Install the GlazeLauncher extension in VS Code (open tabs and recent folders in the launcher)' `
            @('yes', 'no') (& $yesNo $options.vscodeExtension)) -eq 'yes'
    }
    $options.autostart = (Read-SetupChoice 'Start GlazeWM when you sign in' @('yes', 'no') (& $yesNo $options.autostart)) -eq 'yes'
    return [pscustomobject] $options
}

# Why setup leaves a bundle component out, or $null when it installs it.
function Get-ComponentSkipReason([string] $Id, $Options) {
    if ($Id -eq 'browser' -and !@($Options.browserExtension).Count) { return 'no browser selected for the extension' }
    if ($Id -eq 'vscode' -and !$Options.vscodeExtension) { return 'the VS Code extension is not selected' }
    if (!$Options.zebar -and $Id -in @('zebar', 'collector', 'widgets', 'webview2')) { return 'the Zebar bar is off' }
    if ($Id -eq 'index' -and $Options.PSObject.Properties['indexInstalled'] -and !$Options.indexInstalled) { return 'GlazeIndex was uninstalled' }
    return $null
}

# The bundle components setup installs for these options, with the versions that result. Refuses a downgrade, and a
# component update for something this installation has turned off (-Reconfigure turns it back on).
function Select-SetupComponents($Components, $Options, [hashtable] $Versions, [bool] $IsFull, [bool] $PlanOnly, $WidgetRequires) {
    $versions = @{} + $Versions
    $active = [Collections.Generic.List[object]]::new()
    $skipped = [Collections.Generic.List[object]]::new()
    foreach ($component in $Components) {
        $reason = Get-ComponentSkipReason $component.id $Options
        if ($reason) {
            if (!$IsFull -and !$PlanOnly -and $component.id -notin @('browser', 'vscode')) {
                throw "Component '$($component.id)' is off in this installation ($reason). Run CLI Installer.cmd -Reconfigure to turn it on."
            }
            $skipped.Add([pscustomobject] @{ Id = $component.id; Reason = $reason })
            continue
        }
        $oldVersion = $versions[$component.id]
        if ($oldVersion -and [version] $oldVersion -gt [version] $component.version) {
            throw "Bundle would downgrade '$($component.id)' from $oldVersion to $($component.version)."
        }
        $versions[$component.id] = $component.version
        if ($component.id -eq 'widgets') { $WidgetRequires = $component.requires }
        $active.Add($component)
    }
    [pscustomobject] @{ Active = @($active); Skipped = @($skipped); Versions = $versions; WidgetRequires = $WidgetRequires }
}

# Waits until $Condition holds. Prints progress every 10 s. $Alive (optional) tells whether the program being waited for
# still runs: once it ran, its exit is a real failure and ends the wait at once, while a program that still runs at the
# timeout is only slow and gets up to twice the time before setup gives up.
function Wait-SetupCondition([scriptblock] $Condition, [string] $Description, [double] $TimeoutSeconds = 60,
    [scriptblock] $Alive, [double] $PollSeconds = 0.3, [double] $ProgressSeconds = 10) {
    Write-Host "Waiting for $Description."
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $limit = $TimeoutSeconds
    $nextNote = $ProgressSeconds
    $seen = $false
    $gone = 0
    while ($true) {
        if (& $Condition) { return }
        $elapsed = $clock.Elapsed.TotalSeconds
        if ($Alive) {
            if (& $Alive) { $seen = $true; $gone = 0 }
            elseif ($seen -and ++$gone -ge 3) { throw "Stopped waiting for ${Description}: the program exited after $([int] $elapsed) s." }
        }
        if ($elapsed -ge $limit) {
            if ($Alive -and $seen -and $gone -eq 0 -and $limit -lt 2 * $TimeoutSeconds) {
                $limit = 2 * $TimeoutSeconds
                Write-Host "  It is still starting; waiting up to $([int] $limit) s in all."
                continue
            }
            throw "Timed out waiting for $Description after $([int] $elapsed) s."
        }
        if ($elapsed -ge $nextNote) {
            Write-Host "  Still waiting for $Description ($([int] $elapsed) s)."
            $nextNote += $ProgressSeconds
        }
        Start-Sleep -Milliseconds ([int] ($PollSeconds * 1000))
    }
}

# The GlazeWM commands that start and stop the Zebar bar, as the generated config writes them.
function Get-ZebarGlazeCommands([string] $ZebarPath) {
    [pscustomobject] @{
        Startup = 'shell-exec ' + $ZebarPath.Replace('\', '/')
        Shutdown = 'shell-exec --hide-window taskkill /IM zebar.exe /F'
    }
}

function Get-GlazeConfig($Options, [string] $ZebarPath) {
    $startup = @()
    $zebar = Get-ZebarGlazeCommands $ZebarPath
    if ($Options.zebar) {
        $startup += "    - '" + $zebar.Startup.Replace("'", "''") + "'"
    }
    $startup += "    - 'shell-exec %USERPROFILE%/.glzr/launcher/GlazeSupervisor.exe'"
    $shutdown = if ($Options.zebar) { "['" + $zebar.Shutdown + "']" } else { '[]' }
    $topGap = if ($Options.zebar) { $Options.barHeight + 16 } else { 20 }
    $workspaces = @(
        foreach ($group in 1..6) {
            foreach ($slot in (1..9 + 0)) {
                "  - name: '$group$slot'"
                $binding = if ($slot -eq 1) { "&group${group}_monitor 0" } else { "*group${group}_monitor" }
                "    bind_to_monitor: $binding"
            }
        }
    )
    $template = Get-Content -LiteralPath "$PSScriptRoot\glazewm.yaml" -Raw -Encoding UTF8
    $template.Replace('__STARTUP__', ($startup -join "`r`n")).Replace('__SHUTDOWN__', $shutdown).
        Replace('__TOP_GAP__', [string] $topGap).Replace('__WORKSPACES__', ($workspaces -join "`r`n"))
}

function New-GlazeCondition([string] $Key, [string] $Op, [string] $Value) {
    [pscustomobject] @{ Key = $Key; Op = $Op; Value = $Value }
}

# GlazeWM 3.10.1's standard ignore entries, also in glazewm.yaml. Updates add any that an existing config lacks.
$script:GlazeIgnoreEntries = @(
    [pscustomobject] @{ Label = 'Zebar'; Conditions = @(New-GlazeCondition window_process equals 'zebar') }
    [pscustomobject] @{ Label = 'browser picture-in-picture'; Conditions = @(
        New-GlazeCondition window_title regex '[Pp]icture.in.[Pp]icture'
        New-GlazeCondition window_class regex 'Chrome_WidgetWin_1|MozillaDialogClass') }
    [pscustomobject] @{ Label = 'PowerToys Quick Accent'; Conditions = @(
        New-GlazeCondition window_process equals 'PowerToys'
        New-GlazeCondition window_class regex 'HwndWrapper\[PowerToys\.PowerAccent.*?\]') }
    [pscustomobject] @{ Label = 'Command Palette'; Conditions = @(
        New-GlazeCondition window_title equals 'Command Palette'
        New-GlazeCondition window_class equals 'WinUIDesktopWin32WindowClass') }
    [pscustomobject] @{ Label = 'PowerToys Peek'; Conditions = @(
        New-GlazeCondition window_process equals 'PowerToys'
        New-GlazeCondition window_title regex '.*? - Peek') }
    [pscustomobject] @{ Label = 'Lively'; Conditions = @(
        New-GlazeCondition window_process equals 'Lively'
        New-GlazeCondition window_class regex 'HwndWrapper') }
    [pscustomobject] @{ Label = 'Excel popups'; Conditions = @(
        New-GlazeCondition window_process equals 'EXCEL'
        New-GlazeCondition window_class not_regex 'XLMAIN') }
    [pscustomobject] @{ Label = 'Word popups'; Conditions = @(
        New-GlazeCondition window_process equals 'WINWORD'
        New-GlazeCondition window_class not_regex 'OpusApp') }
    [pscustomobject] @{ Label = 'PowerPoint popups'; Conditions = @(
        New-GlazeCondition window_process equals 'POWERPNT'
        New-GlazeCondition window_class not_regex 'PPTFrameClass') }
)

function Remove-YamlComment([string] $Line) {
    $quote = [char] 0
    $last = [char] 0
    for ($i = 0; $i -lt $Line.Length; $i++) {
        $c = $Line[$i]
        if ($quote -eq [char] "'") {
            if ($c -eq "'") {
                if ($i + 1 -lt $Line.Length -and $Line[$i + 1] -eq "'") { $i++ } else { $quote = [char] 0; $last = $c }
            }
        } elseif ($quote -eq [char] '"') {
            if ($c -eq '\') { $i++ } elseif ($c -eq '"') { $quote = [char] 0; $last = $c }
        } elseif ($c -eq '#' -and ($i -eq 0 -or [char]::IsWhiteSpace($Line[$i - 1]))) {
            return $Line.Substring(0, $i).TrimEnd()
        } elseif (($c -eq "'" -or $c -eq '"') -and ($last -eq [char] 0 -or ':{[,-'.Contains([string] $last))) {
            $quote = $c
        } elseif (![char]::IsWhiteSpace($c)) {
            $last = $c
        }
    }
    return $Line.TrimEnd()
}

function ConvertFrom-YamlScalar([string] $Text) {
    $value = $Text.Trim()
    if ($value.Length -ge 2 -and $value[0] -eq "'" -and $value[-1] -eq "'") {
        return $value.Substring(1, $value.Length - 2).Replace("''", "'")
    }
    if ($value.Length -ge 2 -and $value[0] -eq '"' -and $value[-1] -eq '"') {
        $evaluator = [Text.RegularExpressions.MatchEvaluator] {
            param($match)
            switch -CaseSensitive ($match.Groups[1].Value) { 'n' { "`n" } 't' { "`t" } default { $match.Groups[1].Value } }
        }
        return [regex]::Replace($value.Substring(1, $value.Length - 2), '\\(.)', $evaluator)
    }
    return $value
}

function Get-YamlLineInfo([string] $Text) {
    # Each line keeps its offset and terminator so edits can splice the original text unchanged.
    foreach ($match in [regex]::Matches($Text, '[^\n]*\n|[^\n]+$')) {
        $raw = $match.Value.TrimEnd("`r", "`n")
        $content = Remove-YamlComment $raw
        [pscustomobject] @{
            Index = $match.Index; Length = $match.Length; Raw = $raw; Content = $content
            Indent = $raw.Length - $raw.TrimStart(' ').Length; Blank = $content.Trim().Length -eq 0
        }
    }
}

function ConvertTo-YamlItemLines($Lines) {
    # Turn '- key: value' into 'key: value' two columns deeper, so a sequence item reads like a mapping.
    $first = $true
    foreach ($line in $Lines) {
        $text = $line.Content.Trim()
        $indent = $line.Indent
        if ($first -and $text.StartsWith('-')) {
            $rest = $text.Substring(1).TrimStart()
            $indent += $text.Length - $rest.Length
            $text = $rest
        }
        $first = $false
        [pscustomobject] @{ Indent = $indent; Text = $text }
    }
}

function Get-YamlConditions($Lines) {
    $key = 'window_process|window_class|window_title'
    $op = 'equals|includes|regex|not_equals|not_regex'
    $scalar = "'(?:[^']|'')*'|`"(?:[^`"\\]|\\.)*`"|[^,}]+?"
    $joined = ($Lines | ForEach-Object { $_.Text }) -join "`n"
    foreach ($match in [regex]::Matches($joined, "(?<key>$key)\s*:\s*\{\s*(?<op>$op)\s*:\s*(?<value>$scalar)\s*\}")) {
        New-GlazeCondition $match.Groups['key'].Value $match.Groups['op'].Value (ConvertFrom-YamlScalar $match.Groups['value'].Value)
    }
    for ($i = 0; $i -lt $Lines.Count - 1; $i++) {
        if ($Lines[$i].Text -match "^(?<key>$key)\s*:$" -and $Lines[$i + 1].Indent -gt $Lines[$i].Indent -and
            $Lines[$i + 1].Text -match "^(?<op>$op)\s*:\s*(?<value>.+)$") {
            $name = $Lines[$i].Text.TrimEnd(':', ' ')
            New-GlazeCondition $name $Matches['op'] (ConvertFrom-YamlScalar $Matches['value'])
        }
    }
}

function Get-YamlRuleIgnoreEntries($RuleLines) {
    $lines = @(ConvertTo-YamlItemLines $RuleLines)
    if (!$lines[0].Text -and $lines.Count -gt 1) { $lines = @($lines | Select-Object -Skip 1) }
    $keyIndent = $lines[0].Indent
    $commands = $null
    $matchAt = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        if ($line.Indent -ne $keyIndent -or $line.Text.StartsWith('-')) { continue }
        if ($line.Text -match '^commands\s*:\s*(.*)$') {
            $inline = $Matches[1].Trim()
            if ($inline -match '^\[(.*)\]$') {
                $commands = @($Matches[1].Split(',') | Where-Object { $_.Trim() } | ForEach-Object { ConvertFrom-YamlScalar $_ })
            } elseif (!$inline) {
                $commands = @(for ($j = $i + 1; $j -lt $lines.Count -and $lines[$j].Indent -ge $keyIndent -and
                        !($lines[$j].Indent -eq $keyIndent -and !$lines[$j].Text.StartsWith('-')); $j++) {
                    if ($lines[$j].Text -match '^-\s*(.+)$') { ConvertFrom-YamlScalar $Matches[1] }
                })
            }
        } elseif ($line.Text -match '^match\s*:\s*$') {
            $matchAt = $i
        }
    }
    if (!$commands -or $commands.Count -ne 1 -or $commands[0] -cne 'ignore' -or $matchAt -lt 0) { return }
    $entry = $null
    $entryIndent = -1
    for ($j = $matchAt + 1; $j -lt $lines.Count; $j++) {
        $line = $lines[$j]
        if ($line.Indent -lt $keyIndent -or ($line.Indent -eq $keyIndent -and !$line.Text.StartsWith('-'))) { break }
        if ($line.Text.StartsWith('-') -and ($entryIndent -lt 0 -or $line.Indent -eq $entryIndent)) {
            if ($null -ne $entry) { , @(Get-YamlConditions @(ConvertTo-YamlItemLines $entry)) }
            $entryIndent = $line.Indent
            $entry = [Collections.Generic.List[object]]::new()
        }
        if ($null -ne $entry) { $entry.Add([pscustomobject] @{ Indent = $line.Indent; Content = $line.Text }) }
    }
    if ($null -ne $entry) { , @(Get-YamlConditions @(ConvertTo-YamlItemLines $entry)) }
}

function Test-GlazeIgnoreCovered($Entry, $Existing) {
    foreach ($conditions in $Existing) {
        if (!$conditions.Count) { continue }
        $covered = $true
        foreach ($condition in $conditions) {
            if (!($Entry.Conditions | Where-Object {
                $_.Key -ceq $condition.Key -and $_.Op -ceq $condition.Op -and $_.Value -ceq $condition.Value
            })) { $covered = $false; break }
        }
        # An existing entry with the same or fewer conditions ignores at least the same windows.
        if ($covered) { return $true }
    }
    return $false
}

function Add-GlazeIgnoreRules([string] $Yaml) {
    $newline = if ($Yaml.Contains("`r`n")) { "`r`n" } else { "`n" }
    $lines = @(Get-YamlLineInfo $Yaml)
    $header = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].Indent -eq 0 -and $lines[$i].Content -match '^window_rules\s*:(.*)$') { $header = $i; break }
    }
    $existing = @()
    $itemIndent = 2
    $layout = 'append'
    if ($header -ge 0) {
        $inline = $lines[$header].Content.Substring($lines[$header].Content.IndexOf(':') + 1).Trim()
        if ($inline -match '^\[\s*\]$') { $layout = 'replace' }
        elseif ($inline) {
            return [pscustomobject] @{ Text = $Yaml; Added = @(); Warning = 'window_rules uses a layout setup cannot edit.' }
        } else {
            $layout = 'insert'
            $section = @(for ($i = $header + 1; $i -lt $lines.Count; $i++) {
                $line = $lines[$i]
                if (!$line.Blank -and $line.Indent -eq 0 -and !$line.Content.StartsWith('-')) { break }
                if (!$line.Blank) { $line }
            })
            if ($section.Count) {
                $itemIndent = $section[0].Indent
                if (!$section[0].Content.TrimStart().StartsWith('-')) {
                    return [pscustomobject] @{ Text = $Yaml; Added = @(); Warning = 'window_rules is not a list setup can edit.' }
                }
                $rule = $null
                foreach ($line in $section + @($null)) {
                    if (!$line -or ($line.Indent -eq $itemIndent -and $line.Content.TrimStart().StartsWith('-'))) {
                        if ($null -ne $rule) { $existing += @(Get-YamlRuleIgnoreEntries $rule) }
                        $rule = [Collections.Generic.List[object]]::new()
                    }
                    if ($null -ne $line) { $rule.Add($line) }
                }
            }
        }
    }
    $missing = @($script:GlazeIgnoreEntries | Where-Object { !(Test-GlazeIgnoreCovered $_ $existing) })
    if (!$missing.Count) { return [pscustomobject] @{ Text = $Yaml; Added = @(); Warning = $null } }

    $pad = ' ' * $itemIndent
    $rule = @(
        "$pad# Added by setup: GlazeWM's standard ignore rules that this config lacked (see the installer README)."
        "$pad- commands: ['ignore']"
        "$pad  match:"
        foreach ($entry in $missing) {
            $prefix = "$pad    - "
            foreach ($condition in $entry.Conditions) {
                $prefix + $condition.Key + ': { ' + $condition.Op + ": '" + $condition.Value.Replace("'", "''") + "' }"
                $prefix = "$pad      "
            }
        }
    )
    $block = ($rule -join $newline) + $newline
    $text = switch ($layout) {
        'append' {
            $separator = if ($Yaml.Length -and !$Yaml.EndsWith("`n")) { $newline } else { '' }
            $Yaml + $separator + 'window_rules:' + $newline + $block
        }
        'replace' {
            $line = $lines[$header]
            $Yaml.Substring(0, $line.Index) + 'window_rules:' + $newline + $block + $Yaml.Substring($line.Index + $line.Length)
        }
        'insert' {
            $line = $lines[$header]
            $end = $line.Index + $line.Length
            $separator = if ($Yaml.Substring($line.Index, $line.Length).EndsWith("`n")) { '' } else { $newline }
            $Yaml.Substring(0, $end) + $separator + $block + $Yaml.Substring($end)
        }
    }
    return [pscustomobject] @{ Text = $text; Added = @($missing.Label); Warning = $null }
}

# Plans (or, with $Destination, writes) the changes setup makes to an existing GlazeWM config: the missing standard ignore
# rules, with $Zebar set ($true or $false) adding or removing the Zebar bar's start and stop commands, and with
# -EnsureViaSupervisor (the launcher component is installed in the same run) Alt+Space's --ensure moved to GlazeSupervisor,
# and with -DisableAltEnterCmd the old template's Alt+Enter cmd binding commented out.
# The file's encoding (UTF-8, with or without a BOM) and line endings stay as they are.
function Update-GlazeConfig([string] $Path, [string] $Destination, $Zebar = $null, [string] $ZebarPath = '', [switch] $SkipIgnoreRules,
    [switch] $EnsureViaSupervisor, [switch] $DisableAltEnterCmd, $ManagedGap = $null, $TargetGap = $null) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $offset = if ($bom) { 3 } else { 0 }
    try {
        $text = [Text.UTF8Encoding]::new($false, $true).GetString($bytes, $offset, $bytes.Length - $offset)
    } catch {
        return [pscustomobject] @{ Text = $null; Added = @(); Warning = 'The GlazeWM config is not UTF-8 text.'; ZebarChanged = $false; ZebarWarnings = @(); EnsureChanged = $false; AltEnterChanged = $false; Changed = $false }
    }
    $result = if ($SkipIgnoreRules) { [pscustomobject] @{ Text = $text; Added = @(); Warning = $null } } else { Add-GlazeIgnoreRules $text }
    $zebarChanged = $false
    $zebarWarnings = @()
    if ($null -ne $Zebar) {
        $edit = Set-GlazeZebarCommands $result.Text ([bool] $Zebar) $ZebarPath
        $zebarChanged = $edit.Changed
        $zebarWarnings = $edit.Warnings
        $result = [pscustomobject] @{ Text = $edit.Text; Added = $result.Added; Warning = $result.Warning }
    }
    $ensureChanged = $false
    if ($EnsureViaSupervisor) {
        $edit = Set-GlazeEnsureCommand $result.Text
        $ensureChanged = $edit.Changed
        $result = [pscustomobject] @{ Text = $edit.Text; Added = $result.Added; Warning = $result.Warning }
    }
    $altEnterChanged = $false
    if ($DisableAltEnterCmd) {
        $edit = Set-GlazeAltEnterCommand $result.Text
        $altEnterChanged = $edit.Changed
        $result = [pscustomobject] @{ Text = $edit.Text; Added = $result.Added; Warning = $result.Warning }
    }
    $gap = Get-TopGapMatch $result.Text
    $gapChanged = $false
    if ($null -ne $TargetGap -and $gap -and $null -ne $ManagedGap -and [int]$gap.Value -eq $ManagedGap -and $ManagedGap -ne $TargetGap) {
        $result.Text = $result.Text.Remove($gap.Index,$gap.Length).Insert($gap.Index,[string]$TargetGap)
        $gapChanged = $true
    }
    $changed = $result.Added.Count -gt 0 -or $zebarChanged -or $ensureChanged -or $altEnterChanged -or $gapChanged
    if ($Destination -and $changed) {
        [IO.File]::WriteAllText($Destination, $result.Text, [Text.UTF8Encoding]::new($bom))
    }
    return [pscustomobject] @{ Text = $result.Text; Added = $result.Added; Warning = $result.Warning
        ZebarChanged = $zebarChanged; ZebarWarnings = @($zebarWarnings); EnsureChanged = $ensureChanged
        AltEnterChanged = $altEnterChanged; Changed = $changed }
}

# The template up to 2026-12-19 (and GlazeWM's own default config) bound Alt+Enter to "shell-exec cmd", which hides
# Alt+Enter from apps (Properties in Explorer, fullscreen in players and terminals). Comments out exactly those two lines,
# with the note the template now has; any other Alt+Enter binding is the user's and stays.
function Set-GlazeAltEnterCommand([string] $Yaml) {
    $pattern = "(?m)^([ \t]*)- commands: \['shell-exec cmd'\][ \t]*(\r?\n)\1  bindings: \['alt\+enter'\][ \t]*(?=\r?$)"
    $text = [regex]::Replace($Yaml, $pattern, {
        param($m)
        $indent = $m.Groups[1].Value
        $newline = $m.Groups[2].Value
        $indent + '# Alt+Enter stays with apps (Properties in Explorer, fullscreen in players and terminals). To open cmd with it,' + $newline +
            $indent + "# uncomment the next two lines (or use 'shell-exec wt' for Windows Terminal)." + $newline +
            $indent + "# - commands: ['shell-exec cmd']" + $newline +
            $indent + "#   bindings: ['alt+enter']"
    })
    return [pscustomobject] @{ Text = $text; Changed = $text -ne $Yaml }
}

# Alt+Space's "shell-exec .../.glzr/launcher/GlazeLauncher.exe --ensure" started a whole .NET launcher on every press only to
# find the running one; GlazeSupervisor.exe --ensure (same folder) checks in a few milliseconds and starts the launcher only
# when it isn't running. Rewrites just that exe name on such lines, for the installed launcher folder only (a launcher
# elsewhere, such as a development build, has no supervisor next to it), and keeps every other byte.
function Set-GlazeEnsureCommand([string] $Yaml) {
    $pattern = '(?im)(shell-exec\s+["'']?(?:%USERPROFILE%|[a-z]:[/\\]Users[/\\][^/\\''"\r\n]+)[/\\]\.glzr[/\\]launcher[/\\])GlazeLauncher\.exe(["'']?\s+--ensure\b)'
    $text = [regex]::Replace($Yaml, $pattern, '${1}GlazeSupervisor.exe${2}')
    return [pscustomobject] @{ Text = $text; Changed = $text -ne $Yaml }
}

# Adds or removes the Zebar bar's start and stop commands in an existing GlazeWM config (general.startup_commands and
# general.shutdown_commands) and keeps every other byte. It handles block lists and one-line flow lists, the forms the
# generated profile and GlazeWM's own config use; any other layout stays as it is, with a warning.
function Set-GlazeZebarCommands([string] $Yaml, [bool] $Enabled, [string] $ZebarPath) {
    $commands = Get-ZebarGlazeCommands $ZebarPath
    $newline = if ($Yaml.Contains("`r`n")) { "`r`n" } else { "`n" }
    $segments = [Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($Yaml, '[^\n]*\n|[^\n]+$')) { $segments.Add($match.Value) }
    $lines = @(Get-YamlLineInfo $Yaml)
    $warnings = [Collections.Generic.List[string]]::new()
    $general = -1
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].Indent -eq 0 -and $lines[$i].Content -match '^general\s*:\s*$') { $general = $i; break }
    }
    if ($general -lt 0) {
        return [pscustomobject] @{ Text = $Yaml; Changed = $false; Warnings = @('The config has no general section setup can edit.') }
    }
    $end = $lines.Count
    for ($i = $general + 1; $i -lt $lines.Count; $i++) {
        if (!$lines[$i].Blank -and $lines[$i].Indent -eq 0) { $end = $i; break }
    }
    $targets = @(
        foreach ($key in @('startup_commands', 'shutdown_commands')) {
            for ($i = $general + 1; $i -lt $end; $i++) {
                if ($lines[$i].Indent -gt 0 -and $lines[$i].Content -match "^\s*$key\s*:(.*)$") {
                    [pscustomobject] @{ Key = $key; Line = $i; Rest = $Matches[1].Trim()
                        Command = $(if ($key -eq 'startup_commands') { $commands.Startup } else { $commands.Shutdown }) }
                    break
                }
            }
        }
    )
    # Zebar started or stopped by name, with or without .exe and a path (GlazeWM's own config says 'shell-exec zebar').
    $zebarItem = '(?i)(^|[\s/\\''"])zebar(\.exe)?(?=$|[\s''",\]])'
    $changed = $false
    # Later lines first, so inserting or removing lines keeps the earlier indexes valid.
    foreach ($target in @($targets | Sort-Object Line -Descending)) {
        $keyLine = $lines[$target.Line]
        $quoted = "'" + $target.Command.Replace("'", "''") + "'"
        if (!$target.Rest) {
            $items = @(
                for ($j = $target.Line + 1; $j -lt $end; $j++) {
                    $line = $lines[$j]
                    if ($line.Blank) { continue }
                    $isItem = $line.Content.TrimStart().StartsWith('-')
                    if ($line.Indent -lt $keyLine.Indent -or ($line.Indent -eq $keyLine.Indent -and !$isItem)) { break }
                    if ($isItem) { [pscustomobject] @{ Index = $j; Line = $line } }
                }
            )
            $zebarItems = @($items | Where-Object { $_.Line.Content -match $zebarItem })
            if ($Enabled -and !$zebarItems.Count) {
                $indent = if ($items.Count) { $items[0].Line.Indent } else { $keyLine.Indent + 2 }
                if (!$segments[$target.Line].EndsWith("`n")) { $segments[$target.Line] += $newline }
                $segments.Insert($target.Line + 1, (' ' * $indent) + "- $quoted" + $newline)
                $changed = $true
            } elseif (!$Enabled) {
                $removedAll = $zebarItems.Count -and $zebarItems.Count -eq $items.Count
                foreach ($item in @($zebarItems | Sort-Object Index -Descending)) {
                    $next = $item.Index + 1
                    if ($next -lt $end -and !$lines[$next].Blank -and $lines[$next].Indent -gt $item.Line.Indent -and
                        !$lines[$next].Content.TrimStart().StartsWith('-')) {
                        $warnings.Add("A $($target.Key) entry for Zebar spans several lines; remove it by hand.")
                        $removedAll = $false
                        continue
                    }
                    $segments.RemoveAt($item.Index)
                    $changed = $true
                }
                # An empty block list would read as null; GlazeWM expects a list.
                if ($removedAll) {
                    $raw = $keyLine.Raw
                    $comment = $raw.Substring($keyLine.Content.Length)
                    $segments[$target.Line] = $keyLine.Content.TrimEnd() + ' []' + $comment + $segments[$target.Line].Substring($raw.Length)
                }
            }
        } elseif ($target.Rest -match '^\[(.*)\]$') {
            $elements = @([regex]::Matches($Matches[1], "'(?:[^']|'')*'|`"(?:[^`"\\]|\\.)*`"|[^,\s][^,]*") |
                ForEach-Object { $_.Value.Trim() } | Where-Object { $_ })
            $hasZebar = @($elements | Where-Object { $_ -match $zebarItem }).Count -gt 0
            $newElements = $null
            if ($Enabled -and !$hasZebar) { $newElements = @($elements) + $quoted }
            elseif (!$Enabled -and $hasZebar) { $newElements = @($elements | Where-Object { $_ -notmatch $zebarItem }) }
            if ($null -ne $newElements) {
                $raw = $keyLine.Raw
                $comment = $raw.Substring($keyLine.Content.Length)
                $terminator = $segments[$target.Line].Substring($raw.Length)
                $segments[$target.Line] = $raw.Substring(0, $raw.IndexOf(':') + 1) + ' [' + ($newElements -join ', ') + ']' + $comment + $terminator
                $changed = $true
            }
        } else {
            $warnings.Add("$($target.Key) uses a layout setup cannot edit.")
        }
    }
    if (!@($targets | Where-Object Key -eq 'startup_commands').Count) {
        $warnings.Add('The config has no startup_commands under general.')
    }
    [pscustomobject] @{ Text = -join $segments; Changed = $changed; Warnings = @($warnings) }
}

# Zebar's settings.json with this pack's bar starting (first, replacing Zebar's starter bar) or not starting.
function Set-ZebarStartupConfig($Settings, [bool] $Enabled) {
    if (!$Settings) { $Settings = [pscustomobject] @{} }
    $current = @(if ($Settings.PSObject.Properties['startupConfigs']) { $Settings.startupConfigs })
    $others = @($current | Where-Object { $_ -and $_.pack -ne 'cpu-activity' })
    $startup = if ($Enabled) {
        @([pscustomobject] @{ pack = 'cpu-activity'; widget = 'bar'; preset = 'default' }) +
            @($current | Where-Object { $_ -and $_.pack -ne 'glzr-io.starter' -and ($_.pack -ne 'cpu-activity' -or $_.widget -ne 'bar') })
    } else { $others }
    $Settings | Add-Member -NotePropertyName startupConfigs -NotePropertyValue @($startup) -Force
    return $Settings
}

# Resolve the settings the applications actually use before asking the user for changes.
function Get-SetupField($InputObject, [string] $Name, $Default = $null) {
    if ($null -ne $InputObject -and $InputObject.PSObject.Properties[$Name]) { return $InputObject.$Name }
    return $Default
}

# A failed first install can leave only the preserved .failed-install executable
# in Programs and an empty drive list created by GlazeIndex before setup enabled C:.
function Test-UnmanagedIndexFolder([string] $Directory, $Journal) {
    if (!(Test-Path -LiteralPath $Directory)) { return $false }
    if ((Get-SetupField $Journal 'phase') -ne 'restored') { return $true }
    $exe = Join-Path $Directory 'GlazeIndex.exe'
    $saved = @(Get-SetupField $Journal 'changes' | Where-Object { $_.Destination -eq $exe } | ForEach-Object Failed)
    $items = @(Get-ChildItem -LiteralPath $Directory -Force -ErrorAction Stop)
    return !($items.Count -eq 1 -and !$items[0].PSIsContainer -and $items[0].Name -match '^GlazeIndex\.exe\.failed-install-' -and $items[0].FullName -in $saved)
}

function Test-NewIndexSettings([string] $Path, $Journal) {
    if (!(Test-Path -LiteralPath $Path)) { return $true }
    if ((Get-SetupField $Journal 'phase') -ne 'restored' -or (Get-SetupField $Journal 'operation') -ne 'install' -or
        !(Get-SetupField (Get-SetupField $Journal 'options') 'index')) { return $false }
    $settings = Read-SetupJson $Path
    return $settings.PSObject.Properties['drives'] -and $settings.drives -is [array] -and !$settings.drives.Count
}

function Get-EffectiveOptions($Recorded, [string] $LauncherSettings, [string] $BarSettings) {
    $options = Get-SetupOptions -Defaults -Current $Recorded
    if (Test-Path -LiteralPath $LauncherSettings) {
        $live = Read-SetupJson $LauncherSettings
        $providers = Get-SetupField (Get-SetupField $live 'search') 'providers'
        $options.clipboard = Get-SetupField $providers 'clipboard' $true
        $options.browserTabs = Get-SetupField $providers 'tabs' $true
        $auto = Get-SetupField (Get-SetupField $live 'fileIndex') 'autoStart' $true
        $files = Get-SetupField $providers 'files' $true
        foreach ($flag in $auto,$files,$options.clipboard,$options.browserTabs) {
            if ($flag -isnot [bool]) { throw "Expected true or false in $LauncherSettings." }
        }
        $options.index = $options.indexInstalled -and $auto -and $files
    }
    if (Test-Path -LiteralPath $BarSettings) {
        $live = Read-SetupJson $BarSettings
        $height = Get-SetupField $live 'barHeight' $options.barHeight
        if ($height -in (34..52)) { $options.barHeight = [int]$height }
        $style = Get-SetupField (Get-SetupField $live 'metricDisplay') 'cpu'
        if ($style -in 'graph','compact') { $options.barStyle = $style }
    }
    return $options
}

function Set-SetupChoices($Options, $Choices) {
    foreach ($field in $Choices.PSObject.Properties) {
        $name = $field.Name
        $v = $field.Value
        $ok = switch ($name) {
            'barHeight' { "$v" -match '^(3[4-9]|4[0-9]|5[0-2])$' }
            'barStyle' { $v -is [string] -and $v -in 'graph','compact' }
            'browserExtension' { $v -is [array] -and !@($v | Where-Object { $_ -notin 'Chrome','Edge' }).Count }
            default { $name -in 'zebar','clipboard','index','browserTabs','autostart','vscodeExtension' -and $v -is [bool] }
        }
        if (!$ok) { throw "Invalid setup option '$name'." }
        if ($name -eq 'barHeight') { $v = [int]$v }
        $Options.$name = $v
    }
    if ($Options.index) { $Options.indexInstalled = $true }
}

function Get-SetupFingerprint([string[]] $Paths) {
    $entries = foreach ($path in $Paths) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
        else { '-' }
    }
    $entries -join '.'
}

function Get-ManagedTopGap($Options) {
    if ($Options.zebar) { return ([int]$Options.barHeight + 16) }
    return 20
}

# Restrict edits to the single gaps.outer_gap.top line in a setup-generated block.
function Get-TopGapMatch([string] $Text) {
    $m = [regex]::Matches($Text, '(?m)^gaps:[ \t]*\r?\n(?:^  (?!outer_gap:)[^\r\n]*\r?\n)*^  outer_gap:[ \t]*\r?\n    top: [''"]?(?<px>\d+)px[''"]?[ \t]*(?:#[^\r\n]*)?\r?$')
    if ($m.Count -eq 1) { return $m[0].Groups['px'] }
}

function Repair-WidgetRecord($State) {
    # A hidden bar retains its payload and dependencies. Only removal drops them.
    if (!$State.options.zebar -and !$State.versions.PSObject.Properties['widgets']) {
        $State.widgetRequires = [pscustomobject]@{}
        if ($State.PSObject.Properties['builds']) {
            foreach ($id in 'widgets','collector') {
                if (!$State.versions.PSObject.Properties[$id]) { $State.builds.PSObject.Properties.Remove($id) }
            }
        }
    }
}

# The launcher's settings.json with the wizard's answers applied, keeping every other setting.
function Update-LauncherPreferences($Settings, $Options, [string[]] $Edited = @('index','browserTabs','clipboard')) {
    if (!$Settings) { $Settings = [pscustomobject] @{} }
    $child = {
        param($parent, $name)
        if (!$parent.PSObject.Properties[$name] -or $parent.$name -isnot [pscustomobject]) {
            $parent | Add-Member -NotePropertyName $name -NotePropertyValue ([pscustomobject] @{}) -Force
        }
        $parent.$name
    }
    if ('index' -in $Edited) {
        $fileIndex = & $child $Settings 'fileIndex'
        $fileIndex | Add-Member -NotePropertyName autoStart -NotePropertyValue ([bool] $Options.index) -Force
    }
    $map = @{index='files'; browserTabs='tabs'; clipboard='clipboard'}
    foreach ($name in $Edited) {
        if (!$map.ContainsKey($name)) { continue }
        $providers = & $child (& $child $Settings 'search') 'providers'
        $providers | Add-Member -NotePropertyName $map[$name] -NotePropertyValue ([bool] $Options.$name) -Force
    }
    return $Settings
}

# ---- Start menu shortcut ----

# The per-user Start menu shortcut (no admin needed), so Windows Search finds "GlazeLauncher".
function Get-LauncherShortcutPath {
    Join-Path ([Environment]::GetFolderPath('Programs')) 'GlazeLauncher.lnk'
}

# Writes (or rewrites) the shortcut: GlazeSupervisor.exe --open in $LauncherDir opens the launcher, starting it under the
# supervisor when it isn't running. The icon is the launcher's.
function Set-LauncherShortcut([string] $Path, [string] $LauncherDir) {
    $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $Path))
    $shell = New-Object -ComObject WScript.Shell
    try {
        $link = $shell.CreateShortcut($Path)
        $link.TargetPath = Join-Path $LauncherDir 'GlazeSupervisor.exe'
        $link.Arguments = '--open'
        $link.WorkingDirectory = $LauncherDir
        $link.IconLocation = (Join-Path $LauncherDir 'GlazeLauncher.exe') + ',0'
        $link.Description = 'Open GlazeLauncher (starts it if it isn''t running)'
        $link.Save()
    } finally { $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
}

# The shortcut's target, arguments, icon and description; $null when there is none.
function Get-LauncherShortcut([string] $Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }
    $shell = New-Object -ComObject WScript.Shell
    try {
        $link = $shell.CreateShortcut($Path)
        [pscustomobject] @{
            TargetPath = $link.TargetPath; Arguments = $link.Arguments; WorkingDirectory = $link.WorkingDirectory
            IconLocation = $link.IconLocation; Description = $link.Description
        }
    } finally { $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
}

# ---- uninstall ----

$script:UninstallOrder = @('Startup', 'Browser', 'VsCode', 'Bar', 'Index', 'Launcher')

# The parts -Uninstall removes, in the order it removes them. All is every part; the launcher goes only with All, because
# GlazeWM's config starts it.
function Resolve-UninstallComponents([string[]] $Component) {
    $names = @($Component | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if (!$names.Count -or 'All' -in $names) { return $script:UninstallOrder }
    $allowed = @($script:UninstallOrder | Where-Object { $_ -ne 'Launcher' })
    foreach ($name in $names) {
        if ($name -notin $allowed) { throw "-Component takes All or $($allowed -join ', '), not '$name'." }
    }
    @($allowed | Where-Object { $_ -in $names })
}

# The files and folders -Uninstall removes for these parts, and the user data it keeps unless -RemoveUserData. $Paths
# holds the installation's paths (Install.ps1 has them).
function Get-UninstallTargets([string[]] $Components, [hashtable] $Paths, [bool] $RemoveUserData) {
    $remove = [Collections.Generic.List[string]]::new()
    $keep = [Collections.Generic.List[string]]::new()
    $add = { param($list, $path) if ($path -and !$list.Contains($path)) { $list.Add($path) } }
    if ('Browser' -in $Components) { & $add $remove $Paths.BrowserDir; & $add $remove $Paths.BrowserHostDir }
    if ('Bar' -in $Components) {
        if ($RemoveUserData) { & $add $remove $Paths.PackDir }
        else {
            foreach ($name in @('dist', 'zpack.json', 'zebar-cpu-collector.exe')) { & $add $remove (Join-Path $Paths.PackDir $name) }
            foreach ($name in @('settings.json', 'timer.json')) { & $add $keep (Join-Path $Paths.PackDir $name) }
        }
    }
    if ('Index' -in $Components) {
        & $add $remove $Paths.IndexDir
        if ($RemoveUserData) { & $add $remove $Paths.IndexData } else { & $add $keep $Paths.IndexData }
    }
    if ('Launcher' -in $Components) {
        & $add $remove $Paths.LauncherDir
        if ($Paths.ContainsKey('StartMenuShortcut')) { & $add $remove $Paths.StartMenuShortcut }
        if ($RemoveUserData) { & $add $remove $Paths.LauncherData } else { & $add $keep $Paths.LauncherData }
    }
    [pscustomobject] @{ Remove = @($remove); Keep = @($keep) }
}

function Get-SetupIdentityDecision($User, [object[]] $DesktopOwners, [bool] $IsAdmin, [bool] $UacEnabled) {
    # $User and each desktop owner have Sid and Name. The owners are the accounts running Explorer in setup's session.
    $owners = @($DesktopOwners | Where-Object { $_ -and $_.Sid })
    if ($owners.Count -and !($owners | Where-Object { $_.Sid -eq $User.Sid })) {
        $desktop = ($owners | ForEach-Object { $_.Name } | Select-Object -Unique) -join ', '
        return [pscustomobject] @{ Allowed = $false; Warning = $null; Error =
            "Setup runs as $($User.Name), but this desktop belongs to $desktop. Setup installs into the profile of the " +
            "account that runs it. Run CLI Installer.cmd as $desktop (administrator rights are fine)." }
    }
    $warning = if ($IsAdmin -and $UacEnabled) {
        'Setup runs as administrator, so GlazeWM, Zebar and the launcher start with administrator rights until you sign ' +
        'out and back in. Run CLI Installer.cmd without "Run as administrator" to avoid this.'
    }
    return [pscustomobject] @{ Allowed = $true; Warning = $warning; Error = $null }
}

function Get-LauncherPreferences($Options) {
    @{
        version = 1; hotkey = 'Alt+Space'; glazeSignalMode = 'glazelauncher-open'
        fileIndex = @{ autoStart = $Options.index }
        search = @{ providers = @{ files = $Options.index; tabs = $Options.browserTabs; clipboard = $Options.clipboard } }
    }
}

function Get-BarPreferences($Options) {
    $display = @{}
    foreach ($metric in @('storage', 'ram', 'cpu', 'gpu', 'network')) { $display[$metric] = $Options.barStyle }
    @{ barHeight = $Options.barHeight; bar = @{ weather = $false }; metricDisplay = $display }
}

function Get-WindowsExplorer {
    $windowsPath = [Environment]::GetFolderPath([Environment+SpecialFolder]::Windows)
    if (!$windowsPath) { throw 'Windows did not report its installation directory.' }
    $explorerPath = Join-Path $windowsPath 'explorer.exe'
    if (!(Test-Path -LiteralPath $explorerPath -PathType Leaf)) { throw "Could not find Explorer at '$explorerPath'." }
    return $explorerPath
}

function Get-InstalledWidgetManifest([string] $Source, [string] $PackPath, [string] $ExplorerPath, [string] $Version) {
    $manifest = Read-SetupJson $Source
    $manifest.version = $Version
    foreach ($widget in $manifest.widgets) {
        if (!$widget.PSObject.Properties['privileges'] -or !$widget.privileges.PSObject.Properties['shellCommands']) { continue }
        foreach ($command in $widget.privileges.shellCommands) {
            if ($command.program -eq 'zebar-cpu-collector.exe') {
                $command.program = Join-Path $PackPath 'zebar-cpu-collector.exe'
            } elseif ($widget.name -in @('storage-activity', 'network-activity') -and
                [IO.Path]::GetFileName($command.program) -eq 'explorer.exe') {
                $command.program = $ExplorerPath
            }
        }
    }
    foreach ($name in 'bar','storage-activity','network-activity') {
        $expected = if ($name -eq 'bar') { Join-Path $PackPath 'zebar-cpu-collector.exe' } else { $ExplorerPath }
        $entry = @($manifest.widgets | Where-Object name -eq $name)
        if ($entry.Count -ne 1 -or @($entry[0].privileges.shellCommands | Where-Object { $_.program -ceq $expected }).Count -ne 1) {
            throw "Missing local shell permission for widget '$name'. Rebuild the widget bundle."
        }
    }
    return $manifest
}

function Set-WidgetExplorerPath([string] $Dist, [string] $ExplorerPath) {
    $config = Join-Path $Dist 'shell-paths.json'
    if (Test-Path -LiteralPath $config -PathType Leaf) {
        Write-SetupJson $config @{ explorer = $ExplorerPath }
        return $ExplorerPath
    }
    if ($ExplorerPath -ine 'C:\Windows\explorer.exe') {
        throw 'This older widget build requires C:\Windows. Use a bundle with configurable Explorer paths.'
    }
    # Older JavaScript sends this exact spelling to Zebar.
    return 'C:\Windows\explorer.exe'
}

function Assert-WidgetEntries($Manifest, [string] $Dist) {
    $required = @{bar='bar'; 'cpu-activity'='panel'; 'ram-activity'='ram'; 'gpu-activity'='gpu'
        'storage-activity'='storage'; 'network-activity'='network'; clock='clock'; windows='windows'; settings='settings'}
    foreach ($name in $required.Keys) {
        $entries = @($Manifest.widgets | Where-Object name -eq $name)
        if ($entries.Count -ne 1 -or $entries[0].htmlPath -cne "./dist/$($required[$name]).html") {
            throw "Missing or incompatible widget '$name'. Include the matching zpack.json."
        }
    }
    foreach ($widget in $Manifest.widgets) {
        if ($widget.htmlPath -notmatch '^\./dist/([\w-]+\.html)$' -or
            !(Test-Path -LiteralPath (Join-Path $Dist $Matches[1]) -PathType Leaf)) {
            throw "Widget '$($widget.name)' has no matching HTML in the update. Include its zpack template."
        }
    }
}

# PowerShell 5.1 can follow junctions during recursive removal. Refuse redirected targets.
function Assert-SetupRemovalPath([string] $Path) {
    $target = [IO.Path]::GetFullPath($Path)
    if ($target -eq [IO.Path]::GetPathRoot($target)) { throw 'Cannot remove a drive root.' }
    if (!(Test-Path -LiteralPath $target)) { return }
    $item = Get-Item -LiteralPath $target -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Setup cannot remove a redirected target '$target'." }
    $parent = if ($item.PSIsContainer) { $item.Parent } else { $item.Directory }
    for ($current = $parent; $current; $current = $current.Parent) {
        if ($current.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Setup cannot remove redirected files. Check '$($current.FullName)'."
        }
    }
    if ($item.PSIsContainer) { Get-PlainFiles $target | Out-Null }
}

function New-ChangeStage([string] $Destination, [string] $RunId, [string] $Source) {
    $path = [IO.Path]::GetFullPath($Destination)
    $parent = Split-Path -Parent $path
    $null = [IO.Directory]::CreateDirectory($parent)
    for ($directory = Get-Item -LiteralPath $parent -Force; $directory; $directory = $directory.Parent) {
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Setup cannot replace files through the redirected folder '$($directory.FullName)'."
        }
    }
    $stage = "$path.setup-$RunId"
    if (Test-Path -LiteralPath $stage) { throw "Setup staging path already exists '$stage'." }
    if ($Source) { Copy-Item -LiteralPath $Source -Destination $stage -Recurse }
    return [pscustomobject]@{ Destination = $path; Stage = $stage; Backup = "$path.before-install-$RunId"; Failed = "$path.failed-install-$RunId" }
}

function Move-SetupItem([string] $Source, [string] $Destination) {
    $from = [IO.Path]::GetFullPath($Source)
    $to = [IO.Path]::GetFullPath($Destination)
    if ((Split-Path -Parent $from) -ne (Split-Path -Parent $to)) {
        throw "Setup can only swap items within the same directory."
    }
    $item = Get-Item -LiteralPath $from -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Cannot move redirected item '$from'." }
    # Process exit can precede release of the last Windows image or directory handle.
    # Retry only access/sharing violations on a same-directory move, never an existing target.
    for ($attempt = 0; ; $attempt++) {
        try {
            if ($item.PSIsContainer) { [IO.Directory]::Move($from, $to) }
            else { [IO.File]::Move($from, $to) }
            return
        } catch {
            $win32 = $_.Exception.GetBaseException().HResult -band 0xffff
            if ($attempt -ge 20 -or $win32 -notin 5,32,33 -or (Test-Path -LiteralPath $to) -or
                !(Test-Path -LiteralPath $from)) { throw }
            if (!$attempt) { Write-Host "Waiting for Windows to release $from." }
            Start-Sleep -Milliseconds 250
        }
    }
}

function Invoke-SetupSwap([object[]] $Changes, [scriptblock] $Check, [scriptblock] $BeforeRollback) {
    $applied = [Collections.Generic.Stack[object]]::new()
    try {
        foreach ($change in $Changes) {
            if (Test-Path -LiteralPath $change.Destination) {
                Move-SetupItem $change.Destination $change.Backup
                Write-Host "Backed up $($change.Backup)"
            }
            $applied.Push([pscustomobject]@{ Change = $change; Installed = $false })
            Move-SetupItem $change.Stage $change.Destination
            $applied.Peek().Installed = $true
        }
        & $Check
    } catch {
        $failure = $_
        try { & $BeforeRollback } catch { Write-Warning "Could not stop all updated processes. $_" }
        while ($applied.Count -gt 0) {
            $item = $applied.Pop()
            $change = $item.Change
            try {
                if ($item.Installed) { Move-SetupItem $change.Destination $change.Failed }
                if (Test-Path -LiteralPath $change.Backup) { Move-SetupItem $change.Backup $change.Destination }
            } catch {
                $change | Add-Member -NotePropertyName RestoreFailed -NotePropertyValue $true -Force
                Write-Warning "Restore failed for '$($change.Destination)'. Backup '$($change.Backup)'. $_"
            }
        }
        throw $failure
    }
}
