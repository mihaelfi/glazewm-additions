#requires -Version 5.1
# Builds every payload from this repository and the plugins repository, stamped with the release version and commit, then
# makes the full bundle (New-Bundle.ps1) and its ZIP with a SHA-256 file to compare after the transfer. See README.md.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [version] $ReleaseVersion,
    # The browser extension's private key (PEM), kept outside every repository.
    [string] $ExtensionKey,
    [string] $SignedBrowserCrx,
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
if ([bool]$ExtensionKey -eq [bool]$SignedBrowserCrx) { throw 'Specify exactly one of -ExtensionKey or -SignedBrowserCrx.' }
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
$cargoManifests = @('supervisor\Cargo.toml', 'browser-host\Cargo.toml', 'indexer\Cargo.toml', 'zebar-cpu\Cargo.toml')

# Compilers embed source and debug paths. Map this PC's ones (the checkout, and cargo's registry folders, named after the
# user and the registry) to neutral names, so the release carries no build-PC user name or folders.
$publish = Join-Path $PSScriptRoot 'out\launcher'
if (Test-Path -LiteralPath $publish) { Remove-Item -LiteralPath $publish -Recurse -Force }
Invoke-Native 'Publishing GlazeLauncher' $repo 'dotnet' @(
    'publish', 'launcher/GlazeLauncher.csproj', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-o', $publish,
    "-p:Version=$ReleaseVersion", "-p:SourceRevisionId=$commit", "-p:PathMap=$repo\=/glazewm-additions/")
foreach ($manifest in $cargoManifests) {
    Invoke-Native "Fetching the crates of $manifest" $repo 'cargo' (@('fetch', '--locked', '--manifest-path', $manifest) + $CargoArguments)
}
$cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
$remaps = @("$repo=/glazewm-additions", "$cargoHome=/cargo") + @(
    # rustc applies the last matching mapping, so these come after the cargo folder itself.
    foreach ($folder in @('registry\src', 'git\checkouts')) {
        Get-ChildItem -LiteralPath (Join-Path $cargoHome $folder) -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { "$($_.FullName)=/cargo/$($folder.Replace('\', '/'))" }
    }) | ForEach-Object { "--remap-path-prefix=$_" }
$rustFlags = if ($env:CARGO_ENCODED_RUSTFLAGS) { @($env:CARGO_ENCODED_RUSTFLAGS -split [char] 0x1f) }
    elseif ($env:RUSTFLAGS) { @($env:RUSTFLAGS -split '\s+' | Where-Object { $_ }) } else { @() }
$savedRustFlags = $env:CARGO_ENCODED_RUSTFLAGS
$env:CARGO_ENCODED_RUSTFLAGS = (@($rustFlags) + $remaps) -join [char] 0x1f
try {
    foreach ($manifest in $cargoManifests) {
        Invoke-Native "Building $manifest" $repo 'cargo' (@('build', '--release', '--locked', '--manifest-path', $manifest) + $CargoArguments)
    }
} finally { $env:CARGO_ENCODED_RUSTFLAGS = $savedRustFlags }
foreach ($folder in @((Join-Path $repo 'zebar-cpu'), (Join-Path $PluginsRepository 'vscode'))) {
    Invoke-Native "Installing the npm packages of $folder" $folder 'npm' $NpmInstallArguments
    Invoke-Native "Building $folder" $folder 'npm' @('run', 'build')
}

& (Join-Path $PSScriptRoot 'New-Bundle.ps1') -ReleaseVersion $ReleaseVersion -OutputDirectory $output -Include Full `
    -DependenciesDirectory $DependenciesDirectory -LauncherPublish $publish -WebViewVersion $WebViewVersion `
    -VcRuntimeVersion $VcRuntimeVersion -PluginsRepository $PluginsRepository -ExtensionKey $ExtensionKey -SignedBrowserCrx $SignedBrowserCrx

$zip = Join-Path (Split-Path -Parent $output) "GlazeDesktop-$ReleaseVersion-x64.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
Import-Module (Join-Path $PSScriptRoot 'Bundle.psm1') -Force
$null = New-ReleaseZip $output $zip
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$hash  $([IO.Path]::GetFileName($zip))`r`n", [Text.UTF8Encoding]::new($false))
Write-Host "Release $ReleaseVersion from commit $commit`: $zip"
Write-Host "SHA-256 $hash (also in $([IO.Path]::GetFileName($zip)).sha256); compare it on the target before extracting."
