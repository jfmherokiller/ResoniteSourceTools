using System.Numerics;
using SourcePack.Base;

namespace SourceImport;

/// <summary>
/// Climbing as in the games (hl_gamemovement.cpp, and CGameMovement::LadderMove for ladders that are brushes): walk into a ladder to take hold, forward goes where you
/// look, up or down, jumping lets go. The host says how its player wants to walk and gets back how fast to move them.
/// </summary>
public sealed partial class MapLogic
{
    /// <summary>Someone the host can steer: where they look, that without up and down, where they want to walk (length up to 1), and whether they jump.</summary>
    public sealed record Walker(int Player, float[] View, float[] Facing, float[] Move, bool Jump);
    /// <summary>Held on a ladder, without gravity, at this velocity (units per second); let go = one last push, or none.</summary>
    public sealed record Climbing(int Player, bool On, float[]? Velocity);
    /// <summary>Space around a ladder in which hands reach it, on the map.</summary>
    public sealed record Ladder(float[] Mins, float[] Maxs, bool On);

    const float ClimbSpeed = 200, LadderReach = 32, Near = 16, ExitReach = 100, HalfPlayer = 16, PlayerHeight = 72;

    sealed class Way
    {
        public Tracked? Entity;
        public LadderLogic? Logic;
        public Vector3 Bottom, Top;
        /// <summary>A ladder that is a brush: climbed on whichever side someone comes from.</summary>
        public bool Brush;
        public List<Vector3> Exits = [];
        public bool On => Logic?.Enabled ?? true;
        public bool Told;
        public string Called => Entity?.Sim.Source?.ToString() ?? "a ladder brush";
    }

    sealed class Climber
    {
        public Way? On;
        /// <summary>Let go of while still walking at it: not taken again before they stop or turn.</summary>
        public Way? Left;
        public Vector3 Bottom, Top;
        public double Since, AtEnd, Stuck, Lost;
        public float Last;
    }

    readonly List<Way> ways = [];
    readonly Dictionary<int, Climber> climbers = [];

    void ReadLadders()
    {
        foreach (var t in tracked.Values)
            if (t.Sim.Logic is LadderLogic { Ends: var (bottom, top) } logic) ways.Add(new() { Entity = t, Logic = logic, Bottom = bottom, Top = top, Told = logic.Enabled });
        // Half-Life 2 and what is built on it climb nothing else; the brushes are left over from older maps then.
        if (ways.Count == 0)
            foreach (var b in data.Ladders) ways.Add(new() { Bottom = new(b[0], b[1], b[2]), Top = new(b[3], b[4], b[5]), Brush = true, Told = true });
        foreach (var e in world.Entities)
        {
            if (!e.ClassName.Equals("info_ladder_dismount", StringComparison.OrdinalIgnoreCase) || e.Source is not { } source || !source.TryGetVector("origin", out var at)) continue;
            foreach (var w in ways)
                if (!w.Brush && (e.Get("target") is not { Length: > 0 } to || to.Equals(w.Entity!.Sim.Name, StringComparison.OrdinalIgnoreCase)) && Vector3.Distance(at, On(w.Bottom, w.Top, at)) < ExitReach) w.Exits.Add(at);
        }
    }

    static Vector3 On(Vector3 a, Vector3 b, Vector3 p) => a + (b - a) * Math.Clamp(Vector3.Dot(p - a, b - a) / (b - a).LengthSquared(), 0, 1);

    Ladder[] DescribeLadders() => [.. ways.Select(w =>
    {
        Vector3 low = Vector3.Min(w.Bottom, w.Top), high = Vector3.Max(w.Bottom, w.Top), around = w.Brush ? new(8, 8, 0) : new(24, 24, 0);
        (low, high) = (low - around, high + around + (w.Brush ? default : new(0, 0, PlayerHeight)));
        return new Ladder([low.X, low.Y, low.Z], [high.X, high.Y, high.Z], w.On);
    })];

    Vector3 Along(Way w, Vector3 at) => w.Entity is { } e ? Carried(e.Parent, at, Quaternion.Identity).At : at;

