# Builds qpdf.exe for aestoys' right-click Rotate menu (PDF pages) into dist\.
# Source: qpdf upstream at the commit in PATCHES.md, plus aestoys.patch (bug fixes, see PATCHES.md).
# Needs VS 2022 Build Tools (C++), git, and qpdf's prebuilt static libraries (zlib, libjpeg) from
# https://github.com/qpdf/qpdf/releases/tag/vcpkg-cache-v1 (unpacked x64-windows-static into <src>\vcpkg\installed).
# The result is one static qpdf.exe (static CRT, native crypto) with no DLLs next to it.
param([string]$Src = "$env:USERPROFILE\src\forks\qpdf")
$ErrorActionPreference = 'Continue'
$here = $PSScriptRoot
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$cmake = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
$ninja = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja'
$build = Join-Path $Src 'build-aestoys'
$cfg = "-G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF -DBUILD_STATIC_LIBS=ON -DBUILD_DOC=OFF " +
       "-DUSE_IMPLICIT_CRYPTO=OFF -DREQUIRE_CRYPTO_NATIVE=ON -DSTATIC_JPEG=ON -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded " +
       "-DINSTALL_EXAMPLES=OFF"
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
# --fresh: a configure that once failed (e.g. no compiler found) leaves empty flags in the cache,
# and a build without /EHsc then crashes on damaged PDFs.
# One line per command: cmd expands %PATH% when it reads a line, so vcvars' PATH must be set first.
$bat = Join-Path $env:TEMP 'aestoys-qpdf-build.cmd'
@(
    "@call `"$vcvars`" >nul"
    "@set PATH=$ninja;%PATH%"
    "@`"$cmake`" --fresh -S `"$Src`" -B `"$build`" $cfg || exit /b 1"
    "@`"$cmake`" --build `"$build`" --target qpdf || exit /b 1"
) | Set-Content -Encoding ascii $bat
cmd /c "`"$bat`" 2>&1"
if ($LASTEXITCODE -ne 0) { throw "qpdf build failed ($LASTEXITCODE)" }
New-Item -ItemType Directory -Force "$here\dist" | Out-Null
Copy-Item "$build\qpdf\qpdf.exe" "$here\dist\qpdf.exe" -Force
Copy-Item "$Src\LICENSE.txt" "$here\dist\qpdf-LICENSE.txt" -Force
& "$here\dist\qpdf.exe" --version | Select-Object -First 1
