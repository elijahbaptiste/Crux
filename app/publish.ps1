# Builds a folder and zip that run on another Windows PC without installing .NET. Model files are not included.
param([string]$Out = "$PSScriptRoot\dist", [string]$Version)
$ErrorActionPreference = 'Stop'
$app = Join-Path $Out 'CruxDesk'
if (Test-Path $app) { throw "$app already exists. Delete or rename it first." }
dotnet publish "$PSScriptRoot\CruxDesk.csproj" -c Release -r win-x64 --self-contained -o $app $(if ($Version) { "-p:Version=$Version" })
if ($LASTEXITCODE) { throw 'publish failed' }
if (Test-Path "$PSScriptRoot\engine-timeline") { Copy-Item "$PSScriptRoot\engine-timeline" $app -Recurse }
Copy-Item "$PSScriptRoot\engine" $app -Recurse
Copy-Item "$PSScriptRoot\install.ps1" $app
# the guide and the license texts travel with the program
Copy-Item "$PSScriptRoot\README.md", "$PSScriptRoot\SETUP.md", "$PSScriptRoot\DEVELOPING.md", "$PSScriptRoot\RELEASE-NOTES.md", "$PSScriptRoot\THIRD-PARTY-NOTICES.txt", "$PSScriptRoot\..\LICENSE" $app
# Microsoft's C++ runtime, so the engine starts on a PC that never had it installed
$found = Get-ChildItem "$env:ProgramFiles\Microsoft Visual Studio\2022\*\VC\Redist\MSVC\*\x64\Microsoft.VC*\*.dll"
$runtime = foreach ($name in 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll', 'vcomp140.dll') { $found | Where-Object Name -eq $name | Sort-Object FullName | Select-Object -Last 1 }
if (@($runtime).Count -ne 4) { throw 'The Microsoft C++ runtime files were not found in Visual Studio.' }
Get-ChildItem $app -Directory -Filter 'engine*' | ForEach-Object { Copy-Item $runtime.FullName $_.FullName -Force }
Compress-Archive $app "$Out\CruxDesk.zip" -Force
"Built $Out\CruxDesk.zip"
