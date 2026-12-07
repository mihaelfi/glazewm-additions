Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\Bundle.psm1" -Force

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
        $answer = (Read-Host ("$Label (" + ($Choices -join '/') + ") [$Default]")).Trim()
        if (!$answer) { return $Default }
        if ($answer -in $Choices) { return $Choices.Where({ $_ -eq $answer })[0] }
        Write-Host 'Enter one of the listed choices.'
    } while ($true)
}

# The browsers that get the GlazeLauncher extension, offering only installed ones (none: no question).
function Read-BrowserExtensionChoice([string[]] $InstalledBrowsers) {
    $installed = @($InstalledBrowsers | Where-Object { $_ })
    if ($installed.Count -eq 0) { return }
    $choices = @($installed | ForEach-Object { $_.ToLowerInvariant() })
    if ($installed.Count -gt 1) { $choices += 'both' }
    $choices += 'no'
    $answer = Read-SetupChoice 'Enable the GlazeLauncher browser extension (all open tabs and tab pictures in the launcher)' $choices 'no'
    if ($answer -eq 'no') { return }
    if ($answer -eq 'both') { return $installed }
    return $installed | Where-Object { $_ -eq $answer }
}

function Get-SetupOptions([switch] $Defaults, [string[]] $InstalledBrowsers = @()) {
    $options = [ordered]@{
        zebar = $true; index = $false; clipboard = $false; browserTabs = $true
        autostart = $true; barStyle = 'graph'; barHeight = 38; browserExtension = @()
    }
    if (!$Defaults) {
        Write-Host 'Glaze desktop setup'
        $options.zebar = (Read-SetupChoice 'Enable the Zebar status bar' @('yes', 'no') 'yes') -eq 'yes'
        if ($options.zebar) {
            $options.barStyle = Read-SetupChoice 'Bar metric style' @('graph', 'compact') 'graph'
            do {
                $height = (Read-Host 'Bar height in pixels (34-52) [38]').Trim()
                if (!$height) { $height = '38' }
            } until ($height -match '^(3[4-9]|4[0-9]|5[0-2])$')
            $options.barHeight = [int] $height
        }
        $options.index = (Read-SetupChoice 'Index files on the Windows system drive' @('yes', 'no') 'no') -eq 'yes'
        $options.clipboard = (Read-SetupChoice 'Enable clipboard history (kept on this PC, up to 1 GB)' @('yes', 'no') 'no') -eq 'yes'
        $options.browserTabs = (Read-SetupChoice 'Show local browser tabs in launcher search' @('yes', 'no') 'yes') -eq 'yes'
        $options.browserExtension = @(Read-BrowserExtensionChoice $InstalledBrowsers)
        $options.autostart = (Read-SetupChoice 'Start GlazeWM when you sign in' @('yes', 'no') 'yes') -eq 'yes'
    }
    return [pscustomobject] $options
}

