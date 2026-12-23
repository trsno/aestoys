# Audit log (branch audit/fixes)

Scope: aestoys' own code, the ShellExt add-ons, the File Converter port, and the Compact File Explorer add-on (Rust).
Native/NilesoftShell is upstream C++ (80,000 lines): only the changes listed in its PATCHES.md are audited.
Nothing here is published, installed or pushed.

## Modules

| Module | Audited |
| --- | --- |
| App, Services, Interop, Pages, ShellExt | yes |
| Alt+Tab, Desktops, Shell, Clipboard | yes |
| Tools (windows, wallpapers, OCR, colours, Awake, eye rest, Explorer) | yes |
| Native/FileConverter | |
| Native/ExplorerCompact, NilesoftShell patches | yes |
| Resource sweep (every acquire and its release) | yes |

## Findings

| # | File:line | Issue | Category | Severity | Status |
| --- | --- | --- | --- | --- | --- |
| 1 | Features/Tools/FancyZones.cs OnDisplayChanged | A display change restored minimised and maximised windows that had been in a zone | bug | medium | fixed (build) |
| 2 | Features/Tools/LocksmithScanner.cs FileTypeIndex | The probe file was opened after the handle list was taken, so the type filter never worked: every handle in the system was duplicated and queried; rarely "nothing is using these files" | bug, performance | medium | fixed (test; 1293 -> 692 ms, one run each) |
| 3 | Features/Tools/Wallpapers.cs Schedule | After the last picture was removed, a display change took the user's own wallpaper over again | bug | medium | fixed (test of the condition) |
| 4 | App.xaml.cs ApplyFeatureSettings | Settings file in use at start: defaults unregistered the Explorer menus and add-ons, and moved hand-written menu rules into settings that are never saved | bug, data loss | medium | fixed (build) |
| 5 | Features/Tools/GrabAndMove.cs OnMouse | Key let go before the mouse button: the app under the mouse got a lone button-up (a context menu after a resize) | bug | medium | fixed (test of the button memory) |
| 6 | Interop/MouseHook.cs HeldButtons | A release nobody saw (lock screen) left the button marked: the next ordinary click lost its release (Color Picker, Crop And Lock) | bug | medium | fixed (test) |
| 7 | Features/Tools/FancyZones.cs | Zones used the work area from the last display change (wrong after taskbar auto-hide or a new app bar) | bug | low | fixed (build) |
| 8 | Features/Tools/FancyZones.cs | Two monitors of the same model: windows of the second jumped to the first | bug | low | fixed (build; settings format unchanged) |
| 9 | Features/Tools/CropAndLock.cs Finish | Esc and the hotkey again with the button still down: its release made a crop from the old start point | bug | low | fixed (build) |
| 10 | Features/Tools/ColorPicker.cs ClipboardText | Another app keeping the clipboard open froze the UI for about 10 s (10 tries of about 1 s) | performance | low | fixed (build) |
| 11 | Features/Tools/AlwaysOnTop.cs | Unpinning lost a window's own transparency or colour key after an opacity change | bug | low | fixed (build) |
| 12 | Features/Tools/Wallpapers.cs RunAsync | A picture that was only busy or offline wasn't tried again until something else changed | robustness | low | fixed (build; at most 3 retries, 30 s apart) |
| 13 | Features/Tools/TextExtractor.cs | The selection was compressed on the UI thread | performance | low | fixed (build) |
| 14 | Features/Tools/LocksmithWindow.cs | End task went by process number alone: if that app had closed and Windows reused the number, another app was closed | bug | low | fixed (build) |
| 15 | Features/Tools/GrabAndMove.cs Move | The keyboard hook's thread could end a drag between a check and a write: the drag went on, or a move became a resize | race | low | fixed (build) |
| 16 | Features/Tools/GrabAndMove.cs, FancyZones.cs | A window dragged out of its zone with Grab And Move jumped back on the next display change | bug | low | fixed (build) |
| 17 | Features/Clipboard/ClipboardHistory.cs SetClipboard | GlobalLock failing threw and leaked the block | leak | low | fixed (build) |
| 18 | Features/Desktops/TouchpadSwipe.cs DeviceFor | Device data leaked if reading a touchpad's layout failed | leak | low | fixed (build) |
| 19 | Features/Tools/LocksmithScanner.cs NameQuery | A helper thread given up on never ended, even after its call returned | leak | low | fixed (build) |
| 20 | Features/Tools/TextExtractor.cs RecognizeAsync path | If Windows OCR fails, Gemini isn't tried ("Gemini corrects Windows OCR"), and its error hides Gemini's | bug | low | needs your decision: Text Extractor's behaviour is off limits |
| 21 | Features/Tools/ZoneEditorWindow.cs:57 | Editor may open at the wrong size on a monitor with other scaling | bug | low | suspected, not reproduced |
| 22 | App.xaml.cs OnStartup, Listen | Administrator mode: a normal copy crashed on the elevated copy's mutex, and --exit, --clipboard and the like never reached it | bug | medium | fixed (test of the permissions; not run elevated) |
| 23 | Pages/GeneralPage.xaml.cs OnStartupChanged | "Run on startup" could register an administrator task for a folder any program can write to | security | medium | fixed (build); an elevated copy started from such a folder is now logged |
| 24 | Features/Desktops/DesktopController.cs ExplorerWatcher | Changing the main monitor's scaling also broadcasts TaskbarCreated: aestoys restarted itself and lost its open windows | bug | medium | fixed (build; broadcast documented by Microsoft, not reproduced) |
| 25 | Features/Desktops/DesktopController.cs ExplorerWatcher | Administrator mode: Windows kept Explorer's restart message from aestoys | bug | medium | fixed (build; not run elevated) |
| 26 | App.xaml.cs | A failed write of the startup entry left aestoys running with no features and no tray icon | bug | low | fixed (build) |
| 27 | Services/Startup.cs | With the startup task gone, neither startup nor administrator mode could be turned off | bug | low | fixed (test) |
| 28 | App.xaml.cs RestartAfterExplorer | See-through windows without "Remember" stayed so after an Explorer restart | bug | low | fixed (build) |
| 29 | Pages/ToolsPage.cs AwakeTool | Mode showed "Off" while a timer started from the tray was running, and Off did nothing | bug | low | fixed (build) |
| 30 | Pages/ToolsPage.cs | A page loaded twice in a row kept the closed settings window in memory | leak | low | fixed (build) |
| 31 | ShellExt/ImagePreview.cs | PDF preview: with more than 6 pages in view, every repaint drew pages again | performance | low | fixed (test) |
| 32 | Interop/MouseHook.cs SendClick | With swapped mouse buttons, Grab And Move's replayed click was the other button | bug | low | fixed (build; not tried with swapped buttons) |
| 33 | Features/Clipboard/QuickPasteWindow.cs Open | Win+V while the list was open made the list its own paste target: the pick wasn't pasted | bug | high | fixed (build) |
| 34 | Features/Clipboard/QuickPasteWindow.cs OnKey, Load | Enter, Ctrl+number and Delete right after typing acted on the list from before; a clip coming in moved the selection or dropped a pending Enter | bug | medium | fixed (build) |
| 35 | Features/Clipboard/ClipboardHistory.cs Capture | A copy was missing from the history when another app kept the clipboard for over 0.2 s | bug | medium | fixed (build): tried again up to 4 times |
| 36 | Features/AltTab/WindowEnumerator.cs, AltTabController.cs | An app with a dialog open wasn't in Alt+Tab at all | bug | medium | fixed (build) |
| 37 | Features/AltTab/AltTabController.cs Activate, ShowDesktop | Restoring or minimising a window that has stopped responding hung aestoys, hotkeys included | bug | medium | fixed (build) |
| 38 | Features/AltTab/CompositionCoverflow.cs ShowOn | After a graphics driver restart or update Coverflow showed no pictures until it was idle for a minute | bug | medium | fixed (build; no driver restart tried) |
| 39 | Features/Desktops/StartLauncher.cs LoadIcons | One slow start of the icon helper left the Start-button bar without icons for the whole session | bug | medium | fixed (build): up to 3 tries |
| 40 | Features/Clipboard/ClipboardStore.cs Add | A screenshot was compressed twice, holding the lock the list waits for | performance | low | fixed (existing store tests) |
| 41 | Features/Clipboard/QuickPasteWindow.cs ClipItem | The hidden list kept up to 20,001 characters of every clip | memory | low | fixed (build) |
| 42 | Features/Clipboard/QuickPasteWindow.cs | Double-clicking the scroll bar pasted a clip | bug | low | fixed (build) |
| 43 | Features/Clipboard/QuickPasteWindow.cs Remove | A clip deleted while the list was loading came back in it | bug | low | fixed (build) |
| 44 | Features/AltTab/AltTabController.cs OnKey | Q or F4 held down closed window after window; Enter, Esc or D held down reached the window switched to | bug | low | fixed (build; key memory has its own tests) |
| 45 | Features/AltTab (wheel) | A touchpad's small scroll steps each moved the switcher a whole window | bug | low | fixed (test; no touchpad tried) |
| 46 | Features/Shell/ShellInfo.cs Toast | Messages near the screen's right or bottom edge were cut off | bug | low | fixed (build) |
| 47 | Features/Clipboard/ClipboardHistory.cs Describe | Leftover memory after the text's end was listed and pasted as text | bug | low | fixed (test) |
| 48 | Features/Shell/LayeredWindow.cs Update | Two device contexts leaked if the bitmap couldn't be made | leak | low | fixed (build) |
| 49 | Features/AltTab/AltTabController.cs Dispose | The Alt check timer wasn't stopped | leak | low | fixed (build) |
