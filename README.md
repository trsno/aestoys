# aestoys

A small Windows tray app with desktop tweaks, built with .NET 10, WPF and [WPF-UI](https://github.com/lepoco/wpfui) (Fluent design).

## Features

### Alt+Tab per monitor
Alt+Tab lists only the windows on one monitor: either the monitor with the mouse cursor or the one with the active window. No Windhawk or DLL injection is involved. aestoys uses a low-level keyboard hook and draws its own switcher.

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

### Virtual desktops, windows and Start
Each part can be turned off on the **Virtual desktops**, **Windows** or **Start and taskbar** page.

| Key / action | What it does |
| --- | --- |
| Ctrl+Win+Right on the last desktop | Goes to the first desktop (Ctrl+Win+Left on the first goes to the last). Elsewhere these keys work as normal in Windows. |
| Ctrl+Win+Shift+Left / Right | Moves the active window to the previous / next desktop and goes with it (wraps around). |
| Ctrl+Win+Shift+D | Shows the active window on every desktop, or back on one only. Pinned windows get a blue border. |
| Alt+Space | Centres the active window on its monitor. |

- **Desktop indicator**: the Windows logo on the Start button becomes a 2×2 desktop map. Each pane shows a desktop number and the current one stays lit. It hides while a fullscreen app runs.
- **Centred new windows**: app windows open in the middle of the monitor they appear on.
- **Wallpapers**: a picture for each monitor and each virtual desktop, each sized its own way (fill, fit, stretch, centre or tile). aestoys draws one image per desktop that covers all monitors and gives it to that desktop with Windows' "Span" position, so Windows switches them along with the desktop. Images are only redrawn when a picture, its sizing or the monitor layout changes. They're kept in `%LOCALAPPDATA%\aestoys\wallpaper`, along with aestoys' own copy of each picture. Switching it off puts each desktop's previous wallpaper back.
- **Start button launcher**: rest the mouse on Start and a bar of the shortcuts in a folder (default `C:\Warez\taskbar-launcher\shortcuts`) slides out next to it.

Jumping straight to a desktop, moving windows and pinning use [VirtualDesktopAccessor.dll](https://github.com/Ciantic/VirtualDesktopAccessor) (MIT), which ships next to `aestoys.exe` (see `ThirdParty/`). It relies on undocumented Windows internals, so aestoys checks it against the registry before every jump. Without the DLL, wrapping falls back to stepping through the desktops behind a still snapshot of the screen.

### Context menu
File Explorer's right-click menu through [Nilesoft Shell](https://github.com/moudey/Shell) (MIT), built from source in `Native/NilesoftShell` with a few fixes (see `PATCHES.md` there). In **File Explorer > Context menu**, each built-in item can be shown always, only with Shift held, or never, and items can be renamed, moved (to the top or bottom, or next to another item) and gathered into submenus of your own. Renames, moves and empty submenus already written in `shell.nss` are taken into these settings once (the old file is kept as `shell.nss.before-rules-import`). The theme, icons and anything else stay in `%AppData%\aestoys\nilesoft\shell.nss`. It is registered for the current user only, so no administrator rights are needed.

### General
- **Run on startup**: uses the HKCU Run key, or a scheduled task with highest privileges when administrator mode is on.
- **Run as administrator**: lets the switcher work while an elevated app has focus, and lets it preview elevated windows. Only when aestoys is in a folder that other programs can't change, such as one in Program Files: anywhere else, any program could replace aestoys and get administrator rights through it.

Settings are stored in `%AppData%\aestoys\settings.json`.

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

Several features are ports of, or modelled on, other people's work: Microsoft PowerToys, Ditto, the GNOME CoverflowAltTab extension and Nilesoft Shell. aestoys also ships VirtualDesktopAccessor, WPF-UI, Markdig, ColorCode, Svg.Skia, SkiaSharp, Microsoft.Data.Sqlite and WebView2. The **About** page in the settings lists who made each one, its licence and what aestoys uses it for.
