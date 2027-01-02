using System.Numerics;
using System.Runtime.InteropServices;
using SourceEntities;
using SourceGltf;
using SourcePack.Base;
using SourcePack.Portal2;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary><see cref="Solids"/> as saved with a map: corner points as little-endian floats.</summary>
/// <param name="Entities">Solid entity → shape.</param>
public sealed record PhysicsData(byte[][] World, byte[] Terrain, PhysicsData.Shape[] Shapes, Dictionary<int, int> Entities)
{
    public sealed record Shape(byte[][] Hulls, float Mass);
    /// <summary><see cref="Solids.Follower"/>.</summary>
    public sealed record Follower(int Entity, int Shape, int Bone, float[] At);
    public Follower[] Followers { get; init; } = [];

    static byte[] Pack(IEnumerable<Vector3> p) => MapLogicData.Bytes([.. p.SelectMany(v => new[] { v.X, v.Y, v.Z })]);
    public static Vector3[] Read(byte[] b) => MemoryMarshal.Cast<byte, Vector3>(b).ToArray();
    public static PhysicsData Of(Solids s) => new([.. s.World.Select(Pack)], Pack(s.Triangles), [.. s.Shapes.Select(x => new Shape([.. x.Hulls.Select(Pack)], x.Mass))], new(s.Entities)) { Followers = [.. s.Followers.Select(f => new Follower(f.Entity, f.Shape, f.Bone, [f.At.X, f.At.Y, f.At.Z]))] };
}

// Loose things. The rigid bodies live in PhysicsWorld; here the map's entities become bodies, and what bodies do goes back out as moves.
public sealed partial class MapLogic
{
    const float PersonAround = 18; // a little more than the engine's 16: Resonite stops people at the thing's own collider, and they have to reach it
    const float HandsOff = 250;    // kg, physcannon_maxmass
    const float FastestThrow = 600;

    sealed class Loose
    {
        public required Tracked T;
        public required PhysicsWorld.Body Body;
        public required bool Box; // func_physbox, in its own class of flags
        /// <summary>The middle of its shape from its origin, and how far that reaches on every side.</summary>
        public Vector3 Middle;
        public float Inner;
        public bool Bolted;       // tied to something in a way that isn't simulated
        public int? Holder;
        public Vector3 HeldAt, Throw;
        public Quaternion HeldTurn;
        /// <summary>For how long something has kept it from the hand.</summary>
        public float Away;
        /// <summary>Since it's in a hand: where it was a step ago, where it was last outside of walls, and the portal it is held through.</summary>
        public Vector3? Carried;
        public (Vector3 At, Quaternion Turn)? Free;
        public Gate? Beyond;
        public Pose Pose = Pose.Rest;
        public bool CanGrab, Lost, Handled;
        /// <summary>Held by a gravity gun; shot off by one and nothing met since; dropped because it was stuck.</summary>
        public bool ByGun, Launched, Stuck;
        /// <summary>From its middle to its farthest corner.</summary>
        public float Outer;
        /// <summary>Where it goes as soon as it's let go.</summary>
        public (Vector3 At, Quaternion Turn)? Sent;
        public PhysicsPropLogic? Logic => T.Sim.Logic as PhysicsPropLogic;
        public bool Moves => !Bolted && Logic is not { MotionEnabled: false };
    }

    PhysicsWorld? physics;
    readonly Dictionary<Tracked, Loose> loose = [];
    readonly List<(Tracked T, PhysicsWorld.Body Body)> movers = [];
    readonly Dictionary<int, PhysicsWorld.Body> people = []; // players by number, characters as in 'inside'
    readonly List<(Tracked E, MapLogicData.Brush Volume)> sensors = []; // triggers that things set off
    float bottom = float.MinValue; // below it something is lost

    float ScaleOf(Tracked t) => t.Sim.Get("model") is ['*', ..] ? 1 : t.Sim.Float("modelscale") is var s and > 0 ? s : 1;

