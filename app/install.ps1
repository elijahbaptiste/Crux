# Copies this folder to your user programs folder and adds a Start menu shortcut. No admin rights needed.
# Run it from the unzipped CruxDesk folder. To remove: delete that folder and the shortcut.
param([string]$To = "$env:LOCALAPPDATA\Programs\CruxDesk",
      [string]$StartMenu = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs")
$ErrorActionPreference = 'Stop'
if (-not (Test-Path "$PSScriptRoot\CruxDesk.exe")) { throw 'Run this from the unzipped CruxDesk folder.' }
if (Test-Path "$To\CruxDesk.exe") { Write-Host 'Updating the installed copy. Chats and profiles are kept.' }
New-Item -ItemType Directory -Force $To, $StartMenu | Out-Null
Get-ChildItem $PSScriptRoot -Exclude data | Copy-Item -Destination $To -Recurse -Force
$link = (New-Object -ComObject WScript.Shell).CreateShortcut("$StartMenu\CruxDesk.lnk")
$link.TargetPath = "$To\CruxDesk.exe"; $link.WorkingDirectory = $To; $link.Save()
"Installed to $To"
