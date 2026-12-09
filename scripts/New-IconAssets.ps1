# Format conversion only: preserve the approved artwork, including its alpha and padding.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assetDirectory = Join-Path $PSScriptRoot '../src/ClipInstant/Resources/AppIcon'
$source = [Drawing.Bitmap]::new((Join-Path $assetDirectory 'Source.png'))
function New-IconPng([int]$size) {
    $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $stream = [IO.MemoryStream]::new()
    try {
        $graphics.Clear([Drawing.Color]::Transparent)
        $graphics.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
        $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.DrawImage($source, [Drawing.Rectangle]::new(0, 0, $size, $size))
        $bitmap.Save($stream, [Drawing.Imaging.ImageFormat]::Png)
        return ,$stream.ToArray()
    }
    finally { $graphics.Dispose(); $bitmap.Dispose(); $stream.Dispose() }
}
try {
    $sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
    $frames = @($sizes | ForEach-Object { New-IconPng $_ })
    $icoStream = [IO.MemoryStream]::new()
    $writer = [IO.BinaryWriter]::new($icoStream)
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
        $offset = 6 + 16 * $sizes.Count
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $dimension = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0)
            $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$frames[$i].Length); $writer.Write([uint32]$offset)
            $offset += $frames[$i].Length
        }
        foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
        $writer.Flush()
        [IO.File]::WriteAllBytes((Join-Path $assetDirectory 'ClipInstant.ico'), $icoStream.ToArray())
    }
    finally { $writer.Dispose(); $icoStream.Dispose() }
    foreach ($entry in @(@('Square44x44Logo.png',44), @('Square150x150Logo.png',150), @('StoreLogo.png',50))) {
        [IO.File]::WriteAllBytes((Join-Path $assetDirectory $entry[0]), (New-IconPng $entry[1]))
        foreach ($scale in @(100, 125, 150, 200, 400)) {
            $name = [IO.Path]::GetFileNameWithoutExtension($entry[0])
            $scaledSize = [int][Math]::Ceiling($entry[1] * $scale / 100)
            [IO.File]::WriteAllBytes((Join-Path $assetDirectory "$name.scale-$scale.png"), (New-IconPng $scaledSize))
        }
    }
    foreach ($size in @(16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256)) {
        $png = New-IconPng $size
        foreach ($suffix in @('', '_altform-unplated', '_altform-lightunplated')) {
            [IO.File]::WriteAllBytes((Join-Path $assetDirectory "Square44x44Logo.targetsize-$size$suffix.png"), $png)
        }
    }
}
finally { $source.Dispose() }
