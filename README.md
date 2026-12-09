# WinDock

A modern, customisable application dock for Windows 10 and 11, inspired by RocketDock and rebuilt on .NET 10 / WPF.

![icon](src/WinDock/Assets/WinDock.png)

![WinDock on the bottom edge: pinned and running apps magnify under the cursor, with a Downloads stack and clock, CPU, RAM and network widgets](docs/images/dock.png)

<details open>
<summary><b>Built-in themes</b></summary>

![The six built-in themes: Fluent Dark, Fluent Light, Glass, Classic Shelf, Minimal and Solid Dark](docs/images/themes.png)
</details>

<details open>
<summary><b>Widgets</b></summary>

![Widgets: clock, CPU and GPU usage with temperature, RAM, CPU temperature, network speed and the network kill switch (live and killed)](docs/images/widgets.png)
</details>

<details open>
<summary><b>Settings</b></summary>

![One Settings window for every dock: the dock picker switching between the main and top docks on the General tab, and the sensor service status on the Widgets tab](docs/images/settings.png)
</details>

<sub>Images are mockups drawn from WinDock's rendering code (`docs/mockups`). App icons are generic placeholders; WinDock shows your real app icons.</sub>

## Features

- **Magnifying dock** on any screen edge and monitor, with smooth or parabolic zoom, adjustable size, spacing, zoom amount and speed.
- **Running apps**: indicators, window-count badges, unpinned apps shown automatically, click to focus or minimize, window cycling, and **live window previews**.
- **Stacks**: pin a folder and it pops out as a grid, fan or list. Drag files out of it.
- **Widgets**: clock (AM/PM, opens the calendar), CPU / GPU / RAM usage, CPU / GPU / RAM temperature, combined usage + temperature widgets with hover detail cards, network up/down, network kill switch, Snipping Tool, RAM, Recycle Bin, power menu, show desktop, battery.
- **Themes**: acrylic, Mica, blur, solid, gradient + reflection, or none. Follows Windows light/dark mode and the accent colour. Themes are JSON files you can share.
- **Multiple docks**: e.g. top and bottom, each with its own items and look, all set up from one Settings window (pick the dock at the top).
- **Bring to front on hover** when the dock sits behind windows.
- **Auto-hide**: auto-hide, hide when a window overlaps, or reserve screen space like the taskbar. Hides behind full-screen apps.
- **Add from installed apps**: pick any Start-menu app, Store apps included.
- **Drag & drop**: reorder, drag off to remove, drop from Explorer to pin, drop files onto an app to open them with it.
- Global show/hide hotkey, tray icon, start with Windows, and backup/restore of all docks in one file.

## Install

Download the latest build from [Releases](../../releases):

| File | Use |
|---|---|
| `WinDock-vX.Y.Z-Setup.exe` | **Installer (recommended).** Per-user install, no admin prompt. Starts WinDock at sign-in, adds a Start menu shortcut, and registers an uninstaller in Settings → Apps. |
| `WinDock-vX.Y.Z-win-x64-portable.exe` | Self-contained single exe, no install or .NET needed (~70 MB). |
| `WinDock-vX.Y.Z-win-x64-framework-dependent.zip` | Small exe; needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). |

The installer puts WinDock in `%LOCALAPPDATA%\Programs\WinDock` and adds it to `HKCU\...\CurrentVersion\Run`, so it loads every time you sign in. You can turn that off in the installer or later under Settings → General → *Start WinDock when I sign in*. For a silent install, run `WinDock-vX.Y.Z-Setup.exe /S`; to uninstall silently, run `"%LOCALAPPDATA%\Programs\WinDock\Uninstall.exe" /S`.

Right-click the dock or the tray icon for options. Settings live in `%APPDATA%\WinDock`.

Builds are not code-signed yet, so SmartScreen will warn on first run (More info → Run anyway). To check a download, each release has `SHA256SUMS.txt` (also in the release notes) and a GitHub build provenance attestation that ties every file to this repository and the commit it was built from:

