#requires -Version 5.1
# Installs, updates, reconfigures or removes the Glaze desktop (GlazeWM, the Zebar bar, GlazeLauncher, GlazeIndex and
# the launcher's plugins) for the account that runs it, from a local bundle. See README.md.
[CmdletBinding()]
param(
    [string] $BundleDirectory,
    [switch] $Defaults,
    [switch] $PlanOnly,
    [switch] $AllowClipboardLoss,
    [switch] $ReplaceGlazeConfig,
    # Asks the wizard's questions again on an installed PC, with the saved answers as defaults, and applies the changes.
    [switch] $Reconfigure,
    # The browsers that get the GlazeLauncher extension, overriding the wizard's or the saved choice: Edge, Chrome, both
    # (Edge,Chrome) or None (removes it).
    [string[]] $BrowserExtension,
    # Installs (Yes) or removes (No) the GlazeLauncher extension in VS Code, overriding the wizard's or the saved choice.
    [ValidateSet('Yes', 'No')] [string] $VsCodeExtension,
    # Seconds to wait for each app to start before setup restores the previous installation. An app that still runs at
    # the limit gets the same time again.
    [ValidateRange(10, 600)] [int] $StartupTimeout = 60,
    # Removes the installation (-Component picks parts: Startup, Browser, VsCode, Bar, Index; default All). User data
    # (settings, clipboard history, the file index) stays unless -RemoveUserData. -Force skips the confirmation.
    [switch] $Uninstall,
    [Alias('Component')] [string[]] $UninstallComponent = @('All'),
    [switch] $RemoveUserData,
    # With -Uninstall (All): also uninstalls the GlazeWM and Zebar apps.
    [switch] $RemoveVendorApps,
    [switch] $Force,
    # The same as -Uninstall -Component Browser -Force (the earlier switch, kept).
    [switch] $RemoveBrowserExtension
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\Bundle.psm1" -Force
Import-Module "$PSScriptRoot\Setup.psm1" -Force
Import-Module "$PSScriptRoot\Plugins.psm1" -Force

# ---- where things go ----

$sessionId = (Get-Process -Id $PID).SessionId
$glzr = Join-Path $env:USERPROFILE '.glzr'
$glazeConfig = Join-Path $glzr 'glazewm\config.yaml'
$launcherDir = Join-Path $glzr 'launcher'
$packDir = Join-Path $glzr 'zebar\cpu-activity'
$zebarSettings = Join-Path $glzr 'zebar\settings.json'
$launcherData = Join-Path $env:LOCALAPPDATA 'GlazeLauncher'
$launcherSettings = Join-Path $launcherData 'settings.json'
$indexDir = Join-Path $env:LOCALAPPDATA 'Programs\GlazeIndex'
$indexData = Join-Path $env:LOCALAPPDATA 'GlazeIndex'
$indexSettings = Join-Path $indexData 'settings.json'
$barPreferences = Join-Path $packDir 'settings.json'
$widgetManifestPath = Join-Path $packDir 'zpack.json'
$collectorExe = Join-Path $packDir 'zebar-cpu-collector.exe'
$launcherExe = Join-Path $launcherDir 'GlazeLauncher.exe'
$supervisorExe = Join-Path $launcherDir 'GlazeSupervisor.exe'
$launcherShortcut = Get-LauncherShortcutPath
$indexExe = Join-Path $indexDir 'GlazeIndex.exe'
$glazeExe = Join-Path $env:ProgramFiles 'glzr.io\GlazeWM\glazewm.exe'
$glazeCli = Join-Path $env:ProgramFiles 'glzr.io\GlazeWM\cli\glazewm.exe'
$zebarExe = Join-Path $env:ProgramFiles 'glzr.io\Zebar\zebar.exe'
$browserDir = Join-Path $launcherData 'browser'
$browserExtensionDir = Join-Path $browserDir 'extension'
$browserHostManifest = Join-Path $browserDir 'com.glazelauncher.browser.json'
# The browser keeps its native messaging host running, so the host runs from a copy of its own, not the launcher's folder.
$browserHostDir = Join-Path $launcherData 'browser-host'
$browserHostExe = Join-Path $browserHostDir 'GlazeBrowserHost.exe'
$deployedHost = Join-Path $launcherDir 'GlazeBrowserHost.exe'
$machineBrowserDir = Join-Path $env:ProgramData 'GlazeLauncher\browser'
$statePath = Join-Path $env:LOCALAPPDATA 'GlazeDesktop\installation.json'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$trustRepair = Join-Path $PSScriptRoot 'trust\Repair-GlazeTrust.ps1'

# ---- helpers ----

function Get-VendorVersion($Id) {
    switch ($Id) {
        'vcredist' {
            $value = Get-RegistryValue 'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64' 'Version'
            if ($value) { ([string] $value).TrimStart('v') -as [version] }
        }
        'webview2' {
            $client = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
            foreach ($key in @("HKLM:\SOFTWARE\WOW6432Node\$client", "HKCU:\SOFTWARE\$client")) {
                $value = Get-RegistryValue $key 'pv'
                if ($value -and $value -as [version]) { [version] $value }
            }
        }
        default {
            foreach ($product in Get-VendorProduct $Id) { $product.DisplayVersion -as [version] }
        }
    }
}

# Uninstall entries of GlazeWM or Zebar (Windows Installer products).
function Get-VendorProduct($Id) {
    $uninstall = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    foreach ($product in Get-ItemProperty -Path $uninstall -ErrorAction SilentlyContinue) {
        if ($product.PSObject.Properties['DisplayName'] -and $product.DisplayName -like "$Id*" -and
            $product.PSObject.Properties['DisplayVersion']) {
            $product
        }
    }
}

function Invoke-ElevatedInstaller([string] $Exe, [string] $Arguments, [string] $Name) {
    $process = Start-Process -FilePath $Exe -ArgumentList $Arguments -Verb RunAs -WindowStyle Hidden -PassThru
    try {
        # Wait for setup's result even if Windows Installer restarts an application afterward.
        $process.WaitForExit()
        $exitCode = $process.ExitCode
    } finally { $process.Dispose() }
    if ($exitCode -in @(1641, 3010)) { throw "$Name requires a reboot. Restart Windows and run the installer again." }
    if ($exitCode -ne 0) { throw "$Name installer returned exit code $exitCode." }
}

function Test-VendorCurrent($Component) {
    $id = $Component.id
    $installed = @(Get-VendorVersion $id | Sort-Object -Descending | Select-Object -First 1)
    $appPresent = switch ($id) {
        'glazewm' { Test-Path -LiteralPath $glazeCli -PathType Leaf }
        'zebar' { Test-Path -LiteralPath $zebarExe -PathType Leaf }
        default { $true }
    }
    return [bool] ($installed.Count -and $installed[0] -ge [version] $Component.version -and $appPresent)
}

function Install-VendorPackage($Component) {
    $id = $Component.id
    if (Test-VendorCurrent $Component) { return }
    $payload = Join-Path $bundleRoot "payload\$id"
    if ($id -in @('glazewm', 'zebar')) {
        $exe = Join-Path $env:SystemRoot 'System32\msiexec.exe'
        $arguments = '/i "' + (Join-Path $payload 'setup.msi') + '" /qn /norestart'
        if ($id -eq 'zebar') {
            # The pinned MSI otherwise tries to download WebView2 if its own registry search misses it.
            if (!(Get-VendorVersion 'webview2' | Where-Object { $_ -ge [version] $release.Components['webview2'].version })) {
                throw 'Install the bundled WebView2 runtime before installing Zebar.'
            }
            $arguments += ' WVRTINSTALLED=1'
        }
    } else {
        $exe = Join-Path $payload 'setup.exe'
        $arguments = if ($id -eq 'vcredist') { '/install /quiet /norestart' } else { '/silent /install' }
    }
    Write-Host "Installing $id $($Component.version) from the local bundle (Windows asks for administrator approval)."
    Invoke-ElevatedInstaller $exe $arguments $id
    if ($id -in @('vcredist', 'webview2') -and !(Get-VendorVersion $id | Where-Object { $_ -ge [version] $Component.version })) {
        throw "$id did not register the expected runtime version ($($Component.version))."
    }
}

function Test-SetupAdmin {
    [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
}

# Per-user files and the startup entry go to the account that runs setup, so it must own this desktop.
function Assert-SetupIdentity {
    $current = [Security.Principal.WindowsIdentity]::GetCurrent()
    $uacValue = Get-RegistryValue 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' 'EnableLUA'
    $owners = @(
        foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'explorer.exe' AND SessionId = $sessionId" -ErrorAction SilentlyContinue)) {
            $owner = Invoke-CimMethod -InputObject $process -MethodName GetOwnerSid -ErrorAction SilentlyContinue
            if ($owner -and $owner.ReturnValue -eq 0 -and $owner.Sid) {
                $name = try { ([Security.Principal.SecurityIdentifier] $owner.Sid).Translate([Security.Principal.NTAccount]).Value } catch { $owner.Sid }
                [pscustomobject] @{ Sid = $owner.Sid; Name = $name }
            }
        }
    )
    $decision = Get-SetupIdentityDecision ([pscustomobject] @{ Sid = $current.User.Value; Name = $current.Name }) $owners `
        (Test-SetupAdmin) ($null -eq $uacValue -or [int] $uacValue -ne 0)
    if (!$decision.Allowed) { throw $decision.Error }
    if ($decision.Warning) { Write-Warning $decision.Warning }
    return $decision.Warning
}

function Get-BrowserSetupContext {
    # How this PC is managed (off-store force-installs need a domain, Entra ID or MDM), the rights setup has, the installed
    # browsers and their policies. Read-only.
    $system = Get-CimInstance Win32_ComputerSystem -ErrorAction SilentlyContinue
    $dsregcmd = Join-Path $env:SystemRoot 'System32\dsregcmd.exe'
    $dsreg = if (Test-Path -LiteralPath $dsregcmd) { try { (& $dsregcmd /status 2>$null) -join "`n" } catch { '' } } else { '' }
    $mdm = @(Get-ChildItem -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Enrollments' -ErrorAction SilentlyContinue | ForEach-Object {
        $p = Get-ItemProperty -LiteralPath $_.PSPath -ErrorAction SilentlyContinue
        if ($p -and $p.PSObject.Properties['ProviderID'] -and $p.ProviderID -eq 'MS DM Server' -and
            $p.PSObject.Properties['EnrollmentState'] -and $p.EnrollmentState -eq 1) { $p }
    }).Count -gt 0
    $join = [pscustomobject] @{
        Domain = [bool] ($system -and $system.PartOfDomain); DomainName = $(if ($system) { $system.Domain } else { '' })
        Entra = [bool] (Test-EntraJoined $dsreg); Mdm = $mdm
    }
    $policies = @{}
    foreach ($browser in Get-SupportedBrowsers) { $policies[$browser] = Read-BrowserPolicy $browser }
    [pscustomobject] @{ Join = $join; IsAdmin = (Test-SetupAdmin); Installed = @(Get-InstalledBrowsers); Policies = $policies }
}

