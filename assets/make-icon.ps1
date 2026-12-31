# Generates assets\app.ico (a folder with a paper plane). Run: pwsh -File assets\make-icon.ps1
param(
    [string]$Out = (Join-Path $PSScriptRoot 'app.ico'),
    [string]$Preview
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-FolderPath {
    # Same outline as BuildLogo in MainWindow.xaml.cs, in a 48 x 42 box.
    $p = [Drawing.Drawing2D.GraphicsPath]::new()
    $p.AddArc(0, 3, 10, 10, 180, 90)     # top left
    $p.AddLine(5, 3, 17, 3)
    $p.AddBezier(17, 3, 18.2, 3, 19.2, 3.4, 19.9, 4.2)
    $p.AddLine(19.9, 4.2, 23.5, 8)
    $p.AddArc(38, 8, 10, 10, 270, 90)    # top right
    $p.AddArc(38, 29, 10, 10, 0, 90)     # bottom right
    $p.AddArc(0, 29, 10, 10, 90, 90)     # bottom left
    $p.CloseFigure()
    $p
}

function Get-Points([double[]]$xy) {
    [Drawing.PointF[]]@(for ($i = 0; $i -lt $xy.Count; $i += 2) { [Drawing.PointF]::new($xy[$i], $xy[$i + 1]) })
}

function New-IconPng([int]$size) {
    $bmp = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'

    # Fill the width; the folder is 48 x 36 (y from 3 to 39), so center it vertically.
    $scale = $size / 48.0
    $g.TranslateTransform(0, ($size - 36 * $scale) / 2 - 3 * $scale)
    $g.ScaleTransform($scale, $scale)

    $folder = New-FolderPath
    $fill = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.PointF]::new(0, 3), [Drawing.PointF]::new(0, 39),
        [Drawing.Color]::FromArgb(255, 64, 156, 255), [Drawing.Color]::FromArgb(255, 20, 104, 214))
    $g.FillPath($fill, $folder)

    # Own origami-style plane: two wings and a shaded fold. Larger on small sizes to stay readable.
    $k = if ($size -le 24) { 1.2 } else { 1.0 }
    $state = $g.Save()
    $g.TranslateTransform(24, 23); $g.ScaleTransform($k, $k); $g.TranslateTransform(-24, -23)
    $g.FillPolygon([Drawing.Brushes]::White, (Get-Points @(36, 12, 10, 21, 20, 25)))
    $g.FillPolygon([Drawing.Brushes]::White, (Get-Points @(36, 12, 23, 27, 30, 34)))
    $shade = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(255, 196, 222, 255))
    $g.FillPolygon($shade, (Get-Points @(36, 12, 20, 25, 23, 27)))
    $g.FillPolygon($shade, (Get-Points @(20, 25, 23, 27, 21, 32)))
    $g.Restore($state)

    $ms = [IO.MemoryStream]::new()
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $shade.Dispose(); $fill.Dispose(); $folder.Dispose(); $g.Dispose(); $bmp.Dispose()
    , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 48, 64, 256
$images = @{}
foreach ($s in $sizes) { $images[$s] = New-IconPng $s }

# ICO container with PNG entries.
$stream = [IO.MemoryStream]::new()
$w = [IO.BinaryWriter]::new($stream)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($s in $sizes) {
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$s].Length); $w.Write([uint32]$offset)
    $offset += $images[$s].Length
}
foreach ($s in $sizes) { $w.Write([byte[]]$images[$s]) }
$w.Flush()
[IO.File]::WriteAllBytes($Out, $stream.ToArray())

if ($Preview) {
    # Every size on a light and a dark taskbar color; small ones are also magnified.
    $sheet = [Drawing.Bitmap]::new(760, 600)
    $g = [Drawing.Graphics]::FromImage($sheet)
    $row = 0
    foreach ($bg in [Drawing.Color]::FromArgb(243, 243, 243), [Drawing.Color]::FromArgb(32, 32, 32)) {
        $brush = [Drawing.SolidBrush]::new($bg)
        $g.FillRectangle($brush, 0, $row * 300, 760, 300)
        $x = 10
        foreach ($s in $sizes) {
            $img = [Drawing.Image]::FromStream([IO.MemoryStream]::new($images[$s]))
            if ($s -le 64) { $g.DrawImage($img, $x, $row * 300 + 20, $s, $s); $x += $s + 20 }
            else { $g.DrawImage($img, 480, $row * 300 + 20, 256, 256) }
            $img.Dispose()
        }
        $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
        $x = 10
        foreach ($s in 16, 24, 32) {
            $img = [Drawing.Image]::FromStream([IO.MemoryStream]::new($images[$s]))
            $g.DrawImage($img, $x, $row * 300 + 130, $s * 5, $s * 5); $x += $s * 5 + 20
            $img.Dispose()
        }
        $g.InterpolationMode = 'Bilinear'
        $brush.Dispose(); $row++
    }
    $sheet.Save($Preview); $g.Dispose(); $sheet.Dispose()
}
