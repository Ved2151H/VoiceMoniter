# Generates SoundGuard/Assets/Icons/soundguard.ico and soundguard.png from vector drawing code.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'SoundGuard\Assets\Icons'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [double]$size / 256.0

    # Rounded square background with accent border.
    $pad = 8.0 * $s
    $r = 54.0 * $s
    $d = 2.0 * $r
    $w = $size - 2.0 * $pad
    $h = $size - 2.0 * $pad
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc([float]$pad, [float]$pad, [float]$d, [float]$d, 180, 90)
    $path.AddArc([float]($pad + $w - $d), [float]$pad, [float]$d, [float]$d, 270, 90)
    $path.AddArc([float]($pad + $w - $d), [float]($pad + $h - $d), [float]$d, [float]$d, 0, 90)
    $path.AddArc([float]$pad, [float]($pad + $h - $d), [float]$d, [float]$d, 90, 90)
    $path.CloseFigure()

    $rect = New-Object System.Drawing.RectangleF([float]$pad, [float]$pad, [float]$w, [float]$h)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 22, 23, 26),
        [System.Drawing.Color]::FromArgb(255, 5, 5, 6),
        90)
    $g.FillPath($bg, $path)
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 185, 190, 201), [float](8.0 * $s))
    $borderPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.DrawPath($borderPen, $path)

    # Microphone capsule.
    $cx = 128.0 * $s
    $capW = 60.0 * $s
    $capH = 96.0 * $s
    $capX = $cx - $capW / 2.0
    $capY = 46.0 * $s
    $capR = 30.0 * $s
    $capD = 2.0 * $capR
    $cap = New-Object System.Drawing.Drawing2D.GraphicsPath
    $cap.AddArc([float]$capX, [float]$capY, [float]$capD, [float]$capD, 180, 180)
    $cap.AddArc([float]$capX, [float]($capY + $capH - $capD), [float]$capD, [float]$capD, 0, 180)
    $cap.CloseFigure()
    $capRect = New-Object System.Drawing.RectangleF([float]$capX, [float]$capY, [float]$capW, [float]$capH)
    $capBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $capRect,
        [System.Drawing.Color]::FromArgb(255, 232, 234, 238),
        [System.Drawing.Color]::FromArgb(255, 185, 190, 201),
        90)
    $g.FillPath($capBrush, $cap)

    # Cradle arc, stem and base.
    $micPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 185, 190, 201), [float](16.0 * $s))
    $micPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $micPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $arcX = 64.0 * $s
    $arcY = 84.0 * $s
    $arcW = 128.0 * $s
    $arcH = 98.0 * $s
    $g.DrawArc($micPen, [float]$arcX, [float]$arcY, [float]$arcW, [float]$arcH, 0, 180)

    $stemX = 128.0 * $s
    $g.DrawLine($micPen, [float]$stemX, [float](182.0 * $s), [float]$stemX, [float](204.0 * $s))
    $g.DrawLine($micPen, [float](96.0 * $s), [float](206.0 * $s), [float](160.0 * $s), [float](206.0 * $s))

    $g.Dispose()
    return $bmp
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$pngBytes = @()
$sizeList = @()

foreach ($sz in $sizes) {
    $bmp = New-IconBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose()
    if ($sz -eq 256) {
        [System.IO.File]::WriteAllBytes((Join-Path $outDir 'soundguard.png'), $bytes)
    }
    $bmp.Dispose()
    $pngBytes += , $bytes
    $sizeList += $sz
}

# ICO container with PNG-compressed entries (supported since Windows Vista).
$icoPath = Join-Path $outDir 'soundguard.ico'
$fs = New-Object System.IO.FileStream($icoPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $b = $pngBytes[$i]
    if ($sz -ge 256) { $bw.Write([byte]0) } else { $bw.Write([byte]$sz) }
    if ($sz -ge 256) { $bw.Write([byte]0) } else { $bw.Write([byte]$sz) }
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$b.Length)
    $bw.Write([UInt32]$offset)
    $offset += $b.Length
}
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bw.Write($pngBytes[$i])
}
$bw.Flush()
$bw.Dispose()
$fs.Dispose()

Write-Host "Wrote $icoPath and soundguard.png"
