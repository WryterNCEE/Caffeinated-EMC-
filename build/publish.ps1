# Produces a portable, self-contained Caffeinated EMC release (design-plan §14).
# Output: publish\CaffeinatedEMC-<version>\  — a folder with caffeinated.exe + the bundled .NET runtime.
# No install, no admin, no .NET required on the target PC: xcopy the folder and run caffeinated.exe.
#
# Usage:  pwsh build\publish.ps1            (version read from Caffeinated.App.csproj)
#         pwsh build\publish.ps1 -Zip       (also produce publish\CaffeinatedEMC-<version>.zip)

param([switch]$Zip)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$csproj = Join-Path $root 'src\Caffeinated.App\Caffeinated.App.csproj'

# version from Directory.Build.props (single source of truth for all assemblies)
# (one node, by path: with two PropertyGroups, Windows PowerShell's member enumeration returned
#  " 0.2.0-dev" and the folder was named "CaffeinatedEMC- 0.2.0-dev")
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$node = $props.SelectSingleNode('/Project/PropertyGroup/InformationalVersion')
if (-not $node) { $node = $props.SelectSingleNode('/Project/PropertyGroup/Version') }
$ver = if ($node -and $node.InnerText.Trim()) { $node.InnerText.Trim() } else { '0.0.0' }

$out = Join-Path $root "publish\CaffeinatedEMC-$ver"
Write-Host "Publishing Caffeinated EMC $ver -> $out"

# A fresh output folder every time. Running the published exe from here creates a CaffeinatedData beside it
# (and bench notes land here too); none of that may ride into a zip or be copied over an installed
# package - copying a publish folder over an installed one merges the two CaffeinatedData folders.
if (Test-Path $out) {
    if (Test-Path (Join-Path $out 'CaffeinatedData')) { Write-Host "Removing the CaffeinatedData that grew inside $out (it is not part of a release)" }
    Remove-Item $out -Recurse -Force
}

dotnet publish $csproj -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=false -o $out --nologo

if ($LASTEXITCODE -ne 0) { throw "publish failed" }
if (Test-Path (Join-Path $out 'CaffeinatedData')) { throw "a CaffeinatedData folder appeared inside the publish output; a release never carries lab data" }

# caffeinated-selftest rides along in the same folder: the section-14 update flow is
# "unzip alongside -> run caffeinated-selftest -> then point operators at it".
$selftest = Join-Path $root 'src\Caffeinated.SelfTest\Caffeinated.SelfTest.csproj'
dotnet publish $selftest -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=false -o $out --nologo

if ($LASTEXITCODE -ne 0) { throw "selftest publish failed" }

# caffeinated-import too: headless EMC32 -> CaffeinatedData import (same code path as File > Import) plus
# a cal-table drive/power report, so a bench PC can rebuild or inspect its data by script.
$import = Join-Path $root 'src\Caffeinated.Import\Caffeinated.Import.csproj'
dotnet publish $import -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=false -o $out --nologo

if ($LASTEXITCODE -ne 0) { throw "caffeinated-import publish failed" }