function Get-GlazeConfig($Options, [string] $ZebarPath) {
    $startup = @()
    if ($Options.zebar) {
        $startup += "    - 'shell-exec " + $ZebarPath.Replace('\', '/').Replace("'", "''") + "'"
    }
    $startup += "    - 'shell-exec %USERPROFILE%/.glzr/launcher/GlazeSupervisor.exe'"
    $shutdown = if ($Options.zebar) { "['shell-exec --hide-window taskkill /IM zebar.exe /F']" } else { '[]' }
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
    $template = Get-Content -LiteralPath "$PSScriptRoot\glazewm.yaml" -Raw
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

function Update-GlazeIgnoreRules([string] $Path, [string] $Destination) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $offset = if ($bom) { 3 } else { 0 }
    try {
        $text = [Text.UTF8Encoding]::new($false, $true).GetString($bytes, $offset, $bytes.Length - $offset)
    } catch {
        return [pscustomobject] @{ Text = $null; Added = @(); Warning = 'The GlazeWM config is not UTF-8 text.' }
    }
    $result = Add-GlazeIgnoreRules $text
    if ($Destination -and $result.Added.Count) {
        [IO.File]::WriteAllText($Destination, $result.Text, [Text.UTF8Encoding]::new($bom))
    }
    return $result
}

function Get-SetupIdentityDecision($User, [object[]] $DesktopOwners, [bool] $IsAdmin, [bool] $UacEnabled) {
    # $User and each desktop owner have Sid and Name. The owners are the accounts running Explorer in setup's session.
    $owners = @($DesktopOwners | Where-Object { $_ -and $_.Sid })
    if ($owners.Count -and !($owners | Where-Object { $_.Sid -eq $User.Sid })) {
        $desktop = ($owners | ForEach-Object { $_.Name } | Select-Object -Unique) -join ', '
        return [pscustomobject] @{ Allowed = $false; Warning = $null; Error =
            "Setup runs as $($User.Name), but this desktop belongs to $desktop. Setup installs into the profile of the " +
            "account that runs it. Run Install.cmd as $desktop (administrator rights are fine)." }
    }
    $warning = if ($IsAdmin -and $UacEnabled) {
        'Setup runs as administrator, so GlazeWM, Zebar and the launcher start with administrator rights until you sign ' +
        'out and back in. Run Install.cmd without "Run as administrator" to avoid this.'
    }
    return [pscustomobject] @{ Allowed = $true; Warning = $warning; Error = $null }
}

# ---- browser extension (Edge and Chrome) ----

$script:BrowserExtensionId = 'dbefjjpmfkaeoiojfjhlkgnhanbaijke'
$script:BrowserHostName = 'com.glazelauncher.browser'
$script:BrowserKeys = [ordered]@{
    Edge = @{ Exe = 'msedge.exe'; Hosts = 'Microsoft\Edge\NativeMessagingHosts'; Policies = 'Policies\Microsoft\Edge'; Page = 'edge://extensions' }
    Chrome = @{ Exe = 'chrome.exe'; Hosts = 'Google\Chrome\NativeMessagingHosts'; Policies = 'Policies\Google\Chrome'; Page = 'chrome://extensions' }
}

function Get-BrowserExtensionId { $script:BrowserExtensionId }

# The browsers setup knows, in the wizard's order.
function Get-SupportedBrowsers { @($script:BrowserKeys.Keys) }

# The installed browsers: an App Paths entry (the user's or the machine's) whose exe exists.
function Get-InstalledBrowsers([string[]] $SoftwareRoots = @('HKCU:\Software', 'HKLM:\SOFTWARE')) {
    foreach ($browser in $script:BrowserKeys.Keys) {
        foreach ($root in $SoftwareRoots) {
            $key = Join-Path $root "Microsoft\Windows\CurrentVersion\App Paths\$($script:BrowserKeys[$browser].Exe)"
            $exe = Get-ItemPropertyValue -LiteralPath $key -Name '(default)' -ErrorAction SilentlyContinue
            if ($exe -and (Test-Path -LiteralPath ([string] $exe).Trim('"') -PathType Leaf)) { $browser; break }
        }
    }
}

# A browser's policies as one table (name → value; list policies, which are subkeys with numbered values, as arrays). The
# first root that sets a policy wins, as machine policy wins over user policy in the browsers.
function Read-BrowserPolicy([string] $Browser, [string[]] $SoftwareRoots = @('HKLM:\SOFTWARE', 'HKCU:\Software')) {
    $policy = @{}
    foreach ($root in $SoftwareRoots) {
        $key = Join-Path $root $script:BrowserKeys[$Browser].Policies
        if (!(Test-Path -LiteralPath $key)) { continue }
        $item = Get-Item -LiteralPath $key
        foreach ($name in $item.GetValueNames()) { if ($name -and !$policy.ContainsKey($name)) { $policy[$name] = $item.GetValue($name) } }
        foreach ($sub in Get-ChildItem -LiteralPath $key) {
            if ($policy.ContainsKey($sub.PSChildName)) { continue }
            $policy[$sub.PSChildName] = @($sub.GetValueNames() | Sort-Object { $_ -as [int] } | ForEach-Object { [string] $sub.GetValue($_) })
        }
    }
    return $policy
}

# What a browser's policies block for the extension (pure). Each field is a reason, or null when nothing blocks it:
# Extension (the extension in any form), Unpacked (loading it unpacked in developer mode), Host (the native messaging
# host at all) and UserHost (a host registered per user).
function Get-BrowserPolicyBlocks([hashtable] $Policy) {
    $id = $script:BrowserExtensionId
    $result = [ordered]@{ Extension = $null; Unpacked = $null; Host = $null; UserHost = $null }
    $list = { param($name) if ($Policy.ContainsKey($name)) { @($Policy[$name] | ForEach-Object { ([string] $_).Trim() }) } else { @() } }

    if ($Policy.ContainsKey('ExtensionSettings') -and $Policy['ExtensionSettings']) {
        try { $settings = ConvertFrom-Json -InputObject ([string] $Policy['ExtensionSettings']) } catch { $settings = $null }
        if ($settings) {
            $own = $settings.PSObject.Properties[$id]
            $all = $settings.PSObject.Properties['*']
            if ($own -and $own.Value.PSObject.Properties['installation_mode'] -and $own.Value.installation_mode -in @('blocked', 'removed')) {
                $result.Extension = "ExtensionSettings blocks this extension ($($own.Value.installation_mode))"
            } elseif (!$own -and $all -and $all.Value.PSObject.Properties['installation_mode'] -and $all.Value.installation_mode -eq 'blocked') {
                $result.Unpacked = 'ExtensionSettings blocks extensions not listed by the organization'
            }
            if ($all -and $all.Value.PSObject.Properties['allowed_types'] -and @($all.Value.allowed_types) -notcontains 'extension') {
                $result.Extension = 'ExtensionSettings allows no extensions of this type'
            }
        }
    }
    $allowedTypes = @(& $list 'ExtensionAllowedTypes')
    if ($allowedTypes.Count -and $allowedTypes -notcontains 'extension') { $result.Extension = 'ExtensionAllowedTypes allows no extensions' }
    $blocklist = @(& $list 'ExtensionInstallBlocklist')
    $allowlist = @(& $list 'ExtensionInstallAllowlist')
    if (($blocklist -contains '*' -or $blocklist -contains $id) -and $allowlist -notcontains $id -and !$result.Unpacked) {
        $result.Unpacked = 'ExtensionInstallBlocklist blocks it'
    }
    if ($Policy.ContainsKey('ExtensionDeveloperModeSettings') -and [int] $Policy['ExtensionDeveloperModeSettings'] -eq 1) {
        $result.Unpacked = 'ExtensionDeveloperModeSettings turns developer mode off'
    } elseif (!$Policy.ContainsKey('ExtensionDeveloperModeSettings') -and $Policy.ContainsKey('DeveloperToolsAvailability') -and
        [int] $Policy['DeveloperToolsAvailability'] -eq 2) {
        $result.Unpacked = 'DeveloperToolsAvailability turns developer mode off'
    }
    $hostBlocklist = @(& $list 'NativeMessagingBlocklist')
    $hostAllowlist = @(& $list 'NativeMessagingAllowlist')
    if (($hostBlocklist -contains '*' -or $hostBlocklist -contains $script:BrowserHostName) -and $hostAllowlist -notcontains $script:BrowserHostName) {
        $result.Host = 'NativeMessagingBlocklist blocks the launcher host'
    }
    if ($Policy.ContainsKey('NativeMessagingUserLevelHosts') -and [int] $Policy['NativeMessagingUserLevelHosts'] -eq 0) {
        $result.UserHost = 'NativeMessagingUserLevelHosts allows only machine-wide hosts'
    }
    return [pscustomobject] $result
}

# Whether this PC is managed in a way that lets the browsers force-install an extension from outside their stores (pure):
# joined to an AD domain or Entra ID, or enrolled in MDM. HKLM policy alone isn't enough (the browsers ignore off-store
# force-installs on other PCs).
function Get-DeviceJoinDescription($Join) {
    $parts = @(
        if ($Join.Domain) { "joined to the domain $($Join.DomainName)" }
        if ($Join.Entra) { 'joined to Entra ID' }
        if ($Join.Mdm) { 'enrolled in MDM' }
    )
    if ($parts.Count -gt 1) { $parts = @(($parts[0..($parts.Count - 2)] -join ', ') + ' and ' + $parts[-1]) }
    if ($parts.Count) { 'This PC is ' + $parts[0] + '.' } else { 'This PC is not joined to a domain or Entra ID, nor enrolled in MDM.' }
}

# `dsregcmd /status` text → joined to Entra ID.
function Test-EntraJoined([string] $DsregStatus) { $DsregStatus -match '(?m)^\s*AzureAdJoined\s*:\s*YES\s*$' }

# How setup installs the extension in each selected, installed browser (pure). Mode: force (policy, from the CRX),
# unpacked (setup prepares it; the user loads it once), blocked, or skipped. HostScope: user (HKCU) or machine (HKLM).
function Get-BrowserExtensionPlan([string[]] $Selected, [string[]] $Installed, $Join, [bool] $IsAdmin, [hashtable] $Policies) {
    $managed = $Join.Domain -or $Join.Entra -or $Join.Mdm
    foreach ($browser in $script:BrowserKeys.Keys) {
        $plan = [ordered]@{ Browser = $browser; Installed = $Installed -contains $browser; Selected = $Selected -contains $browser
            Mode = 'skipped'; HostScope = $null; Reasons = @(); Notes = @() }
        if ($plan.Installed) {
            $blocks = Get-BrowserPolicyBlocks ($(if ($Policies -and $Policies.ContainsKey($browser)) { $Policies[$browser] } else { @{} }))
            if ($blocks.Extension) { $plan.Reasons += $blocks.Extension }
            if ($blocks.Host) { $plan.Reasons += $blocks.Host }
            $plan.HostScope = 'user'
            if ($blocks.UserHost) {
                if ($IsAdmin) { $plan.HostScope = 'machine'; $plan.Notes += "$($blocks.UserHost); the host is registered for the whole PC" }
                else { $plan.Reasons += "$($blocks.UserHost); run setup as administrator" }
            }
            if ($plan.Reasons.Count) { $plan.Mode = 'blocked' }
            elseif ($managed -and $IsAdmin) {
                $plan.Mode = 'force'
                if ($browser -eq 'Edge' -and !$Join.Domain) { $plan.Notes += 'Edge documents force-installing outside its store for AD-joined PCs only; check that it appears' }
            } elseif ($blocks.Unpacked) {
                $plan.Mode = 'blocked'
                $plan.Reasons += $blocks.Unpacked
                if ($managed) { $plan.Notes += 'run setup as administrator to force-install it through policy instead' }
            } else {
                $plan.Mode = 'unpacked'
                if ($managed) { $plan.Notes += 'run setup as administrator to force-install it instead' }
            }
            if (!$plan.Selected -and $plan.Mode -ne 'blocked') { $plan.Notes += 'not selected' }
        }
        [pscustomobject] $plan
    }
}

# One line per browser for -PlanOnly and the end of setup.
function Format-BrowserExtensionPlan($Plan) {
    foreach ($p in $Plan) {
        $what = if (!$p.Installed) { 'not installed' }
            elseif ($p.Mode -eq 'force') { 'force-install through policy (no steps for the user)' }
            elseif ($p.Mode -eq 'unpacked') { "load it once in $($script:BrowserKeys[$p.Browser].Page) (Developer mode, Load unpacked)" }
            elseif ($p.Mode -eq 'blocked') { 'blocked: ' + ($p.Reasons -join '; ') }
            else { $p.Mode }
        $notes = @($p.Notes)
        "  $($p.Browser): $what" + $(if ($notes.Count) { ' (' + ($notes -join '; ') + ')' } else { '' })
    }
}

# The native messaging host manifest: GlazeBrowserHost.exe relays the extension to the launcher. It names the host's copy in
# its own folder (Copy-BrowserHost), never the launcher's folder, which a running host would lock.
function Get-BrowserHostManifest([string] $HostExe) {
    [ordered]@{
        name = $script:BrowserHostName
        description = 'GlazeLauncher: relays the browser extension to the launcher'
        path = $HostExe
        type = 'stdio'
        allowed_origins = @("chrome-extension://$($script:BrowserExtensionId)/")
    }
}

function ConvertTo-FileUrl([string] $Path) {
    $parts = @(([IO.Path]::GetFullPath($Path) -replace '\\', '/') -split '/' | ForEach-Object { [Uri]::EscapeDataString($_) -replace '%3A', ':' })
    'file:///' + ($parts -join '/')
}

# The update manifest the force-install policy points at (file:// URLs work offline).
function Get-BrowserUpdateManifest([string] $CrxPath, [string] $Version) {
    $codebase = [Security.SecurityElement]::Escape((ConvertTo-FileUrl $CrxPath))
    @"
<?xml version='1.0' encoding='UTF-8'?>
<gupdate xmlns='http://www.google.com/update2/response' protocol='2.0'>
  <app appid='$($script:BrowserExtensionId)'>
    <updatecheck codebase='$codebase' version='$Version' />
  </app>
</gupdate>
"@
}

# Copies the host deployed with the launcher to its own folder. A copy a browser is running can be renamed but not replaced:
# it's moved aside (deleted on a later run, or by the launcher) and the new one takes its name. The launcher does the same at
# each start (BrowserHost.cs).
function Copy-BrowserHost([string] $Source, [string] $Target) {
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Target))
    $staged = "$Target.new"
    Copy-Item -LiteralPath $Source -Destination $staged -Force
    try { Move-Item -LiteralPath $staged -Destination $Target -Force -ErrorAction Stop }
    catch {
        Move-Item -LiteralPath $Target -Destination "$Target.old-$(Get-Date -Format 'yyyyMMdd-HHmmss')" -Force -ErrorAction Stop
        Move-Item -LiteralPath $staged -Destination $Target -ErrorAction Stop
    }
    Get-ChildItem -LiteralPath ([IO.Path]::GetDirectoryName($Target)) -Filter "$([IO.Path]::GetFileName($Target)).old-*" | ForEach-Object {
        try { Remove-Item -LiteralPath $_.FullName -ErrorAction Stop } catch { }
    }
}

