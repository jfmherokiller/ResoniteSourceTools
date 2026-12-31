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
    sealed record Setup(int[] Usable, int Entities, int Simulated, Clip[]? Clips, Dictionary<int, string>? Animated, Ride[]? Rides, string? SoundFolder, SoundFile[]? SoundFiles);
    sealed record Ride(int E, float[] Mins, float[] Maxs);
    sealed record Move(int E, float[] T, float[] R);
    sealed record Jump(int Player, float[] To, float? Yaw);
    sealed record Output(Move[] Moves, int[] Show, int[] Hide, int[] Draw, int[] Undraw, Jump[] Jumps, string[] Log, Attach[] Attached, Animate[] Animated, Sound[] Sounds);

    // Node names written by SourceGltf.GltfExporter.
    const string AxisNode = "source axis ";
    const float MetersPerUnit = 0.0254f;

    /// <summary>A slot as imported, before anything moved.</summary>
    sealed record Rest(Slot Slot, float3 Position, floatQ Rotation, floatQ Parent);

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
        public float3 Point(float[] v) => Origin + Vector(v);
        public float[] ToSource(float3 p) { p -= Origin; return [MathX.Dot(p, X) / MetersPerUnit, MathX.Dot(p, Y) / MetersPerUnit, MathX.Dot(p, Z) / MetersPerUnit]; }
    }

    public static void Start(Slot map, string name, World world, string file)
    {
        if (Axes.Find(map) is not { } axes) { Plugin.Log.LogWarning($"{name}: the importer dropped the '{AxisNode}' nodes, so the map's logic can't run"); return; }
        Func<string, string> logic;
        try { logic = Plugin.Converter.OpenLogic(file); }
        catch (Exception e) { Plugin.Log.LogError($"{name}: logic didn't start: {e}"); return; }

        var slots = new Dictionary<int, Rest>();
        foreach (var s in map.GetAllChildren())
            if (s.Name is { } n && n.LastIndexOf('#') is var at && at > 0 && int.TryParse(n.AsSpan(at + 1), out var index) && s.Parent is { } parent)
                slots.TryAdd(index, new(s, s.LocalPosition, s.LocalRotation, map.GlobalRotation.Inverted * parent.GlobalRotation));
        var setup = JsonSerializer.Deserialize<Setup>(logic(""))!;
        var buttons = new List<(int Entity, Slot Slot, ValueField<bool> Pressed)>();
        foreach (var index in setup.Usable)
        {
            if (!slots.TryGetValue(index, out var rest)) continue;
            // A press flips a synced value, whoever presses; the runner watches the value.
            var value = rest.Slot.AttachComponent<ValueField<bool>>();
            rest.Slot.AttachComponent<TouchButton>();
            rest.Slot.AttachComponent<ButtonToggle>().TargetValue.Target = value.Value;
            buttons.Add((index, rest.Slot, value));
        }
        var rides = AddRides(map, slots, setup.Rides ?? []);
        Plugin.Log.LogInfo($"{name}: logic running, {setup.Simulated} of {setup.Entities} entities have behaviour, {slots.Count} have slots, {buttons.Count} can be used, {rides} carry players, {setup.SoundFiles?.Length ?? 0} sound files");
        var sounds = setup.SoundFiles is { Length: > 0 } files ? new Sounds(map, name, world, axes, slots, setup.SoundFolder!, files) : null;
        map.StartGlobalTask(async () =>
        {
            try { await Run(map, name, world, axes, logic, slots, buttons, await Animations.Load(map, name, setup.Clips ?? [], setup.Animated ?? [], slots), sounds); }
            catch (Exception e) { Plugin.Log.LogError($"{name}: logic stopped: {e}"); }
        });
    }

    /// <summary>
    /// Moving colliders push riders, but slide away under them. Resonite's CharacterParenter puts whoever is inside a trigger box under the vehicle's slot and takes
    /// them out again when they leave; it runs for each user on their own machine.
    /// </summary>
    static int AddRides(Slot map, Dictionary<int, Rest> slots, Ride[] rides)
    {
        if (Axes.Local(map) is not { } axes) return 0;
        var count = 0;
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
            count++;
        }
        return count;
    }

    static async Task Run(Slot map, string name, World world, Axes axes, Func<string, string> logic, Dictionary<int, Rest> slots, List<(int Entity, Slot Slot, ValueField<bool> Pressed)> buttons, Animations? animations, Sounds? sounds)
    {
        var seen = buttons.Select(b => b.Pressed.Value.Value).ToArray();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var players = new List<float[]>();
        var uses = new List<int[]>();
        while (!map.IsRemoved && !world.IsDisposed)
        {
            players.Clear();
            uses.Clear();
            foreach (var u in world.AllUsers)
                if (u.Root is { } body) players.Add([u.AllocationID, .. axes.ToSource(map.GlobalPointToLocal(body.FeetPosition))]);
            for (var i = 0; i < buttons.Count; i++)
            {
                var (entity, slot, pressed) = buttons[i];
                if (pressed.IsRemoved || pressed.Value.Value == seen[i]) continue;
                seen[i] = pressed.Value.Value;
                if (Nearest(world, slot.GlobalPosition) is { } by) uses.Add([entity, by.AllocationID]);
            }
            var dt = clock.Elapsed.TotalSeconds;
            clock.Restart();
            var answer = logic(JsonSerializer.Serialize(new { Dt = dt, Players = players, Uses = uses }));
            if (answer.Length > 0) Apply(map, name, world, axes, slots, JsonSerializer.Deserialize<Output>(answer)!, animations, sounds);
            animations?.Update();
            sounds?.Update();
            await default(NextUpdate);
        }
    }

    static User? Nearest(World world, float3 point) => world.AllUsers.Where(u => u.Root is not null).OrderBy(u => (u.Root.FeetPosition - point).SqrMagnitude).FirstOrDefault();

    static void Apply(Slot map, string name, World world, Axes axes, Dictionary<int, Rest> slots, Output o, Animations? animations, Sounds? sounds)
    {
        foreach (var a in o.Attached) Reparent(map, slots, a);
        foreach (var m in o.Moves)
        {
            if (!slots.TryGetValue(m.E, out var rest) || rest.Slot.IsRemoved) continue;
            // Offsets and turns come in map space; the slot's parent may be rotated.
            rest.Slot.LocalPosition = rest.Position + rest.Parent.Inverted * axes.Vector(m.T);
            rest.Slot.LocalRotation = rest.Parent.Inverted * axes.Rotation(m.R) * rest.Parent * rest.Rotation;
        }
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
                foreach (var renderer in s.GetComponents<MeshRenderer>()) renderer.Enabled = on;
        }
        foreach (var j in o.Jumps)
        {
            // Everyone positions their own avatar, so only the importer can be moved from here.
            if (world.LocalUser is not { Root: { } user } me || me.AllocationID != j.Player) { Plugin.Log.LogInfo($"{name}: the map wanted to teleport another player"); continue; }
            var feet = map.LocalPointToGlobal(axes.Point(j.To)) + float3.Up * 0.05f;
            user.PositionReliably(() =>
            {
                if (j.Yaw is { } yaw && MathF.SinCos(yaw * MathF.PI / 180) is var (sin, cos))
                    user.FeetRotation = floatQ.LookRotation(map.LocalPointToGlobal(axes.Point([cos, sin, 0])) - map.LocalPointToGlobal(axes.Point([0, 0, 0])), float3.Up);
                user.FeetPosition = feet;
            });
        }
        foreach (var line in o.Log) Plugin.Log.LogInfo($"{name}: {line}");
    }
}
