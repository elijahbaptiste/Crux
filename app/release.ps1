param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Invoke-Git { & git @args; if ($LASTEXITCODE) { throw "git $args failed" } }
if (Invoke-Git status --porcelain) { throw 'Commit or discard your changes first.' }
Invoke-Git fetch origin main
if ((Invoke-Git rev-parse HEAD) -ne (Invoke-Git rev-parse origin/main)) { throw 'Switch to an up-to-date main first.' }
if (-not (Get-Content engine-package.json -Raw | ConvertFrom-Json).sha256) { throw "No engine package is pinned yet. See 'Releases' in DEVELOPING.md." }
$tag = "cruxdesk-v$Version"
Invoke-Git tag -a $tag -m "CruxDesk $Version"
Invoke-Git push origin $tag
"GitHub is now checking and building $tag. A draft release appears when it finishes:"
"https://github.com/elijahbaptiste/Crux/releases"
