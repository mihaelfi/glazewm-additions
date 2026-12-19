Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# GlazeLauncher's plugins that setup installs: the browser extension for Edge and Chrome (policies, the install plan,
# manifests and registry entries) and the VS Code extension.

# ---- browser extension (Edge and Chrome) ----

$script:BrowserExtensionId = 'lhenimkiipbjidggiclmannedelekbgd'
$script:PreviousBrowserExtensionId = 'dbefjjpmfkaeoiojfjhlkgnhanbaijke'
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
            # A key without a default value is skipped (Get-ItemPropertyValue would throw for it).
            $exe = Get-Item -LiteralPath $key -ErrorAction SilentlyContinue | ForEach-Object { $_.GetValue('') }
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
    foreach ($browser in $script:BrowserKeys.Keys) {
        # Generic MDM enrollment alone does not establish off-store eligibility.
        $managed = $Join.Domain -or ($browser -eq 'Chrome' -and $Join.Entra)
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
            elseif ($p.Mode -eq 'force') { 'request installation through policy, then verify in the browser' }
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

function Test-BrowserHostKey([string] $SoftwareRoot, [string] $Browser) {
    Test-Path -LiteralPath (Join-Path $SoftwareRoot "$($script:BrowserKeys[$Browser].Hosts)\$($script:BrowserHostName)")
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
    # Migrate only the entry for our own local feed. Leave IT's URLs untouched.
    if (!$name -and $UpdateUrl -like 'file:///*') {
        $name = $item.GetValueNames() | Where-Object { $item.GetValue($_) -eq "$($script:PreviousBrowserExtensionId);$UpdateUrl" } | Select-Object -First 1
    }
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

# The browsers dropped from and added to the selection (an empty selection drops every browser).
function Get-BrowserSelectionChange([string[]] $Previous, [string[]] $Selected) {
    $old = @($Previous | Where-Object { $_ })
    $new = @($Selected | Where-Object { $_ })
    [pscustomobject] @{
        Dropped = @($old | Where-Object { $_ -notin $new })
        Added = @($new | Where-Object { $_ -notin $old })
    }
}

# ---- VS Code extension ----

$script:VsCodeExtensionId = 'mihaelfi.glazelauncher'

function Get-VsCodeExtensionId { $script:VsCodeExtensionId }

# VS Code's command line (bin\code.cmd) and version: a per-user install, then a machine install, then App Paths. $null
# when VS Code isn't installed. The version is Code.exe's own, so finding it runs nothing.
function Find-VsCode([string[]] $Candidates, [string[]] $SoftwareRoots = @('HKCU:\Software', 'HKLM:\SOFTWARE')) {
    if (!$PSBoundParameters.ContainsKey('Candidates')) {
        $Candidates = @(
            Join-Path $env:LOCALAPPDATA 'Programs\Microsoft VS Code\bin\code.cmd'
            Join-Path $env:ProgramFiles 'Microsoft VS Code\bin\code.cmd'
            foreach ($root in $SoftwareRoots) {
                $exe = Get-Item -LiteralPath (Join-Path $root 'Microsoft\Windows\CurrentVersion\App Paths\Code.exe') `
                    -ErrorAction SilentlyContinue | ForEach-Object { $_.GetValue('') }
                if ($exe) { Join-Path (Split-Path -Parent ([string] $exe).Trim('"')) 'bin\code.cmd' }
            }
        )
    }
    foreach ($cli in $Candidates) {
        if (!$cli -or !(Test-Path -LiteralPath $cli -PathType Leaf)) { continue }
        $exe = Join-Path (Split-Path -Parent (Split-Path -Parent $cli)) 'Code.exe'
        if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
        $text = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
        return [pscustomobject] @{ Cli = $cli; Exe = $exe; Version = $(if ($text -as [version]) { [version] $text } else { $null }) }
    }
}

# The lowest VS Code version an extension's "engines.vscode" accepts ("^1.80.0", ">=1.80.0" or "1.80.0"); $null for "*".
function Get-VsCodeEngineMinimum([string] $Engine) {
    if ($Engine -match '^\s*(\^|>=|~)?\s*v?(\d+\.\d+\.\d+)') { return [version] $Matches[2] }
    return $null
}

# Whether a VS Code version runs an extension with this engine requirement (an unknown version passes).
function Test-VsCodeEngine([string] $Engine, $Version) {
    $minimum = Get-VsCodeEngineMinimum $Engine
    return !$minimum -or !$Version -or [version] $Version -ge $minimum
}
# Runs VS Code's command line (bin\code.cmd) hidden, as the user, and returns its exit code and output. It installs and
# removes a .vsix without a network.
function Invoke-VsCodeCli([string] $Cli, [string[]] $Arguments, [int] $TimeoutSeconds = 180) {
    $out = [IO.Path]::GetTempFileName()
    $err = [IO.Path]::GetTempFileName()
    try {
        $quoted = @($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
        # cmd /s /c ""code.cmd" "arg" ..." keeps the quotes around paths with spaces.
        $process = Start-Process -FilePath $env:ComSpec -ArgumentList ('/d /s /c ""' + $Cli + '" ' + $quoted + '"') `
            -WindowStyle Hidden -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
        try {
            $null = $process.Handle
            if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
                try { $process.Kill() } catch { }
                throw "VS Code's command line did not finish within $TimeoutSeconds s."
            }
            $exitCode = $process.ExitCode
        } finally { $process.Dispose() }
        $text = @(Get-Content -LiteralPath $out, $err -ErrorAction SilentlyContinue | Where-Object { $_ -notmatch 'DeprecationWarning|--trace-deprecation' })
        [pscustomobject] @{ ExitCode = $exitCode; Output = ($text -join "`n").Trim() }
    } finally {
        Remove-Item -LiteralPath $out, $err -ErrorAction SilentlyContinue
    }
}
