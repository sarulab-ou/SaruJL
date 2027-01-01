using namespace System.Drawing
using namespace System.Drawing.Drawing2D
using namespace System.IO

#requires -Version 7.0
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $root 'src/SaruJL/SaruJL.ico'

function New-LogIconFrame([int]$size) {
    # Curly braces around three lines of text, drawn on a 32-unit grid.
    $image = [Bitmap]::new($size, $size)
    $graphics = [Graphics]::FromImage($image)
    $tile = [GraphicsPath]::new()
    $fill = [LinearGradientBrush]::new([Point]::new(4,0), [Point]::new(25,32),
        [Color]::FromArgb(26,110,207), [Color]::FromArgb(35,40,126))
    $brace = [Pen]::new([Color]::White, 2.6)
    $line = [Pen]::new([Color]::FromArgb(114,242,227), 2.4)
    $stream = [MemoryStream]::new()
    try {
        $graphics.SmoothingMode = [SmoothingMode]::AntiAlias
        $graphics.PixelOffsetMode = [PixelOffsetMode]::Half
        $graphics.ScaleTransform(($size / 32), ($size / 32))
        $tile.AddArc(0,0,12,12,180,90)
        $tile.AddArc(20,0,12,12,270,90)
        $tile.AddArc(20,20,12,12,0,90)
        $tile.AddArc(0,20,12,12,90,90)
        $tile.CloseFigure()
        $graphics.FillPath($fill, $tile)
        $brace.StartCap = $brace.EndCap = [LineCap]::Round
        $line.StartCap = $line.EndCap = [LineCap]::Round
        $graphics.DrawLine($line, 13,11,19,11)
        $graphics.DrawLine($line, 13,16,19,16)
        $graphics.DrawLine($line, 13,21,17,21)
        foreach ($side in 0,1) {
            $graphics.DrawBezier($brace,10,7,5,7,10,16,5,16)
            $graphics.DrawBezier($brace,5,16,10,16,5,25,10,25)
            $graphics.TranslateTransform(32,0)
            $graphics.ScaleTransform(-1,1)
        }
        $image.Save($stream, [Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    } finally {
        foreach ($resource in $stream,$brace,$line,$tile,$fill,$graphics,$image) { $resource.Dispose() }
    }
}

$sizes = 16,20,24,32,40,48,64,128,256
$icon = [MemoryStream]::new()
$writer = [BinaryWriter]::new($icon)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    $frames = foreach ($size in $sizes) {
        $png = New-LogIconFrame $size
        $writer.Write([byte]($size % 256))
        $writer.Write([byte]($size % 256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$png.Length)
        $writer.Write([uint32]$offset)
        $offset += $png.Length
        ,$png
    }
    foreach ($frame in $frames) { $writer.Write($frame) }
    [File]::WriteAllBytes($target, $icon.ToArray())
} finally { $writer.Dispose() }
