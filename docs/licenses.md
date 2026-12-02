# Dependency license inventory

Per design-plan §12.7. Updated whenever a package is added. All dependencies must be
permissive (Apache-2.0/MIT/BSD) and vendorable offline (bench PC has no internet).

**As of P0 exit (v0.1.0): Caffeinated EMC ships with ZERO third-party packages.** The only
dependencies are the .NET 8 runtime (bundled by self-contained publish) and the test
stack (xunit, dev-time only, never distributed). Graphing is hand-rolled (§7.2 decided
against OxyPlot for exactly this reason).

| Dependency | License | Used for | Status |
|------------|---------|----------|--------|
| .NET 8 runtime (self-contained) | MIT | Platform | **In use (P0)** |
| System.IO.Ports | MIT (Microsoft platform extension) | Serial EUT monitor channel (P1.5) + future Prologix transport | **In use (P1.5)** — first-party Microsoft, ships in the release folder |
| xunit + Microsoft.NET.Test.Sdk | Apache-2.0 / MIT | Unit tests — dev-time only, not in releases | **In use (P0)** |
| ~~OxyPlot~~ | ~~MIT~~ | ~~Graphing~~ | **Rejected (§7.2 decided: hand-rolled SweepChartControl, zero deps)** |
| OpenCvSharp4 + OpenCvSharp4.runtime.win (bundles OpenCV native) | Apache-2.0 (OpenCV: Apache-2.0) | Video EUT monitoring engine (§10.6) — contained in Caffeinated.Video; Caffeinated.Drivers stays dependency-free | **In use** — the first true third-party package. Adds ~100 MB of native OpenCV to the release folder once the app references it |
| FFmpeg (OpenCV's video I/O plugin, `opencv_videoio_ffmpeg*_64.dll`, shipped inside OpenCvSharp4.runtime.win) | LGPL 2.1 or later (OpenCV's own FFmpeg build, dynamically linked, no GPL components) | Decoding and encoding the evidence clips (MJPG .avi) and any clip the scorer reads | **In use, dynamically linked** — LGPL obligations met by shipping it as its own DLL a user can replace, naming it in THIRD-PARTY-NOTICES.md with the source (https://ffmpeg.org, OpenCV's build at https://github.com/opencv/opencv_3rdparty), and never linking it statically. Decision 2026-10-06: acceptable under the "LGPL dynamic is negotiable" line below |
| Microsoft.Web.WebView2 (SDK: the managed wrappers and WebView2Loader.dll) | BSD-3-Clause | The report layout preview (ReportLayoutWindow) | **In use** (2026-10-22): the SDK ships in the release folder and is named in THIRD-PARTY-NOTICES.md; the Edge WebView2 Runtime it drives is part of current Windows 10/11 and is NOT redistributed |
| OpenCvSharp4.WpfExtensions | Apache-2.0 | Showing OpenCV frames in WPF (BitmapSource conversion) | **In use**: managed only, same source and licence as OpenCvSharp |
| VISA (NI / Keysight / R&S) | Vendor EULA — **runtime dependency on the lab PC only, never distributed** | Instrument I/O | In use (diagnostics; app at P1) |

Rules:
- No GPL/LGPL-static dependencies (keeps Apache-2.0 distribution clean; LGPL dynamic is negotiable if ever needed — record the decision here).
- Vendor VISA libraries are loaded from the user's machine at runtime (§11.5 dynamic loading) and are never redistributed with Caffeinated EMC.
