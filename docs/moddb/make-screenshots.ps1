#Requires -Version 7
<#
.SYNOPSIS
    Builds the mod DB screenshots in docs/moddb/screenshots/ from the raw captures in screenshots-src/.

.DESCRIPTION
    Each entry in $Shots names a raw capture (screenshots-src/, git-ignored), the output file name the
    description links to (screenshots/, committed), a crop rectangle in source pixels (x, y, width,
    height; $null keeps the whole capture), the longest side allowed (never upscaled) and the format:
    'jpg' with a quality for 3D scenes, 'png' for flat UI.

    Crops trim to the window plus a few pixels of the world around its corners. Scaling uses
    high-quality bicubic filtering; output is 24-bit (no alpha), so PNGs stay small.

    The file names are linked from description.html at
    https://raw.githubusercontent.com/Seggr/VS.EvenBetterHandbook/main/docs/moddb/screenshots/<file>
    - once pushed, keep them (see listing.md).

.PARAMETER Compare
    Also report what the other format would weigh for each shot (writes nothing extra to the repo).

.EXAMPLE
    pwsh -File docs/moddb/make-screenshots.ps1
    pwsh -File docs/moddb/make-screenshots.ps1 -Compare
#>
[CmdletBinding()]
param(
    [switch]$Compare
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$srcDir = Join-Path $PSScriptRoot 'screenshots-src'
$outDir = Join-Path $PSScriptRoot 'screenshots'

# Source            -> Out                          Crop (x, y, w, h)      MaxSide Format Quality
$Shots = @(
    @{ Src = 'handbook-overview.png'; Out = '01-handbook-overview.jpg'; Crop = $null; Max = 1920; Fmt = 'jpg'; Q = 90 }
    @{ Src = 'search-scope-menu.png'; Out = '02-search-scope-menu.png'; Crop = $null; Max = 1920; Fmt = 'png' }
    @{ Src = 'category-filter.png';   Out = '03-category-filter.jpg';   Crop = $null; Max = 1920; Fmt = 'jpg'; Q = 90 }
    @{ Src = 'item-page.png';         Out = '04-item-page.png';         Crop = $null; Max = 1920; Fmt = 'png' }
)

function Save-Image([System.Drawing.Bitmap]$bmp, [string]$path, [string]$fmt, [int]$quality) {
    if ($fmt -eq 'jpg') {
        $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
        $params = New-Object System.Drawing.Imaging.EncoderParameters 1
        $params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), ([long]$quality)
        $bmp.Save($path, $codec, $params)
        $params.Dispose()
    } else {
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
}

New-Item -ItemType Directory -Force $outDir | Out-Null

foreach ($s in $Shots) {
    $srcPath = Join-Path $srcDir $s.Src
    if (-not (Test-Path -LiteralPath $srcPath)) { Write-Warning "Missing source: $srcPath"; continue }

    $src = [System.Drawing.Image]::FromFile($srcPath)
    try {
        $crop = if ($s.Crop) { [System.Drawing.Rectangle]::new($s.Crop[0], $s.Crop[1], $s.Crop[2], $s.Crop[3]) }
                else { [System.Drawing.Rectangle]::new(0, 0, $src.Width, $src.Height) }
        $scale = [Math]::Min(1.0, $s.Max / [double][Math]::Max($crop.Width, $crop.Height))
        $w = [int][Math]::Round($crop.Width * $scale)
        $h = [int][Math]::Round($crop.Height * $scale)

        $bmp = New-Object System.Drawing.Bitmap $w, $h, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CompositingMode = 'SourceCopy'
        $g.InterpolationMode = 'HighQualityBicubic'
        $g.PixelOffsetMode = 'HighQuality'
        $g.SmoothingMode = 'HighQuality'
        $attrs = New-Object System.Drawing.Imaging.ImageAttributes
        $attrs.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)   # no dark fringe at the edges
        $g.DrawImage($src, [System.Drawing.Rectangle]::new(0, 0, $w, $h), $crop.X, $crop.Y, $crop.Width, $crop.Height, 'Pixel', $attrs)
        $g.Dispose(); $attrs.Dispose()

        $outPath = Join-Path $outDir $s.Out
        $q = if ($s.Q) { $s.Q } else { 90 }
        Save-Image $bmp $outPath $s.Fmt $q
        $line = '{0,-28} {1,5} x {2,-5} {3,9:N0} bytes' -f $s.Out, $w, $h, (Get-Item -LiteralPath $outPath).Length

        if ($Compare) {
            $alt = if ($s.Fmt -eq 'jpg') { 'png' } else { 'jpg' }
            $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("ebh-shot-compare." + $alt)
            Save-Image $bmp $tmp $alt 90
            $line += '   ({0} would be {1:N0})' -f $alt, (Get-Item -LiteralPath $tmp).Length
            Remove-Item -LiteralPath $tmp
        }
        $bmp.Dispose()
        Write-Host $line
    } finally {
        $src.Dispose()
    }
}