    void ReadPhysics()
    {
        if (data.Physics is not { } d || !tracked.Values.Any(t => t.Sim.Source is { } e && (GltfExporter.IsLoose(e) && d.Entities.ContainsKey(e.Index) || GltfExporter.NeedsSolids(e)))) return;
        physics = new();
        var low = float.MaxValue;
        foreach (var w in d.World)
        {
            var corners = PhysicsData.Read(w);
            physics.AddWall(corners);
            foreach (var c in corners) low = MathF.Min(low, c.Z);
        }
        var terrain = PhysicsData.Read(d.Terrain);
        physics.AddTerrain(terrain);
        foreach (var c in terrain) low = MathF.Min(low, c.Z);

        var shapes = new Dictionary<(int, float, float), (BepuPhysics.Collidables.TypedIndex Shape, Vector3 Centre, BepuPhysics.BodyInertia Inertia, float Mass)?>();
        foreach (var (index, number) in d.Entities.OrderBy(e => e.Key))
        {
            if (!tracked.TryGetValue(index, out var t) || number < 0 || number >= d.Shapes.Length) continue;
            var e = t.Sim.Source!;
            var isLoose = GltfExporter.IsLoose(e) && t.Parent is null; // on a parent it goes where that goes
            var factor = t.Sim.Float("massScale") is var m and > 0 ? m : 1;
            var key = (number, ScaleOf(t), factor); // the weight is part of a shape's inertia
            if (!shapes.TryGetValue(key, out var shape))
                shapes[key] = shape = physics.AddShape([.. d.Shapes[number].Hulls.Select(PhysicsData.Read)], ScaleOf(t), d.Shapes[number].Mass * factor);
            if (shape is not { } s) continue;
            var box = e.ClassName.StartsWith("func_", StringComparison.OrdinalIgnoreCase);
            var body = new PhysicsWorld.Body
            {
                Kind = !isLoose ? PhysicsWorld.Kind.Mover : t.Sim.HasSpawnFlag(box ? 0x4000 : 0x4) ? PhysicsWorld.Kind.Litter : PhysicsWorld.Kind.Loose,
                Mass = s.Mass, Shape = s.Shape, Centre = s.Centre, Inertia = s.Inertia,
            };
            var (at, turn) = Now(t);
            physics.Put(body, at, turn);
            if (isLoose)
            {
                var corners = d.Shapes[number].Hulls.SelectMany(h => PhysicsData.Read(h)).ToList();
                Vector3 least = corners.Aggregate(Vector3.Min) * ScaleOf(t), most = corners.Aggregate(Vector3.Max) * ScaleOf(t), size = most - least;
                loose[t] = new() { T = t, Body = body, Box = box, Middle = (least + most) / 2, Inner = MathF.Min(size.X, MathF.Min(size.Y, size.Z)) / 2, Outer = size.Length() / 2 };
                t.Moves = true;
            }
            else { movers.Add((t, body)); if (Solid(t)) physics.Enter(body, true, false); }
        }
        ReadFollowers(d);
        bottom = low - 1000;
        foreach (var (t, volume, _) in volumes) if (t.Sim.Logic is FloorButtonLogic || t.Sim.Logic is TriggerLogic && (t.Sim.HasSpawnFlag(8) || t.Sim.HasSpawnFlag(64))) sensors.Add((t, volume));
        foreach (var (t, body) in movers) // CFuncVPhysicsClip::EntityPassesFilter
            if (t.Sim.ClassName.Equals("func_clip_vphysics", StringComparison.OrdinalIgnoreCase) && t.Sim.Get("filtername") is { Length: > 0 } f && world.Find(f)?.Logic is FilterLogic filter)
                body.Only = [.. loose.Values.Where(l => filter.Passes(l.T.Sim)).Select(l => l.Body)];
        var ties = Ties();
        foreach (var l in loose.Values) Enter(l);
        stuck.AddRange(tracked.Values.Where(t => t.Parent is null && !loose.ContainsKey(t) && t.Sim.Source is { } e && GltfExporter.IsLoose(e) && t.Sim.Logic is PhysicsPropLogic { MotionEnabled: false }));
        foreach (var (held, one, two, at, axis) in ties) Join(held, one, two, at, axis);
        foreach (var (held, one, two, a, b, length) in chains) JoinRope(held, one, two, a, b, length);
        foreach (var l in loose.Values) l.CanGrab = CanGrab(l);
        pairs = [.. world.Entities.Select(e => e.Logic).OfType<CollisionPairLogic>()];
        KeepApart();
    }

    readonly List<(SimEntity Self, Tracked? One, Tracked Two)> springs = [];
    readonly Dictionary<SimEntity, (Vector3 A, Vector3 B, float Length)> strung = [];

