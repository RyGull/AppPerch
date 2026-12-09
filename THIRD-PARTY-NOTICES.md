# Third-party notices

AppPerch itself is licensed under the MIT License (see `LICENSE`). Release builds also contain the
following open-source components, each under its own license. They are used unmodified; their source
code is available from the links below.

| Component | Version | License | Source |
|---|---|---|---|
| LibreHardwareMonitorLib | 0.9.6 | MPL-2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| DiskInfoToolkit | 1.1.2 | MPL-2.0 | https://github.com/Blacktempel/DiskInfoToolkit |
| RAMSPDToolkit-NDD | 1.4.2 | MPL-2.0 | https://github.com/Blacktempel/RAMSPDToolkit |
| HidSharp | 2.6.4 | Apache-2.0 | https://software.seekye.com/hidsharp |
| Mono.Posix.NETStandard | 1.0.0 | MIT | https://github.com/mono/mono |
| .NET runtime, WPF, Windows Forms, System.Management and other System.* packages | 10.0 | MIT | https://github.com/dotnet |

LibreHardwareMonitorLib and the components it depends on (DiskInfoToolkit, RAMSPDToolkit-NDD, HidSharp,
Mono.Posix.NETStandard) are in the sensor service, `AppPerchSensors.exe`, which is embedded in `AppPerch.exe`
and installed to `%ProgramFiles%\AppPerch` when you turn on temperature sensors.

License texts:
- MPL-2.0: https://www.mozilla.org/MPL/2.0/
- Apache-2.0: https://www.apache.org/licenses/LICENSE-2.0
- MIT: https://opensource.org/license/mit

The PawnIO sensor driver is not part of AppPerch. It is installed separately from winget
(`namazso.PawnIO`) under its own license.
