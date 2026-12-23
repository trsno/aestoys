# Audit log (branch audit/fixes)

Scope: aestoys' own code, the ShellExt add-ons, the File Converter port, and the Compact File Explorer add-on (Rust).
Native/NilesoftShell is upstream C++ (80,000 lines): only the changes listed in its PATCHES.md are audited.
Nothing here is published, installed or pushed.

## Modules

| Module | Audited |
| --- | --- |
| App, Services, Interop, Pages, ShellExt | |
| Alt+Tab, Desktops, Shell, Clipboard | |
| Tools (windows, wallpapers, OCR, colours, Awake, eye rest, Explorer) | yes |
| Native/FileConverter | |
| Native/ExplorerCompact, NilesoftShell patches | |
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
