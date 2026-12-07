#requires -Version 5.1
# Builds every payload from this repository and the plugins repository, stamped with the release version and commit, then
# makes the full bundle (New-Bundle.ps1) and its ZIP with a SHA-256 file to compare after the transfer. See README.md.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [version] $ReleaseVersion,
    # The browser extension's private key (PEM), kept outside every repository.
    [Parameter(Mandatory)] [string] $ExtensionKey,
    # The runtime versions of the WebView2 and VC++ offline installers in -DependenciesDirectory.
    [Parameter(Mandatory)] [version] $WebViewVersion,
    [Parameter(Mandatory)] [version] $VcRuntimeVersion,
    [string] $OutputDirectory,
    [string] $DependenciesDirectory,
    [string] $PluginsRepository,
    # Extra arguments for every cargo build (for example a registry mirror's --config options).
    [string[]] $CargoArguments = @(),
    # How npm installs dependencies: 'ci' (the lockfile, the default), or for example 'install','--no-package-lock'.
    [string[]] $NpmInstallArguments = @('ci')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (!$PluginsRepository) { $PluginsRepository = Join-Path (Split-Path -Parent $repo) 'glazelauncher-plugins' }
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot "out\full-$ReleaseVersion" }
if (!$DependenciesDirectory) { $DependenciesDirectory = Join-Path $PSScriptRoot 'out\dependencies' }
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw "Choose a new output directory. '$output' already exists." }

function Invoke-Native([string] $Description, [string] $Directory, [string] $Program, [string[]] $Arguments) {
    Write-Host "== $Description"
    Push-Location -LiteralPath $Directory
    try {
        & $Program @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$Description failed (exit code $LASTEXITCODE)." }
    } finally { Pop-Location }
}

$commit = (& git -C $repo rev-parse HEAD).Trim()
# The Rust programs report these with --version (GlazeIndex) and in their logs.
$env:GLAZE_RELEASE = $ReleaseVersion.ToString()
$env:GLAZE_COMMIT = $commit

$publish = Join-Path $PSScriptRoot 'out\launcher'
if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
Invoke-Native 'Publishing GlazeLauncher' $repo 'dotnet' @(
    'publish', 'launcher/GlazeLauncher.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $publish,
    "-p:Version=$ReleaseVersion", "-p:SourceRevisionId=$commit")
foreach ($manifest in @('supervisor\Cargo.toml', 'browser-host\Cargo.toml', 'indexer\Cargo.toml', 'zebar-cpu\Cargo.toml')) {
    Invoke-Native "Building $manifest" $repo 'cargo' (@('build', '--release', '--locked', '--manifest-path', $manifest) + $CargoArguments)
}
foreach ($folder in @((Join-Path $repo 'zebar-cpu'), (Join-Path $PluginsRepository 'vscode'))) {
    Invoke-Native "Installing the npm packages of $folder" $folder 'npm' $NpmInstallArguments
    Invoke-Native "Building $folder" $folder 'npm' @('run', 'build')
}

& (Join-Path $PSScriptRoot 'New-Bundle.ps1') -ReleaseVersion $ReleaseVersion -OutputDirectory $output -Include Full `
    -DependenciesDirectory $DependenciesDirectory -LauncherPublish $publish -WebViewVersion $WebViewVersion `
    -VcRuntimeVersion $VcRuntimeVersion -PluginsRepository $PluginsRepository -ExtensionKey $ExtensionKey

$zip = Join-Path (Split-Path -Parent $output) "GlazeDesktop-$ReleaseVersion-x64.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zip
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $([IO.Path]::GetFileName($zip))`r`n", [Text.UTF8Encoding]::new($false))
Write-Host "Release $ReleaseVersion from commit $commit`: $zip"
Write-Host "SHA-256 $hash (also in $([IO.Path]::GetFileName($zip)).sha256); compare it on the target before extracting."
