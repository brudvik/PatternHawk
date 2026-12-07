# Draws the PatternHawk mark (amber hawk on dark rounded square) and writes a multi-size .ico and a 256 px .png.
# Windows only (System.Drawing). Run once; the results are committed under src/PatternHawk.Desktop/Assets.
param([string]$OutDir = (Join-Path $PSScriptRoot '..\..\src\PatternHawk.Desktop\Assets'))
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $r = [single]($s * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [single]($s - 1)
    $path.AddArc(0, 0, $r, $r, 180, 90); $path.AddArc($d - $r, 0, $r, $r, 270, 90)
    $path.AddArc($d - $r, $d - $r, $r, $r, 0, 90); $path.AddArc(0, $d - $r, $r, $r, 90, 90); $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 14, 18, 25))), $path)
    $k = $s / 28.0
    $pts = @(@(3,9),@(14,4),@(25,9),@(19,12),@(14,24),@(9,12)) | ForEach-Object { New-Object System.Drawing.PointF ([single](($_[0]) * $k * 0.8 + $s * 0.1)), ([single](($_[1]) * $k * 0.8 + $s * 0.1)) }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 242, 169, 59)), ([single][Math]::Max(1.2, $s / 14.0))
    $pen.LineJoin = 'Round'
    $g.FillPolygon((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(60, 242, 169, 59))), $pts)
    $g.DrawPolygon($pen, $pts)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $bmp.Save((Join-Path $OutDir 'patternhawk.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $pngs += ,@($s, $ms.ToArray())
}
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $sz = $p[0]; $len = $p[1].Length
    $w.Write([byte]($(if ($sz -ge 256) {0} else {$sz}))); $w.Write([byte]($(if ($sz -ge 256) {0} else {$sz})))
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$len); $w.Write([uint32]$offset); $offset += $len
}
foreach ($p in $pngs) { $w.Write($p[1]) }
[IO.File]::WriteAllBytes((Join-Path $OutDir 'patternhawk.ico'), $out.ToArray())
Write-Host "Wrote icon to $OutDir"
