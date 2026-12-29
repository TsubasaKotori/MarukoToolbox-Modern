<#
.SYNOPSIS
    Generate all MarukoToolbox Modern icons (Assets\* and installer\msix\assets\*).

.DESCRIPTION
    Renders the centered Maruko icon directly from crisp vector geometry using WPF:
      - Pure #2E0016 dark-plum square with standard iOS 60% smooth rounded corners (r = 22.37%).
      - Exact Maruko '丸' glyph (#FF489F -> #FF3B94) with 2022-remake corner fillets, strictly centered.
      - Transparent backgrounds across all MSIX assets, including Square44x44Logo targetsize
        default / altform-unplated / altform-lightunplated variants so Windows 11 renders no backplate.

.EXAMPLE
    powershell -NoProfile -STA -ExecutionPolicy Bypass -File scripts\generate-icons.ps1
#>
[CmdletBinding()]
param(
    [switch]$IncludeMsix
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

# WPF RenderTargetBitmap requires Windows PowerShell STA (or Desktop .NET in STA).
# Re-launch under powershell.exe -STA automatically if invoked from pwsh or MTA.
if ($PSVersionTable.PSEdition -ne 'Desktop' -or [System.Threading.Thread]::CurrentThread.ApartmentState -ne [System.Threading.ApartmentState]::STA) {
    $winPs = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $relaunchArgs = @('-NoProfile', '-STA', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath)
    if ($IncludeMsix) { $relaunchArgs += '-IncludeMsix' }
    & $winPs @relaunchArgs
    exit $LASTEXITCODE
}

Add-Type -AssemblyName PresentationCore, PresentationFramework, WindowsBase

$repoRoot = Split-Path -Parent $PSScriptRoot
$appAssetsDir = Join-Path $repoRoot 'Assets'
$msixAssetsDir = Join-Path $repoRoot 'installer\msix\assets'

if (-not (Test-Path -LiteralPath $appAssetsDir -PathType Container)) {
    New-Item -ItemType Directory -Path $appAssetsDir -Force | Out-Null
}

function New-Color([string]$hex) {
    return [System.Windows.Media.ColorConverter]::ConvertFromString($hex)
}

# Exact Figma / iOS continuous smooth rounded rectangle (cornerSmoothing = 0.60, flat straight sides)
function Get-SmoothRectSvgPath([double]$w, [double]$h, [double]$r, [double]$smoothing = 0.6) {
    $budget = [Math]::Min($w, $h) / 2.0
    $p = (1.0 + $smoothing) * $r
    if ($p -gt $budget) {
        $smoothing = ($budget / $r) - 1.0
        $p = $budget
    }
    $arcMeasure = 90.0 * (1.0 - $smoothing)
    $rad = [Math]::PI / 180.0
    $arcSectionLen = [Math]::Sin(($arcMeasure / 2.0) * $rad) * $r * [Math]::Sqrt(2.0)
    $angleAlpha = (90.0 - $arcMeasure) / 2.0
    $p3ToP4 = $r * [Math]::Tan(($angleAlpha / 2.0) * $rad)
    $angleBeta = 45.0 * $smoothing
    $c = $p3ToP4 * [Math]::Cos($angleBeta * $rad)
    $d = $c * [Math]::Tan($angleBeta * $rad)
    $b = ($p - $arcSectionLen - $c - $d) / 3.0
    $a = 2.0 * $b

    $inv = [System.Globalization.CultureInfo]::InvariantCulture
    $rS   = $r.ToString('0.####', $inv)
    $arcS = $arcSectionLen.ToString('0.####', $inv)
    $aS   = $a.ToString('0.####', $inv)
    $abS  = ($a + $b).ToString('0.####', $inv)
    $abcS = ($a + $b + $c).ToString('0.####', $inv)
    $bcS  = ($b + $c).ToString('0.####', $inv)
    $cS   = $c.ToString('0.####', $inv)
    $dS   = $d.ToString('0.####', $inv)
    $pS   = $p.ToString('0.####', $inv)
    $wpS  = ($w - $p).ToString('0.####', $inv)
    $hpS  = ($h - $p).ToString('0.####', $inv)
    $wS   = $w.ToString('0.####', $inv)
    $hS   = $h.ToString('0.####', $inv)

    return "M $wpS 0 " +
           "c $aS 0 $abS 0 $abcS $dS " +
           "a $rS $rS 0 0 1 $arcS $arcS " +
           "c $dS $cS $dS $bcS $dS $abcS " +
           "L $wS $hpS " +
           "c 0 $aS 0 $abS -$dS $abcS " +
           "a $rS $rS 0 0 1 -$arcS $arcS " +
           "c -$cS $dS -$bcS $dS -$abcS $dS " +
           "L $pS $hS " +
           "c -$aS 0 -$abS 0 -$abcS -$dS " +
           "a $rS $rS 0 0 1 -$arcS -$arcS " +
           "c -$dS -$cS -$dS -$bcS -$dS -$abcS " +
           "L 0 $pS " +
           "c 0 -$aS 0 -$abS $dS -$abcS " +
           "a $rS $rS 0 0 1 $arcS -$arcS " +
           "c $cS -$dS $bcS -$dS $abcS -$dS Z"
}

# Build unified Maruko '丸' vector path (2022 remake style with tangent corner fillets, 120x120 source space)
$stroke1 = [System.Windows.Media.Geometry]::Parse('M 116.152,62.089 A 4.200,4.200 0 0 1 120.203,59.000 L 131.929,59.000 A 4.200,4.200 0 0 1 135.986,64.285 L 108.276,167.876 A 15.000,15.000 0 0 1 93.785,179.000 L 74.200,179.000 A 4.200,4.200 0 0 1 70.000,174.800 L 70.000,166.700 A 4.200,4.200 0 0 1 74.200,162.500 L 86.312,162.500 A 3.000,3.000 0 0 0 89.205,160.294 Z')
$stroke2 = [System.Windows.Media.Geometry]::Parse('M 72.000,79.200 A 4.200,4.200 0 0 1 76.200,75.000 L 171.800,75.000 A 4.200,4.200 0 0 1 176.000,79.200 L 176.000,158.000 A 4.500,4.500 0 0 0 180.500,162.500 L 185.800,162.500 A 4.200,4.200 0 0 1 190.000,166.700 L 190.000,174.800 A 4.200,4.200 0 0 1 185.800,179.000 L 169.500,179.000 A 13.500,13.500 0 0 1 156.000,165.500 L 156.000,93.000 L 76.200,93.000 A 4.200,4.200 0 0 1 72.000,88.800 Z')
$stroke3 = [System.Windows.Media.Geometry]::Parse('M 78.394,116.451 A 3.200,3.200 0 0 1 80.669,111.000 L 95.289,111.000 A 2.200,2.200 0 0 1 96.844,111.644 L 124.857,139.657 A 8.000,8.000 0 0 0 130.514,142.000 L 139.800,142.000 A 4.200,4.200 0 0 1 144.000,146.200 L 144.000,154.800 A 4.200,4.200 0 0 1 139.800,159.000 L 123.630,159.000 A 7.500,7.500 0 0 1 118.299,156.775 Z')

$glyphCombined = [System.Windows.Media.Geometry]::Combine(
    [System.Windows.Media.Geometry]::Combine($stroke1, $stroke2, [System.Windows.Media.GeometryCombineMode]::Union, $null),
    $stroke3,
    [System.Windows.Media.GeometryCombineMode]::Union,
    $null
)
$glyphCombined.Freeze()
$glyphBounds = $glyphCombined.Bounds
$glyphCenterX = $glyphBounds.X + $glyphBounds.Width / 2.0
$glyphCenterY = $glyphBounds.Y + $glyphBounds.Height / 2.0
$glyphMaxDim  = [Math]::Max($glyphBounds.Width, $glyphBounds.Height)

$bgBrush = New-Object System.Windows.Media.SolidColorBrush((New-Color '#2E0016'))
$bgBrush.Freeze()

$pinkBrush = New-Object System.Windows.Media.LinearGradientBrush
$pinkBrush.StartPoint = New-Object System.Windows.Point(0.5, 0.0)
$pinkBrush.EndPoint   = New-Object System.Windows.Point(0.5, 1.0)
$pinkBrush.GradientStops.Add((New-Object System.Windows.Media.GradientStop((New-Color '#FF489F'), 0.0)))
$pinkBrush.GradientStops.Add((New-Object System.Windows.Media.GradientStop((New-Color '#FF3B94'), 1.0)))
$pinkBrush.Freeze()

function Render-IconPngBytes {
    param(
        [Parameter(Mandatory = $true)][int]$Width,
        [Parameter(Mandatory = $true)][int]$Height,
        [double]$BodyRatio = 0.9375,
        [bool]$SnapSmallEdges = $true
    )

    $shortSide = [double][Math]::Min($Width, $Height)
    $bodySize = $shortSide * $BodyRatio
    if ($SnapSmallEdges -and $Width -eq $Height -and $BodyRatio -gt 0.85) {
        # Snap straight outer edges to integer pixel coordinates for razor-sharp small taskbar icons
        $padInt = [Math]::Max(1, [int][Math]::Round($shortSide * (1.0 - $BodyRatio) / 2.0))
        $bodySize = $shortSide - 2.0 * $padInt
    }
    elseif ($SnapSmallEdges) {
        $bodySize = [Math]::Round($bodySize)
    }

    $left = ($Width - $bodySize) / 2.0
    $top  = ($Height - $bodySize) / 2.0
    $cornerRadius = $bodySize * 0.2237

    $badgeSvg = Get-SmoothRectSvgPath $bodySize $bodySize $cornerRadius 0.6
    $badgeGeom = [System.Windows.Media.Geometry]::Parse($badgeSvg).Clone()
    $badgeGeom.Transform = New-Object System.Windows.Media.TranslateTransform($left, $top)
    $badgeGeom.Freeze()

    $glyphScale = ($bodySize * 0.50) / $glyphMaxDim
    $centerX = $Width / 2.0
    $centerY = $Height / 2.0
    $tg = New-Object System.Windows.Media.TransformGroup
    $tg.Children.Add((New-Object System.Windows.Media.TranslateTransform((-$glyphCenterX), (-$glyphCenterY))))
    $tg.Children.Add((New-Object System.Windows.Media.ScaleTransform($glyphScale, $glyphScale)))
    $tg.Children.Add((New-Object System.Windows.Media.TranslateTransform($centerX, $centerY)))
    $glyphGeom = $glyphCombined.Clone()
    $glyphGeom.Transform = $tg
    $glyphGeom.Freeze()

    $dv = New-Object System.Windows.Media.DrawingVisual
    $dc = $dv.RenderOpen()
    $dc.DrawGeometry($bgBrush, $null, $badgeGeom)
    $dc.DrawGeometry($pinkBrush, $null, $glyphGeom)
    $dc.Close()

    $rtb = New-Object System.Windows.Media.Imaging.RenderTargetBitmap($Width, $Height, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($dv)

    $enc = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($rtb))
    $ms = New-Object System.IO.MemoryStream
    try {
        $enc.Save($ms)
        return ,$ms.ToArray()
    }
    finally {
        $ms.Dispose()
    }
}

function Save-IconPng {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][int]$Width,
        [Parameter(Mandatory = $true)][int]$Height,
        [double]$BodyRatio = 0.9375
    )
    [byte[]]$bytes = Render-IconPngBytes -Width $Width -Height $Height -BodyRatio $BodyRatio
    [System.IO.File]::WriteAllBytes($Path, $bytes)
}

