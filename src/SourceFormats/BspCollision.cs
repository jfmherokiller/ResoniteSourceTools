using System.Numerics;

namespace SourceFormats;

/// <summary>Brushes → the polygons a player bumps into.</summary>
public static class BspCollision
{
    public const int ContentsSolid = 0x1, ContentsWindow = 0x2, ContentsGrate = 0x8, ContentsMoveable = 0x4000, ContentsPlayerClip = 0x10000;
    /// <summary>MASK_PLAYERSOLID_BRUSHONLY (bspflags.h).</summary>
    public const int PlayerSolid = ContentsSolid | ContentsWindow | ContentsGrate | ContentsMoveable | ContentsPlayerClip;
    /// <summary>What stops characters (MASK_NPCSOLID).</summary>
    public const int NpcSolid = ContentsSolid | ContentsWindow | ContentsGrate | ContentsMoveable | 0x20000; // CONTENTS_MONSTERCLIP

    readonly record struct Point(double X, double Y, double Z)
    {
        public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Point operator *(Point a, double s) => new(a.X * s, a.Y * s, a.Z * s);
        public double Dot(Vector3 n) => X * n.X + Y * n.Y + Z * n.Z;
        public Vector3 ToVector() => new((float)X, (float)Y, (float)Z);
    }

    /// <summary>One brush's faces: convex, counter-clockwise seen from outside. Bevel planes (added for box traces) are left out.</summary>
    public static IEnumerable<(Vector3 Normal, Vector3[] Points)> BrushFaces(BspGeometry g, BspBrush brush)
    {
        var planes = new List<BspPlane>();
        for (var i = Math.Max(0, brush.FirstSide); i < brush.FirstSide + brush.NumSides && i < g.BrushSides.Length; i++)
        {
            var side = g.BrushSides[i];
            if (!side.Bevel && (uint)side.PlaneNum < (uint)g.Planes.Length) planes.Add(g.Planes[side.PlaneNum]);
        }
        for (var i = 0; i < planes.Count; i++)
        {
            var n = planes[i].Normal;
            // A square on the plane larger than any map, then cut by the other sides. Doubles keep the corners exact.
            var a = Vector3.Normalize(Vector3.Cross(MathF.Abs(n.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX, n));
            var b = Vector3.Cross(n, a);
            Point P(Vector3 v) => new(v.X, v.Y, v.Z);
            Point centre = P(n) * planes[i].Distance, u = P(a) * 65536, w = P(b) * 65536;
            List<Point> poly = [centre - u - w, centre + u - w, centre + u + w, centre - u + w];
            for (var k = 0; k < planes.Count && poly.Count >= 3; k++)
                if (k != i) poly = Clip(poly, planes[k]);
            if (poly.Count >= 3) yield return (n, poly.Select(p => p.ToVector()).ToArray());
        }
    }

    /// <summary>The part of a polygon behind a plane.</summary>
    static List<Point> Clip(List<Point> poly, BspPlane plane)
    {
        const double epsilon = 0.01;
        var result = new List<Point>(poly.Count + 1);
        for (var i = 0; i < poly.Count; i++)
        {
            Point p = poly[i], q = poly[(i + 1) % poly.Count];
            double dp = p.Dot(plane.Normal) - plane.Distance, dq = q.Dot(plane.Normal) - plane.Distance;
            if (dp <= epsilon) result.Add(p);
            if ((dp > epsilon && dq < -epsilon) || (dp < -epsilon && dq > epsilon)) result.Add(p + (q - p) * (dp / (dp - dq)));
        }
        return result;
    }

    /// <summary>True when a face looks into solid all over (against another brush, or the void outside the map), so nobody can touch it.</summary>
    public static bool IsBuried(BspTree tree, Vector3 normal, Vector3[] points)
    {
        var centre = points.Aggregate(Vector3.Zero, (s, p) => s + p) / points.Length;
        if (!tree.IsSolid(centre + normal)) return false;
        foreach (var p in points)
            if (!tree.IsSolid(Vector3.Lerp(p, centre, 0.05f) + normal) || !tree.IsSolid(Vector3.Lerp(p, centre, 0.5f) + normal)) return false;
        return true;
    }
}