function Write-BrowserContext($Context, $Plan) {
    $rights = if ($Context.IsAdmin) { 'as administrator' } else { 'without administrator rights' }
    Write-Host 'Browser extension:'
    Write-Host ('  ' + (Get-DeviceJoinDescription $Context.Join) + " Setup runs $rights.")
    Format-BrowserExtensionPlan $Plan | ForEach-Object { Write-Host $_ }
}

# Removes the extension's host registration and setup's force-install entries for these browsers. Returns what it
# removed; what needs administrator rights is reported as left.
function Remove-BrowserRegistration($Context, [string[]] $Browsers) {
    $removed = @()
    $left = @()
    foreach ($b in $Browsers) {
        if (Remove-BrowserHostKey 'HKCU:\Software' $b) { $removed += "the $b host key" }
        if ($Context.IsAdmin) {
            if (Remove-BrowserHostKey 'HKLM:\SOFTWARE' $b) { $removed += "the machine-wide $b host key" }
            if (Remove-BrowserForceInstall 'HKLM:\SOFTWARE' $b) { $removed += "the $b force-install policy entry" }
        } else {
            $policy = Read-BrowserPolicy $b @('HKLM:\SOFTWARE')
            if ($policy.ContainsKey('ExtensionInstallForcelist') -and
                @($policy['ExtensionInstallForcelist'] | Where-Object { $_ -like "$(Get-BrowserExtensionId);*" }).Count) {
                $left += "the $b force-install policy entry"
            }
            if (Test-BrowserHostKey 'HKLM:\SOFTWARE' $b) { $left += "the machine-wide $b host key" }
        }
    }
    [pscustomobject] @{ Removed = $removed; Left = $left }
}

# Removes the extension completely: every browser's registration, then its files.
function Remove-BrowserExtensionSetup($Context) {
    $result = Remove-BrowserRegistration $Context @(Get-SupportedBrowsers)
    $removed = @($result.Removed)
    $left = @($result.Left)
    if (Test-Path -LiteralPath $machineBrowserDir) {
        if ($Context.IsAdmin) { Remove-Item -LiteralPath $machineBrowserDir -Recurse -Force; $removed += $machineBrowserDir }
        else { $left += $machineBrowserDir }
    }
    if (Test-Path -LiteralPath $browserDir) { Remove-Item -LiteralPath $browserDir -Recurse -Force; $removed += $browserDir }
    if (Test-Path -LiteralPath $browserHostDir) {
        try { Remove-Item -LiteralPath $browserHostDir -Recurse -Force -ErrorAction Stop; $removed += $browserHostDir }
        catch { Write-Warning "$browserHostDir is in use (a browser has the extension open); delete it after closing the browser." }
    }
    foreach ($item in $removed) { Write-Host "Removed $item." }
    if ($left.Count) { Write-Warning ('Run setup as administrator to remove ' + ($left -join ', ') + '.') }
    Write-Host 'Remove GlazeLauncher in edge://extensions or chrome://extensions where it was loaded unpacked; a force-installed copy goes by itself.'
}

function Get-AppProcess([string] $Path) {
    $name = [IO.Path]::GetFileNameWithoutExtension($Path)
    Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $sessionId -and $_.Path -eq $Path }
}

