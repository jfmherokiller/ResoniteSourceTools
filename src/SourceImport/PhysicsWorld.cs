using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuPhysics.Trees;
using BepuUtilities;
using BepuUtilities.Memory;

namespace SourceImport;

/// <summary>
/// Rigid bodies: loose things fall, stack and get pushed; movers and people push them and never give way. Takes and returns Source units and axes; inside it's meters,
/// which the engine's tolerances are made for. One thread, no clock of its own.
/// </summary>
sealed class PhysicsWorld
{
    public const float Meters = 0.0254f;
    const float Gravity = 600 * Meters; // sv_gravity
    const float Substep = 1 / 60f;
    const int MostSubsteps = 4; // after a hitch things fall a little slower instead of making the next frame late too
    const float Heavy = 250;    // kg nobody shoves aside, or lifts (physcannon_maxmass)
    const float Jump = 3;       // meters in one step: put there, not moved there

    public enum Kind { Loose, Litter, Mover, Person }

    public sealed class Body
    {
        public required Kind Kind { get; init; }
        public float Mass { get; init; }
        /// <summary>Hangs on something: walls don't matter to it, or it would jam in its frame.</summary>
        public bool Hinged { get; set; }
        /// <summary>Only these feel it; null = everything.</summary>
        public HashSet<Body>? Only { get; set; }
        /// <summary>These never touch it.</summary>
        public HashSet<Body> Apart { get; } = [];
        internal TypedIndex Shape;
        internal Vector3 Centre; // of mass, from its origin, in its own axes
        internal BodyInertia Inertia;
        internal BodyHandle? Handle;
        internal bool Still;     // not moved by forces
        internal bool Going;     // about to leave the world
        internal Vector3 At;     // while it isn't in the world
        internal Quaternion Turn = Quaternion.Identity;
        internal double Untouched; // until then people pass through it
        /// <summary>In a hand, which is there: it goes after it, and what is in the way stops it.</summary>
        internal (Vector3 At, Quaternion Turn)? Hand;
        internal Vector3 Due;    // where its last pull should have brought it
        /// <summary>Held into an open portal: the wall around that doesn't stop it.</summary>
        public bool Passing { get; set; }
        internal (Vector3 At, Quaternion Turn)? Good; // where it was last in one piece
        internal int Mended;
        internal bool IsLoose => Kind is Kind.Loose or Kind.Litter;
    }

    readonly BufferPool pool = new();
    readonly Simulation sim;
    readonly List<Body?> bodies = [];
    double time;

    public PhysicsWorld() => sim = Simulation.Create(pool, new Contacts(this), new Forces(), new SolveDescription(8, 1));

    ~PhysicsWorld() => pool.Clear(); // nobody says when a map is deleted

    // ---- building ----

    public void AddWall(IReadOnlyList<Vector3> corners)
    {
        if (Hull(corners, 1) is not var (hull, centre)) return;
        sim.Statics.Add(new StaticDescription(centre, sim.Shapes.Add(hull)));
    }

    public void AddTerrain(IReadOnlyList<Vector3> corners)
    {
        // Seen from outside the engine wants its triangles clockwise.
        var good = new List<Triangle>();
        for (var i = 0; i + 2 < corners.Count; i += 3)
            if (Vector3.Cross(corners[i + 1] - corners[i], corners[i + 2] - corners[i]).Length() > 0.01f) good.Add(new(corners[i] * Meters, corners[i + 2] * Meters, corners[i + 1] * Meters));
        if (good.Count == 0) return;
        pool.Take<Triangle>(good.Count, out var triangles);
        for (var i = 0; i < good.Count; i++) triangles[i] = good[i];
        sim.Statics.Add(new StaticDescription(Vector3.Zero, sim.Shapes.Add(new Mesh(triangles, Vector3.One, pool))));
    }

