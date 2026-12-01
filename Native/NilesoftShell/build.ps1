# Builds the patched Nilesoft Shell (src\, from github.com/moudey/Shell; see PATCHES.md) and copies
# shell.dll, shell.exe and the stock imports to dist\, which aestoys.csproj ships under nilesoft\.
# Needs Visual Studio 2022 Build Tools with the C++ workload (v143) and a Windows 10/11 SDK.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) { throw 'Visual Studio Build Tools with the C++ workload were not found.' }
    $msbuild = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
    $sln = (Resolve-Path src).Path + '\'
    foreach ($p in 'src\dll\Shell.vcxproj', 'src\exe\exe.vcxproj') {
        & $msbuild $p -p:Configuration=Release -p:Platform=x64 "-p:SolutionDir=$sln" -m -v:m -nologo
        if ($LASTEXITCODE) { throw "build failed: $p" }
    }
    Remove-Item dist -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force dist | Out-Null
    Copy-Item src\bin\shell.dll, src\bin\shell.exe, LICENSE dist\
    Copy-Item src\bin\imports dist\imports -Recurse
    Copy-Item src\bin\shell.nss dist\shell.nss -ErrorAction SilentlyContinue
    Get-ChildItem dist -File | ForEach-Object { '{0,-12} {1,9:N0} bytes  {2}' -f $_.Name, $_.Length, (Get-FileHash $_.FullName).Hash.Substring(0, 16) }
} finally { Pop-Location }
