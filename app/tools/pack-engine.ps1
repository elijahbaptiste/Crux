param([Parameter(Mandatory)][ValidatePattern('^engine-[\w.-]+$')][string]$Tag)
$ErrorActionPreference = 'Stop'
$app = Split-Path $PSScriptRoot
if (-not (Test-Path "$app\engine\llama-server.exe")) { throw "Put the engine in $app\engine first." }
if (Test-Path "$app\engine\llama-server.runtimeconfig.json") { throw 'That is the stand-in test engine.' }
$folders = @("$app\engine", "$app\engine-timeline") | Where-Object { Test-Path $_ }
New-Item -ItemType Directory -Force "$app\dist" | Out-Null
$zip = "$app\dist\engine.zip"
Compress-Archive $folders $zip -Force
$pin = [ordered]@{ tag = $Tag; asset = 'engine.zip'; sha256 = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant() }
Set-Content "$app\engine-package.json" ($pin | ConvertTo-Json) -Encoding Ascii
"1. On GitHub, create a release with the tag $Tag, tick 'Set as a pre-release', attach $zip and publish it."
"2. Commit app\engine-package.json through a pull request."
