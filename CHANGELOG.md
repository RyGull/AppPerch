# Changelog

All notable changes to WinDock are recorded here. Versions follow [Semantic Versioning](https://semver.org/).
The version in `src/WinDock/WinDock.csproj` (`<Version>`) must match the newest entry below.

## [0.1.3] - 2026-11-21

### Added
- **GPU widget**: a live gauge with a usage history sparkline. Like Task Manager, it shows the busiest GPU engine rather than a sum across engines. The tooltip and right-click menu also show dedicated VRAM in use; clicking opens Task Manager. Works with NVIDIA, AMD and Intel (Windows 10 1709+ and a WDDM 2.x driver), and shows a dash when the counters aren't available. Sampling runs on a background thread so it can't stall the dock's animation.

## [0.1.2] - 2026-11-21

### Fixed
- Dragging virtual items such as **This PC**, Control Panel, Network or Home onto the dock was refused. These have no file path, so Explorer only offers them as a shell ID list, which the dock now reads. They open in Explorer, with their real shell icons.

### Added
- Right-click the dock, then **Dock → Add system location**, to add This PC, Home, Network, Control Panel, the Recycle Bin folder or Settings without dragging.

## [0.1.1] - 2026-11-21

### Fixed
- Jittery, wobbly magnification. The cursor is now sampled every frame instead of 30 times a second, and icon sizes follow the cursor directly. Only zooming in and out is eased, so sizes and positions no longer disagree mid-motion.
- Icons jumped when the cursor crossed the right-hand end of the dock.
- The blurred (Acrylic/Mica/Blur) shelf trailed the icons because its window was resized every frame. The shelf now keeps its resting size by default; *Settings → Appearance → Stretch the shelf while magnifying* restores the growing shelf.
- Lower GPU/CPU load: the transparent dock window is now sized to the dock instead of spanning the whole screen edge, so far less is copied to the screen each frame.

### Changed
- Releases are published as normal releases instead of pre-releases.

## [0.1.0] - 2026-11-20

First preview release. Built and compiled on Linux; not yet run-tested on Windows.

### Added
- Dock window on any screen edge (bottom, top, left, right) of any monitor, with a centre offset and a gap from the edge. Per-monitor DPI aware.
- Smooth cosine or parabolic hover magnification with adjustable zoom amount, zoom width and animation speed. The icon under the cursor stays put while its neighbours spread out.
- Pinned apps, shortcuts, documents, URLs, `ms-settings:` URIs and Store apps (`shell:AppsFolder\<AppID>`), with high-resolution (256 px) shell icons and custom icon overrides (.png/.ico/.exe/.dll).
- Running-app tracking: indicator dots, bars or glow; the active app is highlighted; window-count badges; unpinned running apps appear after a separator and can be pinned.
- Click to focus, click the active app to minimize, cycle or list multiple windows, middle-click or Shift+click for a new instance, Ctrl+Shift+click to run as administrator, mouse wheel cycles windows.
- Live window previews (DWM thumbnails) on hover, with click-to-focus and close buttons.
- Drag to reorder, drag away to remove, lock items. Drop files or folders from Explorer to pin them; drop files onto an app to open them with it.
- Folder stacks with grid, fan and list views, sorting options, a dock icon that previews the newest files, lazy thumbnail loading, and drag-out to Explorer.
- Widgets: clock/calendar tile, CPU gauge with history sparkline, RAM gauge, live Recycle Bin (empty/full icon, empty from the menu), power menu (lock, sleep, sign out, restart, shut down), show desktop, battery.
- Themes: Fluent Dark/Light (follows Windows light/dark), Mica, Glass, Classic Shelf (gradient + reflection), Minimal, Solid Dark. Acrylic, blur and Mica backdrops. Windows accent colour support. JSON theme files in `%APPDATA%\WinDock\Themes`, plus an in-app theme editor.
- Auto-hide modes: always visible, auto-hide, hide when a window overlaps, and reserve screen space (AppBar). Hides behind full-screen apps.
- Window layer: always on top, normal, or on the desktop.
- Global show/hide hotkey (default Ctrl+Alt+D), tray icon, start with Windows, single instance (relaunching opens Settings).
- Settings window with live preview; settings export, import and reset.
- Windows installer (NSIS, per-user, no admin): starts at sign-in, Start menu/desktop shortcuts, Add/Remove Programs entry, silent install/uninstall (`/S`), and an uninstaller that can optionally remove settings.
- Portable single-exe and framework-dependent builds.
