# Stacks the frames saved by openrec.ps1 into one image (strip.png) for viewing.
param([string]$Dir, [int]$Width = 900)
Add-Type -AssemblyName System.Drawing
$files = Get-ChildItem "$Dir\f*.png" | Sort Name
$out = New-Object Drawing.Bitmap $Width, (160 * $files.Count); $g = [Drawing.Graphics]::FromImage($out); $i = 0
foreach ($f in $files) { $b = [Drawing.Image]::FromFile($f.FullName); $g.DrawImage($b, (New-Object Drawing.Rectangle 0, ($i * 160), $Width, 160), (New-Object Drawing.Rectangle 0, 0, $Width, 160), [Drawing.GraphicsUnit]::Pixel); $g.DrawString($f.Name, (New-Object Drawing.Font 'Segoe UI', 10), [Drawing.Brushes]::Yellow, $Width - 200, ($i * 160 + 130)); $b.Dispose(); $i++ }
$out.Save("$Dir\strip.png")