function Wait-Setup([scriptblock] $Condition, [string] $Description, [scriptblock] $Alive, [int] $Timeout = $StartupTimeout) {
    Wait-SetupCondition -Condition $Condition -Description $Description -TimeoutSeconds $Timeout -Alive $Alive
}

function Invoke-SetupCommand([string] $Path, [string] $Arguments, [int] $Timeout) {
    $process = Start-Process -FilePath $Path -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    try {
        $null = $process.Handle
        if (!$process.WaitForExit($Timeout)) {
            if (!$process.HasExited) { $process.Kill() }
            throw "Timed out running $([IO.Path]::GetFileName($Path)) $Arguments."
        }
        return $process.ExitCode
    } finally { $process.Dispose() }
}

function Test-Glaze {
    if (!(Test-Path -LiteralPath $glazeCli -PathType Leaf)) { return $false }
    try {
        return (Invoke-SetupCommand $glazeCli 'query app-metadata' 2000) -eq 0
    } catch { return $false }
}

function Confirm-LauncherStop([bool] $TurningOff) {
    if (!(Get-AppProcess $launcherExe)) { return $true }
    $warning = Get-ClipboardRestartWarning $launcherSettings $TurningOff
    if (!$warning) { return $true }
    Write-Warning $warning
    if ($PlanOnly -or $AllowClipboardLoss) { return $true }
    if ($Defaults -or $Force) { throw 'Setup stopped before changing anything. Use -AllowClipboardLoss to accept losing clipboard history.' }
    return "$(Read-Host 'Continue and risk losing clipboard history? [y/N]')".Trim() -in @('y', 'yes')
}

function Stop-Launcher {
    if ((Get-AppProcess $launcherExe) -or (Get-AppProcess $supervisorExe)) {
        $null = Invoke-SetupCommand $launcherExe '--quit' 5000
        Wait-Setup { !(Get-AppProcess $launcherExe) -and !(Get-AppProcess $supervisorExe) } 'the supervised launcher to exit' -Timeout 20
    }
}

function Stop-Index {
    if (Get-AppProcess $indexExe) {
        $null = & $indexExe --stop
        if ($LASTEXITCODE -ne 0) { throw 'GlazeIndex did not stop cleanly.' }
        Wait-Setup { !(Get-AppProcess $indexExe) } 'GlazeIndex to exit' -Timeout 20
    }
}

function Stop-Bar([switch] $Collector) {
    Get-AppProcess $zebarExe | Stop-Process -Force
    Wait-Setup { !(Get-AppProcess $zebarExe) } 'Zebar to exit' -Timeout 20
    if ($Collector) {
        Get-AppProcess $collectorExe | Stop-Process -Force
        Wait-Setup { !(Get-AppProcess $collectorExe) } 'the collector to exit' -Timeout 20
    }
}

function Stop-SetupApps {
    if ($restartGlaze -and (Test-Glaze)) {
        if ((Invoke-SetupCommand $glazeCli 'command wm-exit' 5000) -ne 0) { throw 'GlazeWM did not accept a clean exit.' }
        Wait-Setup { !(Get-AppProcess $glazeExe) } 'GlazeWM to exit' -Timeout 20
    }
    if ($updateLauncher -or $restartLauncher) { Stop-Launcher }
    if ($updateIndex -or $stopIndex) { Stop-Index }
    if ($restartBar -or $stopBar) { Stop-Bar -Collector:($updateCollector -or $stopBar) }
}

function Start-SetupApps {
    if ($isFull -and !(Test-Glaze)) {
        if (!(Get-AppProcess $glazeExe)) {
            Write-Host 'Starting GlazeWM.'
            # UIAccess requires the shell to launch GlazeWM.
            Start-Process -FilePath $glazeExe -WindowStyle Hidden
        }
        try {
            Wait-Setup { Test-Glaze } 'GlazeWM IPC' -Alive { [bool] (Get-AppProcess $glazeExe) }
        } catch {
            try {
                & (Join-Path $PSScriptRoot 'diagnostics\Check-GlazeDisplay.ps1')
            } catch {
                Write-Warning "Could not check the Windows display devices. $_"
            }
            Write-Warning ('GlazeWM error log: ' + (Join-Path $glzr 'glazewm\errors.log'))
            throw
        }
    }
    if ($reloadGlaze -and (Test-Glaze)) {
        Write-Host 'Reloading the GlazeWM config.'
        if ((Invoke-SetupCommand $glazeCli 'command wm-reload-config' 5000) -ne 0) { throw 'GlazeWM did not reload its config.' }
    }
    if ($updateLauncher -or $restartLauncher) {
        if (!(Get-AppProcess $supervisorExe)) {
            Write-Host 'Starting GlazeSupervisor.'
            $null = Start-SetupAppDetached $supervisorExe
        }
        Wait-Setup { Get-AppProcess $launcherExe } 'GlazeLauncher to start' -Alive { [bool] (Get-AppProcess $supervisorExe) }
    }
    if ($restartBar) {
        if (!(Get-AppProcess $zebarExe)) {
            Write-Host 'Starting Zebar.'
            $null = Start-SetupAppDetached $zebarExe
        }
        Wait-Setup {
            if (!(Get-AppProcess $zebarExe) -or !(Get-AppProcess $collectorExe)) { return $false }
            try {
                $response = Invoke-RestMethod -Uri 'http://127.0.0.1:6128/settings' -Method Post -Headers @{
                    Origin = 'http://127.0.0.1:6124'
                } -TimeoutSec 2 -UseBasicParsing
                return $null -ne $response.settings
            } catch { return $false }
        } 'Zebar and its collector' -Alive { [bool] (Get-AppProcess $zebarExe) }
    }
    if ($startIndex) {
        if (!(Get-AppProcess $indexExe)) {
            $null = & $indexExe --user
            if ($LASTEXITCODE -ne 0) { throw 'GlazeIndex could not start.' }
        }
        Wait-Setup { Get-AppProcess $indexExe } 'GlazeIndex to start'
        if ($enableSystemDrive) {
            $reply = & $indexExe --enable $env:SystemDrive | ConvertFrom-Json
            if ($LASTEXITCODE -ne 0 -or $reply.ok -ne $true) { throw "Could not enable indexing on $env:SystemDrive." }
        }
    }
}

function Set-StartupEntry([bool] $Enabled) {
    if ($Enabled) {
        if (!(Test-Path -LiteralPath $runKey)) { $null = New-Item -Path $runKey }
        $null = New-ItemProperty -Path $runKey -Name 'GlazeDesktop' -Value ('"' + $glazeExe + '"') -PropertyType String -Force
    } elseif (Get-RegistryValue $runKey 'GlazeDesktop') {
        Remove-ItemProperty -LiteralPath $runKey -Name 'GlazeDesktop'
        return $true
    }
    return $false
}

function Read-SetupState {
    if (!(Test-Path -LiteralPath $statePath)) { return $null }
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if ($state.format -ne 1) { throw 'This installer does not recognize the existing setup state.' }
    $null = Complete-SetupOptions $state.options
    return $state
}