    void StepLadders(Input input, Output o)
    {
        if (ways.Count == 0) return;
        for (var i = 0; i < ways.Count; i++)
            if (ways[i].On != ways[i].Told) o.Ladders.Add([i, (ways[i].Told = ways[i].On) ? 1 : 0]);
        foreach (var (id, c) in climbers)
            if (c.On is not null && input.Walkers.All(w => w.Player != id)) LetGo(id, c, o, "stops walking", null); // flying, holding on by hand, or gone
        foreach (var w in input.Walkers)
        {
            if (input.Players.FirstOrDefault(p => (int)p[0] == w.Player) is not { } feet) continue;
            var at = new Vector3(feet[1], feet[2], feet[3]);
            if (!climbers.TryGetValue(w.Player, out var c)) climbers[w.Player] = c = new();
            Vector3 view = Unit(new(w.View)), facing = Unit(new(w.Facing[0], w.Facing[1], 0)), move = new(w.Move[0], w.Move[1], 0);
            if (move.Length() > 1) move = Unit(move);
            if (c.On is null) TakeHold(w.Player, c, at, view, facing, move, o);
            if (c.On is not null) ClimbOn(w, c, at, view, facing, move, Math.Clamp(input.Dt, 0, 0.25), o);
        }
    }

    static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-8f ? Vector3.Normalize(v) : default;

    void TakeHold(int player, Climber c, Vector3 at, Vector3 view, Vector3 facing, Vector3 move, Output o)
    {
        // Only forward: nobody backs onto a ladder (CheckLadderAutoMountCone).
        var forward = Vector3.Dot(move, facing);
        Way? found = null;
        (Vector3 Bottom, Vector3 Top) line = default;
        var best = float.MaxValue;
        if (forward > 0.3f && forward > move.Length() * 0.7f)
            foreach (var w in ways)
                if (w.On && (w.Brush ? AtBrush(w, at, facing) : AtLine(w, at, view, facing)) is { } l && Vector3.Distance(at, On(l.Bottom, l.Top, at)) is var far && far < best) (found, line, best) = (w, l, far);
        if (c.Left is { } left && ((On(left.Bottom, left.Top, at) - at) with { Z = 0 }) is var to
            && (forward <= 0.3f || to.Length() > LadderReach && Vector3.Dot(Unit(to), facing) < 0.3f)) c.Left = null;
        if (found is null) return;
        if (c.Left == found) return;
        if (found.Logic is { OnlyTells: true } sign)
        {
            c.Left = found;
            sign.Climbed(players[player], true);
            return;
        }
        (c.On, c.Left, c.Bottom, c.Top, c.Since, c.AtEnd, c.Stuck, c.Lost, c.Last) = (found, null, line.Bottom, line.Top, 0, 0, 0, 0, float.NaN);
        found.Logic?.Climbed(players[player], true);
        o.Log.Add($"player {player} takes hold of {found.Called} at {At(at)}, {found.Exits.Count} ways off");
    }

    (Vector3 Bottom, Vector3 Top)? AtLine(Way w, Vector3 at, Vector3 view, Vector3 facing)
    {
        Vector3 bottom = Along(w, w.Bottom), top = Along(w, w.Top), closest = On(bottom, top, at), to = closest - at;
        var far = to.Length();
        if (far > LadderReach) return null;
        // The engine wants 15 degrees; a head in a headset isn't as steady as a mouse.
        var flat = Unit(new(to.X, to.Y, 0));
        var toward = far < 4 || Vector3.Dot(flat, facing) > 0.86f;
        // At an end, looking along it is enough: down into a hatch.
        var axis = Unit(top - bottom);
        var end = Vector3.Distance(at, top) < Near && Vector3.Dot(view, -axis) > 0.4f || Vector3.Distance(at, bottom) < Near && Vector3.Dot(view, axis) > 0.4f;
        if (!toward && !end) return null;
        var chest = new Vector3(0, 0, PlayerHeight / 2);
        return far > 4 && walls is not null && walls.Trace(at + chest, closest + chest) < 0.99f ? null : (bottom, top);
    }

    static (Vector3 Bottom, Vector3 Top)? AtBrush(Way w, Vector3 at, Vector3 facing)
    {
        if (at.Z < w.Bottom.Z - PlayerHeight || at.Z > w.Top.Z - 4) return null;
        var face = new Vector3(Math.Clamp(at.X, w.Bottom.X, w.Top.X), Math.Clamp(at.Y, w.Bottom.Y, w.Top.Y), at.Z);
        var off = at - face;
        var far = off.Length();
        if (far > HalfPlayer + 8 || far > 0.1f && Vector3.Dot(Unit(off), facing) > -0.7f) return null;
        var stand = far > 0.1f ? face + Unit(off) * HalfPlayer : at;
        return (stand with { Z = w.Bottom.Z }, stand with { Z = w.Top.Z });
    }

