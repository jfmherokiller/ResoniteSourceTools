using System.Numerics;
using SourcePack.HalfLife2;

namespace SourceImport;

// Lens flares: how bright each is for each pair of eyes. Where its parts lie in the picture is up to the host, which knows what frame it draws.
public sealed partial class MapLogic
{
    /// <param name="Strength">1 = as made, 0 = not to be seen.</param>
    /// <param name="At">Where the light is on the map.</param>
    /// <param name="Color">Instead of the parts' own; null = theirs.</param>
    public sealed record Lens(int Player, int E, float Strength, float[] At, float Scale, float[]? Color);

    const double LensPause = 0.1;
    readonly List<(Tracked T, LensFlareLogic Logic)> lenses = [];
    readonly Dictionary<(int Player, int E), float> lensSeen = [];
    double lensesAt = double.NegativeInfinity;

    void UpdateLenses(Input input, Output o)
    {
        if (lenses.Count == 0 || world.Time - lensesAt < LensPause) return;
        lensesAt = world.Time;
        foreach (var p in input.Players)
        {
            var id = (int)p[0];
            var eyes = Array.Find(input.Views, v => (int)v[0] == id) is { } view ? new Vector3(view[1], view[2], view[3]) : new(p[1], p[2], p[3] + EyeHeight);
            foreach (var (t, logic) in lenses)
            {
                var at = Now(t).At;
                var distance = Vector3.Distance(eyes, at);
                var strength = logic.At(distance);
                // The light itself often sits in its lamp: a ball of 'GlowProxySize' counts.
                if (strength > 0 && walls is not null)
                {
                    var ball = Math.Clamp(t.Sim.Float("GlowProxySize", 2), 1, 64) + 2;
                    if (distance > ball && walls.Trace(eyes, at + (eyes - at) * (ball / distance)) < 0.999f) strength = 0;
                }
                strength = MathF.Round(strength * 25) / 25;
                var key = (id, t.Sim.Source!.Index);
                if (strength == lensSeen.GetValueOrDefault(key)) continue;
                lensSeen[key] = strength;
                o.Lenses.Add(new(id, key.Index, strength, [at.X, at.Y, at.Z], logic.Scale, logic.Color is { } c ? [c.X, c.Y, c.Z] : null));
            }
        }
        foreach (var gone in lensSeen.Keys.Where(k => input.Players.All(p => (int)p[0] != k.Player)).ToList()) lensSeen.Remove(gone);
    }
}
