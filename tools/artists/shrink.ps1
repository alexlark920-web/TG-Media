# Cuts the downloaded photos to squares of 144 pixels: <work>\img -> <work>\small. Done ones are skipped.
param([Parameter(Mandatory)][string]$Work)
Add-Type -AssemblyName System.Drawing
$side = 144
New-Item -ItemType Directory -Force "$Work\small" | Out-Null
$jpeg = [Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
$quality = [Drawing.Imaging.EncoderParameters]::new(1)
$quality.Param[0] = [Drawing.Imaging.EncoderParameter]::new([Drawing.Imaging.Encoder]::Quality, [long]80)
$bad = 0
foreach ($file in Get-ChildItem "$Work\img" -File) {
    $target = "$Work\small\$($file.Name).jpg"
    if (Test-Path $target) { continue }
    try {
        $photo = [Drawing.Image]::FromFile($file.FullName)
        $cut = [Math]::Min($photo.Width, $photo.Height)
        # Faces are in the upper part of a portrait and in the middle of a group.
        $top = ($photo.Height - $cut) * 0.15
        $square = [Drawing.Bitmap]::new($side, $side, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $paint = [Drawing.Graphics]::FromImage($square)
        $paint.Clear([Drawing.Color]::White)
        $paint.InterpolationMode = 'HighQualityBicubic'
        $paint.PixelOffsetMode = 'HighQuality'
        $paint.DrawImage($photo, [Drawing.RectangleF]::new(0, 0, $side, $side), [Drawing.RectangleF]::new(($photo.Width - $cut) / 2, $top, $cut, $cut), 'Pixel')
        $square.Save($target, $jpeg, $quality)
        $paint.Dispose(); $square.Dispose(); $photo.Dispose()
    }
    catch { $bad++; "$($file.Name): $($_.Exception.Message)" }
}
"$((Get-ChildItem "$Work\small").Count) small photos, $bad failed"