    void ClimbOn(Walker who, Climber c, Vector3 at, Vector3 view, Vector3 facing, Vector3 move, double dt, Output o)
    {
        var way = c.On!;
        if (!way.On) { LetGo(who.Player, c, o, "loses", null); return; }
        if (!way.Brush) (c.Bottom, c.Top) = (Along(way, way.Bottom), Along(way, way.Top));
        c.Since += dt;
        float forward = Vector3.Dot(move, facing), side = Vector3.Dot(move, new(facing.Y, -facing.X, 0));
        if (who.Jump && c.Since > 0.2)
        {
            var leap = (forward < -0.1f ? -view : view) * ClimbSpeed;
            if (view.Z >= 0) leap.Z += 50;
            LetGo(who.Player, c, o, "jumps off", leap);
            return;
        }
        var length = Vector3.Distance(c.Bottom, c.Top);
        var up = Unit(c.Top - c.Bottom);
        var s = Vector3.Dot(at - c.Bottom, up);
        var off = On(c.Bottom, c.Top, at) - at;
        c.Lost = off.Length() > 40 ? c.Lost + dt : 0;
        if (off.Length() > 150 || c.Lost > 0.5) { LetGo(who.Player, c, o, $"is {off.Length():0} units away and loses", null); return; }

        var speed = 0f;
        if (move.Length() > 0.15f)
        {
            // CHL2GameMovement::LadderMove: up, unless they aim clearly at the bottom.
            var wish = Unit(view * forward + new Vector3(facing.Y, -facing.X, 0) * side);
            var flat = MathF.Abs(c.Top.Z - c.Bottom.Z) < 64 ? 0 : 0.3f;
            speed = Vector3.Dot(up, wish) < -flat ? -1 : 1;
        }
        // The floor or a ceiling can stop someone a little before the line's end.
        c.Stuck = speed != 0 && c.Since > 0.3 && MathF.Abs(s - c.Last) < 20 * dt ? c.Stuck + dt : 0;
        c.Last = s;
        var stopped = c.Stuck > 0.25;
        bool atTop = s > length - (stopped ? 40 : 4), atBottom = s < (stopped ? 40 : 4);
        var arrived = speed > 0 && atTop || speed < 0 && atBottom;
        c.AtEnd = arrived ? c.AtEnd + dt : 0;
        if (speed != 0 && (atTop || atBottom) && c.Since > 0.4)
        {
            var exits = way.Exits.Select(e => Along(way, e)).Where(e => Vector3.Distance(e, at) < ExitReach && MathF.Abs(e.Z - at.Z) < 48).ToList();
            var ahead = exits.Select(e => (At: e, Dot: Vector3.Dot(Unit(new(e.X - at.X, e.Y - at.Y, 0)), Unit(move)))).Where(e => e.Dot > 0.5f).OrderByDescending(e => e.Dot).ToList();
            if (ahead.Count > 0) { StepOff(ahead[0].At); return; }
            // The game waits for the "use" key here; there is none.
            if (arrived && c.AtEnd > 0.35)
            {
                if (atTop && exits.Count > 0) StepOff(exits.MinBy(e => Vector3.Distance(e, at)));
                else LetGo(who.Player, c, o, atTop ? "climbs over the top of" : "steps off", atTop ? facing * 120 + new Vector3(0, 0, 150) : null);
                return;
            }
        }
        var velocity = up * (arrived ? 0 : speed * ClimbSpeed * MathF.Min(1, move.Length()));
        var back = off * 6;
        velocity += back.Length() > 150 ? Unit(back) * 150 : back;
        o.Climbs.Add(new(who.Player, true, [velocity.X, velocity.Y, velocity.Z]));

        void StepOff(Vector3 to)
        {
            o.Jumps.Add(new(who.Player, [to.X, to.Y, to.Z], null));
            LetGo(who.Player, c, o, $"steps off to {At(to)} from", null);
        }
    }

    void LetGo(int player, Climber c, Output o, string how, Vector3? push)
    {
        var way = c.On!;
        (c.On, c.Left) = (null, way);
        o.Climbs.Add(new(player, false, push is { } p ? [p.X, p.Y, p.Z] : null));
        o.Log.Add($"player {player} {how} {way.Called}");
        if (players.TryGetValue(player, out var sim)) way.Logic?.Climbed(sim, false);
    }
}
