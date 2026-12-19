#Requires -Version 7
<#
.SYNOPSIS
    Builds the ModDB logo images for EvenBetterHandbook from original vector art drawn by this script.

.DESCRIPTION
    The art is drawn here in code (System.Drawing paths): an open handbook (leather cover, parchment
    pages with text lines, an item-icon frame with a stone block, a ribbon bookmark) with a brass magnifying glass
    over the right page that enlarges the lines under it and marks one as the search hit. Nothing is read from disk except the font, so the logo
    is reproducible and contains no game assets or third-party art.

    The art is drawn "contain" (scaled uniformly, never stretched or cropped) on a dark warm canvas with a
    subtle radial vignette, the same family look as the BetterUIX logo. The wordmark variants add
    "EvenBetterHandbook" under the art: "EvenBetter" in white with a black outline and "Handbook" in
    bronze, in a bold system face (Segoe UI Bold by default; EvenBetterHandbook bundles no font).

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

$outDir = $PSScriptRoot
if (-not (Test-Path -LiteralPath $FontFile)) { throw "Missing font: $FontFile (pass -FontFile)" }

# Art and pixel helpers compiled once (PowerShell loops over every pixel would be far too slow).
if (-not ('EbhLogoArt' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing.Common, System.Drawing.Primitives -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class EbhLogoArt
{
    /// <summary>The art's bounds in its own design space (the book, its shadow and the magnifier handle).</summary>
    public static readonly RectangleF Box = new RectangleF(20f, 18f, 362f, 226f);

    const float Spine = 200f;

    static Color C(string hex) { return ColorTranslator.FromHtml(hex); }
    static Color C(int a, string hex) { return Color.FromArgb(a, ColorTranslator.FromHtml(hex)); }

    /// <summary>Maps a right-page x to the left page when <paramref name="left"/> is set.</summary>
    static float X(bool left, float x) { return left ? 2 * Spine - x : x; }

    /// <summary>One page outline; <paramref name="grow"/> pushes the outer and bottom edges out (page stack, cover).</summary>
    static GraphicsPath Page(bool left, float grow, float drop)
    {
        var p = new GraphicsPath();
        float o = 356f + grow;
        p.AddBezier(X(left, Spine), 52f + drop * 0.35f, X(left, 240f), 30f + drop * 0.2f, X(left, 310f + grow * 0.5f), 28f + drop * 0.2f, X(left, o), 40f + drop * 0.25f);
        p.AddLine(X(left, o), 40f + drop * 0.25f, X(left, o), 200f + drop);
        p.AddBezier(X(left, o), 200f + drop, X(left, 310f + grow * 0.5f), 192f + drop, X(left, 240f), 196f + drop, X(left, Spine), 212f + drop);
        p.CloseFigure();
        return p;
    }

    /// <summary>A text line following the page's top curve, <paramref name="off"/> below it, between x0 and x1 (right-page coordinates).</summary>
    static void Line(Graphics g, Pen pen, bool left, float off, float x0, float x1)
    {
        // Blend the page's top and bottom curves by depth, so lines flatten towards the bottom like a real page.
        Func<float, float, float, float> curve = (x, rise, droop) =>
        {
            float t = (x - Spine) / (356f - Spine);
            return -rise * (float)Math.Sin(Math.Min(1.0, t * 1.35) * Math.PI / 2) + droop * t * t * t;
        };
        float u = Math.Min(1f, off / 160f);
        Func<float, float> top = x => 52f + off + (1 - u) * curve(x, 24f, 12f) + u * curve(x, 18f, 6f);
        int n = 12;
        var pts = new PointF[n + 1];
        for (int i = 0; i <= n; i++)
        {
            float x = x0 + (x1 - x0) * i / n;
            pts[i] = new PointF(X(left, x), top(x));
        }
        g.DrawCurve(pen, pts, 0.5f);
    }

    static void PageText(Graphics g, bool left, float scale)
    {
        using (var head = new Pen(C("#a5672e"), 3.6f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        using (var pen = new Pen(C(235, "#8e7754"), 2.3f * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            if (left)
            {
                Line(g, head, true, 20f, 214f, 300f);
                // Lines beside the item-icon frame, then full-width lines.
                for (int k = 0; k < 3; k++) Line(g, pen, true, 38f + k * 13f, 214f, 284f - (k == 2 ? 22f : 0f));
                for (int k = 0; k < 6; k++) Line(g, pen, true, 90f + k * 13f, 214f, k == 5 ? 290f : 342f);
            }
            else
            {
                Line(g, head, false, 20f, 214f, 312f);
                for (int k = 0; k < 10; k++) Line(g, pen, false, 38f + k * 13f, 214f, k == 4 || k == 9 ? 296f : 342f);
            }
        }
    }

    static void Cube(Graphics g)
    {
        // A small framed item icon on the left page, like a handbook entry's icon.
        float cx = 323f, cy = 66f;   // right-page coordinates, mirrored below
        var frame = new RectangleF(X(true, cx) - 22f, cy - 21f, 44f, 42f);
        using (var b = new SolidBrush(C(70, "#7a5a36"))) g.FillRectangle(b, frame);
        using (var p = new Pen(C("#8e7754"), 1.6f)) g.DrawRectangle(p, frame.X, frame.Y, frame.Width, frame.Height);

        float x = frame.X + frame.Width / 2, y = frame.Y + frame.Height / 2 + 1f, s = 14f, h = s * 0.55f;
        var topF = new[] { new PointF(x, y - h - s * 0.5f), new PointF(x + s, y - s * 0.5f), new PointF(x, y + h - s * 0.5f), new PointF(x - s, y - s * 0.5f) };
        var leftF = new[] { new PointF(x - s, y - s * 0.5f), new PointF(x, y + h - s * 0.5f), new PointF(x, y + h + s * 0.5f), new PointF(x - s, y + s * 0.5f) };
        var rightF = new[] { new PointF(x + s, y - s * 0.5f), new PointF(x, y + h - s * 0.5f), new PointF(x, y + h + s * 0.5f), new PointF(x + s, y + s * 0.5f) };
        using (var b = new SolidBrush(C("#b9b2a6"))) g.FillPolygon(b, topF);
        using (var b = new SolidBrush(C("#8f877b"))) g.FillPolygon(b, leftF);
        using (var b = new SolidBrush(C("#6e675d"))) g.FillPolygon(b, rightF);
        using (var p = new Pen(C("#3a2414"), 1.2f) { LineJoin = LineJoin.Round })
        {
            g.DrawPolygon(p, topF); g.DrawPolygon(p, leftF); g.DrawPolygon(p, rightF);
        }
    }

    /// <summary>Draws the art scaled uniformly ("contain") and centred into <paramref name="dest"/>.</summary>
    public static void Draw(Graphics g, RectangleF dest)
    {
        float s = Math.Min(dest.Width / Box.Width, dest.Height / Box.Height);
        var state = g.Save();
        g.TranslateTransform(dest.X + (dest.Width - Box.Width * s) / 2, dest.Y + (dest.Height - Box.Height * s) / 2);
        g.ScaleTransform(s, s);
        g.TranslateTransform(-Box.X, -Box.Y);

        // Soft shadow under the book.
        using (var sh = new GraphicsPath())
        {
            sh.AddEllipse(30f, 214f, 340f, 26f);
            using (var pb = new PathGradientBrush(sh) { CenterColor = Color.FromArgb(150, 0, 0, 0), SurroundColors = new[] { Color.FromArgb(0, 0, 0, 0) } })
                g.FillPath(pb, sh);
        }

        var ink = C("#1c0f0a");
        foreach (bool left in new[] { true, false })
        {
            // Leather cover, then the page block (three edges), then the top page.
            using (var cover = Page(left, 11f, 16f))
            using (var b = new LinearGradientBrush(new PointF(X(left, Spine), 0), new PointF(X(left, 370f), 0), C("#4a1d14"), C("#7a3422")))
            using (var p = new Pen(ink, 2.4f) { LineJoin = LineJoin.Round })
            {
                g.FillPath(b, cover); g.DrawPath(p, cover);
            }
            for (int i = 3; i >= 1; i--)
            {
                using (var layer = Page(left, i * 2.2f, i * 3.2f))
                using (var b = new SolidBrush(C(i % 2 == 0 ? "#d2bd90" : "#c3ab7c")))
                using (var p = new Pen(C("#6d5638"), 1.1f) { LineJoin = LineJoin.Round })
                {
                    g.FillPath(b, layer); g.DrawPath(p, layer);
                }
            }
            using (var page = Page(left, 0f, 0f))
            using (var b = new LinearGradientBrush(new PointF(X(left, Spine), 0), new PointF(X(left, 356f), 0), C("#c9b083"), C("#f3e7c9")))
            using (var p = new Pen(C("#6d5638"), 1.4f) { LineJoin = LineJoin.Round })
            {
                b.SetBlendTriangularShape(1f, 1f);
                b.Blend = new Blend { Factors = new[] { 0f, 0.75f, 1f, 0.95f }, Positions = new[] { 0f, 0.12f, 0.6f, 1f } };
                g.FillPath(b, page); g.DrawPath(p, page);
            }
            PageText(g, left, 1f);
        }
        Cube(g);

        // Spine gutter line.
        using (var p = new Pen(C(160, "#5b4429"), 1.6f)) g.DrawLine(p, Spine, 53f, Spine, 212f);

        // Ribbon bookmark hanging from the spine.
        using (var r = new GraphicsPath())
        {
            r.AddPolygon(new[] { new PointF(203f, 196f), new PointF(214f, 198f), new PointF(213f, 238f), new PointF(208f, 231f), new PointF(202f, 237f) });
            using (var b = new SolidBrush(C("#a8322a"))) g.FillPath(b, r);
            using (var p = new Pen(C("#3a0d0a"), 1.4f) { LineJoin = LineJoin.Round }) g.DrawPath(p, r);
        }

        DrawMagnifier(g, new PointF(282f, 112f), 50f);
        g.Restore(state);
    }

    static void DrawMagnifier(Graphics g, PointF c, float r)
    {
        double a = Math.PI / 4;   // handle direction: down-right
        float ux = (float)Math.Cos(a), uy = (float)Math.Sin(a);

        // Handle: dark wood with a lighter edge, brass collar at the rim.
        var h0 = new PointF(c.X + ux * (r + 6f), c.Y + uy * (r + 6f));
        var h1 = new PointF(c.X + ux * (r + 72f), c.Y + uy * (r + 72f));
        using (var p = new Pen(C("#1c0f0a"), 21f) { StartCap = LineCap.Flat, EndCap = LineCap.Round }) g.DrawLine(p, h0, h1);
        using (var p = new Pen(C("#5a3420"), 16f) { StartCap = LineCap.Flat, EndCap = LineCap.Round }) g.DrawLine(p, h0, h1);
        using (var p = new Pen(C("#7c4b2c"), 5f) { StartCap = LineCap.Flat, EndCap = LineCap.Round })
            g.DrawLine(p, new PointF(h0.X - uy * 3.5f + ux * 6f, h0.Y + ux * 3.5f - uy * 0f + uy * 6f), new PointF(h1.X - uy * 3.5f - ux * 4f, h1.Y + ux * 3.5f - uy * 4f));
        var k0 = new PointF(c.X + ux * (r + 2f), c.Y + uy * (r + 2f));
        var k1 = new PointF(c.X + ux * (r + 16f), c.Y + uy * (r + 16f));
        using (var p = new Pen(C("#1c0f0a"), 25f)) g.DrawLine(p, k0, k1);
        using (var p = new Pen(C("#c8904f"), 20f)) g.DrawLine(p, k0, k1);

        // Glass: the page under it, magnified, with a cool tint.
        var lens = new RectangleF(c.X - r, c.Y - r, 2 * r, 2 * r);
        using (var clip = new GraphicsPath())
        {
            clip.AddEllipse(lens);
            var st = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            using (var b = new SolidBrush(C("#f8efd8"))) g.FillEllipse(b, lens);
            g.TranslateTransform(c.X, c.Y);
            g.ScaleTransform(1.55f, 1.55f);
            g.TranslateTransform(-c.X - 6f, -c.Y + 4f);
            using (var marker = new Pen(C(200, "#f5b730"), 9f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                Line(g, marker, false, 77f, 236f, 330f);   // the "search hit": a highlighted line under the glass
            PageText(g, false, 1f);
            g.Restore(st);
            using (var pb = new PathGradientBrush(clip) { CenterColor = Color.FromArgb(0, 200, 230, 255), SurroundColors = new[] { Color.FromArgb(70, 120, 170, 200) } })
                g.FillPath(pb, clip);
        }

        // Highlight on the glass.
        using (var p = new Pen(Color.FromArgb(190, 255, 255, 255), 5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(p, c.X - r + 11f, c.Y - r + 11f, 2 * r - 22f, 2 * r - 22f, 200f, 55f);

        // Brass rim: dark outline, brass band, light inner bevel.
        using (var p = new Pen(C("#1c0f0a"), 14f)) g.DrawEllipse(p, lens);
        using (var p = new Pen(new LinearGradientBrush(new PointF(c.X - r, c.Y - r), new PointF(c.X + r, c.Y + r), C("#e9b978"), C("#8a5a2b")), 9.5f))
            g.DrawEllipse(p, lens);
        using (var p = new Pen(C(150, "#fff0cc"), 1.4f)) g.DrawEllipse(p, c.X - r + 3.6f, c.Y - r + 3.6f, 2 * r - 7.2f, 2 * r - 7.2f);
    }
}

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

$edge   = [System.Drawing.ColorTranslator]::FromHtml('#2d2321')   # canvas: dark warm brown (BetterUIX family)
$white  = [System.Drawing.Color]::FromArgb(255, 250, 246, 240)
$bronze = [System.Drawing.ColorTranslator]::FromHtml('#c8904f')
$ink    = [System.Drawing.Color]::FromArgb(255, 12, 9, 7)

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

    # Art: contain it in the area above the wordmark band (or the whole padded canvas).
    $areaH = $H - 2 * $pad - $band
    [EbhLogoArt]::Draw($g, [System.Drawing.RectangleF]::new($pad, $pad, $W - 2 * $pad, $areaH))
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

if ($PreviewDir) {
    $PreviewDir = [System.IO.Path]::GetFullPath($PreviewDir, (Get-Location).ProviderPath)
    New-Item -ItemType Directory -Force $PreviewDir | Out-Null
}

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
    Write-Host ("{0}  {1}x{2}  {3:N0} bytes" -f $out, $bmp.Width, $bmp.Height, (Get-Item -LiteralPath $out).Length)
    if ($PreviewDir) {
        $bmp.Save((Join-Path $PreviewDir $v.Name), [System.Drawing.Imaging.ImageFormat]::Png)
        $sw = [int]([Math]::Round(128.0 * $v.W / $v.H))
        $smallName = $v.Name -replace '^logo-\d+x\d+', ("logo-{0}x128" -f $sw)
        Save-Scaled $bmp $sw 128 (Join-Path $PreviewDir $smallName)
    }
    $bmp.Dispose()
}
$fonts.Dispose()
