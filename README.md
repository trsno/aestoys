# aestoys

A Windows tray app that puts many small desktop tools in one program with one settings window, built with .NET 10, WPF and [WPF-UI](https://github.com/lepoco/wpfui) (Fluent design).

## Features

The sections below follow the pages in the settings window. Every tool can be turned on or off there, and most of the tools beyond window switching and virtual desktops start switched off. The shortcuts are the defaults.

| Page | What's on it |
| --- | --- |
| Alt+Tab per monitor | The window switcher, as a grid or a 3D Coverflow |
| Windows | Centred windows, FancyZones, Grab And Move, Always On Top, Window transparency, Crop And Lock |
| Virtual desktops | Wrap around, take a window along, show on all desktops, desktop indicator, Wallpapers |
| Start and taskbar | Start button launcher |
| File Explorer | Context menu, File Converter, File Locksmith, previews and thumbnails, Compact File Explorer |
| Clipboard and capture | Clipboard history, Text Extractor, Color Picker |
| Awake and reminders | Awake, Eye rest reminders, Water reminders |
| Settings | Startup, administrator mode, About |

### Alt+Tab per monitor
Alt+Tab lists only the windows on one monitor: either the monitor with the mouse cursor or the one with the active window. It involves no Windhawk or DLL injection: aestoys uses a low-level keyboard hook and draws its own switcher.

- **Grid**: a compact grid of icons and titles.
- **Coverflow** (optional): a full-screen 3D switcher with live window snapshots, inspired by the GNOME [CoverflowAltTab](https://github.com/dsheeler/CoverflowAltTab) extension. It has two styles:
  - **Coverflow**: the selected window sits flat in the centre and the others tilt away to the sides.
  - **Timeline**: the windows stack diagonally into the distance.

  It also has settings for vertical offset, title position, background dim and blur, window size ratio, easing and duration, icon style (Classic, Overlay or None), looping method, angles, spacing and scaling.

  Moving the mouse puts a thin white border on the window under it without changing the selection, so the keys still act on the centre window. The border only appears once the mouse actually moves, and a key press clears it. Clicking a window switches to it.

Keys while the switcher is open:

| Key | Action |
| --- | --- |
| Alt+Tab / Alt+Shift+Tab | Next / previous window |
| Arrow keys, mouse wheel | Move the selection |
| Esc | Cancel |
| Enter, release Alt | Switch to the selected window |
| Click a window | Switch to that window |
| Q / F4 | Close the selected window |
| D | Minimize every window on this monitor |
| Ctrl+Alt+Tab | The normal Windows switcher (all monitors) |

### Windows

- **Open new windows centred**: app windows open in the middle of the monitor they appear on. Dialogs, maximized windows and tabs you drag out are left alone.
- **Alt+Space** centres the active window on its monitor.
- **FancyZones**: hold Shift while dragging a window to drop it into a zone. Win+Left / Right moves the active window between zones, and Win+Shift+\` opens the zone editor.
- **Grab And Move**: hold Win (or Alt) and drag anywhere in a window to move it; drag with the right button to resize it.
- **Always On Top**: Win+Ctrl+T keeps the active window above the others, with a coloured frame. Win+Ctrl+= and Win+Ctrl+- change its opacity.
- **Window transparency**: Ctrl+Shift+1 to 9 makes the active window see-through (1 is the most), Ctrl+Shift+0 makes it solid again. The level can be remembered per app.
- **Crop And Lock**: Win+Ctrl+Shift+T, then drag over the active window: that part opens as its own live window.

### Virtual desktops

| Key | What it does |
| --- | --- |
| Ctrl+Win+Right on the last desktop | Goes to the first desktop (Ctrl+Win+Left on the first goes to the last). Elsewhere these keys work as normal in Windows. |
| Ctrl+Win+Shift+Left / Right | Moves the active window to the previous / next desktop and goes with it (wraps around). |
| Ctrl+Win+Shift+D | Shows the active window on every desktop, or back on one only. Pinned windows get a blue border. |

- **Desktop indicator**: the Windows logo on the Start button becomes a 2×2 desktop map. Each pane shows a desktop number and the current one stays lit. It hides while a fullscreen app runs.
- **Wallpapers**: a picture for each monitor and each virtual desktop, each sized its own way (fill, fit, stretch, centre or tile). aestoys draws one image per desktop that covers all monitors and gives it to that desktop with Windows' "Span" position, so Windows switches them along with the desktop. Images are only redrawn when a picture, its sizing or the monitor layout changes. They're kept in `%LOCALAPPDATA%\aestoys\wallpaper`, along with aestoys' own copy of each picture. Switching it off puts each desktop's previous wallpaper back.

Jumping straight to a desktop, moving windows and pinning use [VirtualDesktopAccessor.dll](https://github.com/Ciantic/VirtualDesktopAccessor) (MIT), which ships next to `aestoys.exe` (see `ThirdParty/`). It relies on undocumented Windows internals, so aestoys checks it against the registry before every jump. Without the DLL, wrapping falls back to stepping through the desktops behind a still snapshot of the screen.

### Start and taskbar

- **Start button launcher**: rest the mouse on Start and a bar of the shortcuts in a folder (default `C:\Warez\taskbar-launcher\shortcuts`) slides out next to it.

### File Explorer

#### Context menu
File Explorer's right-click menu through [Nilesoft Shell](https://github.com/moudey/Shell) (MIT), built from source in `Native/NilesoftShell` with a few fixes (see `PATCHES.md` there). In **File Explorer > Context menu**, each built-in item can be shown always, only with Shift held, or never, and items can be renamed, moved (to the top or bottom, or next to another item) and gathered into submenus of your own. Renames, moves and empty submenus already written in `shell.nss` are taken into these settings once (the old file is kept as `shell.nss.before-rules-import`). The theme, icons and anything else stay in `%AppData%\aestoys\nilesoft\shell.nss`. It is registered for the current user only, so no administrator rights are needed.

#### File Converter
Right-click files > **File Converter** converts audio, video, images and documents with your own presets. It is [Adrien Allard's File Converter](https://github.com/Tichau/FileConverter), ported and bundled (`Native/FileConverter`). Audio and video need ffmpeg, which aestoys downloads (checked against its SHA-256) and looks for updates to once a week. Office documents need Excel, Word or PowerPoint installed.

#### File Locksmith
Right-click a file or folder > **Unlock with File Locksmith** shows which apps are using it.

#### Previews and thumbnails
Preview pane and thumbnails for SVG, Markdown, source code, PDF, G-code, STL and QOI files. They run in Windows' own preview and thumbnail hosts, and previews never load anything from the internet.

#### Compact File Explorer (experimental)
A one-row header: back, forward, up and refresh, then the commands. Tabs, the address bar and search are hidden. It changes the header from inside File Explorer (`Native/ExplorerCompact`); switching it off or quitting aestoys puts Explorer back. The header height needs Microsoft's public symbols for `Windows.UI.FileExplorer.dll`, downloaded once per Windows update.

### Clipboard and capture

- **Clipboard history**: Win+V lists the text, images and files you've copied. Enter pastes, Shift+Enter pastes plain text. Copies that password managers mark as private aren't saved.
- **Text Extractor (OCR)**: Win+Shift+T freezes the screens; drag around any text and it's copied. Hold Shift when letting go to get one line. It uses Windows' own OCR. Gemini is optional and off by default: with it on, the selected area is sent to Google, using your own API key.
- **Color Picker**: Win+Shift+C picks a colour from anywhere on screen and copies it in the format you choose.

### Awake and reminders

- **Awake**: keeps the PC from sleeping, indefinitely or for a set time chosen from the tray icon's **Keep awake** menu.
- **Eye rest reminders**: every 20 minutes (adjustable), a reminder to look away from the screen for 20 seconds. Nothing is shown while the PC is locked.
- **Water reminders**: every 60 minutes (adjustable), a reminder to drink some water. One that comes due while the PC is locked is shown when you unlock.

### Settings
- **Run on startup**: uses the HKCU Run key, or a scheduled task with highest privileges when administrator mode is on.
- **Run as administrator**: lets the switcher work while an elevated app has focus, and lets it preview elevated windows. Only when aestoys is in a folder that other programs can't change, such as one in Program Files: anywhere else, any program could replace aestoys and get administrator rights through it.

Settings are stored in `%AppData%\aestoys\settings.json`.

To bring over settings from PowerToys or the clipboard history from Ditto, quit aestoys (and Ditto) and start it once with `--import-powertoys` or `--import-ditto`.

## Build

To check that everything compiles (nothing is installed or published):

```powershell
dotnet build aestoys.csproj -c Release
dotnet build ShellExt\aestoys.ShellExt.csproj -c Release
dotnet build Native\FileConverter\Application\FileConverter\FileConverter.csproj -c Release
```

### Tests

```powershell
dotnet run --project tests\aestoys.Tests
```

A console program without a test framework; its exit code is the number of failed checks. It uses its own settings, clipboard and preset folders (`AESTOYS_DATA` and `FILECONVERTER_DATA`), never yours. The File Converter checks need an `ffmpeg.exe`: the one in `C:\Warez\aestoys\fileconverter` is used, or set `AESTOYS_FFMPEG`; without one they are skipped. Add `-- --office` to also convert a workbook, a document and a presentation with a hidden Excel, Word and PowerPoint (each skipped while it's open).

### Publish

```powershell
dotnet publish aestoys.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o C:\warez\aestoys
```

Running it requires the .NET 10 Desktop Runtime. Keep `VirtualDesktopAccessor.dll` next to `aestoys.exe`.

Test switches (they reach the copy that is already running): `--demo` and `--demo-all` show the switcher and write timings to `%AppData%\aestoys\perf.log`; `--demo-launcher` shows the launcher bar for a few seconds; `--page desktops` opens settings on that page (also `alttab`, `windows`, `taskbar`, `explorer`, `clipboard`, `awake`, `general`).

## Credits

Several features are ports of, or modelled on, other people's work: Microsoft PowerToys, Ditto, the GNOME CoverflowAltTab extension, Nilesoft Shell and File Converter. aestoys also ships VirtualDesktopAccessor, WPF-UI, Markdig, ColorCode, Svg.Skia, SkiaSharp, Microsoft.Data.Sqlite and WebView2. The **About** page in the settings lists who made each one, its licence and what aestoys uses it for.
