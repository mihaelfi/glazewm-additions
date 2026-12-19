#requires -Version 5.1
# Run on the Hyper-V host. No VM start, reset, credential prompts or installation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [guid] $VMId,
    [Parameter(Mandatory)] [pscredential] $Credential,
    [string] $BundleZip
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$machine = Get-VM -Id $VMId
if ($machine.State -ne 'Running' -or @(Get-VMNetworkAdapter -VM $machine).Count) {
    throw 'Expected a running test guest with no network adapters.'
}
if ($BundleZip) {
    $archive = Get-Item -LiteralPath $BundleZip
    $hash = (Get-FileHash -LiteralPath $archive.FullName -Algorithm SHA256).Hash
}
$run = 'GlazeLab-' + [guid]::NewGuid().ToString('N')
$output = New-Item -ItemType Directory -Path "$PSScriptRoot\..\out\lab\$run"
Write-Host "Local test report in $($output.FullName)"
$session = New-PSSession -VMId $VMId -Credential $Credential
try {
    $folder = Invoke-Command -Session $session -ArgumentList $run -ScriptBlock {
        param($run)
        $ErrorActionPreference = 'Stop'
        $who = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $desktop = Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | Where-Object {
            $_.SessionId -gt 0 -and (Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid).Sid -eq $who
        }
        if (!$desktop) { throw 'Sign into the guest desktop with the test account first.' }
        (New-Item -ItemType Directory -Path (Join-Path $env:LOCALAPPDATA $run)).FullName
    }
    Copy-Item -LiteralPath "$PSScriptRoot\DesktopProbe.ps1" -ToSession $session -Destination $folder
    if ($BundleZip) {
        Copy-Item -LiteralPath $archive.FullName -ToSession $session -Destination "$folder\bundle.zip"
        $received = Invoke-Command -Session $session -ArgumentList $folder -ScriptBlock {
            param($folder)
            (Get-FileHash -LiteralPath "$folder\bundle.zip" -Algorithm SHA256).Hash
        }
        if ($received -ne $hash) { throw 'Guest ZIP hash mismatch.' }
        $hash | Set-Content -LiteralPath "$output\bundle.sha256"
    }
    $result = Invoke-Command -Session $session -ArgumentList $folder,$run -ScriptBlock {
        param($folder,$run)
        $ErrorActionPreference = 'Stop'
        $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
        $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
        $action = New-ScheduledTaskAction -Execute "$PSHOME\powershell.exe" -WorkingDirectory $folder -Argument (
            '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "{0}\DesktopProbe.ps1"' -f $folder)
        $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 5)
        $null = Register-ScheduledTask -TaskName $run -Action $action -Principal $principal -Settings $settings
        try {
            Start-ScheduledTask -TaskName $run
            $deadline = (Get-Date).AddMinutes(5)
            do {
                Start-Sleep -Milliseconds 500
                $info = Get-ScheduledTaskInfo -TaskName $run
                if ((Get-Date) -gt $deadline) { throw 'Guest probe timed out.' }
            } until ($info.LastRunTime.Year -gt 2000 -and (Get-ScheduledTask -TaskName $run).State -eq 'Ready')
            $info.LastTaskResult
        } finally {
            Unregister-ScheduledTask -TaskName $run -Confirm:$false
        }
    }
    Copy-Item -FromSession $session -Path "$folder\*.txt" -Destination $output.FullName
    if ($result -ne 0) { throw "Desktop task failed ($result). Inspect $output." }
    Get-Content -LiteralPath "$output\desktop.txt"
    if ($BundleZip) { Get-Content -LiteralPath "$output\plan.txt" }
} finally {
    Remove-PSSession $session
}
