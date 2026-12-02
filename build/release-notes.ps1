# Extracts one version's section from CHANGELOG.md as release notes (used by CI when it
# creates a GitHub Release from a vX.Y.Z tag). Falls back to a pointer at the changelog.
# NOTE: keep this file ASCII-only (PS 5.1 misparses BOM-less UTF-8 punctuation).
#
# Usage:  pwsh build\release-notes.ps1 -Version 0.3.0 -Out publish\release-notes.md

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [Parameter(Mandatory = $true)][string]$Out
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$lines = Get-Content (Join-Path $root 'CHANGELOG.md') -Encoding utf8

$start = -1
for ($i = 0; $i -lt $lines.Count; $i++) {
    if ($lines[$i] -match ('^## \[' + [regex]::Escape($Version) + '\]')) { $start = $i; break }
}

$body = @()
if ($start -ge 0) {
    for ($j = $start + 1; $j -lt $lines.Count; $j++) {
        if ($lines[$j] -match '^## \[') { break }
        $body += $lines[$j]
    }
}
if (($body -join '').Trim().Length -eq 0) {
    $body = @("See CHANGELOG.md for the changes in $Version.")
}

$footer = @(
    '',
    '---',
    "Install: download CaffeinatedEMC-$Version.zip, unzip it to its own folder (for example beside your current CaffeinatedEMC-x.y.z), run caffeinated.exe.",
    'Already running Caffeinated EMC? Help > Check for updates installs this release side-by-side; your current version stays as the rollback.',
    "Verify by hand: the SHA-256 of the zip is in CaffeinatedEMC-$Version.zip.sha256."
)

$dir = Split-Path $Out -Parent
if ($dir) { New-Item -ItemType Directory -Force $dir | Out-Null }
[IO.File]::WriteAllText($Out, (($body + $footer) -join "`n").Trim() + "`n")
Write-Host "Release notes -> $Out"