function Get-ShortCommit($Source) {
    if (!$Source -or !$Source.PSObject.Properties['commit']) { return 'unknown' }
    $text = ([string] $Source.commit).Substring(0, [Math]::Min(7, ([string] $Source.commit).Length))
    if ($Source.PSObject.Properties['dirty'] -and $Source.dirty) { "$text (with uncommitted changes)" } else { $text }
}

# ---- uninstall ----

function Invoke-Uninstall {
    $parts = Resolve-UninstallComponents $UninstallComponent
    $all = 'Launcher' -in $parts
    $state = Read-SetupState
    $paths = @{
        BrowserDir = $browserDir; BrowserHostDir = $browserHostDir; PackDir = $packDir; IndexDir = $indexDir; IndexData = $indexData
        LauncherDir = $launcherDir; LauncherData = $launcherData; StartMenuShortcut = $launcherShortcut
    }
    $targets = Get-UninstallTargets $parts $paths ([bool] $RemoveUserData)
    $context = if ('Browser' -in $parts) { Get-BrowserSetupContext } else { $null }
    $vsCode = if ('VsCode' -in $parts) { Find-VsCode } else { $null }
    $runId = [guid]::NewGuid().ToString('N').Substring(0, 6) + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss')

    $verb = if ($PlanOnly) { 'would' } else { 'will' }
    Write-Host "Setup $verb remove ($($parts -join ', ')):"
    if ('Startup' -in $parts) { Write-Host '  - the sign-in entry that starts GlazeWM' }
    if ('Browser' -in $parts) {
        Write-Host ('  - the browser extension''s host registration (HKCU' + $(if ($context.IsAdmin) { ', HKLM and setup''s force-install policy entries' } else { '' }) + ')')
    }
    if ('VsCode' -in $parts) {
        Write-Host ('  - the GlazeLauncher extension in VS Code' + $(if (!$vsCode) { ' (VS Code not found: nothing to do)' } else { '' }))
    }
    if ('Bar' -in $parts) {
        Write-Host '  - the bar from Zebar''s startup list and its start and stop commands from the GlazeWM config (backed up)'
    }
    foreach ($path in $targets.Remove) { if (Test-Path -LiteralPath $path) { Write-Host "  - $path" } }
    if ($all) {
        if (Test-Path -LiteralPath $glazeConfig) { Write-Host "  - the GlazeWM config (moved to config.yaml.before-uninstall-$runId; GlazeWM writes its default config at its next start)" }
        Write-Host "  - setup's record of the installation ($statePath)"
        if ($RemoveVendorApps) { Write-Host '  - the GlazeWM and Zebar apps (Windows asks for administrator approval)' }
    }
    $kept = @($targets.Keep | Where-Object { Test-Path -LiteralPath $_ })
    if ($kept.Count) {
        Write-Host 'User data stays (add -RemoveUserData to remove it too):'
        foreach ($path in $kept) { Write-Host "  - $path" }
    }
    if ($all -and !(Confirm-LauncherStop $false)) { Write-Host 'Nothing was removed.'; return }
    if ($PlanOnly) { return }

    $null = Assert-SetupIdentity
    if (!$Force) {
        if ("$(Read-Host 'Remove these? [y/N]')".Trim() -notin @('y', 'yes')) { Write-Host 'Nothing was removed.'; return }
    }

    $failures = [Collections.Generic.List[string]]::new()
    $step = {
        param([string] $Name, [scriptblock] $Action)
        try { & $Action } catch { $failures.Add("${Name}: $($_.Exception.Message)"); Write-Warning "${Name}: $($_.Exception.Message)" }
    }
    if ($all -and $RemoveVendorApps -and (Test-Glaze)) {
        & $step 'Stopping GlazeWM' {
            $null = Invoke-SetupCommand $glazeCli 'command wm-exit' 5000
            Wait-Setup { !(Get-AppProcess $glazeExe) } 'GlazeWM to exit' -Timeout 20
        }
    }
    if ($all) { & $step 'Stopping the launcher' { Stop-Launcher } }
    if ('Index' -in $parts) { & $step 'Stopping GlazeIndex' { Stop-Index } }
    if ('Bar' -in $parts) { & $step 'Stopping Zebar' { Stop-Bar -Collector } }

    if ('Startup' -in $parts) {
        & $step 'The sign-in entry' { if (Set-StartupEntry $false) { Write-Host 'Removed the sign-in entry.' } }
    }
    if ('Browser' -in $parts) { & $step 'The browser extension' { Remove-BrowserExtensionSetup $context } }
    if ('VsCode' -in $parts -and $vsCode) {
        & $step 'The VS Code extension' {
            $result = Invoke-VsCodeCli $vsCode.Cli @('--uninstall-extension', (Get-VsCodeExtensionId))
            if ($result.ExitCode -eq 0) { Write-Host 'Removed the GlazeLauncher extension from VS Code.' }
            elseif ($result.Output -match 'not installed') { Write-Host 'The GlazeLauncher extension was not installed in VS Code.' }
            else { throw "VS Code reported: $($result.Output)" }
        }
    }
    if ('Bar' -in $parts) {
        if (!$all -and (Test-Path -LiteralPath $glazeConfig)) {
            & $step 'The GlazeWM config' {
                $plan = Update-GlazeConfig $glazeConfig '' $false $zebarExe -SkipIgnoreRules
                foreach ($warning in $plan.ZebarWarnings) { Write-Warning "GlazeWM config: $warning" }
                if ($plan.ZebarChanged) {
                    Copy-Item -LiteralPath $glazeConfig -Destination "$glazeConfig.before-uninstall-$runId"
                    $null = Update-GlazeConfig "$glazeConfig.before-uninstall-$runId" $glazeConfig $false $zebarExe -SkipIgnoreRules
                    Write-Host "Removed Zebar from the GlazeWM config (backup: config.yaml.before-uninstall-$runId)."
                    if (Test-Glaze) { $null = Invoke-SetupCommand $glazeCli 'command wm-reload-config' 5000 }
                }
            }
        }
        if (Test-Path -LiteralPath $zebarSettings) {
            & $step 'Zebar''s startup list' {
                Copy-Item -LiteralPath $zebarSettings -Destination "$zebarSettings.before-uninstall-$runId"
                Write-SetupJson $zebarSettings (Set-ZebarStartupConfig (Get-Content -LiteralPath $zebarSettings -Raw | ConvertFrom-Json) $false)
            }
        }
    }
    foreach ($path in $targets.Remove) {
        if (Test-Path -LiteralPath $path) {
            & $step "Removing $path" { Remove-Item -LiteralPath $path -Recurse -Force; Write-Host "Removed $path." }
        }
    }
    if ($all) {
        if (Test-Path -LiteralPath $glazeConfig) {
            & $step 'The GlazeWM config' {
                Move-Item -LiteralPath $glazeConfig -Destination "$glazeConfig.before-uninstall-$runId"
                Write-Host "Moved the GlazeWM config to config.yaml.before-uninstall-$runId."
            }
        }
        if ($RemoveVendorApps) {
            foreach ($id in @('zebar', 'glazewm')) {
                foreach ($product in @(Get-VendorProduct $id)) {
                    & $step "Uninstalling $($product.DisplayName)" {
                        $code = $product.PSChildName
                        if ($code -notmatch '^\{[0-9A-Fa-f-]{36}\}$') { throw 'Not a Windows Installer product; remove it in Settings > Apps.' }
                        Invoke-ElevatedInstaller (Join-Path $env:SystemRoot 'System32\msiexec.exe') "/x $code /qn /norestart" $product.DisplayName
                        Write-Host "Uninstalled $($product.DisplayName)."
                    }
                }
            }
        }
        foreach ($path in @($statePath, "$statePath.lock")) {
            if (Test-Path -LiteralPath $path) { & $step 'Setup''s record' { Remove-Item -LiteralPath $path -Force } }
        }
    } elseif ($state) {
        & $step 'Setup''s record' {
            $options = $state.options
            if ('Startup' -in $parts) { $options.autostart = $false }
            if ('Browser' -in $parts) { $options.browserExtension = @() }
            if ('VsCode' -in $parts) { $options.vscodeExtension = $false }
            if ('Bar' -in $parts) { $options.zebar = $false }
            if ('Index' -in $parts) { $options.index = $false; $options.indexInstalled = $false }
            $gone = @{ Browser = @('browser'); VsCode = @('vscode'); Bar = @('widgets', 'collector'); Index = @('index') }
            foreach ($part in $parts) {
                if (!$gone.ContainsKey($part)) { continue }
                foreach ($id in $gone[$part]) { if ($state.versions.PSObject.Properties[$id]) { $state.versions.PSObject.Properties.Remove($id) } }
            }
            Write-SetupJson $statePath $state
        }
    }
    if ($failures.Count) { throw ('Uninstall finished with errors: ' + ($failures -join '; ')) }
    if ($all -and !$RemoveVendorApps -and (Get-AppProcess $glazeExe)) {
        Write-Host 'GlazeWM keeps running until you sign out or press Alt+Shift+E; it starts with its default config next time.'
    }
    Write-Host 'Uninstall finished.'
}

