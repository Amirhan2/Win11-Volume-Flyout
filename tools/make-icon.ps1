# Generates src/VolumeFlyout/Assets/tray.ico — multi-size, PNG-compressed ICO.
# Run: powershell -ExecutionPolicy Bypass -File tools/make-icon.ps1
Add-Type -AssemblyName System.Drawing

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$outPath = Join-Path $PSScriptRoot '..\src\VolumeFlyout\Assets\tray.ico'
$outDir = Split-Path $outPath -Parent
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # rounded square
    $r = [Math]::Max(2, [int][Math]::Round($s * 0.22))
    $d = 2 * $r
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($s - $d, 0, $d, $d, 270, 90)
    $path.AddArc($s - $d, $s - $d, $d, $d, 0, 90)
    $path.AddArc(0, $s - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $brush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(0, 0)),
        (New-Object System.Drawing.Point($s, $s)),
        [System.Drawing.Color]::FromArgb(255, 79, 140, 255),
        [System.Drawing.Color]::FromArgb(255, 128, 88, 255))
    $g.FillPath($brush, $path)
    $brush.Dispose()
    $path.Dispose()

    # speaker body + cone
    $white = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)
    $pts = @(
        (New-Object System.Drawing.PointF([float]($s * 0.20), [float]($s * 0.41))),
        (New-Object System.Drawing.PointF([float]($s * 0.31), [float]($s * 0.41))),
        (New-Object System.Drawing.PointF([float]($s * 0.46), [float]($s * 0.27))),
        (New-Object System.Drawing.PointF([float]($s * 0.46), [float]($s * 0.73))),
        (New-Object System.Drawing.PointF([float]($s * 0.31), [float]($s * 0.59))),
        (New-Object System.Drawing.PointF([float]($s * 0.20), [float]($s * 0.59)))
    )
    $wb = New-Object System.Drawing.SolidBrush($white)
    $g.FillPolygon($wb, $pts)
    $wb.Dispose()

    # sound waves
    if ($s -ge 20) {
        $pen = New-Object System.Drawing.Pen($white, [float]([Math]::Max(1.0, $s * 0.075)))
        $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $cx = [float]($s * 0.46); $cy = [float]($s * 0.50)
        foreach ($rad in @(0.14, 0.24)) {
            $rr = [float]($s * $rad)
            $rect = New-Object System.Drawing.RectangleF(($cx - $rr), ($cy - $rr), (2 * $rr), (2 * $rr))
            $g.DrawArc($pen, $rect, -52, 104)
        }
        $pen.Dispose()
    }

    $g.Dispose()
    return $bmp
}

$payloads = @()
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $payloads += , $ms.ToArray()
    $ms.Dispose()
    $bmp.Dispose()
}

$fs = [System.IO.File]::Create($outPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)                 # reserved
$bw.Write([UInt16]1)                 # type = icon
$bw.Write([UInt16]$sizes.Count)      # count

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $len = $payloads[$i].Length
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0)               # palette
    $bw.Write([byte]0)               # reserved
    $bw.Write([UInt16]1)             # planes
    $bw.Write([UInt16]32)            # bpp
    $bw.Write([UInt32]$len)
    $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $payloads) { $bw.Write($p) }

$bw.Flush()
$bw.Dispose()
$fs.Dispose()

Write-Host "Wrote $outPath ($((Get-Item $outPath).Length) bytes)"
