#requires -Version 5.1
[CmdletBinding()]
param(
    [string] $BundleDirectory,
    [switch] $Defaults,
    [switch] $PlanOnly,
    [switch] $ReplaceGlazeConfig,
    # The browsers that get the GlazeLauncher extension, overriding the wizard's or the saved choice: Edge, Chrome, both
    # (Edge,Chrome) or None.
    [string[]] $BrowserExtension,
    # Removes the extension's host registration, policy entries and files (with -PlanOnly: only lists them).
    [switch] $RemoveBrowserExtension
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot\Setup.psm1" -Force
Import-Module "$PSScriptRoot\Bundle.psm1" -Force
if (!$BundleDirectory) { $BundleDirectory = Join-Path $PSScriptRoot 'Bundle' }

function Get-RegistryValue($Path, $Name) {
    Get-ItemPropertyValue -LiteralPath $Path -Name $Name -ErrorAction SilentlyContinue
}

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
            $uninstall = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
            foreach ($product in Get-ItemProperty -Path $uninstall -ErrorAction SilentlyContinue) {
                if ($product.PSObject.Properties['DisplayName'] -and $product.DisplayName -like "$Id*" -and
                    $product.PSObject.Properties['DisplayVersion']) {
                    $product.DisplayVersion -as [version]
                }
            }
        }
    }
}

function Install-VendorPackage($Component) {
    $id = $Component.id
    $installed = @(Get-VendorVersion $id | Sort-Object -Descending | Select-Object -First 1)
    $appPresent = switch ($id) {
        'glazewm' { Test-Path -LiteralPath $glazeCli -PathType Leaf }
        'zebar' { Test-Path -LiteralPath $zebarExe -PathType Leaf }
        default { $true }
    }
    if ($installed.Count -and $installed[0] -ge [version] $Component.version -and $appPresent) { return }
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
    Write-Host "Installing $id $($Component.version) from the local bundle."
    $process = Start-Process -FilePath $exe -ArgumentList $arguments -Verb RunAs -WindowStyle Hidden -PassThru
    try {
        # Wait for setup's result even if Windows Installer restarts an application afterward.
        $process.WaitForExit()
        $exitCode = $process.ExitCode
    } finally { $process.Dispose() }
    if ($exitCode -in @(1641, 3010)) { throw "$id requires a reboot. Restart Windows and run the installer again." }
    if ($exitCode -ne 0) { throw "$id installer returned exit code $exitCode." }
    if ($id -in @('vcredist', 'webview2') -and !(Get-VendorVersion $id | Where-Object { $_ -ge [version] $Component.version })) {
        throw "$id did not register the expected runtime version ($($Component.version))."
    }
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
    $isAdmin = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    $policies = @{}
    foreach ($browser in Get-SupportedBrowsers) { $policies[$browser] = Read-BrowserPolicy $browser }
    [pscustomobject] @{ Join = $join; IsAdmin = $isAdmin; Installed = @(Get-InstalledBrowsers); Policies = $policies }
}

function Write-BrowserContext($Context, $Plan) {
    $rights = if ($Context.IsAdmin) { 'as administrator' } else { 'without administrator rights' }
    Write-Host 'Browser extension:'
    Write-Host ('  ' + (Get-DeviceJoinDescription $Context.Join) + " Setup runs $rights.")
    Format-BrowserExtensionPlan $Plan | ForEach-Object { Write-Host $_ }
}

