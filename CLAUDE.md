# WinDock: working notes for Claude

A RocketDock-style dock for Windows: C# / WPF on .NET 10 (`net10.0-windows`). The UI is code-only (no XAML) so it compiles on Linux with `EnableWindowsTargeting`.

## Git & releases (owner's standing instructions)

- **Always commit and push to `main`.** Don't use feature branches unless asked.
- **Track version numbers.** Every change that ships bumps `<Version>` in `src/WinDock/WinDock.csproj` (SemVer: patch = fixes, minor = features, major = breaking settings/theme format) and adds a matching section at the top of `CHANGELOG.md` (`## [x.y.z] - YYYY-MM-DD`).
- **Push a release for each version.** Releases are automated: every push to `main` runs `.github/workflows/build.yml` on `windows-latest`. If the csproj `<Version>` has no GitHub release yet, the workflow tags the commit `vX.Y.Z` and publishes the release with `WinDock-vX.Y.Z-Setup.exe`, `-win-x64-portable.exe` and `-win-x64-framework-dependent.zip`. Notes come from the CHANGELOG via `scripts/release-notes.ps1`. Releases are published as normal (Latest) releases, not pre-releases. So shipping means bumping the version, updating the CHANGELOG, and pushing to `main`. The workflow fails if the CHANGELOG has no section for the version.
  - Claude cloud sessions cannot push tags or create releases themselves (the proxy and API refuse with 403), so leave that to CI. Don't try to work around it.
  - After pushing, check the run with `gh api "repos/RyGull/Windows-Dock/actions/runs?per_page=3"` and report the release URL, or the failure.
- Never leave the csproj version, CHANGELOG and git tag out of step.

## Build

```bash
dotnet build src/WinDock/WinDock.csproj -c Release
dotnet publish src/WinDock/WinDock.csproj -c Release -r win-x64 -p:SelfContained=true -p:PublishSingleFile=true -o publish/sc
cd installer && makensis -DVERSION=<x.y.z> -DSRC_EXE=../publish/sc/WinDock.exe -DOUT_FILE=../publish/WinDock-v<x.y.z>-Setup.exe WinDock.nsi
```

On Linux: `apt-get install dotnet-sdk-10.0 nsis`. Use Ubuntu's SDK package. It lacks the WindowsDesktop SDK, which is why the csproj uses `FrameworkReference` to WPF/WinForms instead of `UseWPF` and there is no XAML. Keep it that way. The app can't run on Linux, so every runtime behaviour needs testing on Windows; say so when reporting.

## Layout

- `Program.cs` / `App.cs`: single instance (named mutex + event; a second launch opens Settings), tray icon, settings lifecycle.
- `Models/`: `DockSettings` (JSON at `%APPDATA%\WinDock\settings.json`), `DockItem` (app/stack/separator/widget), `DockTheme` (built-ins + `%APPDATA%\WinDock\Themes\*.json`).
- `Native/NativeMethods.cs`: all P/Invoke (user32, dwmapi, shell32, COM IShellLink / IShellItemImageFactory).
- `Services/`: icon loading (256px, alpha-correct), window tracking (Alt+Tab rules, UWP via ApplicationFrameHost child), launching, startup (HKCU Run), system theme, metrics, recycle bin, power.
- `UI/DockWindow*.cs` (partial): `.cs` = window, positioning, auto-hide, AppBar, hotkey. `.Layout.cs` = entries, animation loop, zoom math. `.Render.cs` = all drawing. `.Input.cs` = clicks, drag, drop, previews. `.Menus.cs` = context menus, stacks.
- `UI/BackdropWindow.cs`: separate non-layered window behind the shelf for acrylic/mica/blur (DWM effects can't be limited to part of a layered window).
- `UI/StackPopup.cs`, `UI/WindowPreviewPopup.cs` (DWM thumbnails need a non-layered window), `UI/SettingsWindow.cs`.
- `Widgets/WidgetRenderer.cs`: clock, CPU, RAM, recycle bin, power, show desktop, battery.
- `installer/WinDock.nsi`: per-user NSIS installer that writes the same HKCU Run value as `StartupService`.

## Design rules

- The dock window is a full-edge, layered, `WS_EX_NOACTIVATE` window. Pixels with alpha 0 are click-through, so the shelf and the hover zone are painted with at least alpha 1 (`HitBrush`). Don't let the dock take focus: click-to-minimize relies on the app staying in the foreground.
- Geometry works in (u, v): u runs along the edge and v outward from it, in DIPs. Convert with `UVRect` / `ScreenToUV`; screen px via `ToScreen`.
- The HKCU Run key is the source of truth for "start with Windows". On startup the app reads it into settings and never deletes it.
