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
                await default(ToBackground);
                var urls = new Uri[files.Length + 1];
                urls[0] = await db.SaveAssetAsync(Table(null)).ConfigureAwait(false);
                for (var i = 0; i < files.Length; i++) urls[i + 1] = await db.SaveAssetAsync(Table(File.ReadAllBytes(Path.Combine(folder, files[i])))).ConfigureAwait(false);
                await default(ToWorld);
                if (home!.IsRemoved) return;
                StaticTexture3D Texture(Uri url)
                {
                    var t = home.AttachComponent<StaticTexture3D>();
                    t.URL.Value = url;
                    t.WrapMode = TextureWrapMode.Clamp;
                    return t;
                }
                plain = Texture(urls[0]);
                for (var i = 0; i < files.Length; i++) tables[i] = Texture(urls[i + 1]);
                Plugin.Log.LogInfo($"{name}: {files.Length} colour tables");
                foreach (var (id, v) in views) if (v.Grade is { } g) Show(id, v, g);
            }
            catch (Exception e)
            {
                await default(ToWorld);
                Plugin.Log.LogWarning($"{name}: CHECK: no colour correction: {e}");
            }
        }

        /// <summary>
        /// The filter asks the table for a colour with gamma and expects linear light back. It takes 0 and 1 for the outer edges of the first and last texel, where the game means their middles,
        /// so every texel gets what the game's table has at the place the filter will ask from.
        /// </summary>
        static Bitmap3D Table(byte[]? table)
        {
            var made = new Bitmap3D(Side, Side, Side, TextureFormat.RGBAHalf, false, ColorProfile.Linear);
            float At(int r, int g, int b, int c) => table is null ? (c == 0 ? r : c == 1 ? g : b) / (Side - 1f) : table[((b * Side + g) * Side + r) * 3 + c] / 255f;
            for (var b = 0; b < Side; b++)
                for (var g = 0; g < Side; g++)
                    for (var r = 0; r < Side; r++)
                    {
                        Span<float> value = stackalloc float[3];
                        float Place(int i) => (i + 0.5f) / Side * (Side - 1);
                        float pr = Place(r), pg = Place(g), pb = Place(b);
                        for (var c = 0; c < 3; c++)
                        {
                            var sum = 0f;
                            for (var k = 0; k < 8; k++)
                            {
                                int ir = Math.Min((int)pr + (k & 1), Side - 1), ig = Math.Min((int)pg + (k >> 1 & 1), Side - 1), ib = Math.Min((int)pb + (k >> 2), Side - 1);
                                sum += At(ir, ig, ib, c) * Share(pr, k & 1) * Share(pg, k >> 1 & 1) * Share(pb, k >> 2);
                            }
                            value[c] = MathF.Pow(sum, 2.2f);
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
                v.Table = v.Lens.AttachComponent<LUT_Material>();
                v.Table.UseSRGB.Value = true;
                v.Table.Sidedness.Value = Sidedness.Double;
                v.Table.ZWrite.Value = ZWrite.Off;
                v.Table.ZTest.Value = ZTest.Always;
                var r = v.Lens.AttachComponent<MeshRenderer>();
                r.Mesh.Target = mesh;
                r.Materials.Add(v.Table);
                r.ShadowCastMode.Value = ShadowCastMode.Off;
                Plugin.Log.LogInfo($"{name}: colour correction for user {player}");
            }
            v.Lens.ActiveSelf = true;
            (v.Table!.LUT.Target, v.Table.SecondaryLUT.Target, v.Table.Lerp.Value) = (Of(g.A)!, Of(g.B)!, g.Mix);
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
        readonly Dictionary<int, Slot> boxes = [];

        public Pushes(Slot map, string name, Axes axes, Dictionary<int, Rest> slots, Push[] pushes)
        {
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
            foreach (var c in changes ?? []) if (boxes.TryGetValue(c[0], out var slot) && !slot.IsRemoved) slot.ActiveSelf = c[1] != 0;
        }
    }
}