function Remove-BrowserExtensionSetup($Context) {
    $userKeys = @(foreach ($b in Get-SupportedBrowsers) { if (Remove-BrowserHostKey 'HKCU:\Software' $b) { "the $b host key" } })
    $machine = @()
    $left = @()
    foreach ($b in Get-SupportedBrowsers) {
        if ($Context.IsAdmin) {
            if (Remove-BrowserHostKey 'HKLM:\SOFTWARE' $b) { $machine += "the machine-wide $b host key" }
            if (Remove-BrowserForceInstall 'HKLM:\SOFTWARE' $b) { $machine += "the $b force-install policy entry" }
        } else {
            $forcelist = Read-BrowserPolicy $b @('HKLM:\SOFTWARE')
            if ($forcelist.ContainsKey('ExtensionInstallForcelist') -and
                @($forcelist['ExtensionInstallForcelist'] | Where-Object { $_ -like "$(Get-BrowserExtensionId);*" }).Count) {
                $left += "the $b force-install policy entry"
            }
        }
    }
    if ($Context.IsAdmin -and (Test-Path -LiteralPath $machineBrowserDir)) { Remove-Item -LiteralPath $machineBrowserDir -Recurse; $machine += $machineBrowserDir }
    elseif (Test-Path -LiteralPath $machineBrowserDir) { $left += $machineBrowserDir }
    if (Test-Path -LiteralPath $browserDir) { Remove-Item -LiteralPath $browserDir -Recurse; $userKeys += $browserDir }
    if (Test-Path -LiteralPath $browserHostDir) {
        try { Remove-Item -LiteralPath $browserHostDir -Recurse -ErrorAction Stop; $userKeys += $browserHostDir }
        catch { Write-Warning "$browserHostDir is in use (a browser has the extension open); delete it after closing the browser." }
    }
    foreach ($item in $userKeys + $machine) { Write-Host "Removed $item." }
    if ($left.Count) { Write-Warning ('Run setup as administrator to remove ' + ($left -join ', ') + '.') }
}

function Get-AppProcess([string] $Path) {
    $name = [IO.Path]::GetFileNameWithoutExtension($Path)
    Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $sessionId -and $_.Path -eq $Path }
}

function Wait-Setup([scriptblock] $Condition, [string] $Description) {
    Write-Host "Waiting for $Description."
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (& $Condition) { return }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $Description."
}

function Invoke-SetupCommand([string] $Path, [string] $Arguments, [int] $Timeout) {
    $process = Start-Process -FilePath $Path -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit($Timeout)) {
            if (!$process.HasExited) { $process.Kill() }
            throw "Timed out running $([IO.Path]::GetFileName($Path)) $Arguments."
        }
        return $process.ExitCode
    } finally { $process.Dispose() }
}

function Test-Glaze {
    try {
        return (Invoke-SetupCommand $glazeCli 'query app-metadata' 2000) -eq 0
    } catch { return $false }
}

function Stop-SetupApps {
    if ($restartGlaze -and (Test-Glaze)) {
        if ((Invoke-SetupCommand $glazeCli 'command wm-exit' 5000) -ne 0) { throw 'GlazeWM did not accept a clean exit.' }
        Wait-Setup { !(Get-AppProcess $glazeExe) } 'GlazeWM to exit'
    }
    if ($updateLauncher -and ((Get-AppProcess $launcherExe) -or (Get-AppProcess $supervisorExe))) {
        $null = Invoke-SetupCommand $launcherExe '--quit' 5000
        Wait-Setup { !(Get-AppProcess $launcherExe) -and !(Get-AppProcess $supervisorExe) } 'the supervised launcher to exit'
    }
    if ($updateIndex -and (Get-AppProcess $indexExe)) {
        $null = & $indexExe --stop
        if ($LASTEXITCODE -ne 0) { throw 'GlazeIndex did not stop cleanly.' }
        Wait-Setup { !(Get-AppProcess $indexExe) } 'GlazeIndex to exit'
    }
    if ($restartBar) {
        Get-AppProcess $zebarExe | Stop-Process -Force
        Wait-Setup { !(Get-AppProcess $zebarExe) } 'Zebar to exit'
    }
    if ($updateCollector) {
        Get-AppProcess $collectorExe | Stop-Process -Force
        Wait-Setup { !(Get-AppProcess $collectorExe) } 'the collector to exit'
    }
}

