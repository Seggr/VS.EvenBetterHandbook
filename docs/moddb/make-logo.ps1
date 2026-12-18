#Requires -Version 7
<#
.SYNOPSIS
    Builds the ModDB logo images for EvenBetterHandbook from a capture of its handbook window.

.DESCRIPTION
    Source: screenshots-src/handbook-overview.png (git-ignored; the raw capture make-screenshots.ps1 turns
    into screenshots/01-handbook-overview.jpg). EvenBetterHandbook ships no art of its own (no modicon.png),
    so the logo shows the handbook window itself.

    The window is cut out of the capture ($Crop: the window from its dark outer border, without the world
    around it) and drawn "contain" (scaled uniformly, never stretched or cropped) on a canvas filled with
    that border colour, so the padding is seamless. A subtle radial vignette darkens the corners. The
    wordmark variants add "EvenBetterHandbook" under the art: "EvenBetter" in white with a black outline
    and "Handbook" in bronze, in a bold system face (Segoe UI Bold by default; EvenBetterHandbook bundles
    no font).

    ModDB wants the logo at 480 x 480 or 480 x 320; it is uploaded as a screenshot and then selected as
    the logo. 480 x 320 matches the listing cards.

    Outputs (docs/moddb/):
        logo-480x320.png         3:2, wordmark      (recommended ModDB logo; listing-card shape)
        logo-480x480.png         square, wordmark   (alternative ModDB logo)
        logo-480x320-plain.png   3:2, art only
        logo-480x480-plain.png   square, art only
    With -PreviewDir, also writes the same files plus 128 px downscales (128x128 square, 192x128 3:2)
    into that folder to judge legibility at small sizes.

.PARAMETER FontFile
    The bold TrueType font for the wordmark (default: Segoe UI Bold from the Windows font folder).

.EXAMPLE
    pwsh docs/moddb/make-logo.ps1
    pwsh docs/moddb/make-logo.ps1 -PreviewDir $env:TEMP\logo-preview
