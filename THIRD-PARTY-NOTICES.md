# Third-party notices

Quick Sweep itself is released under the [MIT license](LICENSE). The release zip bundles the libraries below, unmodified, next to `QuickSweep.exe`. Each keeps its own license.

| Library | Version | License | Source |
|---|---|---|---|
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| BlackSharp.Core | 1.0.7 | MPL-2.0 | https://github.com/Blacktempel/BlackSharp |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp | 2.6.4 | Apache-2.0 | https://software.seekye.com/hidsharp |
| Mono.Posix.NETStandard (with its native `MonoPosixHelper`) | 1.0.0 | MIT | https://github.com/mono/mono.posix |
| System.IO.Ports | 10.0.3 | MIT | https://github.com/dotnet/dotnet |
| System.Management | 10.0.2 | MIT | https://github.com/dotnet/dotnet |

Copies of the license texts are in the [`licenses`](licenses) folder (and in the release zip). The four MPL-2.0 libraries are used as unmodified binaries from NuGet. The Mozilla Public License 2.0 applies to those files only; it does not apply to the rest of Quick Sweep. The complete source of each of them is available at the addresses above, and the license text is at https://www.mozilla.org/MPL/2.0/. The Apache License 2.0 text for HidSharp is at https://www.apache.org/licenses/LICENSE-2.0 and ships inside the NuGet package (`LICENSE.txt`). The MIT licenses of the Microsoft and Mono packages are at https://licenses.nuget.org/MIT.

## Linux build

The Linux download (`quicksweep`) is self-contained: it carries the libraries below, unmodified, next to the program.

| Library | Version | License | Source |
|---|---|---|---|
| Avalonia (with Avalonia.Desktop, Themes.Fluent, Headless, Fonts.Inter) | 12.2.2 | MIT | https://github.com/AvaloniaUI/Avalonia |
| SkiaSharp (with Skia, BSD-3-Clause) | 3.119.4 | MIT | https://github.com/mono/SkiaSharp |
| HarfBuzzSharp (with HarfBuzz, MIT) | 8.3.1.3 | MIT | https://github.com/mono/SkiaSharp |
| MicroCom.Runtime | 0.11.7 | MIT | https://github.com/kekekeks/MicroCom |
| Tmds.DBus.Protocol | 0.95.2 | MIT | https://github.com/tmds/Tmds.DBus |
| .NET runtime | 10.0 | MIT | https://github.com/dotnet/dotnet |
| Inter (the interface font) | as shipped with Avalonia.Fonts.Inter | SIL Open Font License 1.1 | https://github.com/rsms/inter |

The license texts are in the [`licenses`](licenses) folder, which is also in the download: [MIT with the copyright lines of these libraries](licenses/Linux-libraries-MIT.txt), [Inter](licenses/Inter-OFL.txt), [the parts inside SkiaSharp and HarfBuzzSharp](licenses/SkiaSharp-HarfBuzzSharp-third-party.txt) (Skia, HarfBuzz and others) and [the parts inside the .NET runtime](licenses/dotnet-runtime-third-party.txt).

## Not bundled

- **.NET 10 Desktop Runtime** (MIT, Microsoft): installed on request by `install.ps1` through `winget`; not part of the zip.
- **PawnIO** (https://pawnio.eu, by namazso): the signed kernel driver that LibreHardwareMonitor uses to read the CPU temperature. It is installed on request by `install.ps1` through `winget` (`namazso.PawnIO`) under its own license, which you accept with that package. It is not in this repository or in the zip.
- **NVIDIA Management Library (NVML)**: `nvml.dll` ships with the NVIDIA display driver; Quick Sweep only calls it, it is not redistributed.
