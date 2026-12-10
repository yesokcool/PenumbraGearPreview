# Builds Penumbra Gear Preview (needs the .NET 10 SDK and Dalamud, which XIVLauncher installs).
# With -InstallTo FOLDER it also copies the plugin to that dev plugin folder; Dalamud reloads a
# loaded dev plugin by itself when its files change.
#
# Optional, not in git: a build.local.ps1 next to this script can set
#   $Dotnet          = 'path\to\dotnet.exe'   # if the .NET 10 SDK isn't the 'dotnet' on PATH
#   $DevPluginFolder = 'path\to\folder'        # where to install when -InstallTo isn't given
param([string]$InstallTo)
$ErrorActionPreference = 'Stop'

$Dotnet = 'dotnet'
$DevPluginFolder = $null
$local = Join-Path $PSScriptRoot 'build.local.ps1'
if (Test-Path $local) { . $local }
if (-not $InstallTo) { $InstallTo = $DevPluginFolder }

if (-not (Get-Command $Dotnet -ErrorAction SilentlyContinue)) {
    throw "No '$Dotnet' found. Install the .NET 10 SDK, or set `$Dotnet in build.local.ps1."
}
if (Test-Path $Dotnet) { $env:DOTNET_ROOT = Split-Path (Resolve-Path $Dotnet) }

$project = Join-Path $PSScriptRoot 'PenumbraGearPreview\PenumbraGearPreview.csproj'
$out     = Join-Path $PSScriptRoot 'PenumbraGearPreview\bin\Release'

& $Dotnet build $project -c Release
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

if ($InstallTo) {
    New-Item -ItemType Directory -Force $InstallTo | Out-Null
    Copy-Item (Join-Path $out 'PenumbraGearPreview.dll'), (Join-Path $out 'PenumbraGearPreview.json'), (Join-Path $out 'PenumbraGearPreview.deps.json') $InstallTo -Force
    Write-Host "Installed to $InstallTo"
} else {
    Write-Host "Built: $out (the installable zip is in $(Join-Path $out 'PenumbraGearPreview\latest.zip'))"
}
