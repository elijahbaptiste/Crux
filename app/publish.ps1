param([string]$Out = "$PSScriptRoot\dist", [string]$Version, [string]$Engine = "$PSScriptRoot\engine", [switch]$TestOnly)
$ErrorActionPreference = 'Stop'
$app = Join-Path $Out 'CruxDesk'
if (Test-Path $app) { throw "$app already exists. Delete or rename it first." }
if (-not (Test-Path "$Engine\llama-server.exe")) { throw "No engine in $Engine. A download without the engine is not built." }
if (-not $TestOnly -and (Test-Path "$Engine\llama-server.runtimeconfig.json")) { throw 'That is the stand-in test engine. It can only go in a -TestOnly package.' }
dotnet publish "$PSScriptRoot\CruxDesk.csproj" -c Release -r win-x64 --self-contained -o $app $(if ($Version) { "-p:Version=$Version" })
if ($LASTEXITCODE) { throw 'publish failed' }
if (-not $TestOnly -and (Test-Path "$PSScriptRoot\engine-timeline")) { Copy-Item "$PSScriptRoot\engine-timeline" $app -Recurse }
Copy-Item $Engine "$app\engine" -Recurse
Copy-Item "$PSScriptRoot\install.ps1" $app
Copy-Item "$PSScriptRoot\README.md", "$PSScriptRoot\SETUP.md", "$PSScriptRoot\DEVELOPING.md", "$PSScriptRoot\RELEASE-NOTES.md", "$PSScriptRoot\CHANGELOG.md", "$PSScriptRoot\THIRD-PARTY-NOTICES.txt", "$PSScriptRoot\icon.svg", "$PSScriptRoot\..\LICENSE" $app
$found = Get-ChildItem "$env:ProgramFiles\Microsoft Visual Studio\*\*\VC\Redist\MSVC\*\x64\Microsoft.VC*\*.dll"
$runtime = foreach ($name in 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll', 'vcomp140.dll') { $found | Where-Object Name -eq $name | Sort-Object { $_.VersionInfo.FileVersionRaw } | Select-Object -Last 1 }
if (@($runtime).Count -ne 4) { throw 'The Microsoft C++ runtime files were not found in Visual Studio.' }
Get-ChildItem $app -Directory -Filter 'engine*' | ForEach-Object { Copy-Item $runtime.FullName $_.FullName -Force }
$name = if ($TestOnly) { 'CruxDesk-TEST-ONLY.zip' } else { 'CruxDesk.zip' }
if ($TestOnly) { Set-Content "$app\TEST-ONLY.txt" 'This package holds a stand-in engine. It is for automated tests and is not a release.' }
Compress-Archive $app "$Out\$name" -Force
$hash = (Get-FileHash "$Out\$name" -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$Out\$name.sha256" "$hash  $name" -Encoding Ascii
"Built $Out\$name"