function Save-MultiFrameIco {
    param(
        [Parameter(Mandatory = $true)][string]$Path,
        [Parameter(Mandatory = $true)][int[]]$Sizes
    )
    $frames = New-Object System.Collections.Generic.List[object]
    foreach ($sz in $Sizes) {
        [byte[]]$png = Render-IconPngBytes -Width $sz -Height $sz -BodyRatio 0.9375
        $frames.Add([PSCustomObject]@{ Size = $sz; Bytes = $png })
    }

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    try {
        # ICONDIR header (6 bytes)
        $bw.Write([uint16]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]$frames.Count)

        $offset = 6 + 16 * $frames.Count
        foreach ($f in $frames) {
            [byte[]]$buf = $f.Bytes
            $dimByte = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
            $bw.Write($dimByte)                # bWidth
            $bw.Write($dimByte)                # bHeight
            $bw.Write([byte]0)                 # bColorCount
            $bw.Write([byte]0)                 # bReserved
            $bw.Write([uint16]0)               # wPlanes (0 for PNG frame)
            $bw.Write([uint16]32)              # wBitCount
            $bw.Write([uint32]$buf.Length)     # dwBytesInRes
            $bw.Write([uint32]$offset)         # dwImageOffset
            $offset += $buf.Length
        }
        $bw.Flush()
        foreach ($f in $frames) {
            [byte[]]$buf = $f.Bytes
            $ms.Write($buf, 0, $buf.Length)
        }
        [System.IO.File]::WriteAllBytes($Path, $ms.ToArray())
    }
    finally {
        $bw.Dispose()
        $ms.Dispose()
    }
}

