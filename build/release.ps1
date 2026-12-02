# Cuts a release (change control, design-plan 12.1; roadmap T-1): refuses a dirty tree, runs the
# tests, sets the version (drops -dev), commits and tags vX.Y.Z - and with -Push, pushes the tag.
# CI then builds THE release from the tag: the zip, its SHA-256, the validation record run from the
# published build and the test results, all attached to the GitHub Release. Those are what the lab
# files. Nothing built on this PC is a release artifact (its hash would not be the one installed).
# NOTE: keep this file ASCII-only (PS 5.1 misparses BOM-less UTF-8 punctuation).
#
# Usage:  pwsh build\release.ps1 -Version 0.3.0           bump, test, commit, tag (local)
#         pwsh build\release.ps1 -Version 0.3.0 -Push     ... and push the tag: CI makes the release
#         pwsh build\release.ps1 -Version 0.3.0 -Rehearse no git change: tests, a local publish and
#                                                         the validation record, to check before tagging

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [switch]$Push,
    [switch]$Rehearse
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must be X.Y.Z (got '$Version')" }

$dirty = git status --porcelain --untracked-files=no
if ($dirty) {
    throw ("Working tree has uncommitted changes - a release is built from a clean, committed tree:`n" + ($dirty -join "`n"))
}

dotnet test tests\Caffeinated.Tests -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Tests failed - no release.' }

if ($Rehearse) {
    & (Join-Path $PSScriptRoot 'publish.ps1') -Zip
    if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
    [xml]$propsXml = Get-Content (Join-Path $root 'Directory.Build.props')
    $built = $propsXml.SelectSingleNode('/Project/PropertyGroup/InformationalVersion').InnerText.Trim()
    $env:CAFFEINATED_DATA = Join-Path ([IO.Path]::GetTempPath()) ('caffeinated-rehearse-' + [guid]::NewGuid().ToString('n'))
    & (Join-Path $root "publish\CaffeinatedEMC-$built\caffeinated-selftest.exe") --validate (Join-Path $root 'publish')
    $validateExit = $LASTEXITCODE
    Write-Host ''
    Write-Host "Rehearsal of v$Version on $($built): nothing committed or tagged. The release build check fails here by design"
    Write-Host '(a -dev build is not a release); every other check must pass. Do NOT file this zip - CI builds the release.'
    Write-Host "  validation exit $validateExit"
    return
}

if (git tag -l "v$Version") { throw "Tag v$Version already exists" }
$props = Join-Path $root 'Directory.Build.props'
$xml = Get-Content $props -Raw
$xml = $xml -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"
$xml = $xml -replace '<InformationalVersion>[^<]*</InformationalVersion>', "<InformationalVersion>$Version</InformationalVersion>"
[IO.File]::WriteAllText($props, $xml)
git add $props
git commit -q -m "Release v$Version"
git tag -a "v$Version" -m "Caffeinated EMC v$Version"
Write-Host "Committed and tagged v$Version"

if ($Push) {
    git push --follow-tags
    if ($LASTEXITCODE -ne 0) { throw 'push failed - the tag is local; push it by hand when the remote is reachable' }
    Write-Host 'Pushed. CI builds the release from the tag; file the zip SHA-256, the validation record and the test results'
    Write-Host 'attached to the GitHub Release.'
} else {
    Write-Host 'Local only. When ready: git push --follow-tags (CI then builds and attaches the release).'
}
Write-Host 'Then set InformationalVersion in Directory.Build.props to <next>-dev and commit.'
