# Draw the same five-bar mark as the live window using Windows' built-in drawing APIs.
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$navy = [Drawing.ColorTranslator]::FromHtml('#122F3F')
$mint = [Drawing.ColorTranslator]::FromHtml('#71E6C7')

function Draw-DeskMark([Drawing.Graphics]$Canvas, [float]$X, [float]$Y, [float]$Size) {
    $Canvas.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $stroke = [Drawing.Pen]::new($mint, $Size * 0.075)
    $stroke.StartCap = $stroke.EndCap = [Drawing.Drawing2D.LineCap]::Round
    $heights = @(0.16, 0.44, 0.70, 0.36, 0.12)
    try {
        for ($i = 0; $i -lt 5; $i++) {
            $cx = $X + $Size * (0.18 + 0.16 * $i)
            $cy = $Y + $Size / 2
            $dy = $Size * $heights[$i] / 2
            $Canvas.DrawLine($stroke, [float]$cx, [float]($cy - $dy), [float]$cx, [float]($cy + $dy))
        }
    } finally { $stroke.Dispose() }
}

# An ICO directory followed by one transparent PNG per Windows scale.
$sizes = @(16, 24, 32, 48, 64, 128, 256)
$writer = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $Output 'DeskHaptics.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Length)
    $offset = 6 + 16 * $sizes.Length
    $blocks = foreach ($size in $sizes) {
        $bitmap = [Drawing.Bitmap]::new($size, $size)
        $canvas = [Drawing.Graphics]::FromImage($bitmap)
        $stream = [IO.MemoryStream]::new()
        $path = [Drawing.Drawing2D.GraphicsPath]::new()
        $brush = [Drawing.SolidBrush]::new($navy)
        try {
            $canvas.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $d = [int]($size * 0.43)
            $path.AddArc(0, 0, $d, $d, 180, 90)
            $path.AddArc(($size - $d), 0, $d, $d, 270, 90)
            $path.AddArc(($size - $d), ($size - $d), $d, $d, 0, 90)
            $path.AddArc(0, ($size - $d), $d, $d, 90, 90)
            $path.CloseFigure()
            $canvas.FillPath($brush, $path)
            Draw-DeskMark $canvas 0 0 $size
            $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
            $writer.Write([byte]($size % 256))
            $writer.Write([byte]($size % 256))
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$stream.Length)
            $writer.Write([uint32]$offset)
            $offset += $stream.Length
            ,$stream.ToArray()
        } finally {
            $brush.Dispose()
            $path.Dispose()
            $stream.Dispose()
            $canvas.Dispose()
            $bitmap.Dispose()
        }
    }
    foreach ($bytes in $blocks) { $writer.Write([byte[]]$bytes) }
} finally { $writer.Dispose() }

foreach ($height in 58, 312) {
    $bitmap = [Drawing.Bitmap]::new(493, $height, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $canvas = [Drawing.Graphics]::FromImage($bitmap)
    $brush = [Drawing.SolidBrush]::new($navy)
    try {
        $canvas.Clear([Drawing.Color]::White)
        if ($height -eq 58) {
            $canvas.FillRectangle($brush, 435, 0, 58, 58)
            Draw-DeskMark $canvas 442 7 44
            $name = 'Banner.bmp'
        } else {
            $canvas.FillRectangle($brush, 0, 0, 164, 312)
            Draw-DeskMark $canvas 31 105 102
            $name = 'Dialog.bmp'
        }
        $bitmap.Save((Join-Path $Output $name), [Drawing.Imaging.ImageFormat]::Bmp)
    } finally {
        $brush.Dispose()
        $canvas.Dispose()
        $bitmap.Dispose()
    }
}
