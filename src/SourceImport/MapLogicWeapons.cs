using System.Numerics;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>Crowbars and gravity guns, and what thrown things break (weapon_crowbar.cpp, basebludgeonweapon.cpp, weapon_physcannon.cpp, physics_impact_damage.cpp). People and monsters aren't hurt.</summary>
public sealed partial class MapLogic
{
    /// <summary>What somebody does with a weapon, in <see cref="Input.Swings"/>. Pull is the gravity gun's second button going down, Pulling as long as it stays down.</summary>
    public enum Act { Swing = 1, Punt = 2, Pull = 3, Pulling = 4 }

    sealed class Grip
    {
        public Loose? What;
        public Quaternion Turn;     // of the thing, as if its holder looked along x
        public float Far;
        public bool Pulling;
        public double NextPull, NextPunt, NextSwing;
    }

    const float GunReach = 250; // physcannon_tracelength
    readonly Dictionary<int, int> weapons = [];
    readonly Dictionary<int, Grip> grips = [];
    readonly List<Tracked> arms = [];
    readonly List<(Loose L, Vector3 Shove, Vector3 At)> shoves = [];
    int broughtWeapons;

    void ReadWeapons(NextMap? from)
    {
        broughtWeapons = from is { Fresh: false } ? from.Weapons : 0;
        arms.AddRange(tracked.Values.Where(t => ItemLogic.WeaponOf(t.Sim.ClassName) != 0));
    }

    ItemLogic? Arm(int weapon) => arms.Select(t => t.Sim.Logic).OfType<ItemLogic>().FirstOrDefault(i => i.Weapon == weapon);

    void GiveWeapon(int player, int which, Output o)
    {
        for (var w = ItemLogic.Crowbar; w <= ItemLogic.GravityGun; w <<= 1)
        {
            var had = weapons.GetValueOrDefault(player);
            if ((which & w) == 0 || (had & w) != 0) continue;
            weapons[player] = had | w;
            var like = arms.FirstOrDefault(t => ItemLogic.WeaponOf(t.Sim.ClassName) == w);
            var turn = like is null ? Quaternion.Identity : Rotation(like.Angles);
            o.Weapons.Add([player, w, like?.Sim.Source!.Index ?? -1, turn.X, turn.Y, turn.Z, turn.W]);
            o.Log.Add($"player {player} has a {(w == ItemLogic.Crowbar ? "crowbar" : "gravity gun")}");
        }
    }

    /// <summary>Returns the input with what gravity guns hold among the things in hands.</summary>
    Input StepWeapons(Input input, Output o)
    {
        if (arms.Count == 0 && broughtWeapons == 0) return input;
        foreach (var gone in weapons.Keys.Where(k => !players.ContainsKey(k)).ToList()) { weapons.Remove(gone); grips.Remove(gone); }
        foreach (var t in arms)
            if (t.Sim.Logic is ItemLogic { Taken: { } who } item && handed.Add(t.Sim) && players.FirstOrDefault(p => ReferenceEquals(p.Value, who)) is { Value: not null } p) GiveWeapon(p.Key, item.Weapon, o);
        if (broughtWeapons != 0) foreach (var id in players.Keys) GiveWeapon(id, broughtWeapons, o);

        foreach (var s in input.Swings)
        {
            if (s is not [var id, var what, var x, var y, var z, var dx, var dy, var dz, var far] || new Vector3(dx, dy, dz) is var way && way.Length() < 1e-4f || players.GetValueOrDefault((int)id) is not { } by) continue;
            var act = (Act)(int)what;
            if ((weapons.GetValueOrDefault((int)id) & (act == Act.Swing ? ItemLogic.Crowbar : ItemLogic.GravityGun)) == 0) continue;
            if (!grips.TryGetValue((int)id, out var grip)) grips[(int)id] = grip = new();
            (Vector3 from, way) = (new(x, y, z), Vector3.Normalize(new(dx, dy, dz)));
            switch (act)
            {
                case Act.Swing: Swung(grip, from, way, far, by, $"player {id}", o); break;
                case Act.Punt: Punt(grip, from, way, by, $"player {id}", o); break;
                case Act.Pull:
                    if (grip.What is not null) { LetGoOf(grip); Arm(ItemLogic.GravityGun)?.Say(ItemLogic.Drop); break; }
                    grip.Pulling = true;
                    Draw(grip, from, way, true, $"player {id}", o);
                    break;
                case Act.Pulling: if (grip.Pulling) Draw(grip, from, way, false, $"player {id}", o); break;
            }
        }

        List<float[]>? held = null;
        foreach (var (id, grip) in grips)
        {
            if (grip.What is not { } l) continue;
            var aim = input.Aims.FirstOrDefault(a => a.Length == 7 && (int)a[0] == id);
            // Gone, stuck behind something, or somebody took it with their hand; or the gun was put away.
            if (aim is null || l.T.Sim.Removed || l.Lost || l.Stuck || !CanGrab(l) || input.Held.Any(h => (int)h[0] == l.T.Sim.Source!.Index)) { LetGoOf(grip); continue; }
            var (from, way) = (new Vector3(aim[1], aim[2], aim[3]), Vector3.Normalize(new Vector3(aim[4], aim[5], aim[6])));
            var turn = Quaternion.Normalize(Heading(way) * grip.Turn);
            var at = from + way * grip.Far - Vector3.Transform(l.Middle, turn);
            var told = Quaternion.Normalize(turn * Quaternion.Conjugate(Rotation(l.T.Angles)));
            l.ByGun = true;
            (held ??= [.. input.Held]).Add([l.T.Sim.Source!.Index, id, at.X, at.Y, at.Z, told.X, told.Y, told.Z, told.W]);
        }
        return held is null ? input : input with { Held = [.. held] };
    }

