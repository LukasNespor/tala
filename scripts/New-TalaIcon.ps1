<#
Generates src\Tala.App\Assets\tala.ico: a dark grey rounded square with a light "T",
the same design as the tray icon of the original Python version (ui.py, _make_tray_image).
Each size is drawn separately and the "T" is aligned to whole pixels so it stays sharp even at 16 px.
#>
param(
    [string]$OutFile = (Join-Path $PSScriptRoot "..\src\Tala.App\Assets\tala.ico")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

# Geometry from the Python version on a 64 px grid.
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$background = [System.Drawing.Color]::FromArgb(255, 45, 45, 45)
$foreground = [System.Drawing.Color]::FromArgb(255, 220, 220, 220)

function New-IconPng([int]$size) {
    $scale = $size / 64.0
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square over the whole area.
    $r = [Math]::Max(2.0, 12 * $scale)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $w = $size
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($w - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($w - 2 * $r, $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc(0, $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.SolidBrush($background)
    $g.FillPath($brush, $path)

    # "T": horizontal bar and vertical stem, pixel aligned and symmetric.
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::None
    $pad = [Math]::Max(3, [int][Math]::Round(14 * $scale))
    $thick = [Math]::Max(2, [int][Math]::Round(9 * $scale))
    if (($size - $thick) % 2 -ne 0) { $thick++ }  # stem exactly in the middle
    $mid = ($size - $thick) / 2
    $fg = New-Object System.Drawing.SolidBrush($foreground)
    $g.FillRectangle($fg, $pad, $pad, $size - 2 * $pad, $thick)
    $g.FillRectangle($fg, $mid, $pad, $thick, $size - 2 * $pad)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose(); $brush.Dispose(); $fg.Dispose(); $path.Dispose()
    return , $ms.ToArray()
}

$images = foreach ($s in $sizes) { , (New-IconPng $s) }

# ICO: header, directory and data (PNG inside ICO is supported since Windows Vista).
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($out)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $data = $images[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length); $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($data in $images) { $bw.Write($data) }
$bw.Flush()

New-Item -ItemType Directory -Force -Path (Split-Path $OutFile) | Out-Null
[System.IO.File]::WriteAllBytes($OutFile, $out.ToArray())
Write-Host "Written: $((Resolve-Path $OutFile).Path) ($($sizes -join ', ') px)"