    /// <summary>A shape to make bodies from; null = the pieces are flat or empty.</summary>
    public (TypedIndex Shape, Vector3 Centre, BodyInertia Inertia, float Mass)? AddShape(IReadOnlyList<Vector3[]> pieces, float scale, float mass)
    {
        var hulls = new List<(ConvexHull Hull, Vector3 Centre)>();
        var volumes = new List<float>();
        foreach (var p in pieces)
            if (Hull(p, scale) is { } made) { hulls.Add(made); volumes.Add(Volume(p) * MathF.Pow(scale * Meters, 3)); }
        if (hulls.Count == 0) return null;
        if (mass <= 0) mass = Math.Clamp(volumes.Sum() * 300, 1, 5000); // mostly hollow or wood
        if (hulls.Count == 1) return (sim.Shapes.Add(hulls[0].Hull), hulls[0].Centre, hulls[0].Hull.ComputeInertia(mass), mass);
        using var builder = new CompoundBuilder(pool, sim.Shapes, hulls.Count);
        for (var i = 0; i < hulls.Count; i++) builder.Add(hulls[i].Hull, new RigidPose(hulls[i].Centre), mass * volumes[i] / volumes.Sum());
        builder.BuildDynamicCompound(out var children, out var inertia, out var centre);
        return (sim.Shapes.Add(new Compound(children)), centre, inertia, mass);
    }

    /// <summary>Someone standing, their feet at the origin; turn it <see cref="Upright"/>. Starts a little above them, so that what they stand on isn't pushed down.</summary>
    public (TypedIndex Shape, Vector3 Centre, BodyInertia Inertia, float Mass) AddPersonShape(float radius, float height)
    {
        const float Clear = 4;
        return (sim.Shapes.Add(new Cylinder(radius * Meters, (height - Clear) * Meters)), new Vector3(0, (height + Clear) / 2 * Meters, 0), default, 0);
    }