    static Quaternion Heading(Vector3 way) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(way.Y, way.X));

    static void LetGoOf(Grip grip)
    {
        if (grip.What is { } l) l.Stuck = false;
        (grip.What, grip.Pulling) = (null, false);
    }

    /// <summary>The first thing along a line, or beside it when that meets nothing but walls (the engine sweeps a box). Null = nothing at all.</summary>
    (Loose? L, Tracked? T, Vector3 At)? Meets(Vector3 from, Vector3 way, float far, float wide)
    {
        (Loose?, Tracked?, Vector3)? first = null;
        var side = Vector3.Cross(way, MathF.Abs(way.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX);
        side = Vector3.Normalize(side) * wide;
        var up = Vector3.Normalize(Vector3.Cross(side, way)) * wide;
        foreach (var off in new[] { Vector3.Zero, side, -side, up, -up, (side + up) * 0.7f, (side - up) * 0.7f, (up - side) * 0.7f, (-side - up) * 0.7f })
        {
            // Beside it, but not around a corner.
            if (off != Vector3.Zero && physics!.Ray(from, from + off) is not null) continue;
            if (physics!.Ray(from + off, from + off + way * (off == Vector3.Zero ? far : far - wide)) is not { } hit) continue;
            var l = hit.Hit is null ? null : loose.Values.FirstOrDefault(x => x.Body == hit.Hit);
            var t = l?.T ?? (hit.Hit is null ? null : movers.FirstOrDefault(m => m.Body == hit.Hit).T);
            first ??= (l, t, hit.At);
            if (t is not null && Damage.Breaks(t.Sim)) return (l, t, hit.At);
        }
        return first;
    }

    void Swung(Grip grip, Vector3 from, Vector3 way, float far, SimEntity by, string who, Output o)
    {
        const float Range = 75, Points = 10, Force = Points * 75 * 4; // CROWBAR_RANGE, sk_plr_dmg_crowbar, CalculateMeleeDamageForce
        const double Again = 0.4;
        if (world.Time < grip.NextSwing) return;
        var hit = physics is null ? null : Meets(from, way, far > 0 ? far : Range, far > 0 ? 4 : 12);
        if (hit is null && far > 0) return; // moved through the air by hand
        grip.NextSwing = world.Time + Again;
        Arm(ItemLogic.Crowbar)?.Say(hit is null ? ItemLogic.Swing : ItemLogic.Hit);
        if (hit is not var (l, t, at) || t is null) return;
        if (l is not null) { l.Handled = true; shoves.Add((l, way * Force, at)); }
        if (Damage.Deal(world, t.Sim, Points, Damage.Club, by, Force)) o.Log.Add($"{who} hit {t.Sim.Source} with the crowbar{(t.Sim.Removed || t.Sim.Logic is BreakableLogic { Health: <= 0 } ? ": broken" : "")}");
    }

    bool GunMoves(Loose l) => CanGrab(l) && l.Logic?.AllowsGun != false;

    void Punt(Grip grip, Vector3 from, Vector3 way, SimEntity by, string who, Output o)
    {
        const double Again = 0.5;
        const int NeverPunt = 0x400000;
        if (world.Time < grip.NextPunt) return;
        grip.NextPunt = grip.NextPull = world.Time + Again;
        var gun = Arm(ItemLogic.GravityGun);
        if (grip.What is { } mine)
        {
            LetGoOf(grip);
            (mine.Launched, mine.Handled) = (true, true);
            float Chance() => (float)(world.Random.NextDouble() * 2 - 1) * 600;
            world.Throws.Enqueue((mine.T.Sim, way * LaunchSpeed(mine.Body.Mass), new(Chance(), Chance(), Chance())));
            gun?.Say(ItemLogic.Launch);
            o.Log.Add($"{who} shot off {mine.T.Sim.Source}");
            return;
        }
        var hit = physics is null ? null : Meets(from, way, GunReach, 8);
        if (hit is not var (l, t, at) || t is null) { gun?.Say(ItemLogic.Dry); return; }
        if (l is null)
        {
            const float Little = 1, Glass = 15; // physcannon_dmg_glass
            var hurt = Damage.Deal(world, t.Sim, t.Sim.ClassName.Equals("func_breakable", StringComparison.OrdinalIgnoreCase) && t.Sim.Int("material") == 0 ? Glass : Little, Damage.Crush | Damage.PhysGun, by);
            gun?.Say(hurt ? ItemLogic.Launch : ItemLogic.Dry);
            if (hurt) o.Log.Add($"{who} hit {t.Sim.Source} with the gravity gun");
            return;
        }
        if (l.Holder is not null || l.Logic?.AllowsGun == false || l.Bolted || l.Box && t.Sim.HasSpawnFlag(NeverPunt)) { gun?.Say(ItemLogic.Dry); return; }
        l.Logic?.PickUpByGun(by, true);
        gun?.Say(ItemLogic.Launch);
        if (!l.Moves) return;
        (l.Launched, l.Handled) = (true, true);
        if (way.Z < 0) way.Z *= -0.65f; // off the floor, so that it flies at whoever stands there
        shoves.Add((l, way * 15000, t.Origin + l.Pose.Offset + Vector3.Transform(l.Middle, Now(t).Turn)));
        shoves.Add((l, way * (MathF.Min(l.Body.Mass, HandsOff) * 600), at));
        o.Log.Add($"{who} knocked {t.Sim.Source} away");
    }

    /// <summary>Pickup_DefaultPhysGunLaunchVelocity.</summary>
    static float LaunchSpeed(float mass)
    {
        const float Most = 1500, Least = 700;
        var s = Math.Clamp((mass - 100) / 500, 0, 1);
        return Most + (Least - Most) * (s * s * (3 - 2 * s));
    }

    /// <summary>CWeaponPhysCannon::FindObject: what is near is taken, what is farther off is pulled nearer.</summary>
    void Draw(Grip grip, Vector3 from, Vector3 way, bool first, string who, Output o)
    {
        const float Cone = 0.97f, Strong = 4000;
        const double Again = 0.1;
        if (physics is null || grip.What is not null || world.Time < grip.NextPull) return;
        grip.NextPull = world.Time + Again;
        Vector3 Middle(Loose l) => Now(l.T) is var (at, turn) ? at + Vector3.Transform(l.Middle, turn) : default;
        var hit = Meets(from, way, GunReach * 4, 4);
        var l = hit?.L;
        var near = l is not null && Vector3.Distance(from, hit!.Value.At) <= GunReach;
        if (l is null && hit?.T is null) // nothing straight ahead
        {
            l = loose.Values.Where(x => GunMoves(x) && x.Body.Handle is not null && Middle(x) - from is var to && to.Length() is > 1 and <= GunReach && Vector3.Dot(Vector3.Normalize(to), way) >= Cone)
                .OrderBy(x => Vector3.Distance(Middle(x), from)).FirstOrDefault(x => physics.Ray(from, Middle(x), false, x.Body) is null);
            near = l is not null;
        }
        var gun = Arm(ItemLogic.GravityGun);
        if (l is null) { if (first) gun?.Say(hit?.T is null ? ItemLogic.Dry : ItemLogic.TooHeavy); return; }
        if (!GunMoves(l) || l.Holder is not null) { if (first) gun?.Say(ItemLogic.TooHeavy); return; }
        if (!near)
        {
            var pull = Vector3.Normalize(from - Middle(l)) * Strong;
            if (l.Body.Mass < 50) pull *= (l.Body.Mass + 0.5f) / 50;
            if (l.Moves) shoves.Add((l, pull, Middle(l)));
            l.Handled = true;
            return;
        }
        grip.What = l;
        grip.Pulling = l.Stuck = false;
        grip.Turn = Quaternion.Normalize(Quaternion.Conjugate(Heading(way)) * Now(l.T).Turn);
        grip.Far = 24 + 2 * (16 + l.Inner); // CGrabController::UpdateObject
        gun?.Say(ItemLogic.Grab);
        o.Log.Add($"{who} took {l.T.Sim.Source} with the gravity gun");
    }

    /// <summary>Things people threw or shot off that are fast enough to break something.</summary>
    List<(Loose L, Vector3 At, Vector3 Way)>? Fast()
    {
        const float Least = 25;
        List<(Loose, Vector3, Vector3)>? fast = null;
        foreach (var l in loose.Values)
            if (l.Handled && !(l.Holder is not null && l.ByGun) && !l.T.Sim.Removed && !l.Lost && l.Body is { Handle: not null, Still: false } && physics!.Awake(l.Body) && physics.Motion(l.Body).Way is var way && way.Length() > Least)
                (fast ??= []).Add((l, physics.Where(l.Body) is var (at, turn) ? at + Vector3.Transform(l.Middle, turn) : default, way));
        return fast;
    }

    /// <summary>CalculatePhysicsImpactDamage for both sides, when one of them lost speed.</summary>
    void Impacts(List<(Loose L, Vector3 At, Vector3 Way)>? fast, float dt, Output o)
    {
        // The game throws with a click and lets nothing held do damage. Here there is only the hand, so glass also breaks when something held is rammed into it.
        const float Ram = 90;
        const float Lost = 80, LostOnGlass = 20, Light = 2, Small = 5, FirstTimes = 10;
        const int AtOnce = 0x200, NeverBrush = 0x400, NeverProp = 0x10; // SF_BREAK_PHYSICS_BREAK_IMMEDIATELY, SF_BREAK_DONT_TAKE_PHYSICS_DAMAGE, SF_PHYSPROP_DONT_TAKE_PHYSICS_DAMAGE
        foreach (var (l, from, way) in fast ?? [])
        {
            if (l.Body.Handle is null) continue;
            var speed = way.Length();
            var lost = speed - physics!.Motion(l.Body).Way.Length();
            var held = l.Holder is not null;
            if (lost < LostOnGlass || held && speed < Ram) continue;
            var (mass, by) = (MathF.Max(l.Body.Mass, 0.1f), l.T.Sim);
            var ahead = way / speed;
            var side = Vector3.Normalize(Vector3.Cross(ahead, MathF.Abs(ahead.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX)) * l.Outer * 0.6f;
            var up = Vector3.Cross(side, ahead);
            Tracked? met = null;
            var nearest = float.MaxValue;
            foreach (var off in new[] { Vector3.Zero, side, -side, up, -up })
                if (physics.Ray(from + off, from + off + ahead * (speed * dt + l.Outer + 16), false, l.Body) is { Hit: { } body } hit && hit.Share < nearest
                    && (loose.Values.FirstOrDefault(x => x.Body == body)?.T ?? movers.FirstOrDefault(m => m.Body == body).T) is { } t && Damage.Breaks(t.Sim) && (lost >= Lost && !held || Damage.IsGlass(t.Sim)))
                    (met, nearest) = (t, hit.Share);
            if (met is not null && mass >= Light && !met.Sim.HasSpawnFlag(met.Sim.ClassName.StartsWith("func_", StringComparison.OrdinalIgnoreCase) ? NeverBrush : NeverProp))
            {
                var other = loose.GetValueOrDefault(met)?.Body.Mass ?? movers.First(m => m.T == met).Body.Mass;
                var energy = lost * lost * mass / MathF.Max(other, 1) * Scale(met.Sim);
                var points = Damage.IsGlass(met.Sim) ? GlassTable(energy) : Table(energy);
                if (mass < Small) points = MathF.Min(points, 5);
                if (met.Sim.Logic is BreakableLogic b && met.Sim.HasSpawnFlag(AtOnce)) points = b.Health + 1;
                if (Damage.Deal(world, met.Sim, points, Damage.Crush, by, speed * mass) && points > 0) o.Log.Add($"{by.Source} hit {met.Sim.Source} at {speed:0} units/s, {points:0} damage");
            }
            if (held || lost < Lost) continue;
            if (!by.HasSpawnFlag(NeverProp) || l.Box) Damage.Deal(world, by, Table(lost * lost * Scale(by)) * (l.Launched ? FirstTimes : 1), Damage.Crush, by);
            l.Launched = false;
        }

        // m_impactEnergyScale: 1 for brushes, 0.1 for props, unless the map says something else.
        static float Scale(SimEntity e) => e.Float("physdamagescale") is > 0 and var s ? s : e.ClassName.StartsWith("func_", StringComparison.OrdinalIgnoreCase) ? 1 : 0.1f;
        static float Table(float energy) => energy switch { >= 1000 * 1000 => 500, >= 500 * 500 => 100, >= 350 * 350 => 50, >= 250 * 250 => 10, >= 150 * 150 => 5, _ => 0 }; // npcLinearTable
        static float GlassTable(float energy) => energy switch { >= 250 * 250 => 500, >= 200 * 200 => 75, >= 100 * 100 => 50, >= 50 * 50 => 20, >= 25 * 25 => 10, _ => 0 }; // glassLinearTable
    }
}