    /// <summary>CPhysicsSpring: pulls two things together when they are farther apart than 'length', and pushes them apart when nearer unless it only minds being stretched (flag 1).</summary>
    void Pull(float dt)
    {
        const int OnlyStretched = 1;
        const float Hardest = 3000; // units per second squared: a cord that was pulled far shouldn't shoot back
        foreach (var (self, one, two) in springs)
        {
            if (self.Removed || one?.Sim.Removed == true || two.Sim.Removed) continue;
            var ((onAt, onTurn), (at, turn)) = (one is null ? (Vector3.Zero, Quaternion.Identity) : Now(one), Now(two));
            if (!strung.TryGetValue(self, out var s))
            {
                // Its own place is the end on the first thing, 'springaxis' the one on the second, or the other way round: whichever fits.
                Vector3 a = self.Vector("origin"), b = self.Vector("springaxis");
                if (Vector3.Distance(a, at) < Vector3.Distance(b, at)) (a, b) = (b, a);
                strung[self] = s = (Vector3.Transform(a - onAt, Quaternion.Conjugate(onTurn)), Vector3.Transform(b - at, Quaternion.Conjugate(turn)), self.Float("length") is > 0 and var l ? l : Vector3.Distance(a, b));
            }
            Vector3 from = onAt + Vector3.Transform(s.A, onTurn), to = at + Vector3.Transform(s.B, turn), way = to - from;
            var (far, off) = (way.Length(), way.Length() - s.Length);
            if (far < 0.1f || off <= 0 && self.HasSpawnFlag(OnlyStretched)) continue;
            way /= far;
            foreach (var (t, place, sign) in new[] { (two, to, -1f), (one, from, 1f) })
            {
                if (t is null || !loose.TryGetValue(t, out var l) || l.Holder is not null || !l.Moves) continue;
                var (force, parting) = (self.Float("constant", 50) * off, Vector3.Dot(physics!.Motion(l.Body).Way, way) * -sign);
                var pull = Math.Clamp(force / MathF.Max(l.Body.Mass, 0.5f) + parting * self.Float("damping", 2), -Hardest, Hardest);
                physics.Push(l.Body, way * (sign * pull * l.Body.Mass * dt), place);
            }
        }
    }

    /// <summary>A trigger or a script puts something or somebody elsewhere. What is in a hand comes out of it there.</summary>
    void Send(SimEntity who, Vector3 to, Vector3? angles)
    {
        if (LooseOf(who) is { Holder: not null } l)
        {
            l.Sent = (to, angles is { } a ? Rotation(a) : Now(l.T).Turn);
            l.Logic?.SlipAway();
            return;
        }
        Put(who, to, angles);
    }

    CollisionPairLogic[] pairs = [];
    readonly Dictionary<CollisionPairLogic, bool> apart = [];

    void KeepApart()
    {
        PhysicsWorld.Body? BodyOf(SimEntity? e) => e?.Source is { } s && tracked.TryGetValue(s.Index, out var t) ? loose.TryGetValue(t, out var l) ? l.Body : movers.FirstOrDefault(m => m.T == t).Body : null;
        foreach (var p in pairs)
        {
            if (apart.GetValueOrDefault(p) == p.Apart) continue;
            apart[p] = p.Apart;
            if (BodyOf(p.One) is not { } one || BodyOf(p.Two) is not { } two || one == two) continue;
            if (p.Apart) { one.Apart.Add(two); two.Apart.Add(one); } else { one.Apart.Remove(two); two.Apart.Remove(one); }
        }
    }

