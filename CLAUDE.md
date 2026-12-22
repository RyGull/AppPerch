# AppPerch: working notes for Claude

A RocketDock-style dock for Windows: C# / WPF on .NET 10 (`net10.0-windows`). The UI is code-only (no XAML) so it compiles on Linux with `EnableWindowsTargeting`.

## Git & releases (owner's standing instructions)

- **Always commit and push to `main`.** Don't use feature branches unless asked.
- **Track version numbers.** Every change that ships bumps `<Version>` in `src/AppPerch/AppPerch.csproj` (SemVer: patch = fixes, minor = features, major = breaking settings/theme format) and adds a matching section at the top of `CHANGELOG.md` (`## [x.y.z] - YYYY-MM-DD`).
- **Push a release for each version.** Releases are automated: every push to `main` runs `.github/workflows/build.yml`. The `build` job (`windows-latest`, read-only token) builds everything and uploads `dist/`. The `release` job (`ubuntu-latest`, push to `main` only, the only job with write, `id-token` and `attestations` permissions) runs if the csproj `<Version>` has no GitHub release yet: it checks `SHA256SUMS.txt`, records build provenance attestations, tags the commit `vX.Y.Z` and publishes `AppPerch-vX.Y.Z-Setup.exe`, `-win-x64-portable.exe`, `-win-x64-framework-dependent.zip`, `SHA256SUMS.txt` and `SHA256SUMS.txt.sig` (ECDSA P-256 signature made with the `UPDATE_SIGNING_KEY` repo secret; the job fails without it). Notes come from the CHANGELOG via `scripts/release-notes.ps1`, with the checksums and verification steps appended. Releases are published as normal (Latest) releases, not pre-releases. So shipping means bumping the version, updating the CHANGELOG, and pushing to `main`. The workflow fails if the CHANGELOG has no section for the version.
  - Actions are pinned to commit SHAs with the version in a trailing comment; Dependabot (`.github/dependabot.yml`) proposes updates. Keep new actions pinned the same way, and keep `persist-credentials: false` on checkout. NSIS comes from Chocolatey at a pinned version.
  - Claude cloud sessions cannot push tags or create releases themselves (the proxy and API refuse with 403), so leave that to CI. Don't try to work around it.
  - After pushing, check the run with `gh api "repos/RyGull/AppPerch/actions/runs?per_page=3"` and report the release URL, or the failure.
- Never leave the csproj version, CHANGELOG and git tag out of step.
- **When the owner says to hold off publishing**, keep pushing to `main` but don't bump `<Version>`; put changes under `## [Unreleased]` in the CHANGELOG. CI then builds without releasing, because the release for the current version already exists. When they say publish, rename `[Unreleased]` to the new version with a date and bump the csproj.

## Build

```bash
dotnet build src/AppPerch/AppPerch.csproj -c Release
dotnet publish src/AppPerch/AppPerch.csproj -c Release -r win-x64 -p:SelfContained=true -p:PublishSingleFile=true -o publish/sc
cd installer && makensis -DVERSION=<x.y.z> -DSRC_EXE=../publish/sc/AppPerch.exe -DOUT_FILE=../publish/AppPerch-v<x.y.z>-Setup.exe AppPerch.nsi
```

On Linux: `apt-get install dotnet-sdk-10.0 nsis`. Use Ubuntu's SDK package. It lacks the WindowsDesktop SDK, which is why the csproj uses `FrameworkReference` to WPF/WinForms instead of `UseWPF` and there is no XAML. Keep it that way. The app can't run on Linux, so every runtime behaviour needs testing on Windows; say so when reporting.

## Layout

