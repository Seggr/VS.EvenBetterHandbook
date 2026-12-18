using System;
using System.Collections.Generic;
using EvenBetterHandbook.Core;
using Xunit;

namespace EvenBetterHandbook.Tests.Core;

/// <summary>
/// <see cref="HandbookIconShapes"/>: the search options gear (outline polygon + hole), centred in its box with the outer radius half
/// the box's smaller side.
/// </summary>
public sealed class HandbookIconShapesTests
{
    private const double Eps = 1e-9;

    public static readonly TheoryData<double, double, double, double> Boxes = new()
    {
        { 0, 0, 24, 24 },
        { 509, 42, 24, 24 }, // the default search options button
        { 10, 20, 40, 24 }, // wider than high: radius from the height
        { -5, 3, 18, 60 }, // higher than wide: radius from the width
        { 0, 0, 0.5, 0.5 },
    };

    private static (double Cx, double Cy, double R) Circle(double x, double y, double w, double h)
        => (x + w / 2.0, y + h / 2.0, Math.Min(w, h) / 2.0);

    private static double Dist((double X, double Y) p, double cx, double cy)
        => Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));

    [Fact]
    public void Constants()
    {
        Assert.Equal(8, HandbookIconShapes.GearTeeth);
        Assert.Equal(0.72, HandbookIconShapes.GearRootRadius);
        Assert.Equal(0.32, HandbookIconShapes.GearHoleRadius);
        // A tooth is narrower at its tip than at its root, and the root never overlaps the neighbouring tooth.
        Assert.True(HandbookIconShapes.GearToothTipHalf < HandbookIconShapes.GearToothRootHalf);
        Assert.True(HandbookIconShapes.GearToothRootHalf < 0.5);
        // The hole lies inside the root circle.
        Assert.True(HandbookIconShapes.GearHoleRadius < HandbookIconShapes.GearRootRadius);
    }

    [Theory]
    [MemberData(nameof(Boxes))]
    public void GearOutlineHasFourPointsPerTooth(double x, double y, double w, double h)
    {
        Assert.Equal(32, HandbookIconShapes.GearOutline(x, y, w, h).Count);
        Assert.Equal(HandbookIconShapes.GearTeeth * 4, HandbookIconShapes.GearOutline(x, y, w, h).Count);
    }

    [Theory]
    [MemberData(nameof(Boxes))]
    public void GearOutlinePointsLieOnTheTipOrRootCircle(double x, double y, double w, double h)
    {
        (double cx, double cy, double r) = Circle(x, y, w, h);
        IReadOnlyList<(double X, double Y)> points = HandbookIconShapes.GearOutline(x, y, w, h);
        for (int i = 0; i < points.Count; i++)
        {
            // Per tooth: root, tip, tip, root.
            bool tip = i % 4 is 1 or 2;
            double expected = tip ? r : r * HandbookIconShapes.GearRootRadius;
            double d = Dist(points[i], cx, cy);
            Assert.True(Math.Abs(d - expected) < Eps * Math.Max(1.0, r), $"point {i}: distance {d}, expected {expected}");
        }
    }

    [Theory]
    [MemberData(nameof(Boxes))]
    public void GearOutlineFirstToothPointsStraightUp(double x, double y, double w, double h)
    {
        (double cx, double cy, double r) = Circle(x, y, w, h);
        IReadOnlyList<(double X, double Y)> p = HandbookIconShapes.GearOutline(x, y, w, h);
        double tol = Eps * Math.Max(1.0, Math.Abs(cx) + Math.Abs(cy) + r);

        // The two tip points of the first tooth are mirror images about the vertical through the centre, above it (screen y down).
        Assert.True(Math.Abs((p[1].X + p[2].X) / 2.0 - cx) < tol, $"tip midpoint x {(p[1].X + p[2].X) / 2.0} vs centre {cx}");
        Assert.True(Math.Abs(p[1].Y - p[2].Y) < tol);
        Assert.True(p[1].Y < cy);
        // Same for its two root points.
        Assert.True(Math.Abs((p[0].X + p[3].X) / 2.0 - cx) < tol);
        Assert.True(Math.Abs(p[0].Y - p[3].Y) < tol);
        // Root, tip, tip, root run left to right across the top (clockwise in screen coordinates).
        Assert.True(p[0].X < p[1].X && p[1].X < p[2].X && p[2].X < p[3].X);
        // The first tooth's tips are the topmost points of the outline.
        foreach ((double X, double Y) q in p)
        {
            Assert.True(q.Y >= p[1].Y - tol);
        }
        // The second tooth follows clockwise: upper right.
        double secondMidX = (p[5].X + p[6].X) / 2.0;
        double secondMidY = (p[5].Y + p[6].Y) / 2.0;
        Assert.True(secondMidX > cx && secondMidY < cy, $"second tooth at ({secondMidX}, {secondMidY})");
    }

    [Theory]
    [MemberData(nameof(Boxes))]
    public void GearOutlineStaysInsideTheBox(double x, double y, double w, double h)
    {
        double tol = Eps * Math.Max(1.0, Math.Abs(x) + Math.Abs(y) + w + h);
        foreach ((double X, double Y) p in HandbookIconShapes.GearOutline(x, y, w, h))
        {
            Assert.True(p.X >= x - tol && p.X <= x + w + tol, $"x {p.X} outside [{x}, {x + w}]");
            Assert.True(p.Y >= y - tol && p.Y <= y + h + tol, $"y {p.Y} outside [{y}, {y + h}]");
        }
    }

    [Theory]
    [MemberData(nameof(Boxes))]
    public void GearHoleIsCentredWithTheHoleRadius(double x, double y, double w, double h)
    {
        (double cx, double cy, double r) = Circle(x, y, w, h);
        (double hx, double hy, double hr) = HandbookIconShapes.GearHole(x, y, w, h);
        Assert.Equal(cx, hx, 9);
        Assert.Equal(cy, hy, 9);
        Assert.Equal(0.32 * r, hr, 9);
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(0, 0, 0, 24)]
    [InlineData(0, 0, 24, 0)]
    [InlineData(0, 0, -24, 24)]
    [InlineData(0, 0, 24, -24)]
    [InlineData(0, 0, double.NaN, 24)]
    [InlineData(0, 0, 24, double.NaN)]
    [InlineData(0, 0, double.PositiveInfinity, 24)]
    [InlineData(0, 0, 24, double.NegativeInfinity)]
    public void GearWithNoPositiveFiniteBoxIsEmpty(double x, double y, double w, double h)
    {
        Assert.Empty(HandbookIconShapes.GearOutline(x, y, w, h));
        (double hx, double hy, double hr) = HandbookIconShapes.GearHole(x, y, w, h);
        Assert.Equal(0.0, hr);
        Assert.True(double.IsFinite(hx) && double.IsFinite(hy));
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.PositiveInfinity)]
    public void GearInABoxWithABadPositionUsesZero(double x, double y)
    {
        // A NaN / infinite position counts as 0, so the gear still has finite points.
        Assert.Equal(HandbookIconShapes.GearOutline(0, 0, 24, 24), HandbookIconShapes.GearOutline(x, y, 24, 24));
        Assert.Equal(HandbookIconShapes.GearHole(0, 0, 24, 24), HandbookIconShapes.GearHole(x, y, 24, 24));
    }
}