# Registers the host for a browser under a Software root (HKCU:\Software, HKLM:\SOFTWARE, or a test key).
function Set-BrowserHostKey([string] $SoftwareRoot, [string] $Browser, [string] $ManifestPath) {
    $key = Join-Path $SoftwareRoot "$($script:BrowserKeys[$Browser].Hosts)\$($script:BrowserHostName)"
    $null = New-Item -Path $key -Force
    Set-Item -LiteralPath $key -Value $ManifestPath
}

function Remove-BrowserHostKey([string] $SoftwareRoot, [string] $Browser) {
    $key = Join-Path $SoftwareRoot "$($script:BrowserKeys[$Browser].Hosts)\$($script:BrowserHostName)"
    if (Test-Path -LiteralPath $key) { Remove-Item -LiteralPath $key; return $true }
    return $false
}

# Adds or updates this extension's ExtensionInstallForcelist entry ("<id>;<update URL>") under a Software root's policies,
# keeping every other entry (an organization's included).
function Set-BrowserForceInstall([string] $SoftwareRoot, [string] $Browser, [string] $UpdateUrl) {
    $key = Join-Path $SoftwareRoot "$($script:BrowserKeys[$Browser].Policies)\ExtensionInstallForcelist"
    if (!(Test-Path -LiteralPath $key)) { $null = New-Item -Path $key -Force }
    $item = Get-Item -LiteralPath $key
    $entry = "$($script:BrowserExtensionId);$UpdateUrl"
    $name = $item.GetValueNames() | Where-Object { ([string] $item.GetValue($_)).StartsWith("$($script:BrowserExtensionId);") } | Select-Object -First 1
    if (!$name) {
        $used = @($item.GetValueNames() | ForEach-Object { $_ -as [int] } | Where-Object { $_ })
        $next = 1
        while ($used -contains $next) { $next++ }
        $name = [string] $next
    }
    $null = New-ItemProperty -LiteralPath $key -Name $name -Value $entry -PropertyType String -Force
}