```powershell
Get-FileHash .\WinDock-vX.Y.Z-Setup.exe -Algorithm SHA256
gh attestation verify .\WinDock-vX.Y.Z-Setup.exe --repo RyGull/Windows-Dock
```

## Temperatures

Reading temperatures needs administrator rights, but WinDock itself always runs with your normal rights. Temperatures come from a small **sensor service** instead:

1. **The sensor service** (`WinDockSensors.exe`). The installer adds it, or use Settings → Widgets → *Install sensor service*. It's copied to `C:\Program Files\WinDock` and started with Windows as SYSTEM by the scheduled task *WinDock Sensors*. It only serves readings: the dock reads them from a pipe that other programs can't write to. Installing, updating and removing it each ask for administrator permission once. It's embedded in `WinDock.exe`, so the portable exe can install it too.
2. **The PawnIO driver**, for CPU and memory temperatures. The installer can add it, or use Settings → Widgets → *Install PawnIO sensor driver*. Both use `winget install namazso.PawnIO`.

GPU temperature needs the sensor service but not PawnIO. After updating WinDock, Settings → Widgets offers *Update sensor service* when the installed service is from another version.

The administrator mode of WinDock 0.2–0.6 is gone. Its logon task started WinDock elevated with no prompt from a folder any program running as you could write to. WinDock 0.7 removes that task (the installer does it right away; otherwise the dock does it the next time the task runs) and keeps start-at-sign-in through the normal Run key.

## Usage

| Action | Result |
|---|---|
| Click | Launch, focus, or (if active) minimize |
| Shift+click / middle-click | New instance |
| Ctrl+Shift+click | Run as administrator |
| Mouse wheel over an app | Cycle its windows |
| Drag an icon | Reorder; drag up and away to remove |
| Drop a file/folder between icons | Pin it (folders become stacks) |
| Drop files onto an app | Open them with that app |
| Right-click | Item and dock menu |
| Right-click → Fix icon… | Pick a different icon from the program's folder (exe/dll icons, .ico/.png, Store logos) |
| Ctrl+Alt+D | Show / hide the dock (configurable) |

## Build

Requires the .NET 10 SDK.

```bash
dotnet build src/WinDock/WinDock.csproj -c Release
```

```bash
dotnet publish src/WinDock/WinDock.csproj -c Release -r win-x64 -p:SelfContained=true -p:PublishSingleFile=true -o publish
```

Installer (needs [NSIS](https://nsis.sourceforge.io) 3; `makensis` also runs on Linux):

```bash
makensis -DVERSION=0.1.0 -DSRC_EXE=../publish/WinDock.exe -DOUT_FILE=../publish/WinDock-0.1.0-Setup.exe installer/WinDock.nsi
```

The project builds on Linux and macOS too (`EnableWindowsTargeting`), but only runs on Windows. The UI is written in C# rather than XAML so that cross-platform builds work.

## Theme files

Drop a `.json` file into `%APPDATA%\WinDock\Themes`:

```json
{
  "Name": "Midnight",
  "IsDark": true,
  "Backdrop": "Acrylic",
  "BackgroundColor": "#90101828",
  "BorderColor": "#40FFFFFF",
  "CornerRadius": 20,
  "Padding": 8,
  "Indicator": "Bar",
  "ActiveIndicatorColor": "accent",
  "Reflection": false
}
```

`Backdrop`: `None`, `Solid`, `Gradient`, `Acrylic`, `Mica`, `Blur`. `Indicator`: `Dot`, `Bar`, `Glow`, `None`. Colours are `#AARRGGBB`, `#RRGGBB`, or `accent`.

## Contributing

Issues and pull requests are welcome. Build instructions are above; `CLAUDE.md` has notes on the code layout and design rules.

## License

WinDock is open source under the [MIT License](LICENSE). Release builds bundle third-party components under their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
