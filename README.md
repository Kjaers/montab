# montab (Monitors Tabs)

Half a dozen terminals, a few AI-agent sessions — in the taskbar they are all
the same icon with the same label, and finding the right one means alt-tabbing
through every single one. Windows has had hover thumbnails since Vista, but you
have to go hunting for them one hover at a time.

montab is a Windows sidebar taskbar with **always-on live previews** of every
open window: you glance at the panel and see which terminal is still chewing
through your test suite. One panel per monitor, each listing only the windows
living on it. Docks to the left or right edge, reserves the work area (maximized
windows never overlap the panel), previews update in real time straight from
the DWM compositor — practically free in terms of resources.

A single **~0.9 MB** exe (.NET 11 NativeAOT, zero dependencies), ~5 MB of
private memory with a panel on every monitor, ~0% CPU when idle.

![montab: a panel docked to the right edge, live previews on top, minimized windows as strips below](assets/screenshot-montab.png)

## Install

1. Download `montab.exe` from the [latest release](https://github.com/Kjaers/montab/releases/latest).
   It isn't code-signed, so SmartScreen may warn: **More info → Run anyway**.
2. Put it somewhere it can stay, e.g. `%LOCALAPPDATA%\Programs\montab\` (not Downloads).
3. Run it, open settings (the cog at the bottom of a panel) and turn on **Start with Windows**.

To update, close montab from the tray menu, replace `montab.exe` with the new one and run it.

## Features

- A panel on every monitor, listing only that monitor's windows (drag a window
  to the next screen and its tile follows). Any panel can be turned off from
  the tray.
- A vertical taskbar: every window is a compact row (icon + title) by default;
  right-click any row to expand it into a live preview (aspect ratio preserved).
  Minimized windows can be peeked at too — they show how they last looked
  (or the app icon, if Windows kept no image of them, e.g. after a sleep).
- Rows stay where you put them: minimizing or restoring doesn't move them,
  and right-drag reorders them.
- Rename rows: Shift+right-click → Rename… and type a name right in the row
  (Enter saves, Esc cancels). The name belongs to that window, whatever its title
  does, as long as it is open, and survives restarting montab. File Explorer
  windows keep their name with the folder they show, so it comes back when
  Explorer reopens that folder, e.g. after Windows restarts.
- Open directory: Shift+right-click → Open directory opens File Explorer where the
  window's file is, with the file selected. Works for VS Code and similar editors
  (the project folder, or the open file when it's found in it), Office documents,
  editors that show the full path in the title (Sublime Text, Notepad++), and
  programs started with a file. Greyed out when the location can't be told
  (browsers, the new Notepad, files opened from OneDrive on the web).
- Groups: windows of similar programs are gathered under collapsible headers
  (Terminals, Code IDEs, Text Editors, Browsers by default). Groups are fully
  editable — name, which programs belong (e.g. `sublime_text` + `notepad++`),
  how many windows it takes to form the group — and reorderable from the
  header's right-click menu. Everything else goes to Ungrouped.
- Screen share protection: one click on the eye button blurs every window
  title except the row under the pointer.
- Quick launch: the buttons at the bottom open Start, a new browser window or a
  new File Explorer window.
- Settings panel (cog at the bottom of each panel): dock side, width, UI scale,
  previews, magnifier and its delay, screen share protection, autostart,
  groups. Changes apply live and are saved.
- The active window is highlighted with an accent frame, its preview dimmed.
- After minimizing, focus goes to the most recently used open window
  (minimized ones are skipped).
- Virtualization: previews scrolled out of view consume nothing.
- Popup notifications (toasts, banners, OSD) never get a tab.
- Tray icon: left click hides and restores every panel at once (the icon dims,
  per-monitor settings are kept), right click opens the monitor menu.
- Panels never cover the taskbar; with an auto-hide taskbar the bottom strip
  of the panel is kept free and the taskbar slides over it. While the taskbar
  is hidden, that strip shows the time and date (in your regional format;
  "Clock when taskbar hides" in settings turns it off).
- Hide the Windows taskbar (setting): it stays hidden for good, so it never
  slides in over windows or shifts them. Start is the four-squares button at the
  bottom of montab (or the Windows key), and the clock stays at the bottom of each
  panel. Tray icons can't be reached while it's hidden; turning the setting off
  or exiting montab brings the taskbar back.
- Settings are stored in `%APPDATA%\montab\settings.json` (per monitor: edge,
  width, whether the panel is shown; plus the global settings and groups) and
  saved crash-safely: a crash mid-save can't corrupt the file.

## Controls

| Action | Result |
|---|---|
| Click a window (row or preview) | Focus it; if it already has focus, minimize it. A minimized window is restored and focused |
| Shift + click a window | Minimize it |
| Right click a window | Expand it into a live preview / collapse it back to a row. On a minimized window: show how it last looked |
| Right-drag a window | Reorder (within its group, or anywhere when grouping is off) |
| Shift + right click a window | Menu: rename it, remove its name, open the folder of its file, open a new instance of the program, or close it |
| Drag a window (left button) | Reorder as well |
| Click a group header | Collapse / expand the group |
| Right click a group header | Menu: move the group up/down, collapse/expand, edit the group |
| Click ✕ in a title | Close that window |
| Middle click a window | Close that window |
| Four-squares button (bottom, top row left) | Open Start (works with the taskbar hidden) |
| Globe button (bottom, top row middle) | New window of your default browser |
| Folder button (bottom, top row right) | New File Explorer window |
| Eye button (bottom left) | Screen share protection: blur all titles except the hovered row |
| Cog button (bottom right) | Settings panel (Esc, ✕ or a click elsewhere closes it; the wheel scrolls it if it doesn't fit) |
| Mouse wheel | Scroll the list |
| Drag the overlay scrollbar | Trackpad-friendly scrolling; the wide translucent bar appears at the outer edge on hover when the list overflows. ✕ buttons stay clickable through it |
| Hover over a preview (0.7 s by default, adjustable) | Temporary ×5 magnifier; mouse movement pans; leaving the preview restores |
| Ctrl + wheel over a preview | Persistent zoom ×1–5 |
| Ctrl + mouse move | Pan the zoomed preview |
| Ctrl + click | Reset zoom/pan |
| Drag the top handle or empty area | Switch edge on its own monitor; dropping it on a monitor without a panel moves it there |
| Drag the inner edge | Panel width (3–50% of monitor width) |
| Right click the top handle or empty area | Menu: dock edge, settings, hide the panel on this display, autostart, exit |
| Left click the tray icon | Hide/restore the panels on every monitor (the icon dims; settings are kept) |
| Right click the tray icon | Menu: per monitor — "enabled" and "dock left/right"; settings, autostart, exit. A panel hidden with "hide on this display" comes back via "enabled" here |

## Portable mode

montab is a single exe, so it runs from anywhere — a USB stick, a synced
folder, a network share. Settings normally live in `%APPDATA%\montab` on each
PC; to carry them along, turn on **Portable mode** in the settings panel.
That writes `montab.settings.json` next to `montab.exe`, and from then on
montab reads and saves its settings there. Copy the two files together and the
whole setup (groups, scale, panels…) comes with them.

Whenever `montab.settings.json` sits next to the exe at startup, montab is in
portable mode. Turning it off moves the settings back to `%APPDATA%\montab`
and removes that file. The exe's folder must be writable (not Program Files).
"Start with Windows" is per PC. It starts the exe you last ran: if you move montab
or save a new version somewhere else, running it once updates the startup entry.

## Browser preview freezes?

Chromium browsers (Chrome, Brave, Edge) track native window occlusion: once
their window is fully covered by others, the browser stops rendering frames —
audio keeps playing while the panel preview freezes on the last frame. This is
not a montab limitation: DWM can only show what the application itself drew.

The fix is an official browser policy — run **one** PowerShell command for
your browser and restart it:

```powershell
# Brave
New-Item 'HKCU:\Software\Policies\BraveSoftware\Brave' -Force | Out-Null
New-ItemProperty 'HKCU:\Software\Policies\BraveSoftware\Brave' `
  -Name WindowOcclusionEnabled -Value 0 -PropertyType DWord -Force | Out-Null

# Chrome
New-Item 'HKCU:\Software\Policies\Google\Chrome' -Force | Out-Null
New-ItemProperty 'HKCU:\Software\Policies\Google\Chrome' `
  -Name WindowOcclusionEnabled -Value 0 -PropertyType DWord -Force | Out-Null

# Edge
New-Item 'HKCU:\Software\Policies\Microsoft\Edge' -Force | Out-Null
New-ItemProperty 'HKCU:\Software\Policies\Microsoft\Edge' `
  -Name WindowOcclusionEnabled -Value 0 -PropertyType DWord -Force | Out-Null
```

Registry-free alternative — launch flags in the browser shortcut:
`--disable-features=CalculateNativeWinOcclusion --disable-backgrounding-occluded-windows`.

The cost: a fully covered browser keeps spending GPU/CPU on rendering. Minimized windows are unaffected (they are strips in the panel anyway).

## Building

Requires the .NET 11 SDK (pinned in `global.json` — 11.0.100) and MSVC (for NativeAOT
linking). Windows 10 1809+.

```powershell
dotnet build                           # dev build
dotnet publish -c Release -r win-x64   # single ~0.9 MB exe
```

The Release build is trimmed hard: no stack traces and no exception message
texts (`StackTraceSupport=false`, `UseSystemResourceKeys=true`) — use the dev
build for debugging.

If linking fails complaining about `vswhere.exe`, add to PATH:
`C:\Program Files (x86)\Microsoft Visual Studio\Installer`.

## Technology

Pure Win32 (no WPF/WinUI): DWM Thumbnail API (previews — the compositor
serves window frames with no capture or encoding), AppBar API (work-area
reservation), SetWinEventHook (window tracking without polling), GDI with a
cached backbuffer (rendering), CsWin32 (P/Invoke source generator, no
marshaling), Per-Monitor V2 DPI. .NET 11 + C# 15, NativeAOT. Zero allocations
in a steady frame. Details in [PLAN.md](PLAN.md).

## License

[MIT](LICENSE).
