# Generates assets\FanControl.ico (16-256 px, PNG entries) and assets\icon-preview.png.
# The app icon is the same sickle-blade fan glyph as the tray icon (Tray.MakeIcon), in the Silent colour.
# Run:  powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1
param([string]$OutDir = (Join-Path $PSScriptRoot '..\assets'))

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function C([int]$a, [string]$hex) {
    $v = [Convert]::ToInt32($hex.TrimStart('#'), 16)
    [System.Drawing.Color]::FromArgb($a, ($v -shr 16) -band 255, ($v -shr 8) -band 255, $v -band 255)
}

$Glyph = C 255 '84C1A9'   # tray colour of the Silent mode
$Hub   = C 255 '141416'

function Draw-Icon([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    # identical geometry to Tray.MakeIcon: 256-unit blade space, radius ~80, fitted to the bitmap
    $g.TranslateTransform($size / 2.0, $size / 2.0)
    $g.ScaleTransform($size / 2.0 / 84, $size / 2.0 / 84)

    $blade = New-Object System.Drawing.Drawing2D.GraphicsPath
    $blade.AddBezier( -8, -17,  -16, -48,   8, -76,   42, -68)
    $blade.AddBezier( 42, -68,   52, -65,  58, -56,   53, -49)
    $blade.AddBezier( 53, -49,   30, -54,  18, -34,   14, -12)
    $blade.CloseFigure()

    # faint dark edge so the light glyph still reads on white Explorer backgrounds (not at tray sizes)
    if ($size -ge 32) {
        $edge = New-Object System.Drawing.Pen((C 70 '141416'), 3)
        $edge.LineJoin = 'Round'
        for ($i = 0; $i -lt 5; $i++) { $s = $g.Save(); $g.RotateTransform($i * 72); $g.DrawPath($edge, $blade); $g.Restore($s) }
    }
    $fill = New-Object System.Drawing.SolidBrush($Glyph)
    for ($i = 0; $i -lt 5; $i++) { $s = $g.Save(); $g.RotateTransform($i * 72); $g.FillPath($fill, $blade); $g.Restore($s) }
    $g.FillEllipse((New-Object System.Drawing.SolidBrush($Hub)), -24, -24, 48, 48)
    $g.DrawEllipse((New-Object System.Drawing.Pen($Glyph, 12)), -17, -17, 34, 34)
    $g.Dispose()
    $bmp
}
New-Item -ItemType Directory -Force $OutDir | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $b = Draw-Icon $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , @($s, $ms.ToArray())
    $b.Dispose()
}

# --- write .ico (PNG-compressed entries) ---
$icoPath = Join-Path $OutDir 'FanControl.ico'
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($e in $pngs) {
    $s = $e[0]; $data = $e[1]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$data.Length); $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($e in $pngs) { $bw.Write([byte[]]$e[1]) }
$bw.Dispose()

# --- preview: every size on dark and light, plus a 2x blow-up of the 16/32 px ---
$W = 1000; $H = 276
$pv = New-Object System.Drawing.Bitmap($W, (2 * $H))
$g = [System.Drawing.Graphics]::FromImage($pv)
$g.InterpolationMode = 'NearestNeighbor'
$g.PixelOffsetMode = 'Half'
$g.FillRectangle((New-Object System.Drawing.SolidBrush((C 255 '202024'))), 0, 0, $W, $H)
$g.FillRectangle((New-Object System.Drawing.SolidBrush((C 255 'EDEDED'))), 0, $H, $W, $H)
$imgs = @{}
foreach ($e in $pngs) { $imgs[$e[0]] = [System.Drawing.Image]::FromStream((New-Object System.IO.MemoryStream(, $e[1]))) }
foreach ($row in 0, 1) {
    $y0 = 10 + $row * $H
    $x = 10
    foreach ($s in 256, 128, 64, 48, 32, 24, 16) { $g.DrawImage($imgs[$s], $x, $y0, $s, $s); $x += $s + 12 }
    $g.DrawImage($imgs[32], $x, $y0, 128, 128); $x += 140   # 4x zoom of 32 px
    $g.DrawImage($imgs[16], $x, $y0, 128, 128)              # 8x zoom of 16 px
}
$g.Dispose()
$pv.Save((Join-Path $OutDir 'icon-preview.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$pv.Dispose()
Write-Output "wrote $icoPath ($((Get-Item $icoPath).Length) bytes)"

