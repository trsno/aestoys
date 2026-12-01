# Builds the Explorer Compact injector and TAP DLL and copies them to dist\,
# which aestoys.csproj ships next to aestoys.exe. Needs Rust (stable-x86_64-pc-windows-gnu).
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    cargo build --release --locked
    if ($LASTEXITCODE) { throw "cargo build failed" }
    New-Item -ItemType Directory -Force dist | Out-Null
    Copy-Item target\release\explorer-compact.exe, target\release\explorer_compact_tap.dll, rules.default.txt dist\ -Force
    Get-ChildItem dist | ForEach-Object { '{0,-28} {1,9:N0} bytes  {2}' -f $_.Name, $_.Length, (Get-FileHash $_.FullName).Hash.Substring(0, 16) }
} finally { Pop-Location }
