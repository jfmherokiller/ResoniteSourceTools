using System.Text.Json;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;

namespace SourceImporter.Mod;

/// <summary>
/// Runs an imported map's logic on this machine only and moves its slots, which Resonite then syncs to everyone; guests press stock buttons and need no mod.
/// It stops when the map is deleted or the importer leaves.
/// </summary>
static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record Setup(int[] Usable, int Entities, int Simulated, Clip[]? Clips, Dictionary<int, string>? Animated, Ride[]? Rides, string? SoundFolder, SoundFile[]? SoundFiles, float[]? Arrive, string[]? Next, Move[]? Moves, int[]? Check, int[]? Holds, Rope[]? Ropes, int[][]? Grabs, int[][]? Skins, Recipe[]? Particles, Ladder[]? Ladders, bool Looks, Film[]? Films, int[][]? Screens, FaceClip[]? Faces, Dictionary<int, string>? Faced, int[][]? Lamps, Push[]? Pushes, string[]? Grades, bool Fog, Dictionary<int, LensPart[]>? Lenses, Picture[]? Pictures);
    sealed record Ride(int E, float[] Mins, float[] Maxs);
    sealed record Move(int E, float[] T, float[] R);
    sealed record Jump(int Player, float[] To, float? Yaw, View? From);
    sealed record Output(Move[] Moves, int[] Show, int[] Hide, int[] Draw, int[] Undraw, Jump[] Jumps, string[] Log, Attach[] Attached, Animate[] Animated, Sound[] Sounds, NextMap? Next, string[]? Report, int[]? Lit, int[]? Unlit, int[][]? Grabs, int[][]? Copies, int[][]? Skins, Effect[]? Effects, Beam[]? Beams, Tint[]? Tints, Shade[]? Shades, RopeMove[]? Ropes, float? Exposure, Climbing[]? Climbs, int[][]? Ladders, int[][]? Screens, float[][]? Films, Face[]? Faces, int[][]? Lamps, int[][]? Highlights, Fog[]? Fogs, Grade[]? Grades, int[][]? Pushes, Veil[]? Veils, Caption[]? Captions, Shake[]? Shakes, Lens[]? Lenses, float[][]? Speeds, View[]? Views, int[][]? Pictures, LampColor[]? LampColors, Portal[]? Portals, float[][]? Holds, float[][]? Guns, float[][]? Weapons, Sign[]? Signs);
    sealed record LampColor(int Style, float[] Color);
    sealed record Tint(int Lead, float[]? Color, float Size);
    sealed record Shade(int E, float[] Color);

    // Node names written by SourceGltf.GltfExporter.
    const string AxisNode = "source axis ";
    public const float MetersPerUnit = 0.0254f;

    /// <summary>A slot as imported, before anything moved.</summary>
    sealed record Rest(Slot Slot, float3 Position, floatQ Rotation, floatQ Parent)
    {
        /// <summary>The last move from here; null = none.</summary>
        public Move? Now { get; set; }
        /// <summary>Its place on the map itself as imported, whatever it hangs on.</summary>
        public required (float3 Position, floatQ Rotation) Home { get; init; }
    }

    /// <summary>Where Source's axes ended up inside the map slot. The importer mirrors one axis, so rotations need the basis' handedness too.</summary>
    sealed record Axes(float3 Origin, float3 X, float3 Y, float3 Z)
    {
        readonly float hand = MathX.Dot(MathX.Cross(X, Y), Z) < 0 ? -1 : 1;

        public static Axes? Find(Slot map)
        {
            float3? At(string axis) => map.FindChildInHierarchy(AxisNode + axis) is { } s ? map.GlobalPointToLocal(s.GlobalPosition) : null;
            return Of(At("o"), At("x"), At("y"), At("z"));
        }

        /// <summary>For places inside an entity's slot: what the importer did to the axes of every node, without how the map as a whole is turned.</summary>
        public static Axes? Local(Slot map)
        {
            float3? At(string axis) => map.FindChildInHierarchy(AxisNode + axis)?.LocalPosition;
            return Of(At("o"), At("x"), At("y"), At("z"));
        }

        static Axes? Of(float3? origin, float3? ax, float3? ay, float3? az) =>
            origin is { } o && ax is { } x && ay is { } y && az is { } z ? new(o, x - o, y - o, z - o) : null;

        public float3 Vector(float[] v) => (X * v[0] + Y * v[1] + Z * v[2]) * MetersPerUnit;
        public floatQ Rotation(float[] q) { var v = (X * q[0] + Y * q[1] + Z * q[2]) * hand; return new floatQ(v.x, v.y, v.z, q[3]); }
        /// <summary>The other way round.</summary>
        public float[] ToSource(floatQ q) { var v = new float3(q.x, q.y, q.z) * hand; return [MathX.Dot(v, X), MathX.Dot(v, Y), MathX.Dot(v, Z), q.w]; }
        public float3 Point(float[] v) => Origin + Vector(v);
        public float[] ToSource(float3 p) { p -= Origin; return [MathX.Dot(p, X) / MetersPerUnit, MathX.Dot(p, Y) / MetersPerUnit, MathX.Dot(p, Z) / MetersPerUnit]; }
    }

    /// <summary>A place given in Source units, in the world; null = the importer dropped the axis nodes.</summary>
    public static float3? Place(Slot map, float[] at) => Axes.Find(map) is { } axes ? map.LocalPointToGlobal(axes.Point(at)) : null;

    /// <summary>The other way: a point of the world in the map's own units, null when the map has no axes.</summary>
    public static float[]? ToSource(Slot map, float3 at) => Axes.Find(map) is { } axes ? axes.ToSource(map.GlobalPointToLocal(at)) : null;

    /// <param name="path">The file that was dropped, to find neighbouring maps.</param>
    /// <param name="options">What it was imported with.</param>
    /// <param name="floor">Height of the world's own ground; maps stay above it.</param>
    /// <param name="from">SourceImport.MapLogic.NextMap as JSON when players come from another map.</param>
    public static void Start(Slot map, string name, World world, string file, string path, string options, float? floor, string? from, Dictionary<int, List<MeshRenderer>> glows, Glow[] lights, Highlights? highlights)
    {
        if (Axes.Find(map) is not { } axes) { Plugin.Log.LogWarning($"{name}: the importer dropped the '{AxisNode}' nodes, so the map's logic can't run"); return; }
        Func<string, string> logic;
        try { logic = Plugin.Converter.OpenLogic(file, from); }
        catch (Exception e) { Plugin.Log.LogError($"{name}: logic didn't start: {e}"); Failures.Keep(path, options, $"its logic didn't start: {e}"); return; }

        var slots = new Dictionary<int, Rest>();
        foreach (var s in map.GetAllChildren())
            if (s.Name is { } n && n.LastIndexOf('#') is var at && at > 0 && int.TryParse(n.AsSpan(at + 1), out var index) && s.Parent is { } parent)
                slots.TryAdd(index, new(s, s.LocalPosition, s.LocalRotation, map.GlobalRotation.Inverted * parent.GlobalRotation) { Home = (map.GlobalPointToLocal(s.GlobalPosition), map.GlobalRotation.Inverted * s.GlobalRotation) });
        var setup = JsonSerializer.Deserialize<Setup>(logic(""))!;
        // Before anyone is put aboard: a train that turned to its track afterwards would swing its walls through them.
        foreach (var m in setup.Moves ?? []) Place(slots, axes, m);
        foreach (var s in setup.Skins ?? []) ShowSkin(slots, s[0], s[1]);
        SetupLamps(map, name, setup.Lamps ?? []);
        // Not a teleport for those who just walk on: the maps are lined up, so they already stand there.
        if (setup.Arrive is { } spot && world.LocalUser?.Root is { } user && map.LocalPointToGlobal(axes.Point(spot)) + float3.Up * 0.05f is var feet && (user.GroundProjectedHeadPosition - feet).Magnitude > 0.5f)
        {
            user.PositionReliably(() => user.GroundProjectedHeadPosition = feet);
            Plugin.Log.LogInfo($"{name}: arriving at {feet}");
        }
        if (Plugin.Settings.NextMap.Value && Plugin.Settings.PrepareNextMap.Value && setup.Next is { Length: > 0 } ahead) SourceDrop.Prepare(path, ahead, map);
        var buttons = new List<(int Entity, Slot Slot, ValueField<bool> Pressed)>();
        // Those that work while they are held: the button itself says so to everyone, whoever holds it.
        var holds = new List<(int Entity, TouchButton Button)>();
        foreach (var index in setup.Usable)
        {
            if (!slots.TryGetValue(index, out var rest)) continue;
            // A press flips a synced value, whoever presses; the runner watches the value.
            var value = rest.Slot.AttachComponent<ValueField<bool>>();
            var touch = rest.Slot.AttachComponent<TouchButton>();
            if (setup.Holds?.Contains(index) == true) holds.Add((index, touch));
            rest.Slot.AttachComponent<ButtonToggle>().TargetValue.Target = value.Value;
            buttons.Add((index, rest.Slot, value));
        }
        var props = new LooseProps(map, world, axes, slots, setup.Grabs ?? []);
        var rides = AddRides(map, slots, setup.Rides ?? []);
        Plugin.Log.LogInfo($"{name}: logic running, {setup.Simulated} of {setup.Entities} entities have behaviour, {slots.Count} have slots, {buttons.Count} can be used, {rides.Count} carry players, {props.Count} can be picked up, {setup.SoundFiles?.Length ?? 0} sound files");
        var sounds = setup.SoundFiles is { Length: > 0 } files ? new Sounds(map, name, world, axes, slots, setup.SoundFolder!, files) : null;
        var particles = setup.Particles is { Length: > 0 } recipes ? new Particles(map, name, axes, slots, setup.SoundFolder!, recipes) : null;
        if (particles is not null) Plugin.Log.LogInfo($"{name}: {setup.Particles!.Length} particle systems");
        var shades = new Shades(name, SourceDrop.Lit(map));
        // After the shades: what it films is as bright as the map is shown, and mustn't be brightened twice.
        var screens = new Screens(map, name, p => map.LocalPointToGlobal(axes.Point(p)), e => slots.TryGetValue(e, out var on) ? on.Slot : null, setup.Films ?? [], setup.Screens ?? []);
        var faces = new Faces(map, name, setup.Faces ?? [], setup.Faced ?? [], e => slots.TryGetValue(e, out var of) ? of.Slot : null);
        var ropes = new Ropes(map, name, axes, slots, setup.Ropes ?? [], shades);
        var air = new Air(map, name, world, setup.Fog && Plugin.Settings.Fog.Value, Plugin.Settings.ColorCorrection.Value ? setup.Grades ?? [] : [], setup.SoundFolder ?? "");
        var pushes = new Pushes(map, name, axes, slots, setup.Pushes ?? []);
        var overlays = new Overlays(map, name, world, setup.SoundFolder ?? "", setup.Pictures ?? []);
        var lenses = new Lenses(map, name, world, axes, setup.SoundFolder ?? "", Plugin.Settings.LensFlares.Value ? setup.Lenses ?? [] : []);
        var portals = new Portals(map, name, world, axes, Plugin.Settings.WaterReflections.Value);
        var guns = new Guns(map, name, world, axes, slots);
        var ladders = new Ladders(map, name, world, axes, setup.Ladders ?? []);
        map.StartGlobalTask(async () =>
        {
            using var hold = ladders; // whatever ends the logic, nobody stays weightless
            using var pace = new Pace(name, world); // nor slow
            using var eyes = new Views(map, name, world, axes, slots, pace); // nor with somebody else's eyes
            using var suns = new WorldSun(map, name, world);
            try { await Run(map, name, world, axes, logic, slots, buttons, await Animations.Load(map, name, setup.Clips ?? [], setup.Animated ?? [], slots), sounds, particles, path, floor, rides, setup.Check ?? [], holds, glows, lights, props, ladders, shades, ropes, screens, faces, setup.Looks, highlights, air, pushes, lenses, overlays, pace, eyes, portals, guns); }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{name}: logic stopped: {e}");
                if (!map.IsRemoved && !world.IsDisposed) Failures.Keep(path, options, $"its logic stopped: {e}");
            }
        });
    }

    /// <summary>
    /// Moving colliders push riders, but slide away under them. Resonite's CharacterParenter puts whoever is inside a trigger box under the vehicle's slot and takes
    /// them out again when they leave; it runs for each user on their own machine.
    /// </summary>
    static List<Seats> AddRides(Slot map, Dictionary<int, Rest> slots, Ride[] rides)
    {
        if (Axes.Local(map) is not { } axes) return [];
        var found = new List<Seats>();
        foreach (var ride in rides)
        {
            if (!slots.TryGetValue(ride.E, out var rest)) continue;
            float3 a = axes.Vector(ride.Mins), b = axes.Vector(ride.Maxs), size = b - a;
            var box = rest.Slot.AddSlot("source ride");
            var collider = box.AttachComponent<BoxCollider>();
            collider.Type.Value = ColliderType.Trigger;
            collider.IgnoreRaycasts.Value = true; // buttons inside stay in reach
            collider.Offset.Value = (a + b) * 0.5f;
            collider.Size.Value = new float3(MathF.Abs(size.x), MathF.Abs(size.y), MathF.Abs(size.z));
            var parenter = box.AttachComponent<CharacterParenter>();
            parenter.TriggersOnly.Value = true;
            parenter.NestIntoSpace.Value = true;
            parenter.MustBeOnGround.Value = false; // still aboard while jumping
            parenter.ParentSpace.UseLocalSpaceOf(rest.Slot);
            found.Add(new(ride.E, rest.Slot, collider));
        }
        return found;
    }

    /// <summary>A vehicle's box.</summary>
    sealed class Seats(int entity, Slot vehicle, BoxCollider box)
    {
        public readonly int Entity = entity;
        public readonly Slot Vehicle = vehicle;
        public readonly BoxCollider Box = box;
        public float3 Middle, Low, High;
        public double Moved = double.MinValue;
        public bool Gone => Box.IsRemoved || Vehicle.IsRemoved;

        public void Measure(double now)
        {
            var middle = Box.Slot.LocalPointToGlobal(Box.Offset.Value);
            if ((middle - Middle).Magnitude > 0.001f) Moved = now;
            Middle = Low = High = middle;
            var half = Box.Size.Value * 0.5f;
            for (var i = 0; i < 8; i++)
            {
                var p = Box.Slot.LocalPointToGlobal(Box.Offset.Value + new float3((i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z));
                (Low, High) = (MathX.Min(Low, p), MathX.Max(High, p));
            }
        }

        /// <summary>Clearly outside, not just jumping or leaning out.</summary>
        public bool IsFar(float3 feet)
        {
            const float Margin = 1.5f;
            var p = Box.Slot.GlobalPointToLocal(feet) - Box.Offset.Value;
            var half = Box.Size.Value * 0.5f;
            return MathF.Abs(p.x) > half.x + Margin || MathF.Abs(p.y) > half.y + Margin || MathF.Abs(p.z) > half.z + Margin;
        }

        public bool Meets(Seats o) => Low.x <= o.High.x && Low.y <= o.High.y && Low.z <= o.High.z && o.Low.x <= High.x && o.Low.y <= High.y && o.Low.z <= High.z;
    }

    /// <summary>
    /// A tram drives onto a lift: whoever sits in the tram must stay the tram's passenger, or it would leave them on the lift. So where two boxes meet, the one that is
    /// carried counts, else the one that moves, else nothing changes.
    /// </summary>
    static void OneAtATime(List<Seats> rides, double now)
    {
        if (rides.Count < 2) return;
        foreach (var r in rides) if (!r.Gone) r.Measure(now);
        foreach (var r in rides)
        {
            if (r.Gone) continue;
            var meets = false;
            bool? off = null;
            foreach (var o in rides)
            {
                if (ReferenceEquals(o, r) || o.Gone || !r.Meets(o)) continue;
                meets = true;
                bool moves = now - r.Moved < 0.5, other = now - o.Moved < 0.5;
                if (o.Vehicle.IsChildOf(r.Vehicle)) off = true;
                else if (!r.Vehicle.IsChildOf(o.Vehicle) && moves != other) off = off == true || other;
                else if (r.Vehicle.IsChildOf(o.Vehicle)) off ??= false;
            }
            var on = meets ? off is { } decided ? !decided : r.Box.Enabled : true;
            if (r.Box.Enabled != on) r.Box.Enabled = on;
        }
    }

    /// <summary>
    /// Resonite didn't always let go of people who had walked off a lift (bm_c1a0b, 2026-12-31: still aboard 5800 units away); the next ride would have dragged them along.
    /// First the way the parenter does it, then by hand.
    /// </summary>
    static void LetGo(World world, string name, List<Seats> rides, HashSet<(ulong, int)> asked)
    {
        foreach (var u in world.AllUsers)
        {
            if (u.Root is not { Slot: { } body } root || Carrier(body, rides) is var on && on < 0 || rides.First(r => r.Entity == on) is not { } ride || !ride.IsFar(root.GroundProjectedHeadPosition)) continue;
            var again = !asked.Add(((ulong)u.AllocationID, on));
            var walk = u == world.LocalUser ? root.GetRegisteredComponent<LocomotionController>() : null;
            if (walk is not null && !again) walk.PopOutOfSpace(ride.Vehicle);
            else { body.SetParent(world.RootSlot); asked.Remove(((ulong)u.AllocationID, on)); }
            Plugin.Log.LogInfo($"{name}: player {u.AllocationID} walked off #{on} and was still aboard: let go{(walk is not null && !again ? "" : " by hand")}");
        }
    }

    /// <summary>The innermost vehicle a user sits under; -1 = none.</summary>
    static int Carrier(Slot user, List<Seats> rides)
    {
        Seats? found = null;
        foreach (var r in rides)
            if (!r.Gone && user.IsChildOf(r.Vehicle) && (found is null || r.Vehicle.IsChildOf(found.Vehicle))) found = r;
        return found?.Entity ?? -1;
    }

    static async Task Run(Slot map, string name, World world, Axes axes, Func<string, string> logic, Dictionary<int, Rest> slots, List<(int Entity, Slot Slot, ValueField<bool> Pressed)> buttons, Animations? animations, Sounds? sounds, Particles? particles, string path, float? floor, List<Seats> rides, int[] check, List<(int Entity, TouchButton Button)> holds, Dictionary<int, List<MeshRenderer>> glows, Glow[] lights, LooseProps props, Ladders ladders, Shades shades, Ropes ropes, Screens screens, Faces faces, bool looks, Highlights? highlights, Air air, Pushes pushes, Lenses lenses, Overlays overlays, Pace pace, Views camera, Portals portals, Guns guns)
    {
        double now = 0, checkedAt = 0;
        var beams = new Beams(map, name, axes);
        var signs = new Signs(map, name, slots);
        Report.Write($"---- {name}: logic starts ----");
        Task<bool>? travel = null;
        var seen = buttons.Select(b => b.Pressed.Value.Value).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var players = new List<float[]>();
        var uses = new List<int[]>();
        var views = new List<float[]>();
        var asked = new HashSet<(ulong, int)>();
        while (!map.IsRemoved && !world.IsDisposed)
        {
            if (travel is not null)
            {
                // Everything stands still while the next map loads, or a train would leave with its passengers.
                if (!travel.IsCompleted) { await default(NextUpdate); continue; }
                if (await travel) return; // this map is about to go
                travel = null;
                clock.Restart();
            }
            portals.Step();
            players.Clear();
            uses.Clear();
            views.Clear();
            foreach (var u in world.AllUsers)
                if (u.Root is { } body)
                {
                    // Not FeetPosition: those are the avatar's ankles, which are well above the floor and go up and down with each step.
                    players.Add([u.AllocationID, .. axes.ToSource(map.GlobalPointToLocal(body.GroundProjectedHeadPosition))]);
                    if (!looks) continue;
                    // The way they look from a second point, so that the map's own size and turn don't matter.
                    var (from, way) = u == world.LocalUser && camera.Taken ? (world.LocalUserViewPosition, world.LocalUserViewRotation) : (body.HeadPosition, body.HeadRotation); // the fog is where the picture is
                    float[] eyes = axes.ToSource(map.GlobalPointToLocal(from)), ahead = axes.ToSource(map.GlobalPointToLocal(from + way * float3.Forward));
                    views.Add([u.AllocationID, .. eyes, ahead[0] - eyes[0], ahead[1] - eyes[1], ahead[2] - eyes[2]]);
                }
            for (var i = 0; i < buttons.Count; i++)
            {
                var (entity, slot, pressed) = buttons[i];
                if (pressed.IsRemoved || pressed.Value.Value == seen[i]) continue;
                seen[i] = pressed.Value.Value;
                if (Nearest(world, slot.GlobalPosition) is { } by) uses.Add([entity, by.AllocationID]);
            }
            var dt = clock.Elapsed.TotalSeconds;
            clock.Restart();
            // Once a second the logic gets to see where its parts really are; differences end up in the log as "CHECK".
            float[][]? places = null;
            if (now - checkedAt >= 1)
            {
                checkedAt = now;
                LetGo(world, name, rides, asked);
                places = [.. check.Where(e => slots.TryGetValue(e, out var r) && !r.Slot.IsRemoved).Select(e => (float[])[e, .. axes.ToSource(map.GlobalPointToLocal(slots[e].Slot.GlobalPosition))])];
            }
            var aboard = world.AllUsers.Where(u => u.Root is not null).Select(u => new[] { u.AllocationID, Carrier(u.Root.Slot, rides) }).ToList();
            var held = props.Held();
            var (swings, aims) = guns.Swings();
            var answer = logic(JsonSerializer.Serialize(new { Dt = dt, Players = players, Uses = uses, Report = Report.On, Places = places, Aboard = aboard, Held = held, Shots = guns.Shots(), Swings = swings, Aims = aims, Views = views, Riders = camera.Riders(), Walkers = ladders.Walkers(), Pressed = holds.Where(h => !h.Button.IsRemoved && h.Button.IsPressed.Value).Select(h => h.Entity).ToArray() }));
            var output = answer.Length > 0 ? JsonSerializer.Deserialize<Output>(answer)! : null;
            if (output is not null)
            {
                foreach (var c in output.Copies ?? [])
                    if (slots.TryGetValue(c[1], out var like) && props.Copy(c[1], c[0], like) is { } copy)
                    {
                        slots[c[0]] = copy;
                        shades.Follow(like.Slot, copy.Slot);
                    }
                foreach (var s in output.Skins ?? []) ShowSkin(slots, s[0], s[1]);
                foreach (var l in output.Lamps ?? []) SwitchLamps(map, l[0], l[1] != 0);
                foreach (var l in output.LampColors ?? []) if (lamps.TryGetValue(map, out var byStyle) && byStyle.TryGetValue(l.Style, out var pieces)) foreach (var s in pieces) shades.Apply(s, l.Color);
                if (highlights is not null) foreach (var h in output.Highlights ?? []) if (slots.TryGetValue(h[0], out var used)) highlights.Show(used.Slot, h[1]);
                air.Apply(output.Fogs, output.Grades);
                overlays.Apply(output.Veils, output.Captions, output.Shakes, output.Pictures, map.GlobalScale.x);
                if (Plugin.Settings.Texts.Value) signs.Apply(output.Signs);
                lenses.Apply(output.Lenses);
                pushes.Switch(output.Pushes);
                pace.Apply(output.Speeds);
                camera.Apply(output.Views);
                props.Show(output.Holds);
                props.Allow(output.Grabs);
                ladders.Switch(output.Ladders);
                portals.Apply(output.Portals);
                guns.Apply(output.Guns, output.Weapons);
                Apply(map, name, world, axes, slots, output, animations, sounds, camera);
                ladders.Apply(output.Climbs);
                foreach (var e in output.Effects ?? []) particles?.Apply(e);
                foreach (var b in output.Beams ?? []) beams.Apply(b);
                foreach (var t in output.Tints ?? []) Glows.Tint(glows, lights, t.Lead, t.Color, t.Size);
                if (output.Exposure is { } by) { shades.Expose(by); Shines.Expose(map, by); }
                foreach (var s in output.Screens ?? []) screens.Show(s[0], s[1]);
                foreach (var f in output.Films ?? []) screens.Shoot((int)f[0], f[1]);
                foreach (var f in output.Faces ?? []) faces.Play(f);
                foreach (var r in output.Ropes ?? []) ropes.Move(r);
                foreach (var s in output.Shades ?? []) if (slots.TryGetValue(s.E, out var thing)) shades.Apply(thing.Slot, s.Color);
                Glows.Switch(glows, output.Lit, true);
                Glows.Switch(glows, output.Unlit, false);
            }
            OneAtATime(rides, now += dt);
            animations?.Update();
            faces.Update();
            sounds?.Update();
            particles?.Update();
            beams.Update();
            overlays.Update();
            camera.Update();
            pace.Update();
            lenses.Update((float)dt);
            if (output?.Next is { } next) travel = Travel(map, name, world, axes, next, path, floor);
            await default(NextUpdate);
        }
    }

    static Task<bool>? Travel(Slot map, string name, World world, Axes axes, NextMap next, string path, float? floor)
    {
        Plugin.Log.LogInfo($"{name}: goes on in {next.Map}, landmark '{next.Landmark}'{(next.Mark is null ? " (not on this map)" : "")}{(Plugin.Settings.NextMap.Value ? "" : "; Maps.NextMap is off")}");
        if (!Plugin.Settings.NextMap.Value) return null;
        return SourceDrop.Travel(new(path, next.Map, next.Landmark, map, next.Mark is { } m ? axes.Point(m) : null, JsonSerializer.Serialize(next), floor), world);
    }

    /// <summary>Takes riders off a map that is about to go: they sit under its vehicles' slots and would be deleted with them.</summary>
    public static void LetOff(Slot map, World world)
    {
        foreach (var box in map.GetAllChildren().Where(s => s.Name == "source ride").ToList()) box.Destroy(); // or they'd be taken aboard again
        foreach (var u in world.AllUsers)
            if (u.Root?.Slot is { } rider && rider.IsChildOf(map)) rider.SetParent(world.RootSlot);
    }

    static User? Nearest(World world, float3 point) => world.AllUsers.Where(u => u.Root is not null).OrderBy(u => (u.Root.GroundProjectedHeadPosition - point).SqrMagnitude).FirstOrDefault();

    const string SkinNode = "source skin ";

    const string LampNode = "source lightstyle ";
    /// <summary>What each group of lamps lights, by light style (SourceGltf.GltfExporter.LampNode).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Slot, Dictionary<int, List<Slot>>> lamps = [];

    static void SetupLamps(Slot map, string name, int[][] states)
    {
        if (states.Length == 0) return;
        var found = new Dictionary<int, List<Slot>>();
        foreach (var s in map.GetAllChildren())
            if (s.Name is { } n && n.StartsWith(LampNode, StringComparison.Ordinal) && int.TryParse(n.AsSpan(LampNode.Length).ToString().Split(' ')[0], out var style))
                if (found.TryGetValue(style, out var list)) list.Add(s); else found[style] = [s];
        lamps.AddOrUpdate(map, found);
        foreach (var s in states) SwitchLamps(map, s[0], s[1] != 0);
        Plugin.Log.LogInfo($"{name}: {states.Length} groups of lamps that switch, {states.Count(s => s[1] != 0)} on: {string.Join(", ", states.Select(s => $"{s[0]} ({found.GetValueOrDefault(s[0])?.Count ?? 0} pieces)"))}");
    }

    static void SwitchLamps(Slot map, int style, bool on)
    {
        if (!lamps.TryGetValue(map, out var all) || !all.TryGetValue(style, out var list)) return;
        foreach (var s in list) if (!s.IsRemoved && s.ActiveSelf != on) s.ActiveSelf = on;
    }

    /// <summary>Its looks lie under it, or under its moving parts, each named after the skins it is for. One without a skin's look keeps the one it has.</summary>
    static void ShowSkin(Dictionary<int, Rest> slots, int entity, int skin)
    {
        if (!slots.TryGetValue(entity, out var rest) || rest.Slot.IsRemoved) return;
        bool Has(Slot look) => look.Name![SkinNode.Length..].Split(' ').Any(n => int.TryParse(n, out var s) && s == skin);
        foreach (var part in rest.Slot.Children.Where(c => c.Name?.StartsWith("source bone ", StringComparison.Ordinal) == true).Prepend(rest.Slot).ToList())
        {
            var looks = part.Children.Where(c => c.Name?.StartsWith(SkinNode, StringComparison.Ordinal) == true).ToList();
            if (!looks.Any(Has)) continue;
            foreach (var l in looks) l.ActiveSelf = Has(l);
        }
    }

    static void Place(Dictionary<int, Rest> slots, Axes axes, Move m)
    {
        if (!slots.TryGetValue(m.E, out var rest) || rest.Slot.IsRemoved) return;
        rest.Now = m;
        // Offsets and turns come in map space; the slot's parent may be rotated.
        rest.Slot.LocalPosition = rest.Position + rest.Parent.Inverted * axes.Vector(m.T);
        rest.Slot.LocalRotation = rest.Parent.Inverted * axes.Rotation(m.R) * rest.Parent * rest.Rotation;
    }

    static void Apply(Slot map, string name, World world, Axes axes, Dictionary<int, Rest> slots, Output o, Animations? animations, Sounds? sounds, Views camera)
    {
        // Moves are counted from before anything changed hands: a lift that arrives and is hooked onto something in one step would go down twice (bm_c0a0b, 2026-12-30).
        // People who step aboard are the exception, their moves are counted from aboard. tests/SlotHost.cs does the same without Resonite; keep them alike.
        var boarding = o.Attached.Where(a => a.FromRest).Select(a => a.E).ToHashSet();
        foreach (var m in o.Moves) if (!boarding.Contains(m.E)) Place(slots, axes, m);
        foreach (var a in o.Attached) Reparent(map, slots, axes, a);
        foreach (var m in o.Moves) if (boarding.Contains(m.E)) Place(slots, axes, m);
        foreach (var a in o.Animated) animations?.Play(a);
        foreach (var s in o.Sounds) sounds?.Apply(s);
        foreach (var e in o.Show) if (slots.TryGetValue(e, out var r) && !r.Slot.IsRemoved) r.Slot.ActiveSelf = true;
        foreach (var e in o.Hide)
        {
            if (!slots.TryGetValue(e, out var r) || r.Slot.IsRemoved) continue;
            // Riders sit under the slot and must not vanish with it.
            foreach (var u in world.AllUsers)
                if (u.Root?.Slot is { } rider && rider.IsChildOf(r.Slot)) rider.SetParent(world.RootSlot);
            r.Slot.ActiveSelf = false;
        }
        foreach (var e in o.Draw) SetDrawn(e, true);
        foreach (var e in o.Undraw) SetDrawn(e, false);
        // Only the entity's own meshes: things attached to it are other slots, and its collider stays.
        void SetDrawn(int e, bool on)
        {
            if (!slots.TryGetValue(e, out var r) || r.Slot.IsRemoved) return;
            foreach (var s in r.Slot.Children.Where(c => c.Name?.StartsWith("source ", StringComparison.Ordinal) == true).Prepend(r.Slot))
                foreach (var renderer in s.Name?.StartsWith(SkinNode, StringComparison.Ordinal) == true || s.Name?.StartsWith(LampNode, StringComparison.Ordinal) == true ? s.GetComponentsInChildren<MeshRenderer>() : s.GetComponents<MeshRenderer>()) renderer.Enabled = on;
        }
        foreach (var j in o.Jumps)
        {
            // Everyone positions their own avatar, so only the importer can be moved from here.
            if (world.LocalUser is not { Root: { } user } me || me.AllocationID != j.Player) { Plugin.Log.LogInfo($"{name}: the map wanted to teleport another player"); continue; }
            var feet = map.LocalPointToGlobal(axes.Point(j.To)) + float3.Up * 0.05f;
            floatQ? facing = null;
            if (j.From is { } from)
            {
                var (at, turn) = camera.Where(from);
                var ahead = turn * float3.Forward;
                if ((ahead = new float3(ahead.x, 0, ahead.z)).Magnitude > 0.01f) facing = floatQ.LookRotation(ahead.Normalized, float3.Up);
                feet = new float3(at.x, feet.y, at.z);
                Plugin.Log.LogInfo($"{name}: you go on from where the camera was, {at}");
            }
            user.PositionReliably(() =>
            {
                if (facing is { } way) user.FeetRotation = way;
                else if (j.Yaw is { } yaw && MathF.SinCos(yaw * MathF.PI / 180) is var (sin, cos))
                    user.FeetRotation = floatQ.LookRotation(map.LocalPointToGlobal(axes.Point([cos, sin, 0])) - map.LocalPointToGlobal(axes.Point([0, 0, 0])), float3.Up);
                user.GroundProjectedHeadPosition = feet;
            });
        }
        foreach (var line in o.Report ?? []) Report.Write($"{name} {line}");
        foreach (var line in o.Log)
            if (line.StartsWith("CHECK", StringComparison.Ordinal)) Plugin.Log.LogWarning($"{name}: {line}");
            else Plugin.Log.LogInfo($"{name}: {line}");
    }
}