if ($RemoveBrowserExtension) { $Uninstall = $true; $UninstallComponent = @('Browser'); $Force = $true }
if ($Uninstall) {
    Invoke-Uninstall
    return
}

# ---- install, update or reconfigure: what to do ----

if ([Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE') -ne 'AMD64' -or
    [Environment]::OSVersion.Version.Build -lt 17763) {
    throw 'The offline installer requires x64 Windows 10 build 17763 (1809) or later.'
}
if (!$BundleDirectory) { $BundleDirectory = Join-Path $PSScriptRoot 'Bundle' }
$bundleRoot = (Get-Item -LiteralPath $BundleDirectory).FullName
$release = Read-SetupBundle $bundleRoot
$isFull = $release.Manifest.kind -eq 'full'
$state = Read-SetupState
$first = $null -eq $state

if (!$isFull -and $ReplaceGlazeConfig) { throw 'Replacing the GlazeWM config requires a full bundle.' }
if (!$PlanOnly -and (!$isFull -and $first)) { throw 'Install a full bundle before applying a component update.' }
if ($Reconfigure -and $first) { throw 'Nothing is installed yet. Run Install.cmd without -Reconfigure.' }
$identityWarning = $null
if (!$PlanOnly) {
    $identityWarning = Assert-SetupIdentity
    # Files from a downloaded ZIP carry the internet zone mark; Windows then warns before starting the programs.
    Get-ChildItem -LiteralPath $PSScriptRoot, $bundleRoot -Recurse -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
}
if (!$PlanOnly -and $env:GLAZEWM_CONFIG_PATH -and
    [IO.Path]::GetFullPath($env:GLAZEWM_CONFIG_PATH) -ne $glazeConfig) {
    throw 'GLAZEWM_CONFIG_PATH points to a custom file. Run setup with the default GlazeWM config path.'
}
if (!$PlanOnly -and ($first -or $ReplaceGlazeConfig) -and
    (Test-Path -LiteralPath $glazeConfig) -and !$ReplaceGlazeConfig) {
    throw "A GlazeWM config already exists at '$glazeConfig'. To install the generated config with a backup, pass -ReplaceGlazeConfig."
}

$browserContext = Get-BrowserSetupContext
$vsCode = Find-VsCode
$versions = @{}
$builds = @{}
$widgetRequires = [pscustomobject] @{}
if ($first) {
    $previous = $null
    $options = Get-SetupOptions -Defaults:($Defaults -or $PlanOnly) -InstalledBrowsers $browserContext.Installed -VsCodeFound ($null -ne $vsCode)
} else {
    $previous = $state.options | ConvertTo-Json -Depth 5 | ConvertFrom-Json
    $null = Complete-SetupOptions $previous
    $options = if ($Reconfigure) {
        Get-SetupOptions -Defaults:$Defaults -InstalledBrowsers $browserContext.Installed -VsCodeFound ($null -ne $vsCode) -Current $state.options
    } else { $state.options }
    $widgetRequires = $state.widgetRequires
    foreach ($entry in $state.versions.PSObject.Properties) { $versions[$entry.Name] = $entry.Value }
    if ($state.PSObject.Properties['builds'] -and $state.builds) {
        foreach ($entry in $state.builds.PSObject.Properties) { $builds[$entry.Name] = $entry.Value }
    }
}
if ($BrowserExtension) {
    $chosen = @($BrowserExtension | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($name in $chosen) {
        if ($name -notin @('Edge', 'Chrome', 'None')) { throw "-BrowserExtension takes Edge, Chrome, Edge,Chrome or None, not '$name'." }
    }
    $options.browserExtension = @($chosen | Where-Object { $_ -ne 'None' } | ForEach-Object { (Get-Culture).TextInfo.ToTitleCase($_.ToLowerInvariant()) } | Select-Object -Unique)
}
if ($VsCodeExtension) { $options.vscodeExtension = $VsCodeExtension -eq 'Yes' }
$changed = { param($name) $previous -and [string] ($previous.$name -join ',') -ne [string] ($options.$name -join ',') }
$barOn = !$first -and !$previous.zebar -and $options.zebar
$barOff = !$first -and $previous.zebar -and !$options.zebar
if ($barOn -and !$isFull) { throw 'Turning the bar on installs Zebar; run it from a full bundle.' }

# What the bundle installs.
$selection = Select-SetupComponents $release.Manifest.components $options $versions $isFull ([bool] $PlanOnly) $widgetRequires
$active = [Collections.Generic.List[object]] @($selection.Active)
$skipped = [Collections.Generic.List[object]] @($selection.Skipped)
$vsix = $null
if ($release.Components.ContainsKey('vscode')) { $vsix = Read-VsCodeVsix (Join-Path $bundleRoot 'payload\vscode\glazelauncher.vsix') }
$versions = $selection.Versions
foreach ($component in @($active | Where-Object id -eq 'vscode')) {
    $reason = if (!$vsCode) { 'VS Code is not installed' }
        elseif (!(Test-VsCodeEngine $vsix.Engine $vsCode.Version)) { "VS Code $($vsCode.Version) is older than the extension needs ($($vsix.Engine))" }
    if ($reason) {
        $null = $active.Remove($component)
        $skipped.Add([pscustomobject] @{ Id = 'vscode'; Reason = $reason })
        if ($state -and $state.versions.PSObject.Properties['vscode']) { $versions['vscode'] = $state.versions.vscode }
        else { $null = $versions.Remove('vscode') }
    }
}
$widgetRequires = $selection.WidgetRequires
$activeIds = @($active | ForEach-Object { $_.id })
if (!$PlanOnly -or !$first -or $isFull) {
    Assert-SetupDependencies (@($active) + @([pscustomobject] @{ id = 'installed widgets'; requires = $widgetRequires })) $versions
}
foreach ($component in $active) {
    $builds[$component.id] = [ordered]@{
        version = $component.version
        commit = $(if ($component.PSObject.Properties['build'] -and $component.build -and $component.build.PSObject.Properties['commit']) { $component.build.commit } else { $null })
    }
}
if ($isFull) { & $trustRepair -CheckOnly }

Write-Host "$($release.Manifest.kind) bundle $($release.Manifest.version) verified."
if ($release.Manifest.PSObject.Properties['source'] -and $release.Manifest.source) {
    $source = $release.Manifest.source
    $line = 'Built from glazewm-additions ' + (Get-ShortCommit $source.repository)
    if ($source.PSObject.Properties['plugins'] -and $source.plugins) { $line += ' and glazelauncher-plugins ' + (Get-ShortCommit $source.plugins) }
    Write-Host "$line."
}
Write-Host ('Components: ' + $(if ($activeIds.Count) { $activeIds -join ', ' } else { 'none' }))
foreach ($skip in $skipped) { Write-Host "  Leaves out $($skip.Id): $($skip.Reason)." }
foreach ($id in @('vcredist', 'webview2', 'glazewm', 'zebar')) {
    if ($id -notin $activeIds) { continue }
    $component = $release.Components[$id]
    if (Test-VendorCurrent $component) { Write-Host "  $id $($component.version): already installed." }
    else { Write-Host "  $id $($component.version): would install from the bundle (Windows asks for administrator approval)." }
}
if (($first -or $ReplaceGlazeConfig) -and (Test-Path -LiteralPath $glazeConfig)) {
    if ($ReplaceGlazeConfig) { Write-Host "GlazeWM config: would replace $glazeConfig (saved as config.yaml.before-install-<id>-<time>)." }
    else { Write-Warning "A GlazeWM config already exists at $glazeConfig. Setup stops there; pass -ReplaceGlazeConfig to install the generated config with a backup." }
}
if (!$first -and !$Reconfigure -and !$options.vscodeExtension -and $vsCode -and $release.Components.ContainsKey('vscode')) {
    Write-Host '  To add the VS Code extension, run Install.cmd -VsCodeExtension Yes (or -Reconfigure).'
}

# Browser extension: install, register, or remove for browsers no longer selected.
$updateBrowser = 'browser' -in $activeIds
if ($updateBrowser) {
    $crx = Read-ExtensionCrx (Join-Path $bundleRoot 'payload\browser\GlazeLauncher.crx')
    if (!$crx.SignatureValid -or $crx.Id -ne (Get-BrowserExtensionId)) { throw 'The bundled browser extension package does not verify.' }
}
$browserPlan = @(Get-BrowserExtensionPlan @($options.browserExtension) $browserContext.Installed $browserContext.Join `
    $browserContext.IsAdmin $browserContext.Policies)
$browserTargets = @($browserPlan | Where-Object { $_.Selected -and $_.Installed -and $_.Mode -ne 'blocked' })
$previousBrowsers = @(if ($previous) { $previous.browserExtension | Where-Object { $_ } })
$browserChange = Get-BrowserSelectionChange $previousBrowsers @($options.browserExtension)
$registerBrowser = @($options.browserExtension).Count -and ($updateBrowser -or (Test-Path -LiteralPath $browserExtensionDir))
# Choosing no browser removes the extension it had, or one there with an explicit -BrowserExtension None.
$removeBrowserFiles = !@($options.browserExtension).Count -and ($previousBrowsers.Count -or ($BrowserExtension -and (Test-Path -LiteralPath $browserDir)))
if ($PlanOnly -or $updateBrowser -or @($options.browserExtension).Count -or $previousBrowsers.Count) {
    Write-BrowserContext $browserContext $browserPlan
    if (@($options.browserExtension).Count -and !$updateBrowser -and !(Test-Path -LiteralPath $browserExtensionDir)) {
        Write-Warning 'This bundle has no browser extension; use a bundle that includes it to install the extension.'
    }
    if ($updateBrowser) {
        Write-Host "  Would install the extension to $browserExtensionDir, its host to $browserHostDir and its host manifest to $browserHostManifest."
    }
    if ($registerBrowser) {
        if (!$updateBrowser) { Write-Host "  Would copy the host to $browserHostDir and point $browserHostManifest at it." }
        foreach ($p in $browserTargets) {
            $hive = if ($p.HostScope -eq 'machine') { 'HKLM' } else { 'HKCU' }
            Write-Host "  Would register the host for $($p.Browser) under $hive."
            if ($p.Mode -eq 'force' -and $updateBrowser) {
                Write-Host "  Would add $($p.Browser)'s ExtensionInstallForcelist entry (HKLM) for $machineBrowserDir\updates.xml."
            }
        }
    }
    foreach ($b in $browserChange.Dropped) { Write-Host "  Would remove the extension's registration for $b." }
    if ($removeBrowserFiles) { Write-Host "  Would remove $browserDir." }
}

# VS Code extension.
$installVsCode = 'vscode' -in $activeIds
$removeVsCode = $previous -and $previous.vscodeExtension -and !$options.vscodeExtension -and $vsCode
if ($installVsCode) { Write-Host "VS Code $($vsCode.Version): would install the GlazeLauncher extension $($vsix.Version) ($($vsCode.Cli))." }
if ($removeVsCode) { Write-Host 'VS Code: would remove the GlazeLauncher extension.' }

# The Start menu shortcut (per user): written on every run that leaves a launcher installed, so updates and -Reconfigure
# keep it and an older installation gets it.
$writeShortcut = 'launcher' -in $activeIds -or (Test-Path -LiteralPath $supervisorExe)
if ($writeShortcut) {
    $shortcutVerb = if (Test-Path -LiteralPath $launcherShortcut) { 'update' } else { 'create' }
    Write-Host "Start menu: would $shortcutVerb GlazeLauncher ($launcherShortcut), which opens the launcher and starts it if it isn't running."
}

# The GlazeWM config: an existing one keeps its content; only missing standard ignore rules are added, and the bar's
# commands when -Reconfigure turns the bar on or off.
$patchGlaze = !$first -and !$ReplaceGlazeConfig -and (Test-Path -LiteralPath $glazeConfig -PathType Leaf)
$zebarEdit = if ($barOn) { $true } elseif ($barOff) { $false } else { $null }
# The supervisor that understands --ensure arrives with the launcher component, so the binding moves only then.
$ensureViaSupervisor = 'launcher' -in $activeIds
if ($patchGlaze) {
    $glazePatch = Update-GlazeConfig $glazeConfig '' $zebarEdit $zebarExe -EnsureViaSupervisor:$ensureViaSupervisor
    if ($glazePatch.Warning) {
        Write-Warning "$($glazePatch.Warning) Add the ignore rules from glazewm.yaml by hand (see README.md)."
    } elseif ($glazePatch.Added.Count) {
        Write-Host ('GlazeWM config: will add ignore rules for ' + ($glazePatch.Added -join ', ') + '.')
    }
    if ($glazePatch.ZebarChanged) { Write-Host ('GlazeWM config: will ' + $(if ($barOn) { 'add' } else { 'remove' }) + " Zebar's start and stop commands.") }
    if ($glazePatch.EnsureChanged) { Write-Host 'GlazeWM config: Alt+Space will run GlazeSupervisor.exe --ensure instead of GlazeLauncher.exe --ensure (no launcher start per press).' }
    foreach ($warning in $glazePatch.ZebarWarnings) { Write-Warning "GlazeWM config: $warning" }
}
if ($Reconfigure) {
    foreach ($name in @('zebar', 'index', 'clipboard', 'browserTabs', 'autostart', 'vscodeExtension', 'browserExtension')) {
        if (& $changed $name) { Write-Host "Changes ${name}: $($previous.$name -join ',') -> $($options.$name -join ',')." }
    }
    if ($barOff) { Write-Host "  The bar's files stay; Install.cmd -Uninstall -Component Bar removes them." }
}
$changePreferences = !$first -and $Reconfigure -and ((& $changed 'index') -or (& $changed 'clipboard') -or (& $changed 'browserTabs'))
if (('launcher' -in $activeIds -or $changePreferences) -and !(Confirm-LauncherStop ($changePreferences -and !$options.clipboard))) {
    Write-Host 'Setup postponed. Nothing was installed.'
    return
}
if ($PlanOnly) { return }

# ---- install ----

$null = [IO.Directory]::CreateDirectory((Split-Path -Parent $statePath))
$lock = [IO.File]::Open("$statePath.lock", 'OpenOrCreate', 'ReadWrite', 'None')
try {
    # The state may have changed while a second installer was planning or prompting.
    if ($first -eq (Test-Path -LiteralPath $statePath) -or
        (!$first -and (Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json).runId -ne $state.runId)) {
        throw 'Another installation changed the setup state. Run this installer again.'
    }
    foreach ($id in @('vcredist', 'webview2', 'glazewm', 'zebar')) {
        if ($id -in $activeIds) { Install-VendorPackage $release.Components[$id] }
    }
    if (!(Test-Path -LiteralPath $glazeExe) -or !(Test-Path -LiteralPath $glazeCli) -or
        ($options.zebar -and !(Test-Path -LiteralPath $zebarExe))) {
        throw 'Expected the GlazeWM and selected Zebar apps in their default Program Files locations.'
    }
    if ($isFull) { & $trustRepair -RequireTrusted:$Defaults }

    $runId = [guid]::NewGuid().ToString('N').Substring(0, 6) + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
    $updateLauncher = 'launcher' -in $activeIds
    $updateIndex = 'index' -in $activeIds
    $updateCollector = 'collector' -in $activeIds
    $indexOn = !$first -and !$previous.index -and $options.index
    $stopIndex = !$first -and $previous.index -and !$options.index
    $startIndex = $options.index -and ($updateIndex -or $indexOn)
    $enableSystemDrive = $options.index -and (($first -and !(Test-Path -LiteralPath $indexSettings)) -or $indexOn)
    $stopBar = $barOff
    $restartLauncher = $false
    $changes = @()
    $reloadGlaze = $false
    if ($patchGlaze) {
        $change = New-ChangeStage $glazeConfig $runId
        if ((Update-GlazeConfig $glazeConfig $change.Stage $zebarEdit $zebarExe -EnsureViaSupervisor:$ensureViaSupervisor).Changed) {
            $changes += $change
            $reloadGlaze = $true
        }
    }
    # Restarting Zebar after the reload recreates a bar that GlazeWM had already moved.
    $restartBar = $options.zebar -and ($first -or 'widgets' -in $activeIds -or $updateCollector -or $ReplaceGlazeConfig -or $reloadGlaze -or $barOn)
    $restartGlaze = $first -or $ReplaceGlazeConfig
    if ($restartGlaze) {
        $change = New-ChangeStage $glazeConfig $runId
        [IO.File]::WriteAllText($change.Stage, (Get-GlazeConfig $options $zebarExe), [Text.UTF8Encoding]::new($false))
        $changes += $change
    }
    if ($first -and !(Test-Path -LiteralPath $launcherSettings)) {
        $change = New-ChangeStage $launcherSettings $runId
        Write-SetupJson $change.Stage (Get-LauncherPreferences $options)
        $changes += $change
    } elseif ($first) {
        Write-Warning 'Existing launcher preferences take precedence over the wizard preferences.'
    } elseif ($changePreferences) {
        $change = New-ChangeStage $launcherSettings $runId
        $current = if (Test-Path -LiteralPath $launcherSettings) { Get-Content -LiteralPath $launcherSettings -Raw | ConvertFrom-Json } else { $null }
        Write-SetupJson $change.Stage (Update-LauncherPreferences $current $options)
        $changes += $change
        $restartLauncher = $true
    }
    if (($first -and $options.zebar) -or $barOn -or $barOff) {
        $change = New-ChangeStage $zebarSettings $runId
        $settings = if (Test-Path -LiteralPath $zebarSettings) { Get-Content -LiteralPath $zebarSettings -Raw | ConvertFrom-Json } else { $null }
        Write-SetupJson $change.Stage (Set-ZebarStartupConfig $settings ([bool] $options.zebar))
        $changes += $change
        if ($options.zebar -and !(Test-Path -LiteralPath $barPreferences)) {
            $change = New-ChangeStage $barPreferences $runId
            Write-SetupJson $change.Stage (Get-BarPreferences $options)
            $changes += $change
        }
    }
    if ($updateLauncher) { $changes += New-ChangeStage $launcherDir $runId (Join-Path $bundleRoot 'payload\launcher') }
    if ($updateIndex) { $changes += New-ChangeStage $indexExe $runId (Join-Path $bundleRoot 'payload\index\GlazeIndex.exe') }
    if ($updateCollector) { $changes += New-ChangeStage $collectorExe $runId (Join-Path $bundleRoot 'payload\collector\zebar-cpu-collector.exe') }
    if ($updateBrowser) {
        $changes += New-ChangeStage $browserExtensionDir $runId (Join-Path $bundleRoot 'payload\browser\extension')
    }
    # Rewritten on every registration, so a manifest that still names the launcher (an older setup) moves to the host's copy.
    if ($updateBrowser -or $registerBrowser) {
        $change = New-ChangeStage $browserHostManifest $runId
        Write-SetupJson $change.Stage (Get-BrowserHostManifest $browserHostExe)
        $changes += $change
    }
    if ('widgets' -in $activeIds) {
        $dist = Join-Path $bundleRoot 'payload\widgets\dist'
        $template = Join-Path $bundleRoot 'payload\widgets\zpack.json'
        if (!(Test-Path -LiteralPath $template)) { $template = $widgetManifestPath }
        $widgetChange = New-ChangeStage (Join-Path $packDir 'dist') $runId $dist
        $explorerPath = Set-WidgetExplorerPath $widgetChange.Stage (Get-WindowsExplorer)
        $widgetManifest = Get-InstalledWidgetManifest $template $packDir $explorerPath $versions.widgets
        Assert-WidgetEntries $widgetManifest $dist
        $change = New-ChangeStage $widgetManifestPath $runId
        Write-SetupJson $change.Stage $widgetManifest
        $changes += $change
        $changes += $widgetChange
    }
    if ($removeBrowserFiles) { $null = $versions.Remove('browser'); $null = $builds.Remove('browser') }
    if ($removeVsCode) { $null = $versions.Remove('vscode'); $null = $builds.Remove('vscode') }
    $newState = [ordered]@{
        format = 1; runId = $runId; options = $options; versions = $versions; widgetRequires = $widgetRequires; builds = $builds
    }
    $change = New-ChangeStage $statePath $runId
    Write-SetupJson $change.Stage $newState
    $changes += $change

    try {
        Stop-SetupApps
        Invoke-SetupSwap $changes {
            # The browser's host runs from a copy of its own (a browser would lock it in the launcher's folder). Copied before the
            # launcher starts, which refreshes the copy too; a copy in use is renamed aside. A failure here only warns.
            if ($registerBrowser -and (Test-Path -LiteralPath $deployedHost)) {
                try { Copy-BrowserHost $deployedHost $browserHostExe }
                catch { Write-Warning "Could not copy the browser host to $browserHostDir; the launcher copies it at its start. $_" }
            }
            Start-SetupApps
        } { Stop-SetupApps }
    } catch {
        if (!$first) {
            $enableSystemDrive = $false
            try { Start-SetupApps } catch { Write-Warning "Could not restart restored applications. $_" }
        }
        throw
    }

    # Registry entries and the plugins: after the files are in place and the apps run. A failure here leaves the
    # installed files as they are and is reported.
    $postWarnings = [Collections.Generic.List[string]]::new()
    $post = {
        param([string] $Name, [scriptblock] $Action)
        try { & $Action } catch { $postWarnings.Add("${Name}: $($_.Exception.Message)"); Write-Warning "${Name}: $($_.Exception.Message)" }
    }
    if ($first -or (& $changed 'autostart')) {
        & $post 'The sign-in entry' { $null = Set-StartupEntry ([bool] $options.autostart) }
    }
    if ($writeShortcut) {
        & $post 'The Start menu shortcut' { Set-LauncherShortcut $launcherShortcut $launcherDir }
    }
    if ($browserChange.Dropped.Count -or ($updateBrowser -and $browserPlan.Count)) {
        & $post 'Browser registrations' {
            $notTargets = @($browserPlan | Where-Object { $_.Browser -notin @($browserTargets | ForEach-Object { $_.Browser }) } | ForEach-Object { $_.Browser })
            $drop = @(@($browserChange.Dropped) + $(if ($updateBrowser) { $notTargets } else { @() }) | Select-Object -Unique)
            $result = Remove-BrowserRegistration $browserContext $drop
            if ($result.Left.Count) { Write-Warning ('Run setup as administrator to remove ' + ($result.Left -join ', ') + '.') }
        }
    }
    if ($registerBrowser) {
        & $post 'Browser extension' {
            foreach ($p in $browserTargets) {
                $hive = if ($p.HostScope -eq 'machine') { 'HKLM:\SOFTWARE' } else { 'HKCU:\Software' }
                Set-BrowserHostKey $hive $p.Browser $browserHostManifest
                if ($p.Mode -eq 'force' -and $updateBrowser) {
                    $null = [IO.Directory]::CreateDirectory($machineBrowserDir)
                    $crxTarget = Join-Path $machineBrowserDir 'GlazeLauncher.crx'
                    Copy-Item -LiteralPath (Join-Path $bundleRoot 'payload\browser\GlazeLauncher.crx') -Destination $crxTarget -Force
                    $updates = Join-Path $machineBrowserDir 'updates.xml'
                    [IO.File]::WriteAllText($updates, (Get-BrowserUpdateManifest $crxTarget $release.Components['browser'].version),
                        [Text.UTF8Encoding]::new($false))
                    Set-BrowserForceInstall 'HKLM:\SOFTWARE' $p.Browser (ConvertTo-FileUrl $updates)
                }
            }
        }
    }
    if ($removeBrowserFiles) { & $post 'Browser extension' { Remove-BrowserExtensionSetup $browserContext } }
    $vsCodeFailed = $false
    if ($installVsCode) {
        & $post 'VS Code extension' {
            Write-Host 'Installing the GlazeLauncher extension in VS Code.'
            $result = Invoke-VsCodeCli $vsCode.Cli @('--install-extension', (Join-Path $bundleRoot 'payload\vscode\glazelauncher.vsix'), '--force')
            if ($result.ExitCode -ne 0) { throw "VS Code reported: $($result.Output)" }
            Write-Host 'VS Code loads the extension in new windows; reload open windows (Developer: Reload Window) to use it there.'
        }
        $vsCodeFailed = @($postWarnings | Where-Object { $_ -like 'VS Code extension*' }).Count -gt 0
    }
    if ($removeVsCode) {
        & $post 'VS Code extension' {
            $result = Invoke-VsCodeCli $vsCode.Cli @('--uninstall-extension', (Get-VsCodeExtensionId))
            if ($result.ExitCode -ne 0 -and $result.Output -notmatch 'not installed') { throw "VS Code reported: $($result.Output)" }
        }
    }
    if ($vsCodeFailed) {
        # The record says what is installed: without the extension, the next run tries again.
        $null = $versions.Remove('vscode')
        $null = $builds.Remove('vscode')
        Write-SetupJson $statePath $newState
    }

    Write-Host 'Glaze desktop setup finished. Press Alt+Space to open the launcher, then F1 for Help (its first row lists every key).'
    if ($updateBrowser -or $browserChange.Added.Count) {
        foreach ($p in $browserTargets | Where-Object Mode -eq 'unpacked') {
            $page = if ($p.Browser -eq 'Edge') { 'edge://extensions' } else { 'chrome://extensions' }
            Write-Host ("To finish the browser extension in $($p.Browser) (once): open $page, switch on Developer mode, choose " +
                "Load unpacked and pick $browserExtensionDir. Keep Developer mode on; if the browser asks at start whether to " +
                'turn off developer-mode extensions, keep them. Updates replace the folder; the browser reloads it at its next start.')
        }
        foreach ($p in $browserTargets | Where-Object Mode -eq 'force') {
            Write-Host "$($p.Browser) installs the extension through policy at its next start (edge://policy or chrome://policy shows the entry)."
        }
        foreach ($p in $browserPlan | Where-Object { $_.Selected -and $_.Mode -eq 'blocked' }) {
            Write-Warning "The browser extension can't be installed in $($p.Browser): $($p.Reasons -join '; ')."
        }
    }
    if ($barOff) { Write-Host "The bar is off. Its top gap stays in the GlazeWM config (gaps.outer_gap.top); lower it if you like." }
    if ($identityWarning) { Write-Warning $identityWarning }
    if ($postWarnings.Count) { Write-Warning ('Setup finished, but: ' + ($postWarnings -join '; ')) }
} finally {
    $lock.Dispose()
}