- `Program.cs` / `App.cs`: single instance (named mutex + event; a second launch opens Settings), tray icon, settings lifecycle.
- `Models/`: `DockSettings` (JSON at `%APPDATA%\AppPerch\settings.json`), `DockItem` (app/stack/separator/widget), `DockTheme` (built-ins + `%APPDATA%\AppPerch\Themes\*.json`).
- `Native/NativeMethods.cs`: all P/Invoke (user32, dwmapi, shell32, COM IShellLink / IShellItemImageFactory).
- `Services/`: icon loading (256px, alpha-correct), window tracking (Alt+Tab rules, UWP via ApplicationFrameHost child), launching, startup (HKCU Run), system theme, metrics, recycle bin, power.
- `UI/DockWindow*.cs` (partial): `.cs` = window, positioning, auto-hide, AppBar, hotkey. `.Layout.cs` = entries, animation loop, zoom math. `.Render.cs` = all drawing. `.Input.cs` = clicks, drag, drop, previews. `.Menus.cs` = context menus, stacks.
- `UI/BackdropWindow.cs`: separate non-layered window behind the shelf for acrylic/mica/blur (DWM effects can't be limited to part of a layered window). It **owns** the dock window (`GWLP_HWNDPARENT`), so the icons always stay above the blur. Keep that relationship, and detach before closing the backdrop.
- `UI/StackPopup.cs`, `UI/WindowPreviewPopup.cs` (DWM thumbnails need a non-layered window), `UI/SettingsWindow.cs`.
- `Widgets/WidgetRenderer.cs`: clock, CPU, RAM, recycle bin, power, show desktop, battery.
- Hover panels: `Widgets/WidgetPanel.cs` builds each widget's panel as a `Drawing` (partial of `WidgetRenderer`); `UI/WidgetPanelWindow.cs` shows it in a layered, click-through (`WS_EX_TRANSPARENT`), no-activate window beside the icon; `UI/DockWindow.Panel.cs` opens it from the poll after `PanelDelay`. `UI/WidgetPanelSnapshots.cs` renders all panels to PNG in the smoke test when `APPPERCH_SMOKE_SHOTS` is set (CI artifact `smoke-screenshots`).
- `docs/mockups/`: HTML mockup of the dock (follows the render code and built-in themes) and `render.js`, which writes the README images to `docs/images/` with Playwright. Re-render after visible changes to themes or widgets.
- `installer/AppPerch.nsi`: per-user NSIS installer that writes the same HKCU Run value as `StartupService`.

- `Services/UpdateService.cs`: built-in updater. Reads `releases/latest` from the GitHub API, verifies `SHA256SUMS.txt.sig` against `Assets/update-signing-key.pem` (embedded; CI checks each signature against the same file) and the asset's hash against that list. Installed copies (exe dir = HKCU uninstall `InstallLocation`) run `Setup.exe /S /UPDATE`; the NSIS script then waits for AppPerch to exit, skips the optional sections and relaunches with `--updated`. Portable/framework-dependent copies rename the running exe to `.old`, move the new one in and start it with `--wait-pid <old pid> --updated`. Keep asset names, the release-asset URL prefix check and the signature check in step with `build.yml`. Rotating the key means a new `.pem` in the app and the secret together, and older builds can't verify releases signed with the new key.
- `Services/Elevation.cs`: the dock never runs elevated. If it's started elevated (Run as administrator), `LeaveElevation` restarts it through Explorer with `ShellExecuteUnelevated` (IShellDispatch2 via the desktop folder view). Only with a split token (`CanDropElevation`), so UAC-off machines don't loop.
- Multiple docks: `App` holds a list of `DockWindow`s. Each has its own `DockSettings` file (main = `settings.json` with app-wide options; extras = `docks/*.json`, `FilePath` set). GPU/sensor/network monitors are shared and ref-counted in `SharedMonitors`; don't give a dock its own instance. There is one `SettingsWindow` for all docks: its dock picker calls `ShowDock`, which rebuilds the tabs for that dock, so page builders must not subscribe to long-lived objects (register page timers in `_pageTimers`). Export/import is `Models/DockBackup.cs` (all docks, main first, plus the custom themes they use); `DockBackup.Read` also accepts a single dock's settings file.
- Temperatures: `src/AppPerch.SensorHost` (`AppPerchSensors.exe`) runs LibreHardwareMonitorLib 0.9.6 (PawnIO, no WinRing0) as SYSTEM from `%ProgramFiles%\AppPerch`, started at boot by the `AppPerch Sensors` task. It writes one JSON line per sample to the pipe `AppPerch.Sensors.v1` and never reads from clients. The dock's csproj publishes it self-contained and embeds it as a resource; `AppPerch.exe --install-sensors` (elevated, before any WPF code) copies it into Program Files and registers the task through the Task Scheduler COM API. The installed copy's `--uninstall` removes it. `Services/SensorClient.cs` reads the pipe off the UI thread; `Services/SensorService.cs` installs/updates/removes. `src/Shared/` (protocol, Task Scheduler COM, process helpers) is compiled into both projects. Bump `SensorProtocol.Version` when the reading format changes. The host opens LHM with nothing enabled, then adds CPU and memory on their own threads and GPU after the CPU (LHM's GPU setter builds a CPU group under its lock otherwise); a probe past `ProbeTimeoutMs` is reported in the optional `stalled` field. LHM's mutexes and driver are static, so never run two `Computer` instances. It samples on its own thread outside `Gate` and logs events to `sensors.log` in the install folder. `GpuMonitor` and `NetworkMonitor` also sample off the UI thread.

## Design rules

- The dock window is a full-edge, layered, `WS_EX_NOACTIVATE` window. Pixels with alpha 0 are click-through, so the shelf and the hover zone are painted with at least alpha 1 (`HitBrush`). Don't let the dock take focus: click-to-minimize relies on the app staying in the foreground.
- Geometry works in (u, v): u runs along the edge and v outward from it, in DIPs. Convert with `UVRect` / `ScreenToUV`; screen px via `ToScreen`.
- Anything that can take more than a few ms (PDH, LHM, adapter enumeration) runs off the UI thread; the dock animates on it.
- Running packaged apps are keyed by AUMID (`shell:AppsFolder\<AUMID>`), never by their WindowsApps exe.
- Nothing the dock does may need admin rights in-process. Elevated work is either a separate process the user approves through UAC (kill switch `cmd.exe`, sensor service install/remove, PawnIO via winget) or the SYSTEM sensor service, which takes no input.
- Anything started elevated uses full System32 paths (never a bare `cmd.exe` / `schtasks.exe` / `netsh`), `cmd /d`, and nothing read from settings without checking it against the system first (see `NetworkKillSwitch`). Settings files and `%TEMP%` are writable by any program running as the user.
- The sensor host must stay single-file with nothing to extract, with `StartupHookSupport=false`, and run as SYSTEM so the user's environment variables never reach it. Clients trust the pipe only if its owner is SYSTEM or Administrators.
- Start-at-sign-in is the HKCU Run key only.
