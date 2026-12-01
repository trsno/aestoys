# Nilesoft Shell in aestoys

`src/` is [Nilesoft Shell](https://github.com/moudey/Shell) by Moudey (MIT, see `LICENSE`),
taken at upstream commit `81ec1a4` (version 1.9.19, February 2026), with these changes:

| Change | From |
|---|---|
| Menus open in the right place on monitors left of or above the main one (negative coordinates) | PR #834 by MissinLinkk05551 |
| No separator at the top of a menu after items above it were removed | PR #836 by loliri |
| A config change is picked up on the next right-click, also after a config error (no Explorer restart) | PR #842 by Jay Bee (jtabox) |
| `shell.log` can be read while Explorer has it open (issue #715) | aestoys |

Build with `build.ps1` (Visual Studio 2022 Build Tools, C++ workload). It copies the result to
`dist\`, which is committed so aestoys builds don't need a C++ toolchain.

How aestoys uses it (`Features\Tools\NilesoftShell.cs`):

- The binaries are published to `nilesoft\<hash>\` next to `aestoys.exe`. Explorer keeps the DLL
  it loaded open, so a new build goes to a new folder rather than over the old one.
- The DLL is registered for the current user only (`HKCU\Software\Classes`), so no administrator
  rights are needed. Shell's own `shell.exe -register` writes to HKLM instead.
- The config lives in `%APPDATA%\aestoys\nilesoft\shell.nss`; Shell finds it through
  `HKCU\Software\Nilesoft\Shell` value `config`, a setting Shell already had.
- aestoys writes `aestoys-menu.nss` (items shown, Shift-only or hidden) next to it and touches
  `shell.nss`, so the change applies on the next right-click.

Not taken: PR #846 (lazy Send to submenus, rebuilds menu snapshots on every open), #704/#705
(drawing changes against an older base), #847/#797 (new features), translations and docs.
