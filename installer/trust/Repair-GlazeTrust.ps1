#requires -Version 5.1
[CmdletBinding()]
param([switch] $CheckOnly, [switch] $Apply, [switch] $RequireTrusted, [switch] $ApproveRepair, [hashtable] $TrustPrompt)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# These certificates were checked against the signing and timestamp chains of the pinned GlazeWM MSI.
# A root is accepted only by its exact published fingerprint.
$chainFiles = @(
    @{ Phase = 'signing'; Store = 'CA'; File = 'GlobalSign-EV-Code-Signing-CA-2020.cer'; Hash = 'CD0E144DD10BAC221FE2FB901058D16450A0578B3C47C770908F2E9ADA28EF12' }
    @{ Phase = 'signing'; Store = 'Root'; File = 'GlobalSign-Code-Signing-Root-R45.cer'; Hash = '7B9D553E1C92CB6E8803E137F4F287D4363757F5D44B37D52F9FCA22FB97DF86' }
    @{ Phase = 'timestamp'; Store = 'CA'; File = 'DigiCert-G4-Timestamp-2025.cer'; Hash = 'CA0B1554ECD901EA19DCAD8749E9F2648C8D6DFCEA1ADD9D2C2109415BB82CCD' }
    @{ Phase = 'timestamp'; Store = 'CA'; File = 'DigiCert-Trusted-Root-G4-Cross.cer'; Hash = '33846B545A49C9BE4903C60E01713C1BD4E4EF31EA65CD95D69E62794F30B941' }
    @{ Phase = 'timestamp'; Store = 'Root'; File = 'DigiCert-Assured-ID-Root.cer'; Hash = '3E9099B5015E8F486C00BCEA9D111EE721FABA355A89BCF1DF69561E3DC6325C' }
)
$thumbprintForSigner = '7E76485546F5334AA5B6988E59279ABF09092342'

if (!$CheckOnly) {
    $glazeExe = Join-Path $env:ProgramFiles 'glzr.io\GlazeWM\glazewm.exe'
    if (!(Test-Path -LiteralPath $glazeExe -PathType Leaf)) { throw 'Install GlazeWM before running this repair.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $glazeExe
    if ($signature.Status -eq 'Valid') {
        Write-Host 'Windows already trusts the installed GlazeWM signature.'
        return
    }
    if ($RequireTrusted) {
        throw "Windows could not verify GlazeWM's signature. $($signature.Status): $($signature.StatusMessage) Run Tools\trust\Repair-GlazeTrust.cmd, then retry setup."
    }
    if ($signature.Status -notin @('NotTrusted', 'UnknownError') -or
        (Get-FileHash -LiteralPath $glazeExe -Algorithm SHA256).Hash -ne 'F5AE12FB6EADDD70E3D1575229A345C255FD0A5083DF67FA8D36EC9B1D2D8F77') {
        throw "The installed executable did not match a repairable GlazeWM 3.10.1 signature. $($signature.Status): $($signature.StatusMessage)"
    }
}

$certificates = @(
    foreach ($entry in $chainFiles) {
        $path = Join-Path $PSScriptRoot $entry.File
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.Hash) {
            throw "Unexpected SHA-256 for $($entry.File)."
        }
        $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($path)
        [pscustomobject]@{ Phase = $entry.Phase; Store = $entry.Store; Certificate = $certificate }
    }
)
if ($CheckOnly) {
    Write-Host "Verified all $($certificates.Count) GlazeWM trust certificates."
    return
}

if (!$Apply) {
    Write-Host "Windows could not verify GlazeWM's signature. $($signature.StatusMessage)"
    Write-Host 'The offline repair offers the pinned GlobalSign signing certificates. It will add the DigiCert timestamp chain only if needed.'
    if (!$ApproveRepair -and $null -ne $TrustPrompt) {
        # Only reached for the pinned executable and verified certificate files.
        # Share a one-shot reply with the wizard, never access WPF from this worker.
        $TrustPrompt.Requested = $true
        if (!$TrustPrompt.Reply.Task.Wait([TimeSpan]::FromMinutes(30)) -or !$TrustPrompt.Reply.Task.Result) {
            throw 'Setup stopped before adding certificates. Some prerequisite programs may already be installed. Ask your administrator to verify GlazeWM, then run setup again.'
        }
    } elseif (!$ApproveRepair -and (Read-Host 'Allow the repair to add missing certificates to this computer? [y/N]') -notin @('y', 'yes')) {
        throw 'Certificate repair declined.'
    }
    $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" -Apply'
    $process = Start-Process -FilePath $powershell -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    $signature = Get-AuthenticodeSignature -LiteralPath $glazeExe
    if ($process.ExitCode -ne 0) {
        throw "Certificate repair failed with exit code $($process.ExitCode). $($signature.Status): $($signature.StatusMessage)"
    }
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $thumbprintForSigner) {
        throw "GlazeWM signature is still not valid. $($signature.Status): $($signature.StatusMessage)"
    }
    Write-Host 'Windows now trusts the installed GlazeWM signature.'
    return
}

$identity = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (!$identity.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'The certificate import requires administrator approval.' }

$added = [Collections.Generic.Stack[object]]::new()
try {
    foreach ($phase in @('signing', 'timestamp')) {
        foreach ($entry in $certificates | Where-Object Phase -eq $phase) {
            $store = [Security.Cryptography.X509Certificates.X509Store]::new($entry.Store, 'LocalMachine')
            try {
                $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
                $present = $store.Certificates.Find('FindByThumbprint', $entry.Certificate.Thumbprint, $false)
                if ($present.Count -eq 0) {
                    $store.Add($entry.Certificate)
                    $added.Push($entry)
                    Write-Host "Added $($entry.Certificate.Subject) to LocalMachine\$($entry.Store)."
                }
            } finally { $store.Dispose() }
        }
        $signature = Get-AuthenticodeSignature -LiteralPath $glazeExe
        if ($signature.Status -eq 'Valid' -and $signature.SignerCertificate.Thumbprint -eq $thumbprintForSigner) { return }
    }
    throw "The signing chain still did not verify. $($signature.Status): $($signature.StatusMessage)"
} catch {
    while ($added.Count) {
        $entry = $added.Pop()
        $store = [Security.Cryptography.X509Certificates.X509Store]::new($entry.Store, 'LocalMachine')
        try {
            $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
            $store.Remove($entry.Certificate)
        } catch {
            Write-Warning "Could not remove $($entry.Certificate.Thumbprint) from LocalMachine\$($entry.Store). $_"
        } finally { $store.Dispose() }
    }
    throw
}