Write-Host '==> Generating Assets\ icons (portable / installer / app window)' -ForegroundColor Cyan
foreach ($sz in @(16, 32, 44, 48, 64, 150, 256)) {
    Save-IconPng -Path (Join-Path $appAssetsDir "app-$sz.png") -Width $sz -Height $sz -BodyRatio 0.9375
}
Save-MultiFrameIco -Path (Join-Path $appAssetsDir 'app.ico') -Sizes @(16, 24, 32, 48, 64, 128, 256)
Write-Host '    Updated Assets\app-{16,32,44,48,64,150,256}.png and Assets\app.ico' -ForegroundColor DarkGray

if (-not $IncludeMsix -and -not (Test-Path -LiteralPath $msixAssetsDir -PathType Container)) {
    Write-Host '==> Skipping installer\msix\assets\ (directory does not exist; pass -IncludeMsix to generate)' -ForegroundColor DarkGray
    exit 0
}

if (-not (Test-Path -LiteralPath $msixAssetsDir -PathType Container)) {
    New-Item -ItemType Directory -Path $msixAssetsDir -Force | Out-Null
}

Write-Host '==> Generating installer\msix\assets\ transparent MSIX visual assets' -ForegroundColor Cyan
Get-ChildItem -LiteralPath $msixAssetsDir -Filter '*.png' -File | Remove-Item -Force

