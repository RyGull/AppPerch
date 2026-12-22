# Changelog

All notable changes to AppPerch are recorded here. Versions follow [Semantic Versioning](https://semver.org/).
The version in `src/AppPerch/AppPerch.csproj` (`<Version>`) must match the newest entry below.

## [1.3.3] - 2026-12-22

### Fixed
- **Temperatures stuck on "Sensors starting…".** On some PCs the sensor service never got past opening the hardware, so no temperature showed, not even the GPU's. Opening probes the CPU, GPU and memory hardware, and one probe that hangs held up the others with no time limit. This can happen when another hardware monitor uses the same hardware (HWiNFO, or the tool a Rainmeter skin reads from) or when security software stalls the PawnIO driver. The service now opens the CPU, GPU and memory separately, so the ones that work show their temperatures. Anything that takes over 15 seconds is reported as stuck in Settings → Widgets, where the message names the stuck part. Readings also run apart from the connection to the dock, so a read that hangs no longer stops the others from updating.
- After updating AppPerch, click *Update sensor service…* in Settings → Widgets to get the fixed service.

### Added
- The sensor service keeps a log at `C:\Program Files\AppPerch\sensors.log`: when it starts, how long each part takes to open, which hardware it found, and anything that got stuck or failed.

## [1.3.2] - 2026-12-22

### Fixed
- **Now playing panel: the play/pause button overlapped a long title.** When the title wrapped to two lines, the transport buttons ran into the artist name. They now sit in a row of their own under the album art.

## [1.3.1] - 2026-12-22

### Added
- **Media controls on the now playing panel.** The panel now has previous, play/pause and next buttons and a volume slider with a mute button. Hover the widget, then move onto the panel; it stays open while the mouse is on it and never takes focus from the app you're using. Buttons the app doesn't support are greyed out. The slider is the playing app's own volume, the same one as its slider in the Windows volume mixer, not the system volume (the volume widget does that). Drag or click the slider, or scroll over it. A browser has one volume for all its tabs. If AppPerch can't find the app's audio, the slider is replaced by a note.

### Fixed
- The now playing panel showed an internal app ID such as *Brave.UserData.SystemProfile* instead of *Brave*. App names are now looked up in the Start menu for desktop apps too, and fall back to a readable name.

## [1.3.0] - 2026-12-22

### Fixed
- **Lock items now covers every way of changing a dock.** Locking stopped adding apps, stacks and separators, but widgets could still be added from the right-click menu, a running app could still be pinned with *Pin to dock* or *Fix icon…*, and every add, move and remove button on Settings → Items still worked. Those are now greyed out on a locked dock, and Settings → Items says the items are locked. Item properties (icon, label, widget options) can still be changed.
- **Weather widget: the Find button was missing** in Settings → Items. The Location box and the button were wider than the settings column, so the button was cut off. The box now shares the row with the button like the *Browse…* rows. Pressing Enter in the box also searches.
- *Set location…* (or clicking a new weather widget) didn't select the widget in Settings → Items when Settings was already open and the widget had been added from the dock since. The item list now catches up first.

### Changed
- **Widget hover panels redesigned.** Resting the cursor on a widget for a moment opens a large panel in place of the small text card: big numbers, gauges and graphs. CPU and GPU show a usage ring, the temperature (coloured by how hot it is) and a 30-second usage graph; memory shows used and free space with its own graph; network shows download and upload in large type over a 30-second graph; the clock shows the time, week number and this month's calendar; weather shows the conditions symbol, today's range with a marker at the current temperature, humidity and wind; now playing shows large album art, the title and artist and whether it's playing; volume, battery, Recycle Bin and the kill switch get large readouts. The panels use the theme's label colours (coloured text is darkened on light themes so it stays readable), scale with the theme's label font size, and open beside the icon on any dock edge. They're their own click-through window, so they can be larger than the dock and never take focus. Power, Show desktop and Snip keep the one-line label. Panels follow the *Show labels* option.
- The temperature-only widgets now also sample usage, so their panels show both.
- The dock window is shorter on top and bottom docks, since the multi-line cards no longer have to fit inside it.
- The empty Location box shows an example (*e.g. Anytown or 00000*) in grey.

### Build
- The smoke test now also opens every widget's editor on the Items tab and fails if any button on a Settings page is cut off by the layout.
- The smoke test renders every hover panel in Fluent Dark and Fluent Light with sample data, hovers a real widget and captures the screen; CI uploads the images as the `smoke-screenshots` artifact.

## [1.2.0] - 2026-12-22

### Added
- **Attention alerts.** When an app flashes its taskbar button to get your attention (a new Teams or chat message, an incoming call, a reminder), its dock icon bounces and then stays highlighted in orange, with an orange running indicator, until you switch to one of its windows or close it. Choose *Bounce, then highlight*, *Pulse, then highlight*, *Highlight only* or *Do nothing* in Settings → Behavior → Running apps. A dialog that flashes highlights its app. Apps that only change their taskbar badge (an unread count) without flashing don't trigger it, because Windows doesn't let other programs read those badges.
- **Volume widget.** Shows the default playback device's volume as a speaker with one to three waves and a percentage, or *Muted* in red. Scroll over it to change the volume in 2% steps (turning it up unmutes), click to mute or unmute, and right-click for the volume mixer and sound settings. Hover shows the device name. Changes made elsewhere show within a second, and a new default device (headset plugged in) within a few seconds.
- **Weather widget.** Current conditions as a symbol (sun or moon, clouds, rain, snow, fog, thunder) and the temperature. Hover for the conditions, feels-like temperature, today's high and low, humidity and wind. Set the place in Settings → Items (type a city or postal code and press *Find*, then pick the match); a new weather widget shows *Set place* until then, and clicking it opens that page. Afterwards a click opens the Windows Weather app. °C or °F follows the dock's *Show in °F* option, also in the widget's right-click menu, which also has *Refresh now*. Data comes from [Open-Meteo](https://open-meteo.com) (no account or key) and only the place's coordinates are sent, every 15 minutes while the widget is on a dock.
- **Now playing widget.** Shows the album art of whatever Windows' media controls show (Spotify, browsers, Media Player and other apps that report their playback), with a pause or play badge. Click to play or pause, middle-click for the next track, and right-click for previous / next and to bring the playing app to the front. Hover shows the title, artist and app.

### Changed
- AppPerch now targets the Windows 10 SDK (`net10.0-windows10.0.19041.0`) for the media widget's Windows API, and needs Windows 10 version 1809 or later. Downloads are a little larger.

### Build
- CI starts the published exe with `--smoke-test` on Windows: it checks that the docks and tray menu are there, draws every widget, loads the media controls API, opens Settings on every tab, and fails the build on any error, including startup exceptions that the app otherwise logs and survives (the 1.1.0 failure).

## [1.1.1] - 2026-12-22

### Fixed
- **Settings opens again, and the tray icon responds.** In 1.1.0 the tray menu read the updater's state before the updater existed, so AppPerch's startup stopped part-way: the tray icon had no menu or click action, Settings failed to open from anywhere (its About page hit the same missing updater), update checks never ran, and the docks didn't refresh after sleep or unlock. The updater is now created before the tray and Settings use it. 1.1.0 can't update itself because of this, so install 1.1.1 by hand.

## [1.1.0] - 2026-12-22

### Added
- **Built-in updater.** AppPerch checks its GitHub releases a minute after it starts and once a day, and shows a notification when a new version is out. Install it from the notification, the tray menu (*Install AppPerch x.y.z…*) or Settings → About, which also has *Check for updates*, a switch to turn the checks off, and an opt-in *Install updates automatically*.
  - Installed copies run the new installer in the background with `/S /UPDATE`. It needs no administrator rights, waits for AppPerch to close, keeps your startup, shortcut and sensor-service choices, and starts AppPerch again. Portable and framework-dependent copies replace their own exe and restart.
  - Every download is checked before it runs: its SHA-256 must match the release's `SHA256SUMS.txt`, and that file must carry a valid signature (`SHA256SUMS.txt.sig`) from the release build's signing key, which AppPerch has built in.
  - After an update AppPerch says so, and if the temperature sensor service is installed, points you to Settings → Widgets to update it (that step needs administrator permission, so it's never done silently).
- Releases now include `SHA256SUMS.txt.sig`.

### Fixed
- Settings → General showed the *Startup* heading twice.

## [1.0.6] - 2026-12-22

### Fixed
- **Exit from the dock's right-click menu no longer hangs.** The cause was a WPF bug: if a window still holds mouse capture when WPF shuts down (an open menu does, and its popup closes after the click), WPF's stylus code waits forever for its pen thread, which has already stopped. AppPerch now releases mouse capture before it shuts down, and the dock menu's *Exit AppPerch* and *Remove this dock* wait until the menu has closed. The 10-second exit watchdog from 1.0.5 stays as a safety net.
- A menu closing during shutdown no longer restarts a dock's animation loop after the dock has been torn down.

## [1.0.5] - 2026-12-22

### Fixed
- **AppPerch can be started again after Exit.** WPF's shutdown sometimes stalled after AppPerch had finished its own cleanup, leaving an invisible process that still held the single-instance lock. Every later launch handed off to it and quit, so nothing appeared until the process was ended in Task Manager. Now:
  - If the process is still running 10 seconds after Exit, it ends itself. Settings are saved before then.
  - A launch that finds another copy with no working window (none left, or one that doesn't respond), started over a minute ago, ends that copy and starts normally.
  - The log (`%APPDATA%\AppPerch\appperch.log`) records the exit steps, so a stalled shutdown shows where it stopped.

## [1.0.4] - 2026-12-18

### Fixed
- **A window covering a dock no longer makes it react.** Moving the mouse in a window that sits over a dock (Normal or Desktop layer) zoomed the icons and opened window previews as if the cursor were on the dock. The dock now only responds when it's the window under the cursor. Raise on hover and auto-hide still work through a covering window, so the screen-edge (or hover) trigger brings the dock back in front as before.

## [1.0.3] - 2026-12-09

### Changed
- **New icon and logo:** a desktop monitor with app icons and a RAM widget perched on a branch. The icon is used for the app, the tray, the sensor service, the installer and the *AppPerch on GitHub* item, and the icon file has every Windows size from 16 to 256 px. The README shows the new logo.

### Fixed
- The *AppPerch on GitHub* item now picks up a new AppPerch icon after an upgrade. Its icon file was written once and never replaced.

## [1.0.2] - 2026-12-09

### Fixed
- **Backups exported by WinDock import as full backups** (all docks and themes). AppPerch only recognised its own backup marker, so a WinDock export was taken for a single dock's settings file.

## [1.0.1] - 2026-12-09

### Changed
- **New icon:** a bluebird perched on a branch with app tiles. It's used for the app, the tray, the sensor service and the installer, and the icon file has every Windows size from 16 to 256 px.
- **A new main dock starts with an *AppPerch on GitHub* item**, using the AppPerch icon, so the project page is one click away. Remove it like any other item. *Reset this dock to defaults* on the main dock adds it back.
- Links point to the repository's new address, `github.com/RyGull/AppPerch`.

## [1.0.0] - 2026-12-09

### Changed
- **WinDock is now AppPerch.** "WinDock" was already the name of another Windows utility. Everything is renamed: `AppPerch.exe`, settings in `%APPDATA%\AppPerch`, the install folder, the start-at-sign-in entry, the sensor service (`AppPerchSensors.exe` in `%ProgramFiles%\AppPerch`, task *AppPerch Sensors*) and the release files. There's no automatic upgrade from WinDock: uninstall WinDock (remove its sensor service first), then install AppPerch, and move `%APPDATA%\WinDock` to `%APPDATA%\AppPerch` to keep your docks.

### Removed
- Cleanup of the administrator-mode logon task from WinDock 0.2–0.6. WinDock 0.7 and later already removed it.

## [0.9.0] - 2026-12-09

### Changed
- **Network speeds show in bits (Mb/s) by default**, the unit internet plans and speed tests use. This applies to new installs and new docks; existing docks keep their setting. Switch back in Settings → Widgets or by right-clicking the network widget.
- Clearer wording for that option: it picks bits (Kb/s, Mb/s) or bytes (KB/s, MB/s). The scale (K, M, G) still follows the speed, so light traffic reads in Kb/s.

## [0.8.3] - 2026-12-09

### Fixed
- **Memory temperature showed the DIMM's limit instead of its temperature** (e.g. 85 °C on DDR5 running at 49 °C). Besides each module's live reading, the sensor library reports the temperature sensor's configured limits as temperatures, and WinDock took the highest value. It now uses only the live reading. Update the sensor service when Settings → Widgets offers it (the installer does it for you).

## [0.8.2] - 2026-12-09

### Fixed
- **Installing the sensor service failed with "code -532462766"** on every PC that never had the old administrator-mode task (0.2–0.6), so on any new install. While checking for that old task, the installer treated "task not found" as an error and crashed. Missing tasks are now handled, the old-task cleanup can no longer stop the install, and any other failure is written to the log with details.

### Docs
- README: new Settings image showing the dock picker and the sensor service page.

## [0.8.1] - 2026-12-09

### Security
- **Importing settings now warns about network paths and administrator items.** An item, icon or stack pointing to a network location (`\\server\share`, `file://server/…`) makes WinDock connect to that computer to draw icons and list folders, which can send it your Windows sign-in hash before you click anything. Items set to *always run as administrator* came in silently too. If an imported backup or settings file has either, WinDock lists them and asks: import as is, import without them (network items left out, network icon and folder paths cleared, administrator flag off), or cancel.
- **Release downloads can be verified.** Each release has a `SHA256SUMS.txt` asset, the checksums in its notes, and a GitHub build provenance attestation for every file (`gh attestation verify <file> --repo RyGull/Windows-Dock`).
- **Build pipeline hardening.** GitHub Actions are pinned to commit SHAs and kept current by Dependabot. The build job only has read access, and only a separate release job on `main` can write. Checkout no longer leaves the token in the workspace. NSIS is installed at a pinned version.

## [0.8.0] - 2026-12-09

### Changed
- **One Settings window for all docks.** Pick the dock to edit from the list at the top of Settings. *New dock* and *Remove dock* are next to it. Start at sign-in and the sensor service apply to all docks, whichever one is picked. Right-clicking a dock and choosing Settings opens the same window on that dock, and the tray menu has a single *Settings…* entry.
- **Export saves all docks.** *Export all docks…* (Settings → General → Backup) writes one file with every dock's items and settings, plus the custom themes they use. Importing it replaces all docks after asking. Custom icon images aren't included; they stay in `%APPDATA%\WinDock\Icons`.
  - Files exported by older versions hold one dock. They can still be imported and replace the dock picked at the top.
- *Reset to defaults* is now *Reset this dock to defaults* and only affects the picked dock, as before.

## [0.7.0] - 2026-12-09

### Security
- **WinDock no longer runs as administrator. The "Run WinDock as administrator" option is gone.** Its logon task started WinDock elevated with no UAC prompt, but WinDock lives in a folder any program running as you can write to (`%LOCALAPPDATA%\Programs\WinDock`, or wherever the portable exe is). So any program could swap the exe, or set a .NET environment variable, and get administrator rights through that task without a prompt.
  - The task is removed: the installer deletes it during the update (one UAC prompt), and otherwise WinDock deletes it the next time it runs. Start-at-sign-in moves back to the normal Run key.
  - If WinDock is started as administrator anyway, it restarts itself with normal rights.
- Programs started elevated (the kill switch's `cmd.exe` and `netsh`, the uninstall steps) are started by full System32 path, with `cmd /d` so the user's cmd AutoRun command doesn't run elevated. Scheduled tasks are registered through the Task Scheduler API instead of a temporary XML file.

### Changed
- **Temperatures now come from a separate sensor service.** `WinDockSensors.exe` is a small program that runs as SYSTEM from `C:\Program Files\WinDock`, started at boot by the scheduled task *WinDock Sensors*. It reads the sensors with LibreHardwareMonitor and serves the readings on a pipe the dock can only read from. The dock checks that the pipe is owned by SYSTEM before trusting it, and the service never reads anything a client sends.
  - Install it from **Settings → Widgets → Install sensor service** (one UAC prompt), or with the installer's *Temperature sensors* option, which also installs the PawnIO driver as before. It's embedded in `WinDock.exe`, so the portable exe can install it too. Settings shows *Update sensor service* when the installed one is from another WinDock version, and *Remove sensor service* removes it. The uninstaller removes it as well.
  - The service only polls the hardware while a dock is connected. After installing PawnIO, it picks the driver up within about 20 seconds; there's no need to restart anything.
- **Network kill switch:** every toggle now asks for administrator permission, as it did without admin mode before.
- Dragging files and shortcuts in from Explorer always has the drop-position marker now, and virtual items such as This PC can be dropped again. The admin-mode drop workaround is gone.
- The download is larger (the self-contained exe is about 110 MB, up from 72 MB) because it carries the self-contained sensor service.

### Known limits
- GPU temperatures are read from session 0 now (the service runs as SYSTEM). This hasn't been tested with every GPU vendor library yet.

## [0.6.3] - 2026-12-09

### Security
- **Network kill switch: command injection fixed.** Adapter names saved in the settings file went into a `cmd.exe` command line. cmd expands `%VAR%` even inside quotes, so a crafted name plus a user environment variable could run commands with administrator rights when restoring the network. The kill switch now only switches adapters Windows currently lists, by their real names, and skips any name with characters cmd treats specially.
- **An elevated dock no longer starts apps as administrator by accident.** If WinDock is running as administrator and can't hand a launch to Explorer (Explorer crashed or is restarting), it used to start the app with administrator rights. It now refuses and tells you. Items set to *Always run as administrator* are unchanged.
- **Forged file drops are ignored.** In admin mode, any program can send the dock a file drop. Dropped paths that don't exist, or that contain a quote, are now discarded, so a fake drop can't add arguments to an app it's dropped on.
- **.NET startup hooks are disabled.** A `DOTNET_STARTUP_HOOKS` environment variable can no longer load code into WinDock.
- **Narrower rights on the single-instance mutex and activation event.** An elevated dock now only lets normal-rights programs wait on and signal them, instead of also changing their permissions or owner.

## [0.6.2] - 2026-12-08

### Changed
- **WinDock is now open source under the MIT License.** Anyone can use, modify and redistribute it. See `LICENSE`.
- Added `THIRD-PARTY-NOTICES.md` listing the bundled open-source components and their licenses (LibreHardwareMonitorLib, DiskInfoToolkit and RAMSPDToolkit under MPL-2.0, HidSharp under Apache-2.0, .NET under MIT).
- The installer and the framework-dependent zip now include `LICENSE` and `THIRD-PARTY-NOTICES.md`, and the exe and installer carry the copyright notice.

## [0.6.1] - 2026-12-04

### Fixed
- **The dock bounced up and down while the mouse was on the Windows taskbar.** With auto-hide on and the taskbar on the same edge as the dock, hovering a taskbar app under the dock counted as touching the dock's edge, so the dock slid up. The taskbar isn't part of the dock, so it slid away again, then came back, for as long as the mouse stayed there. The taskbar no longer brings the dock up: rest the mouse on the strip just above the taskbar instead. The same applies to *Bring to front* for docks behind windows.

## [0.6.0] - 2026-11-21

### Added
- **Network kill switch widget** (Dock → Add widget → Network kill switch). Click to cut the network: it disables the physical Ethernet adapters and turns into a red **KILLED** tile. Click again to restore.
  - Restore re-enables exactly the adapters the switch disabled, never ones you'd turned off yourself. The list is saved in settings, so it survives a restart.
  - Wi-Fi is opt-in from the widget's right-click menu (**Include Wi-Fi adapters**). Virtual adapters (Hyper-V, VPN, VMware…) are never touched.
  - Hover for each adapter's state. The right-click menu shows what was disabled and links to Network Connections.
  - Disabling adapters needs administrator rights: instant with "Run WinDock as administrator", otherwise one UAC prompt per toggle.

## [0.5.4] - 2026-11-21

### Fixed
- **The dock flickered and popped over full-screen video** (seen with Telegram). The dock sits at the bottom of the work area, which full-screen apps don't change, so its edge trigger landed on the player's seek bar and controls. Moving to the controls revealed and raised the dock, and moving away hid it again. Now:
  - Over a full-screen app the dock stays hidden and the mouse never brings it up, like the Windows taskbar.
  - The show/hide hotkey (default Ctrl+Alt+D) shows it on top until full screen ends.
  - Full-screen detection has to hold briefly before the dock reacts, so overlay controls fading in and out can't make it flicker.

## [0.5.3] - 2026-11-21

### Fixed
- **Right-click menus stayed open until you picked something.** A Windows menu only closes on an outside click when the window that opened it is active, and the dock never takes focus, so click-to-minimize keeps working. The dock now closes its menus itself when you click in another app, on the desktop or taskbar, or on the dock; press Esc; or switch apps. Clicking inside the menu and its submenus works as before.
- **A dock behind windows popped to the front while you worked near the bottom of a window.** While covered, the dock's "hover" area is just the bottom strip of whatever window is in front, such as text boxes and scrollbars. By default it now comes forward only when the mouse goes to the **screen edge** next to the dock, like auto-hide's reveal. Once in front, hovering keeps it there. Settings → General → *Bring to front when* switches back to "mouse anywhere over the dock".

## [0.5.2] - 2026-11-21

### Fixed
- **The dock sometimes turned into an empty blurred bar.** The icons were still there but had ended up behind the blur (Acrylic/Mica/Blur) layer, which then blurred them. The dock is two windows, a blur window under a transparent icon window, and their order was only re-asserted when the dock moved, while WPF re-applies "topmost" to the blur window on its own. The blur window now *owns* the icon window, so Windows always keeps the icons on top and moves the two together.
- Both layers are re-placed and repainted after sleep/resume and after unlocking or reconnecting (RDP), where transparent WPF windows can come back blank.

## [0.5.1] - 2026-11-21

### Added
- **Drag items between docks.** Drag an icon from one dock onto another and it moves there, with its icon and settings. The receiving dock shows where it will land, and the dragged icon reads "Move to Top dock" (or whichever dock) instead of "Release to remove".

### Fixed
- **Dragging shortcuts and files in from Explorer didn't work with "Run WinDock as administrator" on.** Windows blocks OLE drag-and-drop from normal-rights programs into elevated windows. In admin mode the dock now accepts the older WM_DROPFILES drop, which Windows allows through once the dock's message filter permits it. Dropping onto an app icon still opens the files with that app. In this mode there's no drop-position marker while dragging, and virtual items such as This PC still need the right-click menu.

## [0.5.0] - 2026-11-21

### Added
- **Add from installed apps…** (right-click → Dock, or Settings → Items → *Installed app…*). It lists everything in Start → All apps, including Store apps, which have no file or shortcut to drag, with search and icons. Click an app to add it; the window stays open for adding several. Desktop apps added this way still show running indicators, because their exe is resolved from the Start-menu entry.
- **Snipping Tool widget**. Click to start a snip (Win+Shift+S); right-click for a snip in 3 or 10 seconds, or to open Snipping Tool. It uses the Snipping Tool's own icon where available.
- **Recycle Bin empty animation**: when the bin empties (from the dock's menu or from Explorer), the dock icon rattles, scraps of paper burst out and fade, and it settles as the empty bin.
- **"Poof" remove effect**: when an icon is dragged off the dock (or removed from its right-click menu), it swells and fades while a puff of smoke bursts out where it was released, a clear sign the item was deleted.

### Changed
- **Fix icon… → Browse…** (and the Custom icon *Browse…* button in Settings) now opens in the app's own folder. For Store apps that's the package folder holding the logo images, and for stacks it's the stack's folder.

## [0.4.1] - 2026-11-21

### Added
- **Bring-to-front delay** (Settings → General, 0–3000 ms, default 500 ms): how long the cursor has to rest on a dock that sits behind windows before it comes to the front. Moving off the dock resets the timer. Previously this used the auto-hide show delay (150 ms), so a cursor just passing over raised the dock.

## [0.4.0] - 2026-11-21

### Added
- **Multiple docks**, e.g. one at the top and one at the bottom. Add them from right-click → Dock → New dock (Top / Bottom / Left / Right), the tray menu, or Settings → General → Docks. Each dock has its own items, edge, monitor, theme, size, zoom and auto-hide, stored in `%APPDATA%\WinDock\docks\*.json`.
  - New docks start with a clock and don't list running apps; those stay on the main dock unless you turn them on.
  - The main dock keeps the app-wide options: start at sign-in and administrator mode.
  - Remove an extra dock from its right-click menu or its settings.
  - Hardware, GPU and network monitors are shared between docks, so the sensor driver is only opened once.
- **Bring to front on hover**: with the "Normal" or "On the desktop" window layer, hovering the dock (after the show delay) lifts it above all windows. When the cursor leaves, it returns behind the window it was under. On by default (Settings → General); "Always on top" is unchanged.

## [0.3.0] - 2026-11-21

### Added
- **Combined widgets**: CPU, GPU and Memory *(usage + temperature)*. Each has an outer ring for usage and an inner, colour-coded ring for temperature, the usage % in the middle, the temperature underneath, and a usage history graph behind.
- **Hover detail cards** on every stats widget, showing everything for that component: CPU model, usage and temperature; GPU model, usage, temperature, hot spot and video memory in use; memory usage, GB used of total, and temperature; download and upload; the full date for the clock. When a temperature is missing, the card says why (needs admin mode, needs the PawnIO driver, or no sensor).

### Fixed
- Clicking the clock didn't open the calendar. On Windows 11 it now sends Win+N, which Microsoft documents as "notification center and calendar"; Windows 10 keeps Win+Alt+D. The simulated Windows key is now flagged as an extended key, which some builds require.

## [0.2.1] - 2026-11-21

### Added
- **Fix icon…** on every icon's right-click menu. It opens a picker that searches the program's folder for every icon it can find: icons inside the app's .exe and .dll files, .ico and .png files, Store-app logo images, and the shortcut's own icon. Click one to apply it. You can also browse for any file or go back to the default icon. On an unpinned running app, choosing an icon pins it. Loose image files are copied into WinDock's data folder, so they survive app updates.

## [0.2.0] - 2026-11-21

### Added
- **Temperature widgets**: CPU, GPU (with hot spot) and memory, read through [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 0.9.6 (MPL-2.0) and the **PawnIO** driver (not the WinRing0 driver that Microsoft Defender flags). The gauges are colour-coded, with °C/°F switchable. Memory temperature needs DIMMs with a sensor (mostly DDR5).
- **Network widget**: live download and upload speed with a history graph, shown in bytes (MB/s) or bits (Mb/s). Virtual and VPN-filter adapters are skipped so traffic isn't double-counted.
- **Run WinDock as administrator** (Settings → Widgets), which CPU and memory temperatures need. It starts at sign-in through a scheduled task, so there's no UAC prompt each time. Apps launched from an elevated dock still start with normal rights unless the item is set to run as administrator.
- Sensor driver setup: the installer has an optional component, and Settings → Widgets has a button. Both install PawnIO through winget (`namazso.PawnIO`).
- **Clock**: AM/PM. By default it follows the Windows time format; you can force it on or off per clock, and turning it on switches a 24-hour clock to 12-hour.
- **Clock click** opens the Windows calendar flyout (Win+Alt+D) by default. The right-click menu can switch it to the Outlook calendar or the Clock app.

### Fixed
- Icons for Store/packaged apps (Calculator, Photos, new Teams, new Outlook…) were blank or generic when running. Running packaged apps now use their package app ID for the icon, name and launching, and *Pin to dock* pins a launchable shortcut instead of the protected exe.
- An empty icon image from Windows was drawn as a black square; WinDock now falls back to another icon source.
- Large icons that fail at 256 px now fall back to smaller sizes.
- Quoted targets (`"C:\…\app.exe"`) were mistaken for web addresses and lost their icon.
- Shell icon failures are now written to the log, to help diagnose any remaining missing icons.

### Known limitations
- Windows blocks drag-and-drop from Explorer onto a program running as administrator. In admin mode, add items with right-click → Dock → Add instead. *(Fixed in 0.5.1 for files and shortcuts.)*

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
