using System;
using System.Collections.Generic;

namespace EvenBetterHandbook.Core;

/// <summary>
/// Outlines of the small icons EvenBetterHandbook draws itself (vanilla's <c>IconUtil</c> has no options icon), pure: the caller fills
/// the polygon(s) with Cairo.
/// </summary>
public static class HandbookIconShapes
{
    /// <summary>Teeth of the options gear.</summary>
    public const int GearTeeth = 8;

    /// <summary>Root circle radius of the gear, relative to its outer (tooth tip) radius.</summary>
    public const double GearRootRadius = 0.72;

    /// <summary>Radius of the gear's hole, relative to its outer radius.</summary>
    public const double GearHoleRadius = 0.32;

    /// <summary>Half the angular width of a tooth at its root, as a fraction of the angle between two teeth.</summary>
    public const double GearToothRootHalf = 0.27;

    /// <summary>Half the angular width of a tooth at its tip, as a fraction of the angle between two teeth.</summary>
    public const double GearToothTipHalf = 0.16;

    /// <summary>
    /// The options gear's outer outline in the box (<paramref name="x"/>, <paramref name="y"/>, <paramref name="width"/>,
    /// <paramref name="height"/>): <see cref="GearTeeth"/> teeth, four points each (root, tip, tip, root; clockwise in screen
    /// coordinates, the first tooth pointing up), centred in the box with the outer radius half the box's smaller side. Fill it together
    /// with <see cref="GearHole"/> using the even-odd rule. Empty for a box with no positive finite size.
    /// </summary>
    public static IReadOnlyList<(double X, double Y)> GearOutline(double x, double y, double width, double height)
    {
        if (!TryCircle(x, y, width, height, out double cx, out double cy, out double r))
        {
            return Array.Empty<(double, double)>();
        }
        double step = 2.0 * Math.PI / GearTeeth;
        double root = r * GearRootRadius;
        var points = new List<(double X, double Y)>(GearTeeth * 4);
        for (int i = 0; i < GearTeeth; i++)
        {
            double a = -Math.PI / 2.0 + i * step;
            points.Add(Polar(cx, cy, root, a - GearToothRootHalf * step));
            points.Add(Polar(cx, cy, r, a - GearToothTipHalf * step));
            points.Add(Polar(cx, cy, r, a + GearToothTipHalf * step));
            points.Add(Polar(cx, cy, root, a + GearToothRootHalf * step));
        }
        return points;
    }

    /// <summary>
    /// The gear's hole in the same box as <see cref="GearOutline"/>: centre and radius (<see cref="GearHoleRadius"/> of the outer
    /// radius). Radius 0 for a box with no positive finite size.
    /// </summary>
    public static (double X, double Y, double Radius) GearHole(double x, double y, double width, double height)
        => TryCircle(x, y, width, height, out double cx, out double cy, out double r) ? (cx, cy, r * GearHoleRadius) : (cx, cy, 0.0);

    private static bool TryCircle(double x, double y, double width, double height, out double cx, out double cy, out double r)
    {
        double w = double.IsFinite(width) && width > 0 ? width : 0;
        double h = double.IsFinite(height) && height > 0 ? height : 0;
        cx = (double.IsFinite(x) ? x : 0) + w / 2.0;
        cy = (double.IsFinite(y) ? y : 0) + h / 2.0;
        r = Math.Min(w, h) / 2.0;
        return r > 0;
    }

    private static (double X, double Y) Polar(double cx, double cy, double r, double angle)
        => (cx + r * Math.Cos(angle), cy + r * Math.Sin(angle));
}