    /// <summary>The turn that makes people stand: the engine's cylinders lie along y.</summary>
    public static readonly Quaternion Upright = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);

    static float Volume(Vector3[] p)
    {
        Vector3 low = p.Aggregate(Vector3.Min), high = p.Aggregate(Vector3.Max);
        return MathF.Max(1e-3f, (high.X - low.X) * (high.Y - low.Y) * (high.Z - low.Z));
    }

    (ConvexHull Hull, Vector3 Centre)? Hull(IReadOnlyList<Vector3> corners, float scale)
    {
        const float Thin = 0.05f; // units; the hull builder needs something with a volume
        if (corners.Count < 4) return null;
        var a = corners[0];
        var b = corners.MaxBy(p => Vector3.DistanceSquared(p, a));
        if (Vector3.Distance(a, b) < Thin) return null;
        var along = Vector3.Normalize(b - a);
        var c = corners.MaxBy(p => Vector3.Cross(p - a, along).LengthSquared());
        var normal = Vector3.Cross(c - a, along);
        if (normal.Length() < Thin) return null;
        normal = Vector3.Normalize(normal);
        if (corners.Max(p => MathF.Abs(Vector3.Dot(p - a, normal))) < Thin) return null;
        var points = corners.Select(p => p * scale * Meters).ToArray();
        var hull = new ConvexHull(points, pool, out var centre);
        return hull.FaceToVertexIndicesStart.Length >= 4 ? (hull, centre) : null;
    }

    // ---- bodies ----

    /// <summary>Puts it into the world. Sleeping things wait until something touches them.</summary>
    public void Enter(Body b, bool still, bool asleep)
    {
        if (b.Handle is not null) return;
        b.Still = still;
        var pose = new RigidPose(b.At + Vector3.Transform(b.Centre, b.Turn), b.Turn);
        var collidable = new CollidableDescription(b.Shape, 0.05f, ContinuousDetection.Continuous(1e-3f, 1e-2f));
        var activity = new BodyActivityDescription(0.02f);
        var h = sim.Bodies.Add(still || !b.IsLoose ? BodyDescription.CreateKinematic(pose, collidable, activity) : BodyDescription.CreateDynamic(pose, b.Inertia, collidable, activity));
        b.Handle = h;
        while (bodies.Count <= h.Value) bodies.Add(null);
        bodies[h.Value] = b;
        Rejoin(b);
        if (asleep) sim.Sleeper.Sleep(sim.Bodies[h].MemoryLocation.Index);
    }

    public void Leave(Body b)
    {
        if (b.Handle is not { } h) return;
        (b.At, b.Turn) = Place(b);
        sim.Awakener.AwakenBody(h); // what lies on it has to fall
        b.Going = true;
        Rejoin(b);
        sim.Bodies.Remove(h);
        (b.Handle, bodies[h.Value], b.Going) = (null, null, false);
    }

    /// <summary>
    /// Something between two bodies. The solver has it only while both are in the world and at least one can move: between two that can't it works out nonsense (not a number), which
    /// then brings the whole process down as soon as one of them is set free (d1_canals_01a's mud bridge, 2027-01-01).
    /// </summary>
    sealed class Joint(Body a, Body b, Func<BodyHandle, BodyHandle, ConstraintHandle> add)
    {
        public Body A => a;
        public Body B => b;
        public Func<BodyHandle, BodyHandle, ConstraintHandle> Add => add;
        public ConstraintHandle? Handle;
    }
    readonly List<Joint> joints = [];

    /// <summary>Gives the solver this body's joints, or takes them away, as the two ends are now. Before it stops being movable, and after it starts.</summary>
    void Rejoin(Body of)
    {
        static bool Moves(Body b) => b.IsLoose && !b.Still;
        foreach (var j in joints)
        {
            if (j.A != of && j.B != of) continue;
            var wanted = j.A is { Handle: not null, Going: false } && j.B is { Handle: not null, Going: false } && (Moves(j.A) || Moves(j.B));
            if (wanted == j.Handle is not null) continue;
            if (wanted) j.Handle = j.Add(j.A.Handle!.Value, j.B.Handle!.Value);
            else { sim.Solver.Remove(j.Handle!.Value); j.Handle = null; }
        }
    }

    Joint Tied(Body a, Body b, Func<BodyHandle, BodyHandle, ConstraintHandle> add)
    {
        var made = new Joint(a, b, add);
        joints.Add(made);
        Rejoin(b);
        return made;
    }
    Body? post;

    /// <summary>Ties two bodies together at a point; null = to the world. With an axis they only turn about it.</summary>
    public object? Join(Body? one, Body two, Vector3 at, Vector3? axis)
    {
        if (one is null)
        {
            if (post is null) Enter(post = new() { Kind = Kind.Mover, Shape = sim.Shapes.Add(new Sphere(0.001f)), Hinged = true }, true, false);
            one = post;
        }
        if (one.Handle is not { } a || two.Handle is not { } b) return null;
        two.Hinged = true;
        Vector3 In(Body body, Vector3 p) => Vector3.Transform(p * Meters - sim.Bodies[body.Handle!.Value].Pose.Position, Quaternion.Conjugate(sim.Bodies[body.Handle!.Value].Pose.Orientation));
        Vector3 Way(Body body, Vector3 v) => Vector3.Transform(v, Quaternion.Conjugate(sim.Bodies[body.Handle!.Value].Pose.Orientation));
        var spring = new SpringSettings(30, 1);
        Func<BodyHandle, BodyHandle, ConstraintHandle> add;
        if (axis is { } way)
        {
            var hinge = new Hinge { LocalOffsetA = In(one, at), LocalHingeAxisA = Way(one, way), LocalOffsetB = In(two, at), LocalHingeAxisB = Way(two, way), SpringSettings = spring };
            add = (x, y) => sim.Solver.Add(x, y, hinge);
        }
        else
        {
            var ball = new BallSocket { LocalOffsetA = In(one, at), LocalOffsetB = In(two, at), SpringSettings = spring };
            add = (x, y) => sim.Solver.Add(x, y, ball);
        }
        var made = Tied(one, two, add);
        if (one == post && axis is { } about) posts.Add((two, at * Meters, In(two, at), Vector3.Normalize(about), sim.Bodies[b].Pose.Orientation));
        return made;
    }

    /// <summary>Takes one joint away; what hung on it falls.</summary>
    public void Unjoin(object joint)
    {
        if (joint is not Joint j || !joints.Remove(j)) return;
        var two = j.B;
        if (two.Handle is { } h) sim.Awakener.AwakenBody(h);
        if (j.Handle is { } handle) sim.Solver.Remove(handle);
        posts.RemoveAll(p => p.Body == two);
        two.Hinged = joints.Any(j => j.A == two || j.B == two);
    }

    /// <summary>Two points that can't get farther apart than a length. Null = the world.</summary>
    public object? JoinRope(Body? one, Body two, Vector3 from, Vector3 to, float length)
    {
        if (one is null)
        {
            if (post is null) Enter(post = new() { Kind = Kind.Mover, Shape = sim.Shapes.Add(new Sphere(0.001f)), Hinged = true }, true, false);
            one = post;
        }
        if (one.Handle is not { } a || two.Handle is not { } b) return null;
        two.Hinged = true;
        Vector3 In(Body body, Vector3 p) => Vector3.Transform(p * Meters - sim.Bodies[body.Handle!.Value].Pose.Position, Quaternion.Conjugate(sim.Bodies[body.Handle!.Value].Pose.Orientation));
        var limit = new DistanceLimit(In(one, from), In(two, to), 0, MathF.Max(length, 0.1f) * Meters, new SpringSettings(30, 1));
        return Tied(one, two, (x, y) => sim.Solver.Add(x, y, limit));
    }

    /// <summary>Things on a hinge that is fixed to the world. The solver lets the hinge give a hand's width when somebody leans on it; a post doesn't.</summary>
    readonly List<(Body Body, Vector3 At, Vector3 In, Vector3 Axis, Quaternion Start)> posts = [];

    /// <summary>Whether something on such a hinge is within reach.</summary>
    public bool NearPost(Vector3 at, float reach) => posts.Any(p => new Vector2(p.At.X / Meters - at.X, p.At.Y / Meters - at.Y).Length() < reach);

    void HoldPosts()
    {
        foreach (var p in posts)
        {
            if (p.Body.Handle is not { } h || p.Body.Still || sim.Bodies[h] is var body && !body.Awake) continue;
            // Only the part of its turn that goes about the axis.
            var turn = body.Pose.Orientation * Quaternion.Conjugate(p.Start);
            var about = p.Axis * Vector3.Dot(new(turn.X, turn.Y, turn.Z), p.Axis);
            if (about.LengthSquared() + turn.W * turn.W > 1e-6f) body.Pose.Orientation = Quaternion.Normalize(Quaternion.Normalize(new(about, turn.W)) * p.Start);
            var arm = Vector3.Transform(p.In, body.Pose.Orientation);
            body.Pose.Position = p.At - arm;
            const float Fastest = 12; // radians/s: as fast as someone running through makes it go; more is two contacts squeezing it
            var turning = p.Axis * Math.Clamp(Vector3.Dot(body.Velocity.Angular, p.Axis), -Fastest, Fastest);
            body.Velocity = new(Vector3.Cross(turning, -arm), turning);
        }
    }

    /// <summary>A limb of a body: its origin stays at a point of its parent, and it turns only so far (degrees) about each of its own axes from how it rests.</summary>
    public void JoinLimb(Body parent, Body child, Vector3 pivot, Quaternion rest, Vector3 min, Vector3 max)
    {
        if (parent.Handle is null || child.Handle is null) return;
        var spring = new SpringSettings(30, 1);
        Vector3 from = pivot * Meters - parent.Centre, to = -child.Centre;
        // Elbows and knees: two of the axes don't give.
        var free = Enumerable.Range(0, 3).Where(i => max[i] - min[i] > 3).ToArray();
        var axis = free.Length == 1 ? free[0] : -1;
        Vector3 Axis(int i) => i switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ };
        Tied(parent, child, axis >= 0
            ? (a, b) => sim.Solver.Add(a, b, new Hinge { LocalOffsetA = from, LocalHingeAxisA = Vector3.Transform(Axis(axis), rest), LocalOffsetB = to, LocalHingeAxisB = Axis(axis), SpringSettings = spring })
            : (a, b) => sim.Solver.Add(a, b, new BallSocket { LocalOffsetA = from, LocalOffsetB = to, SpringSettings = spring }));
        for (var i = 0; i < 3; i++)
        {
            if (max[i] - min[i] >= 359 || axis >= 0 && i != axis) continue;
            // The engine measures the turn about a basis' z.
            var basis = i switch { 0 => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), 1 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), _ => Quaternion.Identity };
            var limit = new TwistLimit
            {
                LocalBasisA = Quaternion.Normalize(rest * basis), LocalBasisB = basis, MinimumAngle = min[i] * MathF.PI / 180, MaximumAngle = max[i] * MathF.PI / 180, SpringSettings = spring,
            };
            Tied(parent, child, (a, b) => sim.Solver.Add(a, b, limit));
        }
    }

    /// <summary>Where its origin is, in Source units.</summary>
    public (Vector3 At, Quaternion Turn) Where(Body b) => Place(b) is var (at, turn) ? (at / Meters, turn) : default;

    (Vector3 At, Quaternion Turn) Place(Body b)
    {
        if (b.Handle is not { } h) return (b.At, b.Turn);
        var pose = sim.Bodies[h].Pose;
        return (pose.Position - Vector3.Transform(b.Centre, pose.Orientation), pose.Orientation);
    }

    public bool Awake(Body b) => b.Handle is { } h && sim.Bodies[h].Awake;
    /// <summary>It lies on or against something.</summary>
    public bool Rests(Body b) => b.Handle is { } h && sim.Bodies[h] is var body && (!body.Awake || body.Constraints.Count > 0);
    public int AwakeCount => bodies.Count(b => b is { IsLoose: true, Still: false } && Awake(b));

    public void Put(Body b, Vector3 at, Quaternion turn)
    {
        (b.At, b.Turn) = (at * Meters, Quaternion.Normalize(turn));
        if (b.Handle is not { } h) return;
        var body = sim.Bodies[h];
        body.Awake = true;
        body.Pose = new(b.At + Vector3.Transform(b.Centre, b.Turn), b.Turn);
        body.Velocity = default;
        body.UpdateBounds();
    }

    /// <summary>Units a second, and degrees a second about x, y and z.</summary>
    public (Vector3 Way, Vector3 Turn) Motion(Body b) => b.Handle is { } h && sim.Bodies[h].Velocity is var v ? (v.Linear / Meters, v.Angular * 180 / MathF.PI) : default;
    public void Move(Body b, Vector3? way, Vector3? turn)
    {
        if (b.Handle is not { } h || b.Still || !b.IsLoose) return;
        var body = sim.Bodies[h];
        body.Awake = true;
        body.Velocity = new(way * Meters ?? body.Velocity.Linear, turn * (MathF.PI / 180) ?? body.Velocity.Angular);
    }

    /// <summary>Something that forces don't move goes there within the next step, taking along and pushing what it meets.</summary>
    public void Drive(Body b, Vector3 at, Quaternion turn, float seconds)
    {
        if (b.Handle is not { } h || seconds <= 0) { Put(b, at, turn); return; }
        turn = Quaternion.Normalize(turn);
        var body = sim.Bodies[h];
        var to = at * Meters + Vector3.Transform(b.Centre, turn);
        var way = to - body.Pose.Position;
        var by = turn * Quaternion.Conjugate(body.Pose.Orientation);
        if (by.W < 0) by = -by;
        var part = new Vector3(by.X, by.Y, by.Z);
        var angle = 2 * MathF.Atan2(part.Length(), by.W);
        if (way.Length() < 1e-5f && angle < 1e-4f)
        {
            if (body.Awake && (body.Velocity.Linear != Vector3.Zero || body.Velocity.Angular != Vector3.Zero)) body.Velocity = default;
            return;
        }
        if (way.Length() > Jump) { Put(b, at, turn); return; }
        body.Awake = true;
        seconds = MathF.Min(seconds, Substep * MostSubsteps);
        body.Velocity = new(way / seconds, part.Length() > 1e-6f ? Vector3.Normalize(part) * angle / seconds : Vector3.Zero);
    }

    /// <summary>Whether forces move it: not while it's held, or bolted down.</summary>
    public void SetStill(Body b, bool still, Vector3? velocity = null)
    {
        b.Still = still;
        if (b.Handle is not { } h || !b.IsLoose) return;
        var body = sim.Bodies[h];
        body.Awake = true;
        if (still) Rejoin(b); // before, or it would be between two that can't move
        body.SetLocalInertia(still ? default : b.Inertia);
        if (!still) Rejoin(b);
        body.Velocity = still ? default : velocity is { } v ? new(v * Meters) : default;
    }

    /// <summary>What somebody holds is pulled to their hand with each step; null = let go.</summary>
    public void Pull(Body b, (Vector3 At, Quaternion Turn)? hand)
    {
        b.Hand = hand is var (at, turn) ? (at * Meters, Quaternion.Normalize(turn)) : null;
        if (hand is null) { pulled.Remove(b); b.Passing = false; }
        else if (pulled.Add(b) && b.Handle is { } h) b.Due = sim.Bodies[h].Pose.Position;
    }
    readonly HashSet<Body> pulled = [];

    void PullAll(float left, float dt)
    {
        const float Fastest = 25, Pressing = 3, FastestTurn = 30; // m/s and radians/s
        foreach (var b in pulled)
        {
            if (b.Handle is not { } h || b.Still || b.Hand is not var (at, turn)) continue;
            var body = sim.Bodies[h];
            var way = (at + Vector3.Transform(b.Centre, turn) - body.Pose.Position) / left;
            var by = turn * Quaternion.Conjugate(body.Pose.Orientation);
            if (by.W < 0) by = -by;
            var part = new Vector3(by.X, by.Y, by.Z);
            var spin = part.Length() > 1e-6f ? Vector3.Normalize(part) * (2 * MathF.Atan2(part.Length(), by.W) / left) : Vector3.Zero;
            if (way.Length() > Fastest) way *= Fastest / way.Length();
            // Pulled with all its speed it would be pressed some way into what stops it; along that it may go as fast as the hand.
            var lost = b.Due - body.Pose.Position;
            if (lost.Length() > 0.005f && Vector3.Normalize(lost) is var into && Vector3.Dot(way, into) is > Pressing and var hard) way -= into * (hard - Pressing);
            b.Due = body.Pose.Position + way * dt;
            if (spin.Length() > FastestTurn) spin *= FastestTurn / spin.Length();
            body.Awake = true;
            body.Velocity = new(way + new Vector3(0, 0, Gravity * dt), spin);
        }
    }

    /// <summary>People don't push it away until it's clear of them.</summary>
    public void LetPass(Body b, double seconds) => b.Untouched = time + seconds;

    /// <summary>One shove, in kg x units/s, at a point; nothing for what forces don't move.</summary>
    public void Push(Body b, Vector3 shove, Vector3 at)
    {
        const float Fastest = 2000 * Meters;
        if (b.Handle is not { } h || b.Still || !b.IsLoose) return;
        var body = sim.Bodies[h];
        body.Awake = true;
        body.ApplyImpulse(shove * Meters, at * Meters - body.Pose.Position);
        if (body.Velocity.Linear.Length() is var speed && speed > Fastest) body.Velocity.Linear *= Fastest / speed;
    }

    /// <summary>What a ray meets first: the body (null = a wall), where, and which way its surface faces. Clips for some things only don't count.</summary>
    public (Body? Hit, Vector3 At, Vector3 Normal, float Share)? Ray(Vector3 from, Vector3 to, bool pastLoose = false, Body? but = null)
    {
        var way = (to - from) * Meters;
        var hits = new Nearest(this, pastLoose, but) { Share = 2 };
        sim.RayCast(from * Meters, way, 1, ref hits);
        return hits.Share <= 1 ? (hits.What, from + (to - from) * hits.Share, hits.Normal, hits.Share) : null;
    }

    struct Nearest(PhysicsWorld world, bool pastLoose, Body? but) : IRayHitHandler
    {
        public Body? What;
        public Vector3 Normal;
        public float Share;
        public readonly bool AllowTest(CollidableReference c) => world.Of(c) is not { } b || b != but && b.Kind != Kind.Person && b.Only is null && !(pastLoose && b.IsLoose);
        public readonly bool AllowTest(CollidableReference c, int child) => AllowTest(c);
        public void OnRayHit(in RayData ray, ref float most, float t, in Vector3 normal, CollidableReference c, int child)
        {
            if (t >= Share) return;
            (Share, most, Normal, What) = (t, t, normal, world.Of(c));
        }
    }

    public void Step(double seconds)
    {
        if (seconds <= 0) return;
        var n = Math.Clamp((int)Math.Ceiling(seconds / Substep - 1e-3), 1, MostSubsteps);
        var dt = (float)Math.Min(seconds / n, Substep);
        for (var i = 0; i < n; i++)
        {
            time += dt;
            PullAll((n - i) * dt, dt);
            sim.Timestep(dt);
            Mend();
            HoldPosts();
        }
    }

    /// <summary>Loose things whose place stopped being a number, for whoever keeps the log.</summary>
    public Queue<(Body Body, bool ForGood)> Mends { get; } = [];
    readonly List<Body> broken = [];

    /// <summary>
    /// The solver sometimes works out a place that isn't a number (a prop in bm_c1a1d, lying about). The next step would then never end and take the whole process with it, so such things go back to
    /// where they were, without the contacts that did it. Those that keep doing it stay put.
    /// </summary>
    void Mend()
    {
        const int Often = 3;
        ref var active = ref sim.Bodies.ActiveSet;
        for (var i = 0; i < active.Count; i++)
        {
            if (active.IndexToHandle[i].Value is var h && (h >= bodies.Count || bodies[h] is not { IsLoose: true })) continue;
            var b = bodies[h]!;
            var now = sim.Bodies[b.Handle!.Value];
            if (float.IsFinite(now.Pose.Position.LengthSquared() + now.Pose.Orientation.LengthSquared() + now.Velocity.Linear.LengthSquared() + now.Velocity.Angular.LengthSquared()))
                b.Good = (now.Pose.Position, now.Pose.Orientation);
            else broken.Add(b);
        }
        foreach (var b in broken)
        {
            var (at, turn) = b.Good ?? (b.At + Vector3.Transform(b.Centre, b.Turn), b.Turn);
            var body = sim.Bodies[b.Handle!.Value];
            (body.Pose, body.Velocity) = (new(at, turn), default);
            body.UpdateBounds();
            var still = b.Still || ++b.Mended >= Often;
            Leave(b);
            Enter(b, still, true);
            Mends.Enqueue((b, still));
        }
        broken.Clear();
    }

    // ---- what touches what ----

    Body? Of(CollidableReference c) => c.Mobility == CollidableMobility.Static ? null : c.BodyHandle.Value < bodies.Count ? bodies[c.BodyHandle.Value] : null;

    bool Touch(CollidableReference a, CollidableReference b)
    {
        Body? one = Of(a), two = Of(b);
        if (one is not { IsLoose: true }) (one, two) = (two, one);
        if (one is not { IsLoose: true }) return false;
        if (two is not null && one.Apart.Contains(two)) return false;
        if (one.Still && (two is null || !two.IsLoose || two.Still)) return false;
        if (one.Passing || two is { Passing: true }) return false;
        if (one.Hand is not null && two is { Kind: Kind.Person }) return false; // or it would push whoever carries it
        if (two is null) return !one.Hinged;
        if (two.Kind == Kind.Mover) return !one.Hinged && two.Only?.Contains(one) != false;
        if (two.Kind == Kind.Person)
        {
            if (one.Kind == Kind.Litter || one.Mass > Heavy && !one.Hinged) return false;
            if (one.Untouched <= time) return true;
            one.Untouched = Math.Max(one.Untouched, time + 0.1); // still inside somebody
            return false;
        }
        return !(one.Kind == Kind.Litter && two.Kind == Kind.Litter);
    }

    struct Contacts(PhysicsWorld world) : INarrowPhaseCallbacks
    {
        public readonly void Initialize(Simulation simulation) { }
        public readonly void Dispose() { }
        public readonly bool AllowContactGeneration(int worker, CollidableReference a, CollidableReference b, ref float margin) => world.Touch(a, b);
        public readonly bool AllowContactGeneration(int worker, CollidablePair pair, int a, int b) => true;
        public readonly bool ConfigureContactManifold(int worker, CollidablePair pair, int a, int b, ref ConvexContactManifold manifold) => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool ConfigureContactManifold<T>(int worker, CollidablePair pair, ref T manifold, out PairMaterialProperties material) where T : unmanaged, IContactManifold<T>
        {
            Body? one = world.Of(pair.A), two = world.Of(pair.B);
            var person = one?.Kind == Kind.Person || two?.Kind == Kind.Person;
            // Without friction the tip of a turnstile's arm slips aside when someone walks at it; with it they'd stand there.
            var hinged = one is { Hinged: true } || two is { Hinged: true };
            var held = one is { Hand: not null } || two is { Hand: not null }; // slides along what it is pressed against
            material = new() { FrictionCoefficient = held ? 0 : person ? hinged ? 0 : 0.2f : 0.7f, MaximumRecoveryVelocity = person ? 1.5f : 2, SpringSettings = new(30, 1) };
            return true;
        }
    }

    struct Forces : IPoseIntegratorCallbacks
    {
        Vector3Wide fall;
        Vector<float> slide, spin;
        public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public readonly bool AllowSubstepsForUnconstrainedBodies => false;
        public readonly bool IntegrateVelocityForKinematics => false;
        public readonly void Initialize(Simulation simulation) { }

        public void PrepareForIntegration(float dt)
        {
            fall = Vector3Wide.Broadcast(new Vector3(0, 0, -Gravity * dt));
            slide = new Vector<float>(MathF.Pow(0.95f, dt));
            spin = new Vector<float>(MathF.Pow(0.4f, dt)); // a pushed turnstile runs on for a moment
        }

        public readonly void IntegrateVelocity(Vector<int> bodies, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide inertia, Vector<int> mask, int worker, Vector<float> dt, ref BodyVelocityWide velocity)
        {
            velocity.Linear = (velocity.Linear + fall) * slide;
            velocity.Angular *= spin;
        }
    }
}
