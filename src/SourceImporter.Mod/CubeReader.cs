using System.Numerics;

namespace SourceImporter.Mod;

/// <summary>Reads the light around a place as the converter packed it (SourceGltf.Reflection). Without anything of Resonite's, so the tests can use it.</summary>
sealed class CubeReader(byte[] data, int side)
{
    static readonly float[] Scale = [.. Enumerable.Range(0, 256).Select(e => MathF.Pow(2, e - 128) / 255.99f)];

    public int Side => side;
    public int Levels => 1 + (int)MathF.Round(MathF.Log2(side));

    /// <param name="way">Direction in the map's own axes.</param>
    public Vector3 Look(Vector3 way, int level)
    {
        var n = side;
        var start = 0;
        for (var l = 0; l < level && n > 1; l++, n /= 2) start += 6 * n * n;
        var a = Vector3.Abs(way);
        var (face, u, v, most) = a.X >= a.Y && a.X >= a.Z ? way.X > 0 ? (0, -way.Z, -way.Y, a.X) : (1, way.Z, -way.Y, a.X)
            : a.Y >= a.Z ? way.Y > 0 ? (2, way.X, way.Z, a.Y) : (3, way.X, -way.Z, a.Y)
            : way.Z > 0 ? (4, way.X, -way.Y, a.Z) : (5, -way.X, -way.Y, a.Z);
        if (!(most > 0)) return Vector3.Zero;
        float x = (u / most + 1) / 2 * n - 0.5f, y = (v / most + 1) / 2 * n - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        Vector3 At(int i, int j)
        {
            var o = (start + (face * n + Math.Clamp(j, 0, n - 1)) * n + Math.Clamp(i, 0, n - 1)) * 4;
            return o + 3 < data.Length ? new Vector3(data[o], data[o + 1], data[o + 2]) * Scale[data[o + 3]] : Vector3.Zero;
        }
        return Vector3.Lerp(Vector3.Lerp(At(x0, y0), At(x0 + 1, y0), x - x0), Vector3.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), x - x0), y - y0);
    }
}
