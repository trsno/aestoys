# Audit log (branch audit/fixes)

Scope: aestoys' own code, the ShellExt add-ons, the File Converter port, and the Compact File Explorer add-on (Rust).
Native/NilesoftShell is upstream C++ (80,000 lines): only the changes listed in its PATCHES.md are audited.
Nothing here is published, installed or pushed.

## Modules

| Module | Audited |
| --- | --- |
| App, Services, Interop, Pages, ShellExt | |
| Alt+Tab, Desktops, Shell, Clipboard | |
| Tools (windows, wallpapers, OCR, colours, Awake, eye rest, Explorer) | |
| Native/FileConverter | |
| Native/ExplorerCompact, NilesoftShell patches | |
| Resource sweep (every acquire and its release) | |

## Findings

| # | File:line | Issue | Category | Severity | Status |
| --- | --- | --- | --- | --- | --- |
