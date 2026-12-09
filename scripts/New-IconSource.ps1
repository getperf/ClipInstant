# Rasterize the repository-owned SVG with Windows Presentation Foundation.
# Supports the path, rounded rectangle and circle elements used by Source.svg.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
$assetDirectory = Join-Path $PSScriptRoot '../src/ClipInstant/Resources/AppIcon'
[xml]$svg = Get-Content (Join-Path $assetDirectory 'Source.svg') -Raw
$visual = [Windows.Media.DrawingVisual]::new()
$context = $visual.RenderOpen()
try {
    foreach ($shape in $svg.DocumentElement.ChildNodes) {
        $brush = [Windows.Media.BrushConverter]::new().ConvertFromString($shape.fill)
        switch ($shape.LocalName) {
            'path' {
                $geometry = [Windows.Media.Geometry]::Parse($shape.d)
                $context.DrawGeometry($brush, $null, $geometry)
            }
            'rect' {
                $rectangle = [Windows.Rect]::new([double]$shape.x,[double]$shape.y,[double]$shape.width,[double]$shape.height)
                $context.DrawRoundedRectangle($brush,$null,$rectangle,[double]$shape.rx,[double]$shape.rx)
            }
            'circle' {
                $center = [Windows.Point]::new([double]$shape.cx,[double]$shape.cy)
                $context.DrawEllipse($brush,$null,$center,[double]$shape.r,[double]$shape.r)
            }
            default { throw "Unsupported SVG element: $($shape.LocalName)" }
        }
    }
}
finally { $context.Close() }
$bitmap = [Windows.Media.Imaging.RenderTargetBitmap]::new(1024,1024,96,96,[Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($visual)
$encoder = [Windows.Media.Imaging.PngBitmapEncoder]::new()
$encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$stream = [IO.File]::Create((Join-Path $assetDirectory 'Source.png'))
try { $encoder.Save($stream) } finally { $stream.Dispose() }
