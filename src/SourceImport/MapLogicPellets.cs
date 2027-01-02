using System.Numerics;
using SourcePack.Portal2;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>High energy pellets: no weight and no friction, so their way is worked out here instead of by the physics, which only says what they meet.</summary>
public sealed partial class MapLogic
{
    sealed class Pellet
    {
        public required Tracked T;
        public SimEntity? Live;
        public double Silent;
    }

    List<Pellet>? pellets;

    /// <summary>For tests.</summary>
    internal bool InSolid(Vector3 at) => walls?.IsSolid(at) == true;

    void StepPellets(double dt, Output o)
    {
        const double Step = 1 / 60.0;
        pellets ??= [.. tracked.Values.Where(t => t.Sim.ClassName == SourceEntities.Pellets.ClassName).Select(t => new Pellet { T = t })];
        foreach (var p in pellets)
        {
            if (p.Live is { } gone && (gone.Removed || !ReferenceEquals(gone, p.T.Sim)))
            {
                p.Live = null;
                world.Sounds.Enqueue(new(gone, PelletLogic.Loop, SoundAction.Stop));
                Feel(p, gone, false);
                (gone.Logic as PelletLogic)?.From?.Lost();
            }
            if (p.T.Sim is not { Removed: false, Logic: PelletLogic ball } sim) continue;
            if (p.Live is null)
            {
                if (ball.From?.Self.Source is not { } from || !tracked.TryGetValue(from.Index, out var launcher)) continue;
                p.Live = sim;
                var (at, turn) = Now(launcher);
                ball.Launch(at, Vector3.Transform(Vector3.UnitX, turn));
                if (told.Add($"pellet {from.Index}")) o.Log.Add(FormattableString.Invariant($"{launcher.Sim.Source} sends out an energy ball at {At(at)}, {ball.Way.Length():0} units/s, {ball.Left ?? -1:0} s"));
            }
            p.Silent -= dt;
            var left = Math.Clamp(dt, 0, 0.25);
            while (left > 1e-6 && !sim.Removed)
            {
                var part = Math.Min(left, Step);
                left -= part;
                Fly(p, ball, (float)part, o);
                Feel(p, sim, true);
                if (!ball.Ages(part)) o.Log.Add($"an energy ball's time was up at {At(ball.Position)}");
            }
        }
    }

    void Fly(Pellet p, PelletLogic ball, float dt, Output o)
    {
        const float R = PelletLogic.Radius, Quiet = 0.1f;
        var (at, way) = (ball.Position, ball.Way);
        var left = way.Length() * dt;
        for (var turns = 0; left > 1e-4f && turns < 6; turns++)
        {
            var ahead = Vector3.Normalize(way);
            var go = left;
            // Where the ball touches what its middle flies towards.
            Vector3? wall = null;
            var far = left + R * 4;
            if (physics?.Ray(at, at + ahead * far) is { Share: > 0 } hit)
            {
                var normal = Vector3.Dot(hit.Normal, ahead) > 0 ? -hit.Normal : hit.Normal;
                var into = -Vector3.Dot(normal, ahead);
                if (into > 1e-3f && MathF.Max(0, hit.Share * far - R / into) is var until && until < go) (go, wall) = (until, normal);
            }
            // A portal before that wall.
            Gate? door = null;
            foreach (var g in gates)
            {
                if (g.Other is null || -Vector3.Dot(ahead, g.Ahead) is var toward && toward < 1e-3f) continue;
                var from = g.Local(at);
                var until = MathF.Max(0, (from.X - R) / toward);
                if (from.X < 0 || until > go + 1) continue;
                var there = g.Local(at + ahead * until);
                if (MathF.Abs(there.Y) < g.Logic.HalfWidth && MathF.Abs(there.Z) < g.Logic.HalfHeight) (door, go) = (g, until);
            }
            at += ahead * go;
            left -= go;
            if (door is { Other: { } to })
            {
                var inside = door.Local(at);
                at = to.At + Vector3.Transform(new Vector3(R + 1, -inside.Y, inside.Z), to.Turn);
                way = Vector3.Transform(way, door.Through);
                ball.WentThrough();
                door.Logic.Took(p.T.Sim, false, to.Logic);
                o.Log.Add($"an energy ball went through {door.T.Sim.Source} to {to.T.Sim.Source}");
            }
            else if (wall is { } normal)
            {
                way -= 2 * Vector3.Dot(way, normal) * normal;
                if (p.Silent <= 0) { ball.Bounced(); p.Silent = Quiet; }
            }
        }
        ball.Fly(at, way);
    }

    /// <summary>Sets off the triggers it is in, those of catchers above all.</summary>
    void Feel(Pellet p, SimEntity sim, bool there)
    {
        var id = -2 - p.T.Sim.Source!.Index;
        foreach (var (trigger, volume) in sensors)
        {
            var isIn = there && !sim.Removed && !trigger.Sim.Removed && sim.Logic is PelletLogic ball && Meets(trigger, volume, ball.Position, new(PelletLogic.Radius));
            if (isIn && inside.Add((trigger.Sim, id))) world.StartTouch(trigger.Sim, sim);
            else if (!isIn && inside.Remove((trigger.Sim, id))) world.EndTouch(trigger.Sim, sim);
        }
    }
}
