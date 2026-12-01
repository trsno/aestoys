# Test cycle against an isolated `explorer /separate` window, never the shell.
# Closes the previous test window (pid in <Data>\testpid.txt), opens a new one,
# injects, and saves before/after header screenshots to OutDir.
param([Parameter(Mandatory)][string]$Data, [string]$OutDir = $env:TEMP, [int]$Wait = 3, [switch]$Dump)
$root = Split-Path $PSScriptRoot
New-Item -ItemType Directory -Force $Data | Out-Null
$state = Join-Path $Data 'testpid.txt'
if (Test-Path $state) { Stop-Process -Id ([int](Get-Content $state)) -Force -ErrorAction SilentlyContinue; Start-Sleep 1 }
$shell = (Get-Process explorer | Sort-Object StartTime | Select-Object -First 1).Id
$known = (Get-Process explorer).Id
Start-Process explorer.exe -ArgumentList '/separate,C:\Users\akifa\Downloads'
$p = $null
for ($i = 0; $i -lt 40 -and -not $p; $i++) {
  Start-Sleep -Milliseconds 250
  $p = (Get-Process explorer | Where-Object { $_.Id -ne $shell -and $known -notcontains $_.Id -and $_.MainWindowHandle -ne 0 } | Select-Object -First 1).Id
}
if (-not $p) { throw 'test window did not appear' }
Set-Content $state $p
Start-Sleep 2
& "$PSScriptRoot\shot.ps1" -ProcessId $p -Out "$OutDir\before.png" -Height 200 | Out-Null
$args2 = @('--data', $Data, '--pid', $p); if ($Dump) { $args2 += '--dump' }
& "$root\target\release\explorer-compact.exe" @args2
Start-Sleep $Wait
& "$PSScriptRoot\shot.ps1" -ProcessId $p -Out "$OutDir\after.png" -Height 200 | Out-Null
"pid $p"