#>
[CmdletBinding()]
param(
    [string]$PreviewDir,
    [string]$FontFile = (Join-Path $env:WINDIR 'Fonts\segoeuib.ttf')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$srcPath = Join-Path $PSScriptRoot 'screenshots-src\handbook-overview.png'
$outDir  = $PSScriptRoot
$Crop    = @(7, 11, 943, 866)   # x, y, w, h: the handbook window inside the capture

if (-not (Test-Path -LiteralPath $srcPath)) { throw "Missing source capture: $srcPath (see listing.md, Screenshots)" }
if (-not (Test-Path -LiteralPath $FontFile)) { throw "Missing font: $FontFile (pass -FontFile)" }

# Pixel helper compiled once (PowerShell loops over every pixel would be far too slow).
if (-not ('EbhLogoPixels' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing.Common, System.Drawing.Primitives -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class EbhLogoPixels
{
    /// <summary>Radial vignette: darkens by up to <paramref name="strength"/> from <paramref name="inner"/> to the corners (radii as a fraction of the half-diagonal).</summary>
    public static void Vignette(Bitmap bmp, double strength, double inner)
    {
        var d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var buf = new byte[d.Stride * bmp.Height];
        Marshal.Copy(d.Scan0, buf, 0, buf.Length);
        double cx = bmp.Width / 2.0, cy = bmp.Height / 2.0, half = Math.Sqrt(cx * cx + cy * cy);
        for (int y = 0; y < bmp.Height; y++)
        {
            for (int x = 0; x < bmp.Width; x++)
            {
                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                double t = (Math.Sqrt(dx * dx + dy * dy) / half - inner) / (1.0 - inner);
                if (t <= 0) continue;
                if (t > 1) t = 1;
                double k = 1.0 - strength * t * t * (3 - 2 * t);
                int i = y * d.Stride + x * 4;
                buf[i] = (byte)(buf[i] * k); buf[i + 1] = (byte)(buf[i + 1] * k); buf[i + 2] = (byte)(buf[i + 2] * k);
            }
        }
        Marshal.Copy(buf, 0, d.Scan0, buf.Length);
        bmp.UnlockBits(d);
    }
}
'@
}

$edge   = [System.Drawing.ColorTranslator]::FromHtml('#2d2321')   # the handbook window's dark outer border
$white  = [System.Drawing.Color]::FromArgb(255, 250, 246, 240)
$bronze = [System.Drawing.ColorTranslator]::FromHtml('#c8904f')
$ink    = [System.Drawing.Color]::FromArgb(255, 12, 9, 7)

$src = [System.Drawing.Bitmap]::new($srcPath)
$bounds = [System.Drawing.Rectangle]::new($Crop[0], $Crop[1], $Crop[2], $Crop[3])
Write-Host ("Source {0}x{1}, window {2},{3} {4}x{5}" -f $src.Width, $src.Height, $bounds.X, $bounds.Y, $bounds.Width, $bounds.Height)

$fonts = [System.Drawing.Text.PrivateFontCollection]::new()
$fonts.AddFontFile($FontFile)
$family = $fonts.Families[0]

function New-Logo([int]$W, [int]$H, [bool]$Wordmark) {
    $bmp = [System.Drawing.Bitmap]::new($W, $H, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear($edge)

    $pad = [Math]::Round([Math]::Min($W, $H) * 0.06)
    $band = 0
    if ($Wordmark) { $band = [Math]::Round($H * $(if ($W -eq $H) { 0.20 } else { 0.24 })) }

    # Art: contain the window in the area above the wordmark band.
    $areaW = $W - 2 * $pad
    $areaH = $H - 2 * $pad - $band
    $s = [Math]::Min($areaW / $bounds.Width, $areaH / $bounds.Height)
    $dw = $bounds.Width * $s; $dh = $bounds.Height * $s
    $dx = ($W - $dw) / 2
    $dy = $pad + ($areaH - $dh) / 2
    if (-not $Wordmark) { $dy = ($H - $dh) / 2 }
    $attrs = [System.Drawing.Imaging.ImageAttributes]::new()
    $attrs.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)   # no dark fringe at the scaled edges
    $g.DrawImage($src, [System.Drawing.Rectangle]::new([int][Math]::Round($dx), [int][Math]::Round($dy), [int][Math]::Round($dw), [int][Math]::Round($dh)),
        $bounds.X, $bounds.Y, $bounds.Width, $bounds.Height, [System.Drawing.GraphicsUnit]::Pixel, $attrs)
    $g.Dispose()

    [EbhLogoPixels]::Vignette($bmp, 0.45, 0.45)

    if ($Wordmark) {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $fmt = [System.Drawing.StringFormat]::GenericTypographic

        # Size the em so the cap height fills ~62% of the band and the word fits 88% of the width.
        $parts = @(@{ Text = 'EvenBetter'; Fill = $white }, @{ Text = 'Handbook'; Fill = $bronze })
        $em = 100.0
        $measure = {
            param($size)
            $paths = @()
            foreach ($p in $parts) {
                $gp = [System.Drawing.Drawing2D.GraphicsPath]::new()
                $gp.AddString($p.Text, $family, [int][System.Drawing.FontStyle]::Bold, $size, [System.Drawing.PointF]::new(0, 0), $fmt)
                $paths += , @($gp, $p.Fill)
            }
            return , $paths
        }
        $probe = & $measure $em
        $wTotal = 0.0; $top = [double]::MaxValue; $bot = 0.0
        foreach ($pp in $probe) { $r = $pp[0].GetBounds(); $wTotal += $r.Width; $top = [Math]::Min($top, $r.Top); $bot = [Math]::Max($bot, $r.Bottom) }
        $gap = $em * 0.04
        $wTotal += $gap
        $k = [Math]::Min(($band * 0.62) / ($bot - $top), ($W * 0.88) / $wTotal)
        $em *= $k
        $paths = & $measure $em
        $widths = @(); $top = [double]::MaxValue; $bot = 0.0
        foreach ($pp in $paths) { $r = $pp[0].GetBounds(); $widths += $r; $top = [Math]::Min($top, $r.Top); $bot = [Math]::Max($bot, $r.Bottom) }
        $gap = $em * 0.04
        $total = $widths[0].Width + $gap + $widths[1].Width
        $x = ($W - $total) / 2
        $bandTop = $H - $pad - $band
        $y = $bandTop + ($band - ($bot - $top)) / 2 - $top + $band * 0.04

        $outline = [Math]::Max(1.5, $em * 0.07)
        $shadowOffset = [Math]::Max(1.0, $em * 0.035)
        for ($i = 0; $i -lt 2; $i++) {
            $gp = $paths[$i][0]; $fill = $paths[$i][1]
            $m = [System.Drawing.Drawing2D.Matrix]::new()
            $m.Translate([float]($x - $widths[$i].Left), [float]$y)
            $gp.Transform($m)

            $shadow = $gp.Clone()
            $ms = [System.Drawing.Drawing2D.Matrix]::new(); $ms.Translate([float]$shadowOffset, [float]$shadowOffset); $shadow.Transform($ms)
            $shadowBrush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(150, 0, 0, 0))
            $g.FillPath($shadowBrush, $shadow)

            $pen = [System.Drawing.Pen]::new($ink, [float]$outline)
            $pen.LineJoin = 'Round'
            $g.DrawPath($pen, $gp)
            $g.FillPath([System.Drawing.SolidBrush]::new($fill), $gp)
            $x += $widths[$i].Width + $gap
        }
        $g.Dispose()
    }
    return $bmp
}

function Save-Scaled([System.Drawing.Bitmap]$bmp, [int]$w, [int]$h, [string]$path) {
    $small = [System.Drawing.Bitmap]::new($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($small)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $attrs = [System.Drawing.Imaging.ImageAttributes]::new()
    $attrs.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
    $g.DrawImage($bmp, [System.Drawing.Rectangle]::new(0, 0, $w, $h), 0, 0, $bmp.Width, $bmp.Height, [System.Drawing.GraphicsUnit]::Pixel, $attrs)
    $g.Dispose()
    $small.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $small.Dispose()
}

if ($PreviewDir) { New-Item -ItemType Directory -Force $PreviewDir | Out-Null }

$variants = @(
    @{ W = 480; H = 320; Wordmark = $true;  Name = 'logo-480x320.png' },
    @{ W = 480; H = 480; Wordmark = $true;  Name = 'logo-480x480.png' },
    @{ W = 480; H = 320; Wordmark = $false; Name = 'logo-480x320-plain.png' },
    @{ W = 480; H = 480; Wordmark = $false; Name = 'logo-480x480-plain.png' }
)
foreach ($v in $variants) {
    $bmp = New-Logo $v.W $v.H $v.Wordmark
    $out = Join-Path $outDir $v.Name
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Host ("{0}  {1}x{2}  {3:N0} bytes" -f $out, $bmp.Width, $bmp.Height, (Get-Item $out).Length)
    if ($PreviewDir) {
        $bmp.Save((Join-Path $PreviewDir $v.Name), [System.Drawing.Imaging.ImageFormat]::Png)
        $sw = [int]([Math]::Round(128.0 * $v.W / $v.H))
        $smallName = $v.Name -replace '^logo-\d+x\d+', ("logo-{0}x128" -f $sw)
        Save-Scaled $bmp $sw 128 (Join-Path $PreviewDir $smallName)
    }
    $bmp.Dispose()
}
$src.Dispose()
$fonts.Dispose()
