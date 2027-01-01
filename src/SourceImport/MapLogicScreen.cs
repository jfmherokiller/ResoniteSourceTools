using System.Numerics;
using SourcePacks.Logic;

namespace SourceImport;

// What lies over people's pictures or moves them: fades, texts and shakes.
public sealed partial class MapLogic
{
    /// <summary>A colour over everything one player sees. It replaces the one before.</summary>
    /// <param name="Color">sRGB.</param>
    /// <param name="Steps">(seconds, opacity at the start, opacity at the end), one after the other; then it's gone.</param>
    public sealed record Veil(int Player, float[] Color, float[][] Steps);

    /// <summary>A text for one player; it replaces the one on the same channel, null takes that away.</summary>
    public sealed record Caption(int Player, string Channel, ScreenTitle? Title);

    /// <summary>Shakes one player's picture (CViewEffects::Shake).</summary>
    /// <param name="Command">0 = one more, 1 = stop them all, 2 = the longest gets this amplitude, 3 = this frequency.</param>
    /// <param name="Amplitude">Units.</param>
    public sealed record Shake(int Player, int Command, float Amplitude, float Frequency, float Duration);

    /// <summary>The engine keeps a picture dark until the next map or a saved game is loaded. Here neither may come, and nobody should be left standing in the dark.</summary>
    const float LongestDark = 15, Brightens = 1.5f;

    sealed record Rattle(ShakeRequest Request, double Ends) { public float Amplitude = Request.Amplitude; public double Next; public Vector3 Way; }
    readonly List<Rattle> rattles = [];

    internal static float[][] StepsOf(FadeRequest f)
    {
        var steps = new List<float[]>();
        if (f.Duration <= 0 && !f.Stay) return []; // the client drops it at once
        if (f.In)
        {
            if (f.Hold > 0 && f.Duration > 0) steps.Add([f.Hold, f.Alpha, f.Alpha]);
            if (f.Duration > 0) steps.Add([f.Duration, f.Alpha, 0]);
            return [.. steps];
        }
        if (f.Duration > 0) steps.Add([f.Duration, 0, f.Alpha]);
        if (f.Stay) { steps.Add([LongestDark, f.Alpha, f.Alpha]); steps.Add([Brightens, f.Alpha, 0]); }
        else if (f.Hold > 0) steps.Add([f.Hold, f.Alpha, f.Alpha]);
        return [.. steps];
    }

    void UpdateScreen(Input input, Output o)
    {
        while (world.Screen.TryDequeue(out var r))
            foreach (var p in input.Players)
            {
                var id = (int)p[0];
                if (r.Who is not null && !(players.TryGetValue(id, out var sim) && ReferenceEquals(sim, r.Who))) continue;
                switch (r)
                {
                    case FadeRequest f: o.Veils.RemoveAll(v => v.Player == id); o.Veils.Add(new(id, [f.Color.X, f.Color.Y, f.Color.Z], StepsOf(f))); break;
                    case PictureRequest w: o.Pictures.RemoveAll(x => x[0] == id); o.Pictures.Add([id, w.Material is { } m ? Array.FindIndex([.. data.Pictures.Of.Keys], k => k.Equals(m, StringComparison.OrdinalIgnoreCase)) : -1]); break;
                    case SpeedRequest v: o.Speeds.RemoveAll(s => (int)s[0] == id); o.Speeds.Add([id, v.Factor]); break;
                    case TextRequest t: o.Captions.RemoveAll(c => c.Player == id && c.Channel == t.Channel); o.Captions.Add(new(id, t.Channel, t.Title)); break;
                    case ShakeRequest { View: true } s:
                        // ComputeShakeAmplitude, from the middle of the body.
                        var share = s.Radius <= 0 ? 1 : 1 - Vector3.Distance(Centre(s.Source), new(p[1], p[2], p[3] + 36)) / s.Radius;
                        if (share > 0 || s.Command == ShakeCommand.Stop) o.Shakes.Add(new(id, (int)s.Command, s.Amplitude * MathF.Max(share, 0), s.Frequency, s.Duration));
                        break;
                }
                if (r is ShakeRequest { Things: true } things && p == input.Players[0]) ShakeThings(things);
            }
    }

    Vector3 Centre(SimEntity e) => e.Source is { } s && tracked.TryGetValue(s.Index, out var t) ? Now(t).At : e.Vector("origin");

    void ShakeThings(ShakeRequest s)
    {
        switch (s.Command)
        {
            case ShakeCommand.Start: rattles.RemoveAll(r => ReferenceEquals(r.Request.Source, s.Source)); if (s.Duration > 0 && s.Frequency > 0) rattles.Add(new(s, world.Time + s.Duration)); break;
            case ShakeCommand.Stop: rattles.RemoveAll(r => ReferenceEquals(r.Request.Source, s.Source)); break;
            case ShakeCommand.Amplitude: foreach (var r in rattles) if (ReferenceEquals(r.Request.Source, s.Source)) r.Amplitude = s.Amplitude; break;
        }
    }

    /// <summary>CEnvShake::Think and CPhysicsShake: short shoves, mostly upward, that die down.</summary>
    void Rattling(float dt)
    {
        if (physics is null || rattles.Count == 0) return;
        rattles.RemoveAll(r => world.Time >= r.Ends || r.Request.Source.Removed);
        foreach (var r in rattles)
        {
            var s = r.Request;
            if (world.Time > r.Next)
            {
                r.Next = world.Time + 1 / s.Frequency;
                r.Way = Vector3.Normalize(new(world.Random.NextSingle() * 2 - 1, world.Random.NextSingle() * 2 - 1, 4)) * (r.Amplitude * 400);
            }
            var left = (float)((r.Ends - world.Time) / s.Duration);
            if (left <= 0) continue;
            var force = r.Way * (left * left * (float)Math.Sin(world.Time * s.Frequency / left));
            r.Amplitude -= r.Amplitude * Math.Min(1, dt / (s.Duration * s.Frequency));
            var (from, reach) = (Centre(s.Source), s.Radius > 0 ? s.Radius : 512);
            foreach (var l in loose.Values)
                // Only what rests on something: what flies has nothing to shake it.
                if (!l.T.Sim.Removed && !l.Lost && l.Moves && l.Holder is null && l.Body.Handle is not null && PlaceOf(l) is var at && Vector3.Distance(at, from) < reach && physics.Rests(l.Body))
                    physics.Push(l.Body, force * (1 + l.Body.Mass * 0.4f) * dt, at);
        }
    }
}
