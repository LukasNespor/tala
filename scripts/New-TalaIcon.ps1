<#
Generates src\Tala.App\Assets\tala.ico: a blue (#005FB8) rounded square with a white microphone,
the logo of the UI redesign. The glyph is the 24-unit stroke microphone of the design, scaled per size:
small sizes get a larger glyph, a thicker stroke and a filled capsule so they stay readable at 16 px.
#>
param(
    [string]$OutFile = (Join-Path $PSScriptRoot "..\src\Tala.App\Assets\tala.ico")
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$background = [System.Drawing.Color]::FromArgb(255, 0, 95, 184)
$foreground = [System.Drawing.Color]::White

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square over the whole area, corner radius 9/32 of the size as in the design.
    $r = [Math]::Max(2.0, $size * 9 / 32.0)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $w = $size
    $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
    $path.AddArc($w - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
    $path.AddArc($w - 2 * $r, $w - 2 * $r, 2 * $r, 2 * $r, 0, 90)
    $path.AddArc(0, $w - 2 * $r, 2 * $r, 2 * $r, 90, 90)
    $path.CloseFigure()
    $brush = New-Object System.Drawing.SolidBrush($background)
    $g.FillPath($brush, $path)

    # Microphone in a 24-unit box: capsule x 9..15, y 2..14; arc centred at (12, 10), radius 7; stem 17..22.
    $glyph = if ($size -le 24) { 0.72 } elseif ($size -le 48) { 0.62 } else { 0.5625 }
    $stroke = if ($size -le 24) { 2.6 } elseif ($size -le 48) { 2.3 } else { 2.0 }
    $u = $size * $glyph / 24.0
    $o = ($size - $size * $glyph) / 2.0

    $pen = New-Object System.Drawing.Pen($foreground, [single]($stroke * $u))
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $fg = New-Object System.Drawing.SolidBrush($foreground)

    $capsule = New-Object System.Drawing.Drawing2D.GraphicsPath
    $capsule.AddArc([single]($o + 9 * $u), [single]($o + 2 * $u), [single](6 * $u), [single](6 * $u), 180, 180)
    $capsule.AddArc([single]($o + 9 * $u), [single]($o + 8 * $u), [single](6 * $u), [single](6 * $u), 0, 180)
    $capsule.CloseFigure()
    if ($size -le 24) { $g.FillPath($fg, $capsule) }
    $g.DrawPath($pen, $capsule)

    # GDI+ angles run clockwise, so 0 to 180 degrees is the lower half of the circle.
    $g.DrawArc($pen, [single]($o + 5 * $u), [single]($o + 3 * $u), [single](14 * $u), [single](14 * $u), 0, 180)
    $g.DrawLine($pen, [single]($o + 12 * $u), [single]($o + 17 * $u), [single]($o + 12 * $u), [single]($o + 22 * $u))

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose(); $brush.Dispose(); $fg.Dispose(); $pen.Dispose(); $path.Dispose(); $capsule.Dispose()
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
