# Builds CruxDesk.zip for a new version and opens GitHub's "new release" page. Nothing is published until you press Publish there.
#   .\release.ps1 0.2.0
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version, [switch]$NoBrowser, [string]$Out = "$PSScriptRoot\dist\$Version")
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\publish.ps1" -Out $Out -Version $Version
$url = "https://github.com/elijahbaptiste/cruxvk/releases/new?tag=cruxdesk-v$Version&title=CruxDesk%20$Version"
"Attach $Out\CruxDesk.zip to the release, keeping that name, then press Publish release."
if (-not $NoBrowser) { Start-Process $url; Start-Process explorer.exe $Out }
