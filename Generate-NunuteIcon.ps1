Add-Type -AssemblyName System.Drawing

$assetsDir = Join-Path $PSScriptRoot "Assets"
if (-not (Test-Path $assetsDir)) {
    New-Item -ItemType Directory -Path $assetsDir | Out-Null
}

function New-Color([string]$hex) {
    return [System.Drawing.ColorTranslator]::FromHtml($hex)
}

function Render-NunuteBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = $size / 256.0
    $pt = {
        param([double]$x, [double]$y)
        New-Object System.Drawing.PointF(([float]($x * $s)), ([float]($y * $s)))
    }

    $navy = New-Color "#0B4F9F"

    # 1. Silhouette extérieure du colis
    [System.Drawing.PointF[]]$boxOutline = @(
        (& $pt 128 86), (& $pt 200 118), (& $pt 200 194),
        (& $pt 128 228), (& $pt 56 194), (& $pt 56 118)
    )
    $penBox = New-Object System.Drawing.Pen($navy, [float]([Math]::Max(1.5, 14 * $s)))
    $penBox.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $brushNavy = New-Object System.Drawing.SolidBrush($navy)
    $g.DrawPolygon($penBox, $boxOutline)
    $g.FillPolygon($brushNavy, $boxOutline)

    # 2. Intérieur du colis
    [System.Drawing.PointF[]]$cavityOuter = @((& $pt 128 86), (& $pt 200 118), (& $pt 128 150), (& $pt 56 118))
    [System.Drawing.PointF[]]$cavityInner = @((& $pt 128 96), (& $pt 186 120), (& $pt 128 144), (& $pt 70 120))
    $brushCavityDark = New-Object System.Drawing.SolidBrush((New-Color "#094388"))
    $brushCavityMid = New-Object System.Drawing.SolidBrush((New-Color "#0E59AD"))
    $g.FillPolygon($brushCavityDark, $cavityOuter)
    $g.FillPolygon($brushCavityMid, $cavityInner)

    # 3. Face avant gauche
    [System.Drawing.PointF[]]$leftFace = @((& $pt 56 118), (& $pt 128 150), (& $pt 128 228), (& $pt 56 194))
    $rectLeft = New-Object System.Drawing.RectangleF(([float](56 * $s)), ([float](118 * $s)), ([float]([Math]::Max(1, 72 * $s))), ([float]([Math]::Max(1, 110 * $s))))
    $brushLeft = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rectLeft, (New-Color "#2B95F6"), (New-Color "#1976D2"), 45.0)
    $g.FillPolygon($brushLeft, $leftFace)

    # 4. Face avant droite
    [System.Drawing.PointF[]]$rightFace = @((& $pt 128 150), (& $pt 200 118), (& $pt 200 194), (& $pt 128 228))
    $rectRight = New-Object System.Drawing.RectangleF(([float](128 * $s)), ([float](118 * $s)), ([float]([Math]::Max(1, 72 * $s))), ([float]([Math]::Max(1, 110 * $s))))
    $brushRight = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rectRight, (New-Color "#1E82E6"), (New-Color "#115BB5"), 45.0)
    $g.FillPolygon($brushRight, $rightFace)

    # 5. Rabat ouvert gauche
    [System.Drawing.PointF[]]$flapLeft = @((& $pt 56 118), (& $pt 128 150), (& $pt 112 174), (& $pt 40 140))
    $rectFlapL = New-Object System.Drawing.RectangleF(([float](40 * $s)), ([float](118 * $s)), ([float]([Math]::Max(1, 88 * $s))), ([float]([Math]::Max(1, 56 * $s))))
    $brushFlapL = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rectFlapL, (New-Color "#58BCFF"), (New-Color "#2B95F6"), 35.0)
    $penFlap = New-Object System.Drawing.Pen($navy, [float]([Math]::Max(1.0, 7 * $s)))
    $penFlap.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $g.FillPolygon($brushFlapL, $flapLeft)
    $g.DrawPolygon($penFlap, $flapLeft)

    # 6. Rabat ouvert droit
    [System.Drawing.PointF[]]$flapRight = @((& $pt 128 150), (& $pt 200 118), (& $pt 216 140), (& $pt 144 174))
    $rectFlapR = New-Object System.Drawing.RectangleF(([float](128 * $s)), ([float](118 * $s)), ([float]([Math]::Max(1, 88 * $s))), ([float]([Math]::Max(1, 56 * $s))))
    $brushFlapR = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rectFlapR, (New-Color "#3BA4F8"), (New-Color "#1E82E6"), 35.0)
    $g.FillPolygon($brushFlapR, $flapRight)
    $g.DrawPolygon($penFlap, $flapRight)

    # 7. Flèche d'installation blanche avec contour cyan
    [System.Drawing.PointF[]]$arrow = @(
        (& $pt 110 28), (& $pt 146 28), (& $pt 146 76),
        (& $pt 168 76), (& $pt 128 122), (& $pt 88 76), (& $pt 110 76)
    )
    $penArrowOuter = New-Object System.Drawing.Pen($navy, [float]([Math]::Max(1.5, 14 * $s)))
    $penArrowOuter.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $penArrowCyan = New-Object System.Drawing.Pen((New-Color "#38E8FF"), [float]([Math]::Max(1.0, 5.5 * $s)))
    $penArrowCyan.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $rectArrow = New-Object System.Drawing.RectangleF(([float](88 * $s)), ([float](28 * $s)), ([float]([Math]::Max(1, 80 * $s))), ([float]([Math]::Max(1, 94 * $s))))
    $brushArrow = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rectArrow, (New-Color "#FFFFFF"), (New-Color "#D6F7FF"), 90.0)

    $g.DrawPolygon($penArrowOuter, $arrow)
    $g.FillPolygon($brushArrow, $arrow)
    $g.DrawPolygon($penArrowCyan, $arrow)

    $g.Dispose()
    return $bmp
}

$sizes = @(16, 24, 32, 48, 64, 256)
$pngPayloads = @()

foreach ($sz in $sizes) {
    $bmp = Render-NunuteBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $pngPayloads += [PSCustomObject]@{ Size = $sz; Bytes = $bytes }

    if ($sz -eq 256) {
        $pngPath = Join-Path $assetsDir "nunute-icon-256.png"
        [System.IO.File]::WriteAllBytes($pngPath, $bytes)
    }

    $ms.Dispose()
    $bmp.Dispose()
}

$icoPath = Join-Path $assetsDir "app.ico"
$fs = [System.IO.File]::Open($icoPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)

# En-tête ICO (6 octets)
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$pngPayloads.Count)

$offset = 6 + (16 * $pngPayloads.Count)
foreach ($item in $pngPayloads) {
    $dim = if ($item.Size -ge 256) { [byte]0 } else { [byte]$item.Size }
    $bw.Write($dim)
    $bw.Write($dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$item.Bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $item.Bytes.Length
}

foreach ($item in $pngPayloads) {
    $bw.Write($item.Bytes)
}

$bw.Close()
$fs.Close()

Write-Host "Icône générée avec succès : $icoPath" -ForegroundColor Green