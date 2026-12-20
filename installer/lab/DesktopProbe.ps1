#requires -Version 5.1
# Runs once as the signed-in, non-elevated desktop user, in a unique guest directory.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$code = 1
try {
    Set-Location -LiteralPath $PSScriptRoot
    $sessionId = (Get-Process -Id $PID).SessionId
    $user = [Security.Principal.WindowsIdentity]::GetCurrent()
    $desktop = Get-Process -Name explorer -ErrorAction SilentlyContinue | Where-Object SessionId -eq $sessionId
    if (!$sessionId -or !$desktop) { throw 'No Explorer desktop in the task session.' }
    if ([Security.Principal.WindowsPrincipal]::new($user).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Expected a non-elevated desktop.'
    }
    Add-Type -AssemblyName System.Windows.Forms
    $screen = [Windows.Forms.Screen]::PrimaryScreen.Bounds
    $os = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    @(
        "$($os.ProductName) $($os.CurrentBuild).$($os.UBR)"
        "Desktop session $sessionId, $($screen.Width)x$($screen.Height), non-elevated"
        "Glaze installation record present: $(Test-Path "$env:LOCALAPPDATA\GlazeDesktop\installation.json")"
    ) | Set-Content .\desktop.txt -Encoding UTF8
    if (Test-Path .\bundle.zip) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory("$PSScriptRoot\bundle.zip", "$PSScriptRoot\package")
        $tools = if (Test-Path .\package\Tools\Install.cmd) { 'package\Tools' } else { 'package' }
        if (!(Test-Path "$tools\Install.cmd" -PathType Leaf)) { throw 'Missing installer command.' }
        if (Test-Path "$tools\Wizard.ps1") {
            & $env:ComSpec /d /c "$tools\Install.cmd -PlanOnly -Json <nul >plan.txt 2>&1"
            $plan = Get-Content .\plan.txt -Raw | ConvertFrom-Json
            if ($LASTEXITCODE -or !$plan.mediaVerified -or $plan.status -ne 'ready') { throw "Plan is not ready. See plan.txt." }
        } else {
            # Older packages have no structured result.
            & $env:ComSpec /d /c 'package\Install.cmd -PlanOnly <nul >plan.txt 2>&1'
            if ($LASTEXITCODE -ne 0) { throw "Installer plan exited with $LASTEXITCODE. See plan.txt." }
            if (!(Select-String -Path .\plan.txt -Pattern 'bundle .+ verified\.' -Quiet)) { throw 'Plan did not verify the bundle.' }
        }
    }
    $code = 0
} catch {
    $_ | Out-String | Set-Content -LiteralPath "$PSScriptRoot\error.txt" -Encoding UTF8
}
exit $code