    /// <summary>phys_hinge and phys_ballsocket become joints. What the other kinds hold would fall down here, so it stays where it is.</summary>
    List<(Tie Held, Tracked? One, Tracked Two, Vector3 At, Vector3? Axis)> Ties()
    {
        var ties = new List<(Tie, Tracked?, Tracked, Vector3, Vector3?)>();
        chains.Clear();
        foreach (var c in tracked.Values.Where(t => t.Sim.ClassName.StartsWith("phys_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            Tracked? Find(string key) => c.Sim.Get(key) is { Length: > 0 } name && world.Find(name)?.Source is { } s ? tracked.GetValueOrDefault(s.Index) : null;
            Tracked? one = Find("attach1"), two = Find("attach2");
            if (two is null || !loose.ContainsKey(two)) (one, two) = (two, one);
            if (two is null || !loose.ContainsKey(two)) continue;
            var held = new Tie(c.Sim, two.Sim);
            if (c.Sim.Logic is ConstraintLogic) tied.Add(held);
            switch (c.Sim.ClassName.ToLowerInvariant())
            {
                case "phys_hinge":
                    var axis = c.Sim.Vector("hingeaxis") - c.Origin; // a second point on it
                    ties.Add((held, one, two, c.Origin, axis.LengthSquared() > 1e-4f ? Vector3.Normalize(axis) : Vector3.UnitZ));
                    break;
                case "phys_spring": if (!springs.Any(s => s.Self == c.Sim)) springs.Add((c.Sim, one, two)); break;
                // CLengthConstraint: a chain from its own place to 'attachpoint', such as those of a swing.
                case "phys_lengthconstraint":
                    Vector3 from = c.Origin, to = c.Sim.Vector("attachpoint");
                    var length = Vector3.Distance(from, to) + c.Sim.Float("addlength");
                    chains.Add(two == Find("attach2") ? (held, one, two, from, to, length) : (held, one, two, to, from, length));
                    break;
                case "phys_ballsocket": ties.Add((held, one, two, c.Origin, null)); break;
                case "phys_ragdollmagnet" or "phys_convert" or "phys_magnet" or "phys_thruster" or "phys_torque" or "phys_motor" or "phys_keepupright": break;
                default:
                    foreach (var t in new[] { one, two }) if (t is not null && loose.TryGetValue(t, out var l)) Bolt(held, l);
                    break;
            }
        }
        return ties;
    }

    readonly List<(Tie Held, Tracked? One, Tracked Two, Vector3 A, Vector3 B, float Length)> chains = [];

    /// <summary>What a constraint does here: a joint, or things kept where they are because its kind isn't simulated.</summary>
    sealed class Tie(SimEntity self, SimEntity what)
    {
        public SimEntity Self => self;
        public SimEntity What => what;
        public object? Joint;
        public readonly List<Loose> Bolted = [];
    }
    readonly List<Tie> tied = [];

    void Bolt(Tie held, Loose l) { l.Bolted = true; held.Bolted.Add(l); }

    /// <summary>A map that breaks one means what hangs on it to fall.</summary>
    void LetGo(Output o)
    {
        for (var i = tied.Count - 1; i >= 0; i--)
        {
            var t = tied[i];
            // Waiting in a point_template, both are away.
            if (t.Self.Logic is ConstraintLogic { Holds: true } || t.Self.Removed && t.What.Removed) continue;
            tied.RemoveAt(i);
            if (t.Joint is { } joint) physics!.Unjoin(joint);
            foreach (var l in t.Bolted) l.Bolted = tied.Any(x => x.Bolted.Contains(l));
            o.Log.Add($"{t.Self.Source} lets go");
        }
    }

    void JoinRope(Tie held, Tracked? one, Tracked two, Vector3 a, Vector3 b, float length)
    {
        var other = one is null ? null : loose.TryGetValue(one, out var l) ? l.Body : movers.FirstOrDefault(m => m.T == one).Body;
        if (one is not null && other is null) { Bolt(held, loose[two]); physics!.SetStill(loose[two].Body, true); return; }
        held.Joint = physics!.JoinRope(other, loose[two].Body, a, b, length);
    }

    void Join(Tie held, Tracked? one, Tracked two, Vector3 at, Vector3? axis)
    {
        var other = one is null ? null : loose.TryGetValue(one, out var l) ? l.Body : movers.FirstOrDefault(m => m.T == one).Body;
        if (one is not null && other is null) { Bolt(held, loose[two]); physics!.SetStill(loose[two].Body, true); return; } // hangs on something without a shape
        held.Joint = physics!.Join(other, loose[two].Body, at, axis);
    }

    const int MostCopies = 16; // of one thing at a time
    readonly Dictionary<Tracked, List<Tracked>> copies = [];
    readonly List<int[]> copied = [];

    /// <summary>A soda machine gives more than one can. A copy is numbered on from the map's own entities.</summary>
    Entity? Another(Entity original)
    {
        if (physics is null || !tracked.TryGetValue(original.Index, out var t) || !loose.TryGetValue(t, out var l)) return null;
        if (!copies.TryGetValue(t, out var made)) copies[t] = made = [];
        if (made.FirstOrDefault(c => c.Sim.Removed) is { } gone) return gone.Sim.Source;
        if (made.Count >= MostCopies) return null;
        var e = new Entity(tracked.Keys.Max() + 1, original.KeyValues);
        var copy = tracked[e.Index] = new() { Sim = t.Sim, Origin = t.Origin, Angles = t.Angles, Moves = true };
        made.Add(copy);
        watched.Add(copy);
        var body = new PhysicsWorld.Body { Kind = l.Body.Kind, Mass = l.Body.Mass, Shape = l.Body.Shape, Centre = l.Body.Centre, Inertia = l.Body.Inertia };
        foreach (var (_, m) in movers) if (m.Only?.Contains(l.Body) == true) m.Only.Add(body);
        loose[copy] = new() { T = copy, Body = body, Box = l.Box, Middle = l.Middle, Inner = l.Inner, Outer = l.Outer };
        if (litThings.FirstOrDefault(x => x.T == t) is { } lit) litThings.Add(new() { T = copy, Centre = lit.Centre, Base = lit.Base });
        if (skins.ContainsKey(t)) skins[copy] = int.MinValue; // it looks like the first one did when it was copied
        copied.Add([e.Index, original.Index]);
        return e;
    }

    /// <summary>Spawned again: it begins where the map has it, wherever the last one went.</summary>
    void StartOver(Tracked t)
    {
        if (!loose.TryGetValue(t, out var l)) return;
        physics!.Leave(l.Body);
        physics.Put(l.Body, t.Origin, Rotation(t.Angles));
        (l.Pose, l.Lost, l.Handled, l.Holder, l.CanGrab) = (Pose.Rest, false, false, null, false);
    }

    static bool Solid(Tracked t) => Chain(t).All(up => !up.Sim.Removed && up.Pose.Visible) && t.Sim.Logic is not (ToggleBrushLogic { On: false } or DynamicPropLogic { Visible: false });

    void Enter(Loose l)
    {
        if (l.T.Sim.Removed) return;
        physics!.Enter(l.Body, !l.Moves, l.Logic is { Asleep: true });
    }

    bool CanGrab(Loose l) => !l.T.Sim.Removed && !l.Bolted && !l.Body.Hinged && l.Body.Mass <= HandsOff && l.Logic?.CanPickUp != false;

    /// <summary>All that might ever be picked up.</summary>
    IEnumerable<int[]> Grabbables() => loose.Values.Where(l => !l.Bolted && !l.Body.Hinged && l.Body.Mass <= HandsOff && !(l.Box ? l.T.Sim.HasSpawnFlag(0x200000) : l.T.Sim.HasSpawnFlag(0x200))).Select(l => new[] { l.T.Sim.Source!.Index, l.CanGrab ? 1 : 0 });

    double physicsTime;
    readonly List<Tracked> stuck = []; // the map may free them, but without a shape they can't fall
    readonly Dictionary<Loose, (double Since, Vector3 From)> freed = [];

    /// <summary>What the map itself lets go (EnableMotion) is meant to be seen falling: whether it did, and where it ended, goes into the report.</summary>
    void TellFreed(Output o)
    {
        const double Long = 15;
        for (var i = stuck.Count - 1; i >= 0; i--)
        {
            if (stuck[i].Sim.Logic is not PhysicsPropLogic { MotionEnabled: true }) continue;
            if (!stuck[i].Sim.Removed) Check(o, $"{stuck[i].Sim.Source} was let go, but its model has no shape to fall with, so it stays where it is");
            stuck.RemoveAt(i);
        }
        foreach (var (l, (since, from)) in freed.ToList())
        {
            var lies = !physics!.Awake(l.Body);
            if (!l.T.Sim.Removed && !l.Lost && l.Holder is null && !lies && world.Time - since < Long) continue;
            freed.Remove(l);
            if (l.T.Sim.Removed || l.Lost || l.Holder is not null) continue;
            o.Log.Add($"{l.T.Sim.Source} was let go at {At(from)} and {(lies ? "lies" : "is still moving")} at {At(l.T.Origin + l.Pose.Offset)} after {(world.Time - since).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s");
        }
    }

    void StepPhysics(Input input, Output o)
    {
        var dt = (float)Math.Clamp(input.Dt, 0, 0.25);
        if (dt <= 0) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        LetGo(o);
        Hold(input, dt, o);
        foreach (var (t, body) in movers)
        {
            if (!Solid(t)) { physics!.Leave(body); continue; }
            var (at, turn) = Now(t); // where the host shows it, one step behind the logic
            if (body.Handle is null) { physics!.Put(body, at, turn); physics.Enter(body, true, false); }
            else physics!.Drive(body, at, turn, dt);
        }
        Follow(dt, o);
        foreach (var l in loose.Values)
        {
            if (l.T.Sim.Removed || l.Lost) { physics!.Leave(l.Body); if (l.CanGrab) { l.CanGrab = false; o.Grabs.Add([l.T.Sim.Source!.Index, 0]); } continue; }
            if (l.Body.Handle is null) Enter(l);
            else if (l.Holder is null && l.Body.Still == l.Moves)
            {
                physics!.SetStill(l.Body, !l.Moves);
                if (l.Moves) freed[l] = (world.Time, l.T.Origin + l.Pose.Offset);
            }
            if (CanGrab(l) is var can && can != l.CanGrab) { l.CanGrab = can; o.Grabs.Add([l.T.Sim.Source!.Index, can ? 1 : 0]); }
        }
        while (world.Throws.TryDequeue(out var thrown)) if (LooseOf(thrown.What) is { } flies) physics!.Move(flies.Body, thrown.Way, thrown.Turn);
        foreach (var (l, shove, at) in shoves) physics!.Push(l.Body, shove, at);
        shoves.Clear();
        People(input, dt);
        KeepApart();
        while (world.Pushes.TryDequeue(out var push)) if (push.ClassName.Equals("env_physimpact", StringComparison.OrdinalIgnoreCase)) Impact(push, o); else Explode(push, o);
        Rattling(dt);
        Pull(dt);
        var fast = Fast();
        physics!.Step(dt);
        Impacts(fast, dt, o);
        while (physics.Mends.TryDequeue(out var m))
            if (loose.Values.FirstOrDefault(l => l.Body == m.Body) is { } hurt && told.Add($"mended {hurt.T.Sim.Source} {m.ForGood}"))
                Check(o, $"physics lost {hurt.T.Sim.Source} at {At(hurt.T.Origin + hurt.Pose.Offset)}: put back{(m.ForGood ? ", and it stays there" : "")}");
        foreach (var l in loose.Values) if (l.Holder is not null && l.Sent is null && l.Body.Handle is not null) ShowHeld(l, o);
        foreach (var l in loose.Values)
        {
            if (l.Holder is not null || !physics.Awake(l.Body)) continue;
            var (at, turn) = physics.Where(l.Body);
            if (at.Z < bottom)
            {
                l.Lost = true;
                Check(o, $"{l.T.Sim.Source} fell out of the world, from {At(l.T.Origin)}");
                (l.T.Sim.Logic as PhysicsPropLogic)?.FallOut();
                continue;
            }
            l.Pose = Posed(l.T, at, turn);
        }
        TellFreed(o);
        SetOffTriggers();
        physicsTime += clock.Elapsed.TotalMilliseconds;
    }

    static Pose Posed(Tracked t, Vector3 at, Quaternion turn) => Pose.Rest with { Offset = at - t.Origin, Turn = Quaternion.Normalize(turn * Quaternion.Conjugate(Rotation(t.Angles))) };

    void People(Input input, float dt)
    {
        var here = new HashSet<int>();
        void Stand(int id, Vector3 at)
        {
            here.Add(id);
            if (!people.TryGetValue(id, out var body))
            {
                person ??= physics!.AddPersonShape(PersonAround, 72);
                people[id] = body = new() { Kind = PhysicsWorld.Kind.Person, Shape = person.Value.Shape, Centre = person.Value.Centre };
            }
            at += Lean(id, at, dt);
            if (body.Handle is null) { physics!.Put(body, at, PhysicsWorld.Upright); physics.Enter(body, true, false); }
            else physics!.Drive(body, at, PhysicsWorld.Upright, dt);
        }
        foreach (var p in input.Players) Stand((int)p[0], new(p[1], p[2], p[3]));
        // Characters only while they walk: someone sitting at a desk would clear it.
        foreach (var t in watched)
            if (t.Sim.Logic is ICharacterLogic c && !t.Sim.Removed && t.Pose.Visible && c.Position is var was)
            {
                var id = -2 - t.Sim.Source!.Index;
                var walking = strides.TryGetValue(t, out var last) && last.At != was ? 0.3 : Math.Max(0, last.Left - dt);
                strides[t] = (was, walking);
                if (walking > 0) Stand(id, Now(t).At);
            }
        foreach (var (id, body) in people) if (!here.Contains(id)) { physics!.Leave(body); headings.Remove(id); }
        foreach (var gone in people.Keys.Where(k => k >= 0 && !here.Contains(k)).ToList()) people.Remove(gone);
    }

    readonly Dictionary<int, (Vector3 At, Vector3 Speed, float Pace, Vector3 Way, Vector3 Lean)> headings = [];

    /// <summary>
    /// Somebody stopped between the arms of a turnstile pushes both alike, and it would hold them for ever: where they stand doesn't say where they want to go.
    /// So when one holds them up they lean the way they were walking, for some seconds. Not while they get on, or the arm behind would come too close.
    /// </summary>
    Vector3 Lean(int id, Vector3 at, float dt)
    {
        const float Reach = 90, By = 8, Walking = 30, Shift = 60;
        if (!physics!.NearPost(at, Reach)) { headings.Remove(id); return default; }
        if (!headings.TryGetValue(id, out var h)) h = (at, default, 0, default, default);
        var step = (at - h.At) with { Z = 0 };
        var speed = step.Length() > 100 ? default : Vector3.Lerp(h.Speed, step / dt, 1 - MathF.Exp(-dt * 7));
        // Slower than they came means sliding along an arm, not another way to go.
        var pace = MathF.Max(speed.Length(), h.Pace * MathF.Exp(-dt / 2.5f));
        var way = speed.Length() > MathF.Max(Walking, pace * 0.75f) ? Vector3.Normalize(speed) : h.Way;
        var to = pace > Walking && speed.Length() < pace * 0.6f ? way * By : default;
        var more = to - h.Lean;
        var lean = more.Length() > Shift * dt ? h.Lean + Vector3.Normalize(more) * Shift * dt : to;
        headings[id] = (at, speed, pace, way, lean);
        return lean;
    }

    (BepuPhysics.Collidables.TypedIndex Shape, Vector3 Centre, BepuPhysics.BodyInertia Inertia, float Mass)? person;
    readonly Dictionary<Tracked, (Vector3 At, double Left)> strides = [];

    /// <summary>What people hold goes after their hand and stops at what is in the way; let go, it keeps its speed.</summary>
    void Hold(Input input, float dt, Output o)
    {
        foreach (var h in input.Held)
        {
            if (h is not [var e, var by, var x, var y, var z, var qx, var qy, var qz, var qw] || !tracked.TryGetValue((int)e, out var t) || !loose.TryGetValue(t, out var l) || l.Body.Handle is null || l.Sent is not null) continue;
            var at = new Vector3(x, y, z);
            if (l.Holder is null)
            {
                (l.Holder, l.HeldAt, l.Throw, l.Handled, l.Away) = ((int)by, at, default, true, 0);
                if (l.ByGun) l.Logic?.PickUpByGun(players.GetValueOrDefault((int)by), false); else l.Logic?.PickUp(players.GetValueOrDefault((int)by));
                physics!.SetStill(l.Body, false);
            }
            // Smoothed: a hand's last frame before letting go is mostly noise.
            l.Throw = Vector3.Lerp(l.Throw, (at - l.HeldAt) / dt, 1 - MathF.Exp(-dt * 25));
            (l.HeldAt, l.HeldTurn) = (at, Quaternion.Normalize(new Quaternion(qx, qy, qz, qw) * Rotation(t.Angles)));
            Reach(l, input, dt, o);
        }
        foreach (var l in loose.Values)
        {
            if (l.Holder is not { } by || input.Held.Any(h => (int)h[0] == l.T.Sim.Source!.Index)) continue;
            (l.Holder, l.ByGun) = (null, false);
            physics!.Pull(l.Body, null);
            if (l.Body.Handle is null) continue;
            l.Sent ??= Rescue(l, o);
            (l.Free, l.Beyond) = (null, null);
            if (l.Sent is var (there, turned))
            {
                l.Sent = null;
                physics!.Put(l.Body, there, turned);
                physics.SetStill(l.Body, !l.Moves, Vector3.Zero);
                l.Pose = Pose.Rest with { Offset = there - l.T.Origin, Turn = Quaternion.Normalize(turned * Quaternion.Conjugate(Rotation(l.T.Angles))) };
                (l.T.Sim.Logic as PhysicsPropLogic)?.Drop(players.GetValueOrDefault(by));
                continue;
            }
            var speed = l.Throw.Length();
            physics!.SetStill(l.Body, !l.Moves, speed > FastestThrow ? l.Throw * (FastestThrow / speed) : l.Throw);
            physics.LetPass(l.Body, 0.3);
            (l.T.Sim.Logic as PhysicsPropLogic)?.Drop(players.GetValueOrDefault(by));
        }
    }

    Loose? LooseOf(SimEntity? e) => e?.Source is { } s && tracked.TryGetValue(s.Index, out var t) ? loose.GetValueOrDefault(t) : null;
    Vector3 PlaceOf(Loose l) => l.T.Origin + l.Pose.Offset;

    /// <summary>CPhysImpact::InputImpact.</summary>
    void Impact(SimEntity e, Output o)
    {
        const int NoFalloff = 1, Endless = 2, IgnoreMass = 4, IgnoreNormal = 8;
        var from = e.Vector("origin");
        var target = e.Get("directionentityname") is { Length: > 0 } name ? world.Find(name) : null;
        var aim = LooseOf(target);
        var way = target is null ? EntityLogic.Forward(e.Vector("angles")) : (aim is not null ? PlaceOf(aim) : target.Vector("origin")) - from;
        if (way.LengthSquared() < 1e-6f) way = -Vector3.UnitZ;
        way = Vector3.Normalize(way);
        var reach = e.HasSpawnFlag(Endless) ? 56756 : e.Float("distance") is var d and > 0 ? d : 256;
        var hit = physics!.Ray(from, from + way * reach);
        var struck = hit?.Hit is { } body ? loose.Values.FirstOrDefault(l => l.Body == body) : null;
        var (at, share, push) = (hit?.At ?? from, hit?.Share ?? 0, hit is { } h && !e.HasSpawnFlag(IgnoreNormal) && Vector3.Dot(h.Normal, way) < 0 ? -h.Normal : way);
        // A thin thing the ray slips past is still what the map meant.
        if (struck is null && aim is not null && Vector3.Distance(PlaceOf(aim), from) <= reach) (struck, at, share, push) = (aim, PlaceOf(aim), 0, way);
        if (struck is null) { o.Log.Add($"{e.Source} hits nothing loose"); return; }
        var strength = e.Float("magnitude") * (e.HasSpawnFlag(NoFalloff | Endless) ? 1 : 1 - share) * (e.HasSpawnFlag(IgnoreMass) ? struck.Body.Mass : 1);
        physics.Push(struck.Body, Vector3.Normalize(push) * strength, at);
        o.Log.Add($"{e.Source} pushes {struck.T.Sim.Source} ({struck.Body.Mass:0.#} kg)");
    }

    /// <summary>CPhysExplosion::Explode, for loose things.</summary>
    void Explode(SimEntity e, Output o)
    {
        const int Radial = 4, InSight = 8;
        // A prop that exploded (RadiusDamage), or env_physexplosion.
        var prop = e.ClassName.StartsWith("prop_", StringComparison.OrdinalIgnoreCase) ? BreakingProp.BlastOf(e.Get) : null;
        var from = prop is not null && e.Source is { } s && tracked.TryGetValue(s.Index, out var own) ? Now(own).At : e.Vector("origin");
        var magnitude = prop?.Damage ?? e.Float("magnitude");
        var radius = prop?.Radius ?? (e.Float("radius") is var r and > 0 ? r : magnitude * 2.5f);
        var name = prop is not null ? null : e.Get("targetentityname");
        var count = 0;
        foreach (var l in loose.Values)
        {
            if (l.T.Sim.Removed || l.Lost || l.Body.Handle is null) continue;
            if (!string.IsNullOrEmpty(name) && !(l.T.Sim.Name is { } n && EntityTarget.NamesMatch(name, n)) && !name.Equals(l.T.Sim.ClassName, StringComparison.OrdinalIgnoreCase)) continue;
            var at = PlaceOf(l);
            var way = at - (prop is null && e.HasSpawnFlag(Radial) ? new Vector3(from.X, from.Y, at.Z) : from);
            var distance = way.Length();
            if (distance > radius || distance < 1e-3f || (prop is not null || e.HasSpawnFlag(InSight)) && walls is not null && walls.Trace(from, at) < 0.99f) continue;
            // CalculateExplosiveDamageForce: 75 kg at 4 units/s for each point, at most at 400.
            physics!.Push(l.Body, way / distance * MathF.Min(MathF.Max(1, magnitude - distance / 2.5f) * 300, 30000), at);
            count++;
        }
        o.Log.Add($"{e.Source} pushes {count} loose things");
    }

    void SetOffTriggers()
    {
        if (sensors.Count == 0) return;
        foreach (var l in loose.Values)
        {
            if (l.Body.Kind == PhysicsWorld.Kind.Litter && !l.Handled && !l.T.Sim.HasSpawnFlag(0x1000) || l.Body.Handle is not null && !physics!.Awake(l.Body)) continue;
            var id = -2 - l.T.Sim.Source!.Index;
            var at = l.T.Origin + l.Pose.Offset;
            foreach (var (trigger, volume) in sensors)
            {
                var isIn = l.Body.Handle is not null && !trigger.Sim.Removed && Meets(trigger, volume, at, trigger.Sim.Logic is FloorButtonLogic ? new(8, 8, 20) /* a cube's lower half */ : new(l.Holder is not null && trigger.Sim.Logic is RemoveTriggerLogic ? 8 : 4)) // a hand isn't as exact as the slot behind it
                    // The cubes of Portal never get their middle into the thin trigger of a button.
                    || l.Body.Handle is not null && !trigger.Sim.Removed && l.Inner > 4 && Meets(trigger, volume, at + Vector3.Transform(l.Middle, l.Pose.Turn * Rotation(l.T.Angles)), new(l.Inner));
                if (isIn && inside.Add((trigger.Sim, id))) world.StartTouch(trigger.Sim, l.T.Sim);
                else if (!isIn && inside.Remove((trigger.Sim, id))) world.EndTouch(trigger.Sim, l.T.Sim);
            }
        }
    }

    Pose? LoosePose(Tracked t) => loose.TryGetValue(t, out var l) ? l.Pose with { Visible = !l.Lost } : null;

    /// <summary>Changes nobody could see aren't worth the network traffic.</summary>
    bool Rests(Tracked t, Pose now) => loose.ContainsKey(t) && now.Visible == t.Pose.Visible && now.Drawn == t.Pose.Drawn
        && Vector3.DistanceSquared(now.Offset, t.Pose.Offset) < 0.03f * 0.03f && MathF.Abs(Quaternion.Dot(now.Turn, t.Pose.Turn)) > 0.999999f;
}
