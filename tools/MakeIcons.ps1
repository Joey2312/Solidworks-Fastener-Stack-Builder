# MakeIcons.ps1
# Draws the Task Pane tab icons (PNG, 20/32/40/64/96/128 px) with System.Drawing.
# Each size is drawn directly at its own resolution so the strokes stay sharp on high-DPI screens.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\MakeIcons.ps1 [-OutDir <folder>]
param(
    [string]$OutDir = (Join-Path $PSScriptRoot '..\icons')
)

Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$sizes = 20, 32, 40, 64, 96, 128

function New-RoundedRectPath([System.Drawing.RectangleF]$r, [float]$radius) {
    $d = $radius * 2
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($r.X, $r.Y, $d, $d, 180, 90)
    $path.AddArc($r.Right - $d, $r.Y, $d, $d, 270, 90)
    $path.AddArc($r.Right - $d, $r.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($r.X, $r.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # Background: rounded blue tile.
    $inset = [Math]::Max(0.5, $s * 0.04)
    $tile = New-Object System.Drawing.RectangleF $inset, $inset, ($s - 2 * $inset), ($s - 2 * $inset)
    $path = New-RoundedRectPath $tile ([Math]::Max(1.5, $s * 0.18))
    $blue = [System.Drawing.Color]::FromArgb(255, 30, 94, 184)
    $brush = New-Object System.Drawing.SolidBrush $blue
    $g.FillPath($brush, $path)

    $white = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)
    $wb = New-Object System.Drawing.SolidBrush $white
    $lightPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 170, 200, 245)), ([Math]::Max(1, $s / 32))

    # Stack glyph: two plates (rectangles) with a bolt shank through them and a hex head on top.
    $cx = $s / 2
    $plateW = $s * 0.56
    $plateH = $s * 0.14
    $plate1Y = $s * 0.44
    $plate2Y = $s * 0.62
    $g.FillRectangle($wb, $cx - $plateW / 2, $plate1Y, $plateW, $plateH)
    $g.FillRectangle($wb, $cx - $plateW / 2, $plate2Y, $plateW, $plateH)

    $shankW = [Math]::Max(1, $s * 0.09)
    $g.FillRectangle($wb, $cx - $shankW / 2, $s * 0.22, $shankW, $s * 0.58)

    $headW = $s * 0.36
    $headH = $s * 0.16
    $headY = $s * 0.18
    $g.FillRectangle($wb, $cx - $headW / 2, $headY, $headW, $headH)
    $g.DrawRectangle($lightPen, $cx - $headW / 2, $headY, $headW, $headH)

    $file = Join-Path $OutDir ("fsb_{0}.png" -f $s)
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose(); $path.Dispose(); $brush.Dispose(); $wb.Dispose(); $lightPen.Dispose()
    Write-Output ("wrote {0} ({1} px)" -f $file, $s)
}