# 1. Square44x44Logo (Taskbar, Start Menu All Apps, Search, Task Manager, Settings)
#    Scale variants
$sq44Scales = @{
    100 = 44
    125 = 55
    150 = 66
    200 = 88
    400 = 176
}
foreach ($scale in ($sq44Scales.Keys | Sort-Object)) {
    $sz = $sq44Scales[$scale]
    Save-IconPng -Path (Join-Path $msixAssetsDir "Square44x44Logo.scale-$scale.png") -Width $sz -Height $sz -BodyRatio 0.9375
}
#    Targetsize variants: default, altform-unplated (dark/default taskbar), altform-lightunplated (light taskbar)
foreach ($ts in @(16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256)) {
    [byte[]]$bytes = Render-IconPngBytes -Width $ts -Height $ts -BodyRatio 0.9375
    [System.IO.File]::WriteAllBytes((Join-Path $msixAssetsDir "Square44x44Logo.targetsize-$ts.png"), $bytes)
    [System.IO.File]::WriteAllBytes((Join-Path $msixAssetsDir "Square44x44Logo.targetsize-${ts}_altform-unplated.png"), $bytes)
    [System.IO.File]::WriteAllBytes((Join-Path $msixAssetsDir "Square44x44Logo.targetsize-${ts}_altform-lightunplated.png"), $bytes)
}

