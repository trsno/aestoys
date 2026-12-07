VirtualDesktopAccessor.dll
==========================

Source:  https://github.com/Ciantic/VirtualDesktopAccessor
License: MIT, Copyright (c) Jari Pennanen

Built from source: branch "rust" at ceb648849dcc5760a7f4ed223308ffe3de0b51c6 (2026-10-11),
with aestoys.patch (next to this file) applied. SHA-256:
7EB84DE06E466EC72BDB176FC6A51A11F7D253CF05965630D24274E4D33D06D8

Why not the released DLL: the last release (2024-12-16) misses upstream fixes made since,
among them #110 (cached COM objects released during process shutdown, after the system DLLs
they belong to are gone). With that DLL loaded, aestoys could never finish exiting once it had
shown a window: the process stayed behind, unkillable, until a reboot. This build exits cleanly.

aestoys.patch:
- UnregisterPostMessageHook no longer holds the listener list while joining the listener thread
  (an event arriving meanwhile deadlocked the caller), and ignores errors instead of panicking.
- Poisoned locks no longer panic: a panic in an exported function aborts the host process.
- Release profile: stripped, LTO, one codegen unit (1.75 MB -> 400 KB).
- New exports SetDesktopWallpaper / GetDesktopWallpaper (UTF-8 paths) for aestoys' per-monitor
  wallpapers. On build 26320 the setter works (it writes Desktops\{id}\Wallpaper); the getter
  returns an empty path, so aestoys reads that registry value instead.
Open pull requests reviewed and left out: #113 (changes how GoToDesktopNumber moves focus;
aestoys handles focus itself), #120 (test scripts only), #93/#84/#88/#54 and the master-branch
ones (old builds or the old C++ code).

Build (no Visual Studio needed): rustup toolchain stable-x86_64-pc-windows-gnu, then in the
repository root with the patch applied: cargo build -p dll --release --locked
Output: target\release\VirtualDesktopAccessor.dll. Tested on Windows 11 build 26320: desktop
count and current desktop, pin/unpin, move a window to another desktop and back, register and
unregister the post-message hook, and clean process exit.

It uses undocumented Windows internals and can break on a new Windows build.
aestoys checks it against the registry before every jump and falls back to
plain key presses when it disagrees or is missing. To stop using it, delete
VirtualDesktopAccessor.dll next to aestoys.exe.

MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
