# Nilesoft Shell in aestoys

`src/` is [Nilesoft Shell](https://github.com/moudey/Shell) by Moudey (MIT, see `LICENSE`),
taken at upstream commit `81ec1a4` (version 1.9.19, February 2026), with these changes:

| Change | From |
|---|---|
| Menus open in the right place on monitors left of or above the main one (negative coordinates) | PR #834 by MissinLinkk05551 |
| No separator at the top of a menu after items above it were removed | PR #836 by loliri |
| A config change is picked up on the next right-click, also after a config error (no Explorer restart) | PR #842 by Jay Bee (jtabox) |
| `shell.log` can be read while Explorer has it open (issue #715) | aestoys |
| The DLL pins itself before it installs its hooks, so it is never unloaded under them (Pro #16) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `54013ad`, applied by hand |
| COM is no longer initialised from `DllMain` under the loader lock | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `87c0290` (from TCNOco/Shell) |
| A config that imports itself no longer recurses until Explorer crashes | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `6ce8887` |
| Spaces between `=` and the quote in `type`/`clsid` of `modify` parse (issue #708) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `19a9a42` |
| `this.count` returns the menu's system item count instead of always 0 (issue #824); the taskbar menu still shows | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `fff6614` and the count part of `64a5bd5` |
| Duplicate removal replaced the menu's first item instead of the duplicate | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, index part of `2be76d3` (from TCNOco/Shell) |
| `key.ctrl()` sees a held Ctrl key | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `7b96cc5` |
| `color.rgb` / `color(r,g,b)`: red and blue swapped, alpha 0 | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `c74bada` |
| `str.split` on doubled delimiters | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `0064a8a` |
| `sys.temp` returns the system TEMP (issue #508) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `ba8dd60` |
| `clipboard.is_empty` is true when there is no text (issue #515) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `cd21747` |
| The Windows 11 menu is declined before the config has loaded, so the first right-click after Explorer starts is Shell's (Pro #24; `{86ca1aa0-...}` only, `{51668040-...}` stays off through the registry) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `0227c24` |
| Items an extension draws itself (XnView's preview) are drawn at the row's place, not blank below the first row, and their black pixels stay opaque (Pro #14) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `02d7873` |
| Such items keep the owner's full width plus Shell's padding and are not cut by `layout.max-width` (Pro #14) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `a788d55` without the theme-colour scope of `33149b3` |
| `package.path` and friends pick the installed, newest version of a package, not a stale older registration (Pro #21) | [Nilesoft Shell Pro](https://github.com/Abdullah-Masood-05/Shell) by Abdullah Masood, `38778f4` |

Build with `build.ps1` (Visual Studio 2022 Build Tools, C++ workload). It copies the result to
`dist\`, which is committed so aestoys builds don't need a C++ toolchain.

How aestoys uses it (`Features\Tools\NilesoftShell.cs`):

- The binaries are published to `nilesoft\<hash>\` next to `aestoys.exe`. Explorer keeps the DLL
  it loaded open, so a new build goes to a new folder rather than over the old one.
- The DLL is registered for the current user only (`HKCU\Software\Classes`), so no administrator
  rights are needed. Shell's own `shell.exe -register` writes to HKLM instead.
- The config lives in `%APPDATA%\aestoys\nilesoft\shell.nss`; Shell finds it through
  `HKCU\Software\Nilesoft\Shell` value `config`, a setting Shell already had.
- It is also registered per user as a folder extension (`{...BAF3}`, `Drive\shellex\FolderExtensions`),
  so Explorer loads it while it starts and the taskbar menu is hooked before the first right-click.
- Windows 11's new menu is turned off per user (empty `InprocServer32` for `{86ca1aa0-...}` and, since
  the November 2026 update, `{51668040-...}`), as Shell needs the classic menu. aestoys only removes
  the ones it created.
- aestoys writes `aestoys-menu.nss` (items shown, Shift-only or hidden) next to it and touches
  `shell.nss`, so the change applies on the next right-click.

Not taken: the rest of Nilesoft Shell Pro (its app, installer, registration and new functions;
643 commits, read selectively), its theme colours for owner-drawn items (`33149b3`, `9fe2bec`:
process-wide `GetSysColor`/`DrawTextW` detours in Explorer), its file-manager selection fix (`959bb6f`, for
a handler only Pro has), its thread-based taskbar hook (`4658b2b`: untested cross-thread subclassing
inside Explorer, and aestoys already loads Shell at Explorer start through the folder extension), `type.*` constants (`67c27a2`, also changes drive matching), PR #846 (lazy Send to submenus, rebuilds menu snapshots on every open), #704/#705
(drawing changes against an older base), #847/#797 (new features), translations and docs.
