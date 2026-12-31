using System.Globalization;
using System.Numerics;
using SourcePacks.Logic;

namespace SourceImport;

// Ropes on things that move, and how bright the picture is.
public sealed partial class MapLogic
{
    /// <param name="On">The entity both ends hang on: put there once, it goes along by itself. -1 = <see cref="RopeMove"/> says where the ends are.</param>
    /// <param name="Color">Linear.</param>
    public sealed record Rope(int Id, float[] A, float[] B, float Width, float[] Color, int On);
    public sealed record RopeMove(int Id, float[] A, float[] B);

    const float RopeNews = 0.2f; // units
    readonly Dictionary<int, (Vector3 A, Vector3 B)> ropes = [];

    static float[] Three(Vector3 v) => [v.X, v.Y, v.Z];

    (Vector3 A, Vector3 B)? Ends(int id) => tracked.TryGetValue(data.Ropes[id].From, out var a) && tracked.TryGetValue(data.Ropes[id].To, out var b) ? (Now(a).At, Now(b).At) : null;

    Rope[] DescribeRopes()
    {
        var all = new List<Rope>();
        for (var i = 0; i < data.Ropes.Length; i++)
        {
            if (Ends(i) is not var (a, b)) continue;
            var r = data.Ropes[i];
            Tracked? one = tracked[r.From].Parent, two = tracked[r.To].Parent;
            var on = one is not null && one == two ? one.Sim.Source!.Index : -1;
            if (on < 0) ropes[i] = (a, b);
            all.Add(new(i, Three(a), Three(b), r.Width, r.Color, on));
        }
        return [.. all];
    }

    void UpdateRopes(Output o)
    {
        foreach (var (id, last) in ropes)
            if (Ends(id) is var (a, b) && (Vector3.Distance(a, last.A) > RopeNews || Vector3.Distance(b, last.B) > RopeNews))
            {
                ropes[id] = (a, b); // changing a value doesn't disturb the loop
                o.Ropes.Add(new(id, Three(a), Three(b)));
            }
    }

    // ---- exposure ----

    // The engine measures the picture and settles between the two limits that env_tonemap_controller gives it. Measuring isn't possible here (everyone looks somewhere else), so the picture
    // gets the middle between them. Half-Life 2's usual 0.5-2 makes that 1, which is how the owner has seen and liked those maps; it never gets darker than that.
    const float LeastExposure = 0.5f, MostExposure = 2, Brightest = 4, ExposureNews = 1.12f;
    const double ExposurePause = 0.15;
    (float Min, float Max) exposure = (LeastExposure, MostExposure);
    float exposed = 1, exposedTold = 1;
    double exposedAt = -1;

    void Expose(string input, string? value)
    {
        float? Number() => float.TryParse(value?.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) && v >= 0 ? v : null;
        switch (input.ToLowerInvariant())
        {
            case "setautoexposuremin": if (Number() is { } min) exposure.Min = min; break;
            case "setautoexposuremax": if (Number() is { } max) exposure.Max = max; break;
            case "settonemapscale" or "blendtonemapscale": if (Number() is > 0 and var fixedAt) exposure = (fixedAt, fixedAt); break;
            case "usedefaultautoexposure": exposure = (LeastExposure, MostExposure); break;
        }
    }

    void UpdateExposure(float dt, Output o)
    {
        foreach (var e in world.Trace) if (e.Kind == TraceKind.Effect && e.Entity.Contains("env_tonemap_controller", StringComparison.OrdinalIgnoreCase)) Expose(e.Name, e.Detail);
        var want = Math.Clamp(MathF.Sqrt(exposure.Min * MathF.Max(exposure.Min, exposure.Max)), 1, Brightest);
        // From the start as the map wants it, later over a second or two.
        exposed = world.Time < 1 ? want : MathF.Abs(MathF.Log(want / exposed)) < 0.02f ? want : exposed * MathF.Pow(want / exposed, 1 - MathF.Exp(-dt / 0.6f));
        if (exposed == exposedTold) return;
        var change = MathF.Max(exposed / exposedTold, exposedTold / exposed);
        if (exposed != want && change < ExposureNews || world.Time - exposedAt < ExposurePause && exposedAt >= 0) return;
        (exposedTold, exposedAt) = (exposed, world.Time);
        o.Exposure = exposed;
    }
}
