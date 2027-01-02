using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record Fog(int Player, float[] Color, float[][] Shells);
    sealed record Grade(int Player, int A, int B, float Mix);
    sealed record Push(int E, int On, float[] Mins, float[] Maxs, float[] Velocity);

    /// <summary>
    /// Fog and colour correction, both different for everyone. Each user has a slot that follows their eyes and that only they see (a stock <see cref="ValueUserOverride{T}"/>), with see-through
    /// balls that thicken the air, and a small one that puts the picture through the map's colour tables (<see cref="LUT_Material"/>). Stock components: guests have it without the mod.
    /// </summary>
    sealed class Air
    {
        // Over everything solid and what reflects on it (Shines.cs), then the sky, which the engine keeps out of the fog, then what is see-through.
        const int FogQueue = 2950, SkyQueue = 2960;
        const int MostUsers = 8, Side = 32;
        const float Lens = 0.3f; // meters from the eyes

        sealed class View
        {
            public required Slot Slot, Shown;
            public readonly List<(Slot Slot, UnlitMaterial Material)> Shells = [];
            public Slot? Lens;
            public LUT_Material? Table;
            public readonly List<Texture3DAssetMetadata> Loaded = [];
            /// <summary>Since when the host waits for its tables; null = it has them.</summary>
            public double? Waits;
            public Grade? Grade;
        }

        readonly Slot map;
        readonly string name;
        readonly World world;
        readonly bool fog;
        readonly Dictionary<int, View> views = [];
        readonly StaticTexture3D?[] tables;
        readonly Slot? home;
        StaticTexture3D? plain;
        IcoSphereMesh? ball;
        bool told;

        public Air(Slot map, string name, World world, bool fog, string[] grades, string folder)
        {
            (this.map, this.name, this.world, this.fog) = (map, name, world, fog);
            tables = new StaticTexture3D?[grades.Length];
            if (!fog && grades.Length == 0) return;
            home = map.AddSlot("source air");
            home.PersistentSelf = false; // nothing would follow anyone in a saved copy
            if (fog)
            {
                ball = home.AttachComponent<IcoSphereMesh>();
                ball.Radius.Value = 1;
                ball.Subdivisions.Value = 3;
                foreach (var m in SourceDrop.SkyMaterials(map)) m.RenderQueue.Value = SkyQueue;
            }
            if (grades.Length > 0) map.StartGlobalTask(() => Load(grades, folder));
        }

        async Task Load(string[] files, string folder)
        {
            try
            {
                var db = map.Engine.LocalDB;
                async Task<StaticTexture3D?> Texture(Slot on, byte[]? table, Way way, bool upsideDown = false)
                {
                    await default(ToBackground);
                    var url = await db.SaveAssetAsync(Table(table, way, upsideDown)).ConfigureAwait(false);
                    await default(ToWorld);
                    if (on.IsRemoved) return null;
                    var t = on.AttachComponent<StaticTexture3D>();
                    t.PreferredProfile.Value = way.Decoded ? ColorProfile.sRGB : ColorProfile.Linear;
                    t.Uncompressed.Value = true;
                    t.WrapMode = TextureWrapMode.Clamp;
                    t.URL.Value = url;
                    // Resonite loads only what something refers to, and a table that is switched to later must be there already.
                    on.AttachComponent<AssetLoader<Texture3D>>().Asset.Target = t;
                    return t;
                }
                if (await FindWay(Texture) is not { } found) return;
                plain = await Texture(home!, null, found);
                for (var i = 0; i < files.Length; i++) tables[i] = await Texture(home!, File.ReadAllBytes(Path.Combine(folder, files[i])), found);
                await default(ToWorld);
                if (home!.IsRemoved) return;
                Plugin.Log.LogInfo($"{name}: {files.Length} colour tables");
                foreach (var (id, v) in views) if (v.Grade is { } g) Show(id, v, g);
            }
            catch (Exception e)
            {
                await default(ToWorld);
                Plugin.Log.LogWarning($"{name}: CHECK: no colour correction: {e}");
            }
        }

        /// <summary>How the filter treats its table. Encoded = it looks a colour up with gamma; Decoded = what it finds is taken to have gamma.</summary>
        readonly record struct Way(bool Encoded, bool Decoded);
        /// <summary>What worked, for as long as Resonite runs.</summary>
        static Way? works;

        /// <summary>
        /// One gamma too many makes a whole map nearly black (bm_c0a0a, 2026-12-31), so the filter takes an exam first (the shader, Filters/LUT in Resonite.UnityShaders, looks colours up with gamma and gives out what the table has): a table
        /// that turns colours upside down, small pictures of a plain background through it, and the way that gives the right greys is used. An identity table wouldn't do: a filter that
        /// isn't loaded yet would pass. When none is right there is no colour correction.
        /// </summary>
        async Task<Way?> FindWay(Func<Slot, byte[]?, Way, bool, Task<StaticTexture3D?>> texture)
        {
            if (works is { } known) return known;
            await default(ToWorld);
            if (!world.Render.IsRenderingSupported) return null;
            const int Rounds = 40;
            const float Close = 0.05f;
            float[] greys = [0.5f, 0.8f]; // not darker: there 2.2 is no good stand-in for the real curve
            Way[] ways = [new(true, false), new(true, true), new(false, false), new(false, true)];
            var room = home!.AddSlot("colour test");
            try
            {
                room.GlobalPosition = new float3(0, -4000, 0);
                var mesh = room.AttachComponent<IcoSphereMesh>();
                mesh.Radius.Value = Lens;
                mesh.Subdivisions.Value = 2;
                var (lens, filter) = Filter(room, mesh);
                lens.Enabled = false;
                var right = new float[greys.Length];
                // A background comes out darker than asked for, so what it looks like is measured and turned upside down here.
                for (var i = 0; i < greys.Length; i++) right[i] = 1 - await Look(greys[i]);
                // Nothing to go by: the picture doesn't show the background.
                if (MathF.Abs(right[0] - right[1]) < 0.2f) { Plugin.Log.LogWarning($"{name}: CHECK: no colour correction: test pictures don't come out ({right[0]:0.00} {right[1]:0.00})"); return null; }
                var tests = new StaticTexture3D?[ways.Length];
                for (var w = 0; w < ways.Length; w++) tests[w] = await texture(room, null, ways[w], true);
                if (room.IsRemoved) return null;
                lens.Enabled = true;
                var seen = new float[ways.Length, greys.Length];
                var loaded = new bool[ways.Length];
                for (var round = 0; round < Rounds; round++)
                {
                    await default(NextUpdate);
                    await Task.Delay(TimeSpan.FromSeconds(0.25)).ConfigureAwait(false);
                    for (var w = 0; w < ways.Length; w++)
                    {
                        await default(ToWorld);
                        if (room.IsRemoved) return null;
                        if (tests[w] is not { IsAssetAvailable: true }) continue;
                        loaded[w] = true;
                        filter.LUT.Target = tests[w]!;
                        // The material takes a moment to change over.
                        await default(NextUpdate);
                        await default(NextUpdate);
                        var good = true;
                        for (var i = 0; i < greys.Length && good; i++) good = MathF.Abs((seen[w, i] = await Look(greys[i])) - right[i]) < Close;
                        if (!good) continue;
                        // Once more, or what the last table left behind might have passed.
                        await default(NextUpdate);
                        if (MathF.Abs(await Look(greys[0]) - right[0]) >= Close) continue;
                        works = ways[w];
                        Plugin.Log.LogInfo($"{name}: colour filter tested: looks colours up {(ways[w].Encoded ? "with" : "without")} gamma, {(ways[w].Decoded ? "takes it off again" : "gives linear light")}");
                        return ways[w];
                    }
                }
                Plugin.Log.LogWarning($"{name}: CHECK: no colour correction: the filter isn't right any way; wanted {right[0]:0.00} {right[1]:0.00}, got {string.Join(", ", ways.Select((_, w) => loaded[w] ? $"{seen[w, 0]:0.00} {seen[w, 1]:0.00}" : "a table that never loaded"))}");
                return null;
            }
            finally
            {
                await default(ToWorld);
                if (!room.IsRemoved) room.Destroy();
            }

            async Task<float> Look(float grey)
            {
                await default(ToWorld);
                var task = new RenderTask(room.GlobalPosition, floatQ.Identity) { renderObjects = [room], ClearColor = new colorX(grey, grey, grey, 1, ColorProfile.sRGB) };
                task.parameters ??= new();
                task.parameters.resolution = new int2(16, 16);
                task.parameters.textureFormat = TextureFormat.ARGB32;
                task.parameters.projection = CameraProjection.Perspective;
                task.parameters.fov = 60;
                task.parameters.clearMode = CameraClearMode.Color;
                (task.parameters.nearClip, task.parameters.farClip, task.parameters.postProcessing) = (0.01f, 10, false);
                task.ClearColor = new colorX(grey, grey, grey, 1, ColorProfile.sRGB);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var picture = await world.Render.RenderToBitmap(task).WaitAsync(limit.Token).ConfigureAwait(false);
                return picture.GetPixel(8, 8).g;
            }
        }

        static (MeshRenderer, LUT_Material) Filter(Slot on, IcoSphereMesh mesh)
        {
            var m = on.AttachComponent<LUT_Material>();
            m.UseSRGB.Value = true;
            m.Sidedness.Value = Sidedness.Double;
            m.ZWrite.Value = ZWrite.Off;
            m.ZTest.Value = ZTest.Always;
            var r = on.AttachComponent<MeshRenderer>();
            r.Mesh.Target = mesh;
            r.Materials.Add(m);
            r.ShadowCastMode.Value = ShadowCastMode.Off;
            return (r, m);
        }

        /// <summary>
        /// The filter takes 0 and 1 for the outer edges of the first and last texel, where the game means their middles, so every texel gets what the game's table has at the place the
        /// filter will ask from.
        /// </summary>
        static Bitmap3D Table(byte[]? table, Way way, bool upsideDown)
        {
            var made = new Bitmap3D(Side, Side, Side, way.Decoded ? TextureFormat.RGBA32 : TextureFormat.RGBAHalf, false, way.Decoded ? ColorProfile.sRGB : ColorProfile.Linear);
            float At(int r, int g, int b, int c) => table is not null ? table[((b * Side + g) * Side + r) * 3 + c] / 255f : (c == 0 ? r : c == 1 ? g : b) / (Side - 1f) is var same && upsideDown ? 1 - same : same;
            for (var b = 0; b < Side; b++)
                for (var g = 0; g < Side; g++)
                    for (var r = 0; r < Side; r++)
                    {
                        Span<float> value = stackalloc float[3];
                        float Place(int i) => ((i + 0.5f) / Side is var asked && way.Encoded ? asked : MathF.Pow(asked, 1 / 2.2f)) * (Side - 1);
                        float pr = Place(r), pg = Place(g), pb = Place(b);
                        for (var c = 0; c < 3; c++)
                        {
                            var sum = 0f;
                            for (var k = 0; k < 8; k++)
                            {
                                int ir = Math.Min((int)pr + (k & 1), Side - 1), ig = Math.Min((int)pg + (k >> 1 & 1), Side - 1), ib = Math.Min((int)pb + (k >> 2), Side - 1);
                                sum += At(ir, ig, ib, c) * Share(pr, k & 1) * Share(pg, k >> 1 & 1) * Share(pb, k >> 2);
                            }
                            value[c] = way.Decoded ? sum : MathF.Pow(sum, 2.2f);
                        }
                        made.SetPixel(r, g, b, new color(value[0], value[1], value[2], 1));
                    }
            return made;

            static float Share(float at, int upper) => upper == 1 ? at - (int)at : 1 - (at - (int)at);
        }

        View? Of(int player)
        {
            if (views.TryGetValue(player, out var view) && !view.Slot.IsRemoved) return view;
            if (views.Count >= MostUsers || home is null || home.IsRemoved || world.AllUsers.FirstOrDefault(u => u.AllocationID == player) is not { } user) return null;
            var slot = home.AddSlot("view");
            var follow = slot.AttachComponent<PositionAtUser>();
            follow.TargetUser.Target = user;
            follow.PositionSource.Value = UserRoot.UserNode.View;
            follow.RotationSource.Value = UserRoot.UserNode.None;
            if (!follow.PositionDrive.IsLinkValid) follow.PositionDrive.Target = slot.Position_Field;
            follow.RunAfterFinalPoseUpdate.Value = true;
            var shown = slot.AddSlot("shown");
            shown.ActiveSelf = false;
            var only = shown.ActiveSelf_Field.OverrideForUser(user, true);
            only.Default.Value = false;
            only.ClearOnUserLeave.Value = true;
            return views[player] = new() { Slot = slot, Shown = shown };
        }

        public void Apply(Fog[]? fogs, Grade[]? grades)
        {
            if (home is null || home.IsRemoved) return;
            foreach (var (id, v) in views.ToList())
                if (world.AllUsers.All(u => u.AllocationID != id)) { if (!v.Slot.IsRemoved) v.Slot.Destroy(); views.Remove(id); }
            foreach (var (id, v) in views)
                if (id == (int)world.LocalUser.AllocationID && v.Waits is { } since && v.Table is { LUT.IsAssetAvailable: true, SecondaryLUT.IsAssetAvailable: true })
                {
                    Plugin.Log.LogInfo($"{name}: colour tables loaded after {world.Time.WorldTime - since:0.0} s");
                    v.Waits = null;
                }
            if (fog) foreach (var f in fogs ?? []) if (Of(f.Player) is { } v) Show(v, f);
            if (tables.Length > 0) foreach (var g in grades ?? []) if (Of(g.Player) is { } v) { v.Grade = g; Show(g.Player, v, g); }
        }

        void Show(View v, Fog f)
        {
            for (var i = 0; i < f.Shells.Length; i++)
            {
                if (v.Shells.Count <= i)
                {
                    var slot = v.Shown.AddSlot("fog");
                    var m = slot.AttachComponent<UnlitMaterial>();
                    m.BlendMode.Value = BlendMode.Alpha;
                    m.ZWrite.Value = ZWrite.Off;
                    m.Sidedness.Value = Sidedness.Double;
                    m.RenderQueue.Value = FogQueue;
                    var r = slot.AttachComponent<MeshRenderer>();
                    r.Mesh.Target = ball!;
                    r.Materials.Add(m);
                    r.ShadowCastMode.Value = ShadowCastMode.Off;
                    v.Shells.Add((slot, m));
                }
                var (at, material) = v.Shells[i];
                at.LocalScale = float3.One * (f.Shells[i][0] * MetersPerUnit);
                material.TintColor.Value = new colorX(f.Color[0], f.Color[1], f.Color[2], f.Shells[i][1], ColorProfile.sRGB);
            }
            for (var i = 0; i < v.Shells.Count; i++) if (v.Shells[i].Slot.ActiveSelf != i < f.Shells.Length) v.Shells[i].Slot.ActiveSelf = i < f.Shells.Length;
            if (told || f.Shells.Length == 0) return;
            told = true;
            Plugin.Log.LogInfo(FormattableString.Invariant($"{name}: first fog: {f.Shells.Length} layers from {f.Shells[0][0] * MetersPerUnit:0.#} to {f.Shells[^1][0] * MetersPerUnit:0.#} m, up to {1 - f.Shells.Aggregate(1f, (left, s) => left * (1 - s[1])):P0}, colour {f.Color[0]:0.##} {f.Color[1]:0.##} {f.Color[2]:0.##}"));
        }

        void Show(int player, View v, Grade g)
        {
            StaticTexture3D? Of(int i) => i < 0 ? plain : tables[i];
            var on = (g.A >= 0 || g.B >= 0) && Of(g.A) is not null && Of(g.B) is not null;
            if (!on) { if (v.Lens is not null) v.Lens.ActiveSelf = false; return; }
            if (v.Lens is null)
            {
                v.Lens = v.Shown.AddSlot("colours");
                v.Lens.GlobalScale = float3.One;
                var mesh = v.Lens.AttachComponent<IcoSphereMesh>();
                mesh.Radius.Value = Lens;
                mesh.Subdivisions.Value = 2;
                (var lens, v.Table) = Filter(v.Lens, mesh);
                OnlyWhenLoaded(v, lens);
                v.Waits = world.Time.WorldTime;
                Plugin.Log.LogInfo($"{name}: colour correction for user {player}");
            }
            v.Lens.ActiveSelf = true;
            (v.Table!.LUT.Target, v.Table.SecondaryLUT.Target, v.Table.Lerp.Value) = (Of(g.A)!, Of(g.B)!, g.Mix);
            (v.Loaded[0].Texture.Target, v.Loaded[1].Texture.Target) = (Of(g.A)!, Of(g.B)!);
        }

        /// <summary>
        /// A table that isn't loaded is all mid-grey to the shader, and so was the owner's whole screen (infra_c2_m1_reserve1, 2027-01-02: 37 s, and for good the time before). Everybody loads them on
        /// their own, so stock parts switch the filter on everyone's computer: a table says how wide it is once it's there.
        /// </summary>
        static void OnlyWhenLoaded(View v, MeshRenderer lens)
        {
            lens.Enabled = false;
            var all = v.Lens!.AttachComponent<MultiBoolConditionDriver>();
            all.Mode.Value = MultiBoolConditionDriver.ConditionMode.All;
            for (var i = 0; i < 2; i++)
            {
                var table = v.Lens.AttachComponent<Texture3DAssetMetadata>();
                var there = v.Lens.AttachComponent<ValueField<bool>>();
                var wide = v.Lens.AttachComponent<ValueEqualityDriver<int>>();
                wide.Reference.Value = Side;
                wide.TargetValue.Target = table.Width;
                wide.Target.Target = there.Value;
                all.Conditions.Add().Field.Target = there.Value;
                v.Loaded.Add(table);
            }
            all.Target.Target = lens.EnabledField;
        }
    }

    /// <summary>The world's own sun knows nothing of the map's walls. Says so, and with Maps.WorldSunOff switches it off for as long as the map is there.</summary>
    sealed class WorldSun : IDisposable
    {
        readonly List<Light> off = [];

        public WorldSun(Slot map, string name, World world)
        {
            var suns = world.RootSlot.GetComponentsInChildren<Light>().Where(l => l.LightType.Value == LightType.Directional && l.Enabled && l.Slot.IsActive && !l.Slot.IsChildOf(map, true)).ToList();
            if (suns.Count == 0) return;
            if (Plugin.Settings.WorldSunOff.Value)
                foreach (var s in suns) if (!s.EnabledField.IsDriven) { s.Enabled = false; off.Add(s); }
            Plugin.Log.LogInfo($"{name}: the world has {suns.Count} suns of its own ({string.Join(", ", suns.Select(s => $"'{s.Slot.Name}' {s.Intensity.Value:0.##}").Take(4))}), which shine through the map's walls; {(Plugin.Settings.WorldSunOff.Value ? $"{off.Count} switched off until the map is gone" : "Maps.WorldSunOff switches them off")}");
        }

        public void Dispose() { foreach (var s in off) if (!s.IsRemoved) s.Enabled = true; }
    }

    /// <summary>trigger_push: boxes with a stock <see cref="CharacterForceField"/>, which every user's own computer obeys.</summary>
    sealed class Pushes
    {
        readonly Axes axes;
        readonly Dictionary<int, Slot> boxes = [];

        public Pushes(Slot map, string name, Axes axes, Dictionary<int, Rest> slots, Push[] pushes)
        {
            this.axes = axes;
            foreach (var p in pushes)
            {
                var slot = map.AddSlot("source push");
                float3 a = axes.Point(p.Mins), b = axes.Point(p.Maxs), size = b - a;
                slot.LocalPosition = (a + b) * 0.5f;
                var box = slot.AttachComponent<BoxCollider>();
                box.Size.Value = new float3(MathF.Abs(size.x), MathF.Abs(size.y), MathF.Abs(size.z));
                box.Type.Value = ColliderType.Trigger;
                box.IgnoreRaycasts.Value = true;
                var force = slot.AttachComponent<CharacterForceField>();
                force.ForceMode.Value = CharacterForceField.Mode.ConstantVelocity;
                force.ForceSpace.Value = CharacterForceField.Space.Slot;
                force.Force.Value = axes.Vector(p.Velocity);
                slot.ActiveSelf = false;
                // What it hangs on may move.
                if (slots.TryGetValue(p.On, out var on) && !on.Slot.IsRemoved) slot.SetParent(on.Slot);
                boxes[p.E] = slot;
            }
            if (pushes.Length > 0) Plugin.Log.LogInfo($"{name}: {pushes.Length} places that push");
        }

        public void Switch(int[][]? changes)
        {
            foreach (var c in changes ?? []) if (boxes.TryGetValue(c[0], out var slot) && !slot.IsRemoved)
            {
                slot.ActiveSelf = c[1] != 0;
                // A conveyor that changed its speed or direction.
                if (c.Length >= 5 && slot.GetComponent<CharacterForceField>() is { } force) force.Force.Value = axes.Vector([c[2], c[3], c[4]]);
            }
        }
    }
}