# Removes this extension's ExtensionInstallForcelist entries; true when there were any.
function Remove-BrowserForceInstall([string] $SoftwareRoot, [string] $Browser) {
    $key = Join-Path $SoftwareRoot "$($script:BrowserKeys[$Browser].Policies)\ExtensionInstallForcelist"
    if (!(Test-Path -LiteralPath $key)) { return $false }
    $item = Get-Item -LiteralPath $key
    $ours = @($item.GetValueNames() | Where-Object { ([string] $item.GetValue($_)).StartsWith("$($script:BrowserExtensionId);") })
    foreach ($name in $ours) { Remove-ItemProperty -LiteralPath $key -Name $name }
    return $ours.Count -gt 0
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
    $manifest = Get-Content -LiteralPath $Source -Raw | ConvertFrom-Json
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
    foreach ($widget in $Manifest.widgets) {
        if ($widget.htmlPath -notmatch '^\./dist/([\w-]+\.html)$' -or
            !(Test-Path -LiteralPath (Join-Path $Dist $Matches[1]) -PathType Leaf)) {
            throw "Widget '$($widget.name)' has no matching HTML in the update. Include its zpack template."
        }
    }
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
    if ($item.PSIsContainer) { [IO.Directory]::Move($from, $to) }
    else { [IO.File]::Move($from, $to) }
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
            } catch { Write-Warning "Restore failed for '$($change.Destination)'. Backup '$($change.Backup)'. $_" }
        }
        throw $failure
    }
}

Export-ModuleMember -Function Get-SetupOptions, Get-GlazeConfig, Add-GlazeIgnoreRules, Update-GlazeIgnoreRules, Get-SetupIdentityDecision, Get-LauncherPreferences, Get-BarPreferences, Get-WindowsExplorer, Get-InstalledWidgetManifest, Set-WidgetExplorerPath, Assert-WidgetEntries, New-ChangeStage, Invoke-SetupSwap, Copy-BrowserHost, Start-SetupAppDetached,
    Get-BrowserExtensionId, Get-SupportedBrowsers, Get-InstalledBrowsers, Read-BrowserPolicy, Get-BrowserPolicyBlocks, Get-DeviceJoinDescription, Test-EntraJoined,
    Get-BrowserExtensionPlan, Format-BrowserExtensionPlan, Get-BrowserHostManifest, ConvertTo-FileUrl, Get-BrowserUpdateManifest,
    Set-BrowserHostKey, Remove-BrowserHostKey, Set-BrowserForceInstall, Remove-BrowserForceInstall