# 2. StoreLogo (Microsoft Store / App Installer / Settings Installed Apps)
$storeScales = @{ 100 = 50; 125 = 63; 150 = 75; 200 = 100; 400 = 200 }
foreach ($scale in ($storeScales.Keys | Sort-Object)) {
    $sz = $storeScales[$scale]
    Save-IconPng -Path (Join-Path $msixAssetsDir "StoreLogo.scale-$scale.png") -Width $sz -Height $sz -BodyRatio 0.9375
}

# 3. SmallTile (Square71x71Logo, transparent background + centered icon)
$smallScales = @{ 100 = 71; 125 = 89; 150 = 107; 200 = 142; 400 = 284 }
foreach ($scale in ($smallScales.Keys | Sort-Object)) {
    $sz = $smallScales[$scale]
    Save-IconPng -Path (Join-Path $msixAssetsDir "SmallTile.scale-$scale.png") -Width $sz -Height $sz -BodyRatio 0.72
}

# 4. Square150x150Logo (Medium Tile, transparent background + centered icon)
$sq150Scales = @{ 100 = 150; 125 = 188; 150 = 225; 200 = 300; 400 = 600 }
foreach ($scale in ($sq150Scales.Keys | Sort-Object)) {
    $sz = $sq150Scales[$scale]
    Save-IconPng -Path (Join-Path $msixAssetsDir "Square150x150Logo.scale-$scale.png") -Width $sz -Height $sz -BodyRatio 0.64
}

# 5. Square310x310Logo (Large Tile, transparent background + centered icon)
$sq310Scales = @{ 100 = 310; 125 = 388; 150 = 465; 200 = 620; 400 = 1240 }
foreach ($scale in ($sq310Scales.Keys | Sort-Object)) {
    $sz = $sq310Scales[$scale]
    Save-IconPng -Path (Join-Path $msixAssetsDir "Square310x310Logo.scale-$scale.png") -Width $sz -Height $sz -BodyRatio 0.54
}

# 6. Wide310x150Logo (Wide Tile, transparent background + centered icon)
$wideScales = @(
    @{ Scale = 100; W = 310;  H = 150 },
    @{ Scale = 125; W = 388;  H = 188 },
    @{ Scale = 150; W = 465;  H = 225 },
    @{ Scale = 200; W = 620;  H = 300 },
    @{ Scale = 400; W = 1240; H = 600 }
)
foreach ($entry in $wideScales) {
    Save-IconPng -Path (Join-Path $msixAssetsDir "Wide310x150Logo.scale-$($entry.Scale).png") -Width $entry.W -Height $entry.H -BodyRatio 0.68
}

# 7. SplashScreen (transparent background + centered icon)
$splashScales = @(
    @{ Scale = 100; W = 620;  H = 300 },
    @{ Scale = 125; W = 775;  H = 375 },
    @{ Scale = 150; W = 930;  H = 450 },
    @{ Scale = 200; W = 1240; H = 600 }
)
foreach ($entry in $splashScales) {
    Save-IconPng -Path (Join-Path $msixAssetsDir "SplashScreen.scale-$($entry.Scale).png") -Width $entry.W -Height $entry.H -BodyRatio 0.60
}

$msixFiles = @(Get-ChildItem -LiteralPath $msixAssetsDir -Filter '*.png' -File)
$totalBytes = ($msixFiles | Measure-Object -Property Length -Sum).Sum
Write-Host ("    Generated {0} MSIX PNG assets ({1:N1} KB total)" -f $msixFiles.Count, ($totalBytes / 1KB)) -ForegroundColor Green
