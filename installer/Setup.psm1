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

function Get-SetupOptions([switch] $Defaults) {
    $options = [ordered]@{
        zebar = $true; index = $false; clipboard = $false; browserTabs = $true
        autostart = $true; barStyle = 'graph'; barHeight = 38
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
        $options.clipboard = (Read-SetupChoice 'Enable clipboard history for this session' @('yes', 'no') 'no') -eq 'yes'
        $options.browserTabs = (Read-SetupChoice 'Show local browser tabs in launcher search' @('yes', 'no') 'yes') -eq 'yes'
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

function Get-LauncherPreferences($Options) {
    @{
        version = 1; hotkey = 'Alt+Space'; glazeSignalMode = 'glazelauncher-open'
        fileIndex = @{ autoStart = $Options.index }
        search = @{ providers = @{ files = $Options.index; tabs = $Options.browserTabs; clipboard = $Options.clipboard } }
        clipboard = @{ persist = $false }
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

Export-ModuleMember -Function Get-SetupOptions, Get-GlazeConfig, Get-LauncherPreferences, Get-BarPreferences, Get-WindowsExplorer, Get-InstalledWidgetManifest, Set-WidgetExplorerPath, Assert-WidgetEntries, New-ChangeStage, Invoke-SetupSwap, Start-SetupAppDetached