function Start-SetupApps {
    if ($isFull -and !(Test-Glaze)) {
        if (!(Get-AppProcess $glazeExe)) {
            Write-Host 'Starting GlazeWM.'
            # UIAccess requires the shell to launch GlazeWM.
            Start-Process -FilePath $glazeExe -WindowStyle Hidden
        }
        try {
            Wait-Setup { Test-Glaze } 'GlazeWM IPC'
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
    if ($updateLauncher) {
        if (!(Get-AppProcess $supervisorExe)) {
            Write-Host 'Starting GlazeSupervisor.'
            $null = Start-SetupAppDetached $supervisorExe
        }
        Wait-Setup { Get-AppProcess $launcherExe } 'GlazeLauncher to start'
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
        } 'Zebar and its collector'
    }
    if ($updateIndex) {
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

$browserDir = Join-Path $env:LOCALAPPDATA 'GlazeLauncher\browser'
$browserExtensionDir = Join-Path $browserDir 'extension'
$browserHostManifest = Join-Path $browserDir 'com.glazelauncher.browser.json'
$browserHostDir = Join-Path $env:LOCALAPPDATA 'GlazeLauncher\browser-host'
$browserHostExe = Join-Path $browserHostDir 'GlazeBrowserHost.exe'
$machineBrowserDir = Join-Path $env:ProgramData 'GlazeLauncher\browser'
$statePath = Join-Path $env:LOCALAPPDATA 'GlazeDesktop\installation.json'
if ($RemoveBrowserExtension) {
    $context = Get-BrowserSetupContext
    if ($PlanOnly) {
        Write-Host ('Would remove the browser extension''s host registration (HKCU' + $(if ($context.IsAdmin) { ' and HKLM' } else { '' }) +
            "), its force-install policy entries (as administrator), $browserDir" + $(if ($context.IsAdmin) { " and $machineBrowserDir" } else { '' }) + '.')
        return
    }
    Remove-BrowserExtensionSetup $context
    if (Test-Path -LiteralPath $statePath) {
        $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
        $state.options | Add-Member -NotePropertyName browserExtension -NotePropertyValue @() -Force
        if ($state.versions.PSObject.Properties['browser']) { $state.versions.PSObject.Properties.Remove('browser') }
        Write-SetupJson $statePath $state
    }
    Write-Host 'Remove GlazeLauncher in edge://extensions or chrome://extensions where it was loaded unpacked; a force-installed copy goes by itself.'
    return
}

$bundleRoot = (Get-Item -LiteralPath $BundleDirectory).FullName
$release = Read-SetupBundle $bundleRoot
$isFull = $release.Manifest.kind -eq 'full'
$trustRepair = Join-Path $PSScriptRoot 'trust\Repair-GlazeTrust.ps1'
$sessionId = (Get-Process -Id $PID).SessionId
$glzr = Join-Path $env:USERPROFILE '.glzr'
$glazeConfig = Join-Path $glzr 'glazewm\config.yaml'
$launcherDir = Join-Path $glzr 'launcher'
$packDir = Join-Path $glzr 'zebar\cpu-activity'
$zebarSettings = Join-Path $glzr 'zebar\settings.json'
$launcherSettings = Join-Path $env:LOCALAPPDATA 'GlazeLauncher\settings.json'
$indexSettings = Join-Path $env:LOCALAPPDATA 'GlazeIndex\settings.json'
$barPreferences = Join-Path $packDir 'settings.json'
$widgetManifestPath = Join-Path $packDir 'zpack.json'
$collectorExe = Join-Path $packDir 'zebar-cpu-collector.exe'
$launcherExe = Join-Path $launcherDir 'GlazeLauncher.exe'
$supervisorExe = Join-Path $launcherDir 'GlazeSupervisor.exe'
$indexExe = Join-Path $env:LOCALAPPDATA 'Programs\GlazeIndex\GlazeIndex.exe'
$glazeExe = Join-Path $env:ProgramFiles 'glzr.io\GlazeWM\glazewm.exe'
$glazeCli = Join-Path $env:ProgramFiles 'glzr.io\GlazeWM\cli\glazewm.exe'
$zebarExe = Join-Path $env:ProgramFiles 'glzr.io\Zebar\zebar.exe'
$first = !(Test-Path -LiteralPath $statePath)

if (!$isFull -and $ReplaceGlazeConfig) { throw 'Replacing the GlazeWM config requires a full bundle.' }
if (!$PlanOnly -and (!$isFull -and $first)) { throw 'Install a full bundle before applying a component update.' }
if ([Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE') -ne 'AMD64' -or
    [Environment]::OSVersion.Version.Build -lt 17763) {
    throw 'The offline installer requires x64 Windows 10 build 17763 (1809) or later.'
}
$identityWarning = $null
if (!$PlanOnly) {
    # Per-user files and the startup entry go to the account that runs setup, so it must own this desktop.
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
        ([Security.Principal.WindowsPrincipal]::new($current).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) `
        ($null -eq $uacValue -or [int] $uacValue -ne 0)
    if (!$decision.Allowed) { throw $decision.Error }
    $identityWarning = $decision.Warning
    if ($identityWarning) { Write-Warning $identityWarning }
}
if (!$PlanOnly -and $env:GLAZEWM_CONFIG_PATH -and
    [IO.Path]::GetFullPath($env:GLAZEWM_CONFIG_PATH) -ne $glazeConfig) {
    throw 'GLAZEWM_CONFIG_PATH points to a custom file. Run setup with the default GlazeWM config path.'
}
if (!$PlanOnly -and ($first -or $ReplaceGlazeConfig) -and
    (Test-Path -LiteralPath $glazeConfig) -and !$ReplaceGlazeConfig) {
    throw "A GlazeWM config already exists at '$glazeConfig'. To install the generated config with a backup, pass -ReplaceGlazeConfig."
}

$versions = @{}
$widgetRequires = [pscustomobject] @{}
$browserContext = Get-BrowserSetupContext
if ($first) { $options = Get-SetupOptions -Defaults:($Defaults -or $PlanOnly) -InstalledBrowsers $browserContext.Installed }
else {
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    if ($state.format -ne 1) { throw 'This installer does not recognize the existing setup state.' }
    $options = $state.options
    $widgetRequires = $state.widgetRequires
    foreach ($component in $state.versions.PSObject.Properties) { $versions[$component.Name] = $component.Value }
}
# Installations from before the browser extension have no choice saved: none.
if (!$options.PSObject.Properties['browserExtension']) { $options | Add-Member -NotePropertyName browserExtension -NotePropertyValue @() }
if ($BrowserExtension) {
    $chosen = @($BrowserExtension | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($name in $chosen) {
        if ($name -notin @('Edge', 'Chrome', 'None')) { throw "-BrowserExtension takes Edge, Chrome, Edge,Chrome or None, not '$name'." }
    }
    $options.browserExtension = @($chosen | Where-Object { $_ -ne 'None' } | ForEach-Object { (Get-Culture).TextInfo.ToTitleCase($_.ToLowerInvariant()) } | Select-Object -Unique)
}
$browserPlan = @(Get-BrowserExtensionPlan @($options.browserExtension) $browserContext.Installed $browserContext.Join `
    $browserContext.IsAdmin $browserContext.Policies)
$active = @(
    foreach ($component in $release.Manifest.components) {
        # The browser extension's files are installed only for a selected browser.
        if ($component.id -eq 'browser' -and !@($options.browserExtension).Count) { continue }
        $disabled = (!$options.zebar -and $component.id -in @('zebar', 'collector', 'widgets', 'webview2')) -or
            (!$options.index -and $component.id -eq 'index')
        if ($disabled -and !$isFull -and !$PlanOnly) { throw "Component '$($component.id)' was disabled during setup." }
        if (!$disabled -or (!$isFull -and $PlanOnly)) {
            $oldVersion = $versions[$component.id]
            if ($oldVersion -and [version] $oldVersion -gt [version] $component.version) {
                throw "Bundle would downgrade '$($component.id)' from $oldVersion to $($component.version)."
            }
            $versions[$component.id] = $component.version
            if ($component.id -eq 'widgets') { $widgetRequires = $component.requires }
            $component
        }
    }
)
$activeIds = @($active | ForEach-Object { $_.id })
if (!$PlanOnly -or !$first -or $isFull) {
    Assert-SetupDependencies ($active + @([pscustomobject] @{ id = 'installed widgets'; requires = $widgetRequires })) $versions
}
if ($isFull) { & $trustRepair -CheckOnly }
Write-Host "$($release.Manifest.kind) bundle $($release.Manifest.version) verified."
Write-Host ('Components: ' + ($activeIds -join ', '))
$updateBrowser = 'browser' -in $activeIds
if ($updateBrowser) {
    $crx = Read-ExtensionCrx (Join-Path $bundleRoot 'payload\browser\GlazeLauncher.crx')
    if (!$crx.SignatureValid -or $crx.Id -ne (Get-BrowserExtensionId)) { throw 'The bundled browser extension package does not verify.' }
}
$browserTargets = @($browserPlan | Where-Object { $_.Selected -and $_.Installed -and $_.Mode -ne 'blocked' })
if ($PlanOnly -or $updateBrowser -or @($options.browserExtension).Count) {
    Write-BrowserContext $browserContext $browserPlan
    if (@($options.browserExtension).Count -and !$updateBrowser -and !(Test-Path -LiteralPath $browserExtensionDir)) {
        Write-Warning 'This bundle has no browser extension; use a bundle that includes it to install the extension.'
    }
    if ($updateBrowser) {
        Write-Host "  Would install the extension to $browserExtensionDir, its host to $browserHostDir and its host manifest to $browserHostManifest."
        foreach ($p in $browserTargets) {
            $hive = if ($p.HostScope -eq 'machine') { 'HKLM' } else { 'HKCU' }
            Write-Host "  Would register the host for $($p.Browser) under $hive."
            if ($p.Mode -eq 'force') {
                Write-Host "  Would add $($p.Browser)'s ExtensionInstallForcelist entry (HKLM) for $machineBrowserDir\updates.xml."
            }
        }
    }
}
# An existing GlazeWM config keeps its content on updates; only missing standard ignore rules are added.
$patchGlaze = !$first -and !$ReplaceGlazeConfig -and (Test-Path -LiteralPath $glazeConfig -PathType Leaf)
if ($patchGlaze) {
    $glazePatch = Update-GlazeIgnoreRules $glazeConfig
    if ($glazePatch.Warning) {
        Write-Warning "$($glazePatch.Warning) Add the ignore rules from glazewm.yaml by hand (see README.md)."
    } elseif ($glazePatch.Added.Count) {
        Write-Host ('GlazeWM config: will add ignore rules for ' + ($glazePatch.Added -join ', ') + '.')
    }
}
if ($PlanOnly) { return }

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
    $changes = @()
    $reloadGlaze = $false
    if ($patchGlaze) {
        $change = New-ChangeStage $glazeConfig $runId
        if ((Update-GlazeIgnoreRules $glazeConfig $change.Stage).Added.Count) {
            $changes += $change
            $reloadGlaze = $true
        }
    }
    # Restarting Zebar after the reload recreates a bar that GlazeWM had already moved.
    $restartBar = $options.zebar -and ($first -or 'widgets' -in $activeIds -or $updateCollector -or $ReplaceGlazeConfig -or $reloadGlaze)
    $restartGlaze = $first -or $ReplaceGlazeConfig
    $enableSystemDrive = $first -and $options.index -and !(Test-Path -LiteralPath $indexSettings)
    if ($restartGlaze) {
        $change = New-ChangeStage $glazeConfig $runId
        [IO.File]::WriteAllText($change.Stage, (Get-GlazeConfig $options $zebarExe), [Text.UTF8Encoding]::new($false))
        $changes += $change
    }
    if ($first -and !(Test-Path -LiteralPath $launcherSettings)) {
        $change = New-ChangeStage $launcherSettings $runId
        Write-SetupJson $change.Stage (Get-LauncherPreferences $options)
        $changes += $change
    } elseif ($first -and (Test-Path -LiteralPath $launcherSettings)) {
        Write-Warning 'Existing launcher preferences take precedence over the wizard preferences.'
    }
    if ($first -and $options.zebar) {
        $change = New-ChangeStage $zebarSettings $runId
        $settings = if (Test-Path -LiteralPath $zebarSettings) { Get-Content -LiteralPath $zebarSettings -Raw | ConvertFrom-Json }
                    else { [pscustomobject] @{} }
        $startup = @([pscustomobject] @{ pack = 'cpu-activity'; widget = 'bar'; preset = 'default' })
        if ($settings.PSObject.Properties['startupConfigs']) {
            $startup += @($settings.startupConfigs | Where-Object {
                $_.pack -ne 'glzr-io.starter' -and ($_.pack -ne 'cpu-activity' -or $_.widget -ne 'bar')
            })
        }
        $settings | Add-Member -NotePropertyName startupConfigs -NotePropertyValue $startup -Force
        Write-SetupJson $change.Stage $settings
        $changes += $change
        if (!(Test-Path -LiteralPath $barPreferences)) {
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
    $change = New-ChangeStage $statePath $runId
    Write-SetupJson $change.Stage @{
        format = 1; runId = $runId; options = $options; versions = $versions; widgetRequires = $widgetRequires
    }
    $changes += $change

    try {
        Stop-SetupApps
        Invoke-SetupSwap $changes {
            Start-SetupApps
            if ($first -and $options.autostart) {
                $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
                if (!(Test-Path -LiteralPath $runKey)) { $null = New-Item -Path $runKey }
                $null = New-ItemProperty -Path $runKey -Name 'GlazeDesktop' -Value ('"' + $glazeExe + '"') -PropertyType String -Force
            }
            # The browser's host runs from a copy of its own (the browser would lock it in the launcher's folder).
            $deployedHost = Join-Path $launcherDir 'GlazeBrowserHost.exe'
            if ((Test-Path -LiteralPath $browserHostManifest) -and (Test-Path -LiteralPath $deployedHost)) { Copy-BrowserHost $deployedHost $browserHostExe }
            if ($updateBrowser) {
                foreach ($p in $browserPlan) {
                    if ($p.Browser -notin @($browserTargets | ForEach-Object { $_.Browser })) {
                        # A browser no longer selected loses its registration (HKLM entries need administrator rights).
                        $null = Remove-BrowserHostKey 'HKCU:\Software' $p.Browser
                        if ($browserContext.IsAdmin) { $null = Remove-BrowserForceInstall 'HKLM:\SOFTWARE' $p.Browser }
                        continue
                    }
                    $hive = if ($p.HostScope -eq 'machine') { 'HKLM:\SOFTWARE' } else { 'HKCU:\Software' }
                    Set-BrowserHostKey $hive $p.Browser $browserHostManifest
                    if ($p.Mode -eq 'force') {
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
        } { Stop-SetupApps }
    } catch {
        if (!$first) {
            $enableSystemDrive = $false
            try { Start-SetupApps } catch { Write-Warning "Could not restart restored applications. $_" }
        }
        throw
    }
    Write-Host 'Glaze desktop setup finished.'
    if ($updateBrowser) {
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
    if ($identityWarning) { Write-Warning $identityWarning }
} finally {
    $lock.Dispose()
}
