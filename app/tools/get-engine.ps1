param([string]$Pin = "$PSScriptRoot\..\engine-package.json", [string]$Into = "$PSScriptRoot\..", [string]$From)
$ErrorActionPreference = 'Stop'
$want = Get-Content $Pin -Raw | ConvertFrom-Json
if ($want.tag -notmatch '^engine-[\w.-]+$' -or $want.asset -notmatch '^[\w.-]+\.zip$' -or $want.sha256 -notmatch '^[0-9a-fA-F]{64}$') {
    throw "No engine package is pinned in app\engine-package.json, so nothing was released. See 'Releases' in app\DEVELOPING.md."
}
if (Test-Path "$Into\engine") { throw "$Into\engine already exists. It is not overwritten." }
$work = Join-Path ([IO.Path]::GetTempPath()) "cruxdesk-engine-$([guid]::NewGuid())"
New-Item -ItemType Directory $work | Out-Null
try {
    if ($From) { Copy-Item $From "$work\$($want.asset)" }
    else {
        gh release download $want.tag --repo elijahbaptiste/Crux --pattern $want.asset --dir $work
        if ($LASTEXITCODE) { throw "Could not download $($want.asset) from the $($want.tag) release, so nothing was released." }
    }
    $hash = (Get-FileHash "$work\$($want.asset)" -Algorithm SHA256).Hash
    if ($hash -ne $want.sha256) { throw "The engine package does not match its pinned SHA-256 (got $hash), so nothing was released." }
    Expand-Archive "$work\$($want.asset)" "$work\files"
    if (-not (Test-Path "$work\files\engine\llama-server.exe")) { throw 'The engine package has no engine\llama-server.exe, so nothing was released.' }
    if (Get-ChildItem "$work\files" -Recurse -Filter llama-server.runtimeconfig.json) { throw 'The engine package holds the stand-in test engine, so nothing was released.' }
    foreach ($folder in 'engine', 'engine-timeline') {
        if (Test-Path "$work\files\$folder") { Copy-Item "$work\files\$folder" "$Into\$folder" -Recurse }
    }
    "Engine package $($want.tag) matches its SHA-256."
} finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