# caffeinated-emissions: radiated-emissions scans on the Keysight MXE (preliminary), with its example templates
# in emissions\ - the same CaffeinatedData, so the factors caffeinated-import --tdk brought in are the ones it scans with.
$emissions = Join-Path $root 'src\Caffeinated.Emissions\Caffeinated.Emissions.csproj'
dotnet publish $emissions -c Release -r win-x64 --self-contained `
    -p:PublishSingleFile=false -o $out --nologo

if ($LASTEXITCODE -ne 0) { throw "caffeinated-emissions publish failed" }

# Caffeinated.Link: the lab's link to its management platform (docs/toolbox-integration.md), loaded by
# caffeinated.exe when the DLL sits beside it. Private builds only: the public tree has no such project, and
# a publish from one skips this step. One DLL; its only dependencies are Caffeinated.Core and .Data, already here.
$link = Join-Path $root 'src\Caffeinated.Link\Caffeinated.Link.csproj'
if (Test-Path $link) {
    dotnet build $link -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Caffeinated.Link build failed" }
    $linkDll = Join-Path $root 'src\Caffeinated.Link\bin\Release\net8.0-windows\Caffeinated.Link.dll'
    if (-not (Test-Path $linkDll)) { throw "Caffeinated.Link.dll not found after the build: $linkDll" }
    Copy-Item $linkDll (Join-Path $out 'Caffeinated.Link.dll') -Force
    Write-Host "Caffeinated.Link.dll copied beside caffeinated.exe (the Lab tab in Settings)"
} else {
    Write-Host "no src\Caffeinated.Link: published without the lab link (a public tree)"
}

# -- licences (roadmap O-2): Caffeinated EMC's own and every redistributed component's, into licenses\.
#    Each component's files come from the package the build actually used (its version read from
#    the published caffeinated.deps.json), never retyped. A file that cannot be found is named, not skipped.
$lic = Join-Path $out 'licenses'
if (Test-Path $lic) { Remove-Item $lic -Recurse -Force }
New-Item -ItemType Directory -Force $lic | Out-Null
$missing = @()
foreach ($own in @(@('LICENSE', 'CaffeinatedEMC-LICENSE.txt'), @('NOTICE', 'CaffeinatedEMC-NOTICE.txt'), @('oss\NOTICE.public', 'CaffeinatedEMC-NOTICE.txt'))) {
    $src = Join-Path $root $own[0]
    if ((Test-Path $src) -and -not (Test-Path (Join-Path $lic $own[1]))) { Copy-Item $src (Join-Path $lic $own[1]) }
}
if (-not (Test-Path (Join-Path $lic 'CaffeinatedEMC-LICENSE.txt'))) { $missing += 'LICENSE (the Apache-2.0 text; the public repository has it)' }

$nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$deps = Get-Content (Join-Path $out 'caffeinated.deps.json') -Raw | ConvertFrom-Json
$libraries = @($deps.libraries.PSObject.Properties.Name)
$components = @(
    @{ Id = 'Microsoft.NETCore.App.Runtime.win-x64'; Key = 'runtimepack.Microsoft.NETCore.App.Runtime.win-x64'; Name = '.NET runtime'; License = 'MIT'; Url = 'https://github.com/dotnet/runtime' },
    @{ Id = 'Microsoft.WindowsDesktop.App.Runtime.win-x64'; Key = 'runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64'; Name = 'Windows Desktop runtime (WPF)'; License = 'MIT'; Url = 'https://github.com/dotnet/wpf' },
    @{ Id = 'System.IO.Ports'; Key = 'System.IO.Ports'; Name = 'System.IO.Ports'; License = 'MIT'; Url = 'https://github.com/dotnet/runtime' },
    @{ Id = 'OpenCvSharp4'; Key = 'OpenCvSharp4'; Name = 'OpenCvSharp'; License = 'Apache-2.0'; Url = 'https://github.com/shimat/opencvsharp' },
    @{ Id = 'OpenCvSharp4.runtime.win'; Key = 'OpenCvSharp4.runtime.win'; Name = 'OpenCV (native, bundled by OpenCvSharp4.runtime.win)'; License = 'Apache-2.0'; Url = 'https://github.com/opencv/opencv' },
    @{ Id = 'OpenCvSharp4.WpfExtensions'; Key = 'OpenCvSharp4.WpfExtensions'; Name = 'OpenCvSharp WPF extensions'; License = 'Apache-2.0'; Url = 'https://github.com/shimat/opencvsharp' },
    @{ Id = 'Microsoft.Web.WebView2'; Key = 'Microsoft.Web.WebView2'; Name = 'WebView2 SDK (WebView2Loader.dll and the managed wrappers; the Edge WebView2 Runtime itself is not redistributed)'; License = 'BSD-3-Clause'; Url = 'https://github.com/MicrosoftEdge/WebView2Feedback' }
)
$index = @('# Third-party components in this folder', '',
           'Caffeinated EMC is licensed under the Apache License 2.0 (CaffeinatedEMC-LICENSE.txt, CaffeinatedEMC-NOTICE.txt).',
           'It redistributes the components below. Their licence files, where the package ships them, are in',
           'this folder under the component''s name; an Apache-2.0 component''s licence is the same text as Caffeinated EMC''s.', '',
           '| Component | Version | Licence | Source | Files here |', '|---|---|---|---|---|')
foreach ($c in $components) {
    $entry = $libraries | Where-Object { $_ -like "$($c.Key)/*" } | Select-Object -First 1
    if (-not $entry) { $missing += "$($c.Name): not in caffeinated.deps.json"; continue }
    $version = $entry.Split('/')[1]
    $dir = Join-Path $nuget (Join-Path $c.Id.ToLowerInvariant() $version)
    $copied = @()
    foreach ($f in @('LICENSE', 'LICENSE.TXT', 'LICENSE.md', 'THIRD-PARTY-NOTICES.TXT', 'NOTICE', 'NOTICE.txt')) {
        $src = Join-Path $dir $f
        $name = "$($c.Id)-$f"
        if ((Test-Path $src) -and -not ($copied -contains $name)) {
            Copy-Item $src (Join-Path $lic $name); $copied += $name
        }
    }
    if ($copied.Count -eq 0 -and $c.License -ne 'Apache-2.0') { $missing += "$($c.Name) ${version}: no licence file in $dir" }
    $files = if ($copied.Count -gt 0) { ($copied | ForEach-Object { '`' + $_ + '`' }) -join ', ' } else { 'none in the package: Apache-2.0, the text in CaffeinatedEMC-LICENSE.txt' }
    $index += "| $($c.Name) | $version | $($c.License) | $($c.Url) | $files |"
}
# OpenCV's video I/O plugin is an FFmpeg build (LGPL 2.1+), shipped by OpenCvSharp4.runtime.win as its own DLL: named here
# with its source, as the LGPL asks; it is dynamically linked and can be replaced by the user (oss/licenses.md)
$ffmpeg = Get-ChildItem $out -Filter 'opencv_videoio_ffmpeg*.dll' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($ffmpeg) {
    $index += "| FFmpeg (OpenCV video I/O plugin, ``$($ffmpeg.Name)``) | OpenCV's build | LGPL-2.1-or-later, dynamically linked | https://ffmpeg.org · https://github.com/opencv/opencv_3rdparty | the DLL itself (replaceable); licence text: https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html |"
}
$index += @('', 'VISA libraries (NI, Keysight, R&S) are not redistributed: Caffeinated EMC loads the one installed on the PC.')
[IO.File]::WriteAllLines((Join-Path $lic 'THIRD-PARTY-NOTICES.md'), $index)
if ($missing.Count -gt 0) { $missing | ForEach-Object { Write-Warning "licences: $_" } }

if ($Zip) {
    # ($zipPath, not $zip: PS variables are case-insensitive and $zip would
    # clobber the [switch]$Zip parameter)
    $zipPath = Join-Path $root "publish\CaffeinatedEMC-$ver.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    Compress-Archive -Path "$out\*" -DestinationPath $zipPath
    Write-Host "Zipped -> $zipPath"

    # Checksum beside the zip (sha256sum format). The in-app updater refuses any release
    # that doesn't publish one, so every release carries CaffeinatedEMC-<ver>.zip.sha256.
    $hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $sumPath = "$zipPath.sha256"
    [IO.File]::WriteAllText($sumPath, "$hash  CaffeinatedEMC-$ver.zip`n")
    Write-Host "SHA-256 -> $sumPath ($hash)"
}

Write-Host "Done. Run: $out\caffeinated.exe"
Write-Host "For a shared data folder across versions, set CAFFEINATED_DATA before launch (design-plan §14)."
