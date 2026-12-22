<p align="center"><img src="docs/images/logo.png" width="640" alt="AppPerch logo: a desktop monitor with app icons and a RAM widget perched on a branch that runs into the AppPerch wordmark"></p>

AppPerch is an independent project, written from scratch. It isn't affiliated with Punk Labs or RocketDock, or with Microsoft. AppPerch is a modern, customizable application dock for Windows 10 (version 1809 or later) and 11, inspired by RocketDock and rebuilt on .NET 10 / WPF.

![AppPerch on the bottom edge: pinned and running apps magnify under the cursor, a chat app is highlighted in orange because it needs attention, with a Downloads stack and clock, CPU, RAM and network widgets](docs/images/dock.png)

<details open>
<summary><b>Built-in themes</b></summary>

![The six built-in themes: Fluent Dark, Fluent Light, Glass, Classic Shelf, Minimal and Solid Dark](docs/images/themes.png)
</details>

<details open>
<summary><b>Widgets</b></summary>

![Widgets: clock, CPU and GPU usage with temperature, RAM, CPU temperature, network speed, volume, weather, now playing and the network kill switch (live and killed)](docs/images/widgets.png)
</details>

<details open>
<summary><b>Hover panels</b></summary>

![Widget hover panels in Fluent Dark: clock with a month calendar, CPU and GPU usage rings with temperature and 30-second graphs, memory, network, Recycle Bin, battery, volume, weather, the network kill switch, and now playing with previous, play/pause and next buttons and the app's volume slider](docs/images/hover-panels.png)
</details>

<details open>
<summary><b>Settings</b></summary>

![One Settings window for every dock: the dock picker switching between the main and top docks on the General tab, and the sensor service status on the Widgets tab](docs/images/settings.png)
</details>

<sub>The dock, theme, widget and Settings images are mockups drawn from AppPerch's rendering code (`docs/mockups`); app icons are generic placeholders, and AppPerch shows your real app icons. The hover panels are rendered by AppPerch itself on Windows with sample data.</sub>

## Features

- **Magnifying dock** on any screen edge and monitor, with smooth or parabolic zoom, adjustable size, spacing, zoom amount and speed.
- **Running apps**: indicators, window-count badges, unpinned apps shown automatically, click to focus or minimize, window cycling, and **live window previews**.
- **Attention alerts**: when an app flashes its taskbar button (a new chat message, an incoming call, a reminder), its icon bounces or pulses and stays highlighted in orange until you switch to it.
- **Stacks**: pin a folder and it pops out as a grid, fan or list. Drag files out of it.
- **Widgets**: clock (AM/PM, opens the calendar), CPU / GPU / RAM usage, CPU / GPU / RAM temperature, combined usage + temperature widgets, network up/down, network kill switch, volume (scroll to change, click to mute), weather (Open-Meteo, no account needed), now playing (album art, play/pause, next track), Snipping Tool, RAM, Recycle Bin, power menu, show desktop, battery.
- **Hover panels**: rest the cursor on a widget and a large panel opens beside it: usage rings, temperatures and 30-second graphs for CPU, GPU, memory and network, the week number and a month calendar for the clock, today's range, humidity and wind for weather, and large readouts for volume, battery, Recycle Bin and the kill switch. Panels use the theme's colours and font size and never take focus.
- **Media controls**: the now playing panel has previous, play/pause and next buttons and a volume slider with mute for the playing app (its own volume, as in the Windows volume mixer, not the system volume).
- **Themes**: acrylic, Mica, blur, solid, gradient + reflection, or none. Follows Windows light/dark mode and the accent colour. Themes are JSON files you can share.
- **Multiple docks**: e.g. top and bottom, each with its own items and look, all set up from one Settings window (pick the dock at the top).
- **Lock items** (Settings → Behavior or the dock's right-click menu): stops dragging, adding, pinning and removing on that dock, while icons, labels and widget options can still be changed.
- **Bring to front on hover** when the dock sits behind windows.
- **Auto-hide**: auto-hide, hide when a window overlaps, or reserve screen space like the taskbar. Hides behind full-screen apps.
- **Add from installed apps**: pick any Start-menu app, Store apps included.
- **Drag & drop**: reorder, drag off to remove, drop from Explorer to pin, drop files onto an app to open them with it.
- Global show/hide hotkey, tray icon, start with Windows, and backup/restore of all docks in one file.

## Install

Download the latest build from [Releases](../../releases):

| File | Use |
|---|---|
| `AppPerch-vX.Y.Z-Setup.exe` | **Installer (recommended).** Per-user install, no admin prompt. Starts AppPerch at sign-in, adds a Start menu shortcut, and registers an uninstaller in Settings → Apps. |
| `AppPerch-vX.Y.Z-win-x64-portable.exe` | Self-contained single exe, no install or .NET needed (~70 MB). |
| `AppPerch-vX.Y.Z-win-x64-framework-dependent.zip` | Small exe; needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). |

The installer puts AppPerch in `%LOCALAPPDATA%\Programs\AppPerch` and adds it to `HKCU\...\CurrentVersion\Run`, so it loads every time you sign in. You can turn that off in the installer or later under Settings → General → *Start AppPerch when I sign in*. For a silent install, run `AppPerch-vX.Y.Z-Setup.exe /S`; to uninstall silently, run `"%LOCALAPPDATA%\Programs\AppPerch\Uninstall.exe" /S`.

Right-click the dock or the tray icon for options. Settings live in `%APPDATA%\AppPerch`.

Builds are not code-signed yet, so SmartScreen will warn on first run (More info → Run anyway). To check a download, each release has `SHA256SUMS.txt` (also in the release notes) and a GitHub build provenance attestation that ties every file to this repository and the commit it was built from:

```powershell
Get-FileHash .\AppPerch-vX.Y.Z-Setup.exe -Algorithm SHA256
gh attestation verify .\AppPerch-vX.Y.Z-Setup.exe --repo RyGull/AppPerch
```

## Updates

AppPerch checks its GitHub releases a minute after it starts and once a day, and shows a notification when there's a new version. Install it from the notification, the tray menu or Settings → About, or turn on *Install updates automatically*. Settings → About also has *Check for updates* and a switch to turn the checks off.

The installed version runs the new `Setup.exe` in the background (`/S /UPDATE`: no admin prompt, and your startup, shortcut and sensor choices stay as they are). The portable and framework-dependent builds replace their own exe. Either way AppPerch closes for a few seconds and starts again. Before anything runs, AppPerch checks the download against the release's `SHA256SUMS.txt`, and checks that file's signature (`SHA256SUMS.txt.sig`, made by the release build) against a key built into AppPerch. The sensor service is updated separately from Settings → Widgets, since that needs administrator permission.

## Temperatures

Reading temperatures needs administrator rights, but AppPerch itself always runs with your normal rights. Temperatures come from a small **sensor service** instead:

1. **The sensor service** (`AppPerchSensors.exe`). The installer adds it, or use Settings → Widgets → *Install sensor service*. It's copied to `C:\Program Files\AppPerch` and started with Windows as SYSTEM by the scheduled task *AppPerch Sensors*. It only serves readings: the dock reads them from a pipe that other programs can't write to. Installing, updating and removing it each ask for administrator permission once. It's embedded in `AppPerch.exe`, so the portable exe can install it too.
2. **The PawnIO driver**, for CPU and memory temperatures. The installer can add it, or use Settings → Widgets → *Install PawnIO sensor driver*. Both use `winget install namazso.PawnIO`.

GPU temperature needs the sensor service but not PawnIO. After updating AppPerch, Settings → Widgets offers *Update sensor service* when the installed service is from another version.

## Usage

| Action | Result |
|---|---|
| Click | Launch, focus, or (if active) minimize |
| Shift+click / middle-click | New instance |
| Ctrl+Shift+click | Run as administrator |
| Mouse wheel over an app | Cycle its windows |
| Mouse wheel over the volume widget | Change the volume in 2% steps (click to mute) |
| Click / middle-click the now playing widget | Play or pause / next track |
| Rest the cursor on a widget | Open its hover panel (follows *Show labels*) |
| Move onto the now playing panel | Previous / play-pause / next; drag, click or scroll the slider to set the app's volume |
| Drag an icon | Reorder; drag up and away to remove |
| Drop a file/folder between icons | Pin it (folders become stacks) |
| Drop files onto an app | Open them with that app |
| Right-click | Item and dock menu |
| Right-click → Fix icon… | Pick a different icon from the program's folder (exe/dll icons, .ico/.png, Store logos) |
| Ctrl+Alt+D | Show / hide the dock (configurable) |

## Build

Requires the .NET 10 SDK.

```bash
dotnet build src/AppPerch/AppPerch.csproj -c Release
```

```bash
dotnet publish src/AppPerch/AppPerch.csproj -c Release -r win-x64 -p:SelfContained=true -p:PublishSingleFile=true -o publish
```

Installer (needs [NSIS](https://nsis.sourceforge.io) 3; `makensis` also runs on Linux):

```bash
makensis -DVERSION=0.1.0 -DSRC_EXE=../publish/AppPerch.exe -DOUT_FILE=../publish/AppPerch-0.1.0-Setup.exe installer/AppPerch.nsi
```

The project builds on Linux and macOS too (`EnableWindowsTargeting`), but only runs on Windows. The UI is written in C# rather than XAML so that cross-platform builds work.

## Theme files

Drop a `.json` file into `%APPDATA%\AppPerch\Themes`:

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

AppPerch is open source under the [MIT License](LICENSE). Release builds bundle third-party components under their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
