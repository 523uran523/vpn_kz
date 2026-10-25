param([string]$OutputDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$canvas = New-Object System.Drawing.Bitmap 1024,1024
$graphics = [System.Drawing.Graphics]::FromImage($canvas)
$graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$graphics.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
$graphics.Clear([System.Drawing.Color]::Transparent)
$shape = New-Object System.Drawing.Drawing2D.GraphicsPath
$x = 32; $y = 32; $side = 960; $diameter = 410
$shape.AddArc($x,$y,$diameter,$diameter,180,90)
$shape.AddArc(($x+$side-$diameter),$y,$diameter,$diameter,270,90)
$shape.AddArc(($x+$side-$diameter),($y+$side-$diameter),$diameter,$diameter,0,90)
$shape.AddArc($x,($y+$side-$diameter),$diameter,$diameter,90,90)
$shape.CloseFigure()
$bounds = New-Object System.Drawing.Rectangle 32,32,960,960
$gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush $bounds,([System.Drawing.ColorTranslator]::FromHtml('#59B7FF')),([System.Drawing.ColorTranslator]::FromHtml('#1562E7')),70
$graphics.FillPath($gradient,$shape)
$highlight = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(65,255,255,255)),3
$graphics.DrawPath($highlight,$shape)
$font = New-Object System.Drawing.Font 'Segoe UI Semibold',425,([System.Drawing.FontStyle]::Regular),([System.Drawing.GraphicsUnit]::Pixel)
$format = [System.Drawing.StringFormat]::GenericTypographic.Clone()
$format.Alignment = [System.Drawing.StringAlignment]::Center
$format.LineAlignment = [System.Drawing.StringAlignment]::Center
$textBox = New-Object System.Drawing.RectangleF 0,0,1000,1024
$graphics.DrawString('KZ',$font,[System.Drawing.Brushes]::White,$textBox,$format)
$graphics.Dispose()
$frames = @()
foreach ($size in @(16,24,32,48,64,128,256)) {
    $frame = New-Object System.Drawing.Bitmap $size,$size
    $painter = [System.Drawing.Graphics]::FromImage($frame)
    $painter.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $painter.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $painter.DrawImage($canvas,0,0,$size,$size)
    $painter.Dispose()
    $stream = New-Object System.IO.MemoryStream
    $frame.Save($stream,[System.Drawing.Imaging.ImageFormat]::Png)
    $frames += [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
    if ($size -eq 256) { $frame.Save((Join-Path $OutputDirectory 'kz-app-icon.png'),[System.Drawing.Imaging.ImageFormat]::Png) }
    $stream.Dispose()
    $frame.Dispose()
}
$iconStream = [System.IO.File]::Create((Join-Path $OutputDirectory 'kz-app-icon.ico'))
$writer = New-Object System.IO.BinaryWriter $iconStream
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$frames.Count)
$offset = 6 + 16*$frames.Count
foreach ($frame in $frames) {
    $dimension = if ($frame.Size -eq 256) { 0 } else { $frame.Size }
    $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
    $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$frame.Bytes.Length); $writer.Write([uint32]$offset)
    $offset += $frame.Bytes.Length
}
foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
$writer.Dispose(); $iconStream.Dispose()
$canvas.Dispose(); $font.Dispose(); $format.Dispose(); $highlight.Dispose(); $gradient.Dispose(); $shape.Dispose()
'Created PNG and ICO (16–256 px).'
