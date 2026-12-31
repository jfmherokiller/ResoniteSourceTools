using System.Numerics;
using SourceGltf;

namespace SourceImport;

/// <summary>
/// Lets a body drop before the map is written. Resonite has nothing for jointed bodies, and one that only lies there needs no physics afterwards.
/// </summary>
static class Ragdolls
{
    const float Dt = 1 / 60f;
    const int Longest = 20 * 60; // steps

    /// <summary>Where its parts end up; null = it falls out of the map.</summary>
    public static (Vector3 At, Quaternion Turn)[]? Fall(LimpBody body)
    {
        var world = new PhysicsWorld();
        foreach (var w in body.Walls) world.AddWall(w);
        world.AddTerrain(body.Triangles);
        var parts = new PhysicsWorld.Body[body.Parts.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var p = body.Parts[i];
            if (world.AddShape(p.Hulls, 1, MathF.Max(p.Mass, 0.5f)) is not var (shape, centre, inertia, mass)) return null;
            parts[i] = new() { Kind = PhysicsWorld.Kind.Loose, Shape = shape, Centre = centre, Inertia = inertia, Mass = mass };
            world.Put(parts[i], p.At, p.Turn);
        }
        // What is joined, or overlaps from the start, would push itself apart.
        var bounds = body.Parts.Select(p => p.Hulls.SelectMany(h => h).Select(v => p.At + Vector3.Transform(v, p.Turn)).ToList()).Select(v => (Min: v.Aggregate(Vector3.Min), Max: v.Aggregate(Vector3.Max))).ToArray();
        for (var i = 0; i < parts.Length; i++)
            for (var j = 0; j < parts.Length; j++)
                if (i != j && (body.Joints.Any(l => l.Parent == i && l.Child == j || l.Parent == j && l.Child == i || body.Joints.Any(k => k.Child == i && k.Parent == l.Parent && l.Child == j))
                    || bounds[i].Min.X < bounds[j].Max.X && bounds[j].Min.X < bounds[i].Max.X && bounds[i].Min.Y < bounds[j].Max.Y && bounds[j].Min.Y < bounds[i].Max.Y && bounds[i].Min.Z < bounds[j].Max.Z && bounds[j].Min.Z < bounds[i].Max.Z))
                    parts[i].Apart.Add(parts[j]);
        foreach (var p in parts) world.Enter(p, false, false);
        foreach (var j in body.Joints) world.JoinLimb(parts[j.Parent], parts[j.Child], j.Pivot, j.Rest, j.Min, j.Max);

        var before = parts.Select(p => world.Where(p).At).ToArray();
        for (var step = 1; step <= Longest; step++)
        {
            world.Step(Dt);
            if (step % 30 != 0) continue;
            var now = parts.Select(p => world.Where(p).At).ToArray();
            if (now.Any(p => !float.IsFinite(p.LengthSquared())) || now[0].Z < body.Parts[0].At.Z - 1800) return null;
            if (step >= 90 && now.Zip(before).All(x => Vector3.Distance(x.First, x.Second) < 0.3f)) break;
            before = now;
        }
        return [.. parts.Select(p => world.Where(p))];
    }
}
