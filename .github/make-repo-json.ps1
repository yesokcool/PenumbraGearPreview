# Makes repo.json, the file Dalamud reads from a custom plugin repository link, out of the manifest
# the build packs into latest.zip. Used by .github/workflows/release.yml.
param(
    [Parameter(Mandatory)] [string]$Manifest,     # bin/Release/PenumbraGearPreview/PenumbraGearPreview.json
    [Parameter(Mandatory)] [string]$Repository,   # owner/name on GitHub
    [Parameter(Mandatory)] [string]$Tag,          # the release's tag, e.g. v0.5.1
    [Parameter(Mandatory)] [string]$OutFile)
$ErrorActionPreference = 'Stop'

$entry = Get-Content $Manifest -Raw | ConvertFrom-Json
$zip = "https://github.com/$Repository/releases/download/$Tag/latest.zip"
$extra = [ordered]@{
    RepoUrl             = "https://github.com/$Repository"
    DownloadLinkInstall = $zip
    DownloadLinkUpdate  = $zip
    DownloadLinkTesting = $zip
    IsHide              = $false
    IsTestingExclusive  = $false
    LastUpdate          = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
}
foreach ($key in $extra.Keys) { $entry | Add-Member -Force -NotePropertyName $key -NotePropertyValue $extra[$key] }

# Dalamud expects a list of plugins, even for one.
ConvertTo-Json -InputObject @($entry) -Depth 5 | Set-Content $OutFile -Encoding utf8
Write-Host "Wrote $OutFile for $($entry.Name) $($entry.AssemblyVersion)"
