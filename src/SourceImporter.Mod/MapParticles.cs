using System.Diagnostics;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.PhotonDust;
using FrooxEngine.Store;
using Renderite.Shared;
using BoxEmitterDirection = global::PhotonDust.BoxEmitterDirection;
using SphereEmitterDirection = global::PhotonDust.SphereEmitterDirection;
using TextureSheetAnimationType = global::PhotonDust.TextureSheetAnimationType;
using TrailParticleInheritance = global::PhotonDust.TrailParticleInheritance;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.ParticleRecipe and MapLogic.Effect.
    sealed record Recipe(string Name, string? Texture, bool Additive, int Columns, int Rows, float Cycles, int Most, float Rate, int[] Burst, float Delay, float? For,
        float[] Middle, float Radius, bool Shell, float[] Box, bool Turns, bool Outward, float[] Direction, float Chance, float[] Speed, float[] Gravity, float Drag, bool Follows,
        float[] Life, float[] Size, float[] Grow, float[] Angle, float[] Spin, float[] ColorA, float[] ColorB, float[][] Alpha, float[][] Tint, float[]? Trail);
    sealed record Effect(int Id, int System, int E, string? Point, float[] At, float[] Turn, float[] Map, float[] MapTurn, float Delay, bool Start, bool AtOnce, bool Stays);

    /// <summary>
    /// Particle effects, made of Resonite's own particle components (PhotonDust): every user's computer simulates them, nothing runs here per particle, and guests see them
    /// without the mod.
    /// </summary>
    sealed class Particles
    {
        sealed class Running
        {
            public required Effect Effect;
            public required Recipe Recipe;
            public Slot? Slot;
            public ParticleEmitter? Emitter;
            public double Due, Ends = double.PositiveInfinity, Gone = double.PositiveInfinity;
        }

        const double MaxWait = 10;

        readonly Slot map;
        readonly string name;
        readonly Axes axes;
        readonly Axes? local;
        readonly Dictionary<int, Rest> slots;
        readonly Recipe[] recipes;
        readonly Dictionary<int, Running> running = [];
        readonly Dictionary<string, StaticTexture2D?> textures = new(StringComparer.Ordinal);
        readonly Dictionary<(string, bool), UnlitMaterial> materials = [];
        readonly HashSet<int> told = [];
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Slot home;
        /// <summary>Short effects that are over, for the next time at the same place: sparks come again and again, and building them is a hundred messages.</summary>
        readonly Dictionary<string, Running> spent = [];
        const int MostSpent = 80;

        static string Spot(Effect e) => $"{e.System} {e.E} {e.Point} {string.Join(' ', e.E < 0 ? e.Map : e.At)} {string.Join(' ', e.E < 0 ? e.MapTurn : e.Turn)}";

        double Now => clock.Elapsed.TotalSeconds;

        public Particles(Slot map, string name, Axes axes, Dictionary<int, Rest> slots, string folder, Recipe[] recipes)
        {
            (this.map, this.name, this.axes, this.slots, this.recipes, local) = (map, name, axes, slots, recipes, Axes.Local(map));
            home = map.AddSlot("source particles");
            // An effect of half a second can't wait for its texture, so they are all fetched now.
            foreach (var file in recipes.Select(r => r.Texture).OfType<string>().Distinct()) Fetch(file, folder);
        }

        void Fetch(string file, string folder)
        {
            textures[file] = null;
            map.StartGlobalTask(async () =>
            {
                try
                {
                    var db = map.Engine.LocalDB;
                    await default(ToBackground);
                    var url = await db.ImportLocalAssetAsync(Path.Combine(folder, file), LocalDB.ImportLocation.Copy).ConfigureAwait(false);
                    await default(ToWorld);
                    if (home.IsRemoved) return;
                    if (url is null) throw new FileNotFoundException("not imported");
                    var slot = home.AddSlot(Path.GetFileNameWithoutExtension(file));
                    var texture = slot.AttachComponent<StaticTexture2D>();
                    texture.URL.Value = url;
                    texture.WrapModeU.Value = texture.WrapModeV.Value = TextureWrapMode.Clamp;
                    slot.AttachComponent<AssetLoader<Texture2D>>().Asset.Target = texture; // stays loaded, for everyone
                    textures[file] = texture;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: a particle texture couldn't be loaded: {e.Message}"); }
            });
        }

        public void Apply(Effect e)
        {
            if ((uint)e.System >= (uint)recipes.Length) return;
            var recipe = recipes[e.System];
            if (e.Start) { running[e.Id] = new() { Effect = e, Recipe = recipe, Due = Now + e.Delay + recipe.Delay }; return; }
            if (!running.TryGetValue(e.Id, out var r)) return; // over already
            if (r.Slot is null || e.AtOnce) End(r); else Finish(r);
        }

        /// <summary>No new ones; those in the air live their time out.</summary>
        static void Stop(Running r, double now)
        {
            if (r.Emitter is { IsRemoved: false } emitter) emitter.Rate.Value = 0;
            r.Ends = double.PositiveInfinity;
            r.Gone = now + r.Recipe.Life[1] + (r.Recipe.Trail?[1] ?? 0) + 0.5;
        }

        void Finish(Running r)
        {
            if (r.Recipe.Life[1] > 1000) End(r); // they'd never go
            else if (double.IsPositiveInfinity(r.Gone)) Stop(r, Now);
        }

        void End(Running r)
        {
            running.Remove(r.Effect.Id);
            if (r is { Slot.IsRemoved: false, Recipe: { For: 0, Rate: 0 }, Effect: { Stays: false, AtOnce: false } } && Now >= r.Gone && spent.Count < MostSpent && spent.TryAdd(Spot(r.Effect), r)) { r.Slot.ActiveSelf = false; return; }
            if (r.Slot is { IsRemoved: false }) r.Slot.Destroy();
        }

        public void Update()
        {
            if (running.Count == 0) return;
            foreach (var r in running.Values.ToList())
            {
                if (r.Slot is { IsRemoved: true } || Now >= r.Gone) { End(r); continue; }
                if (r.Slot is null)
                {
                    if (Now < r.Due) continue;
                    if (r.Recipe.Texture is not { } file || textures.GetValueOrDefault(file) is not { IsAssetAvailable: true } texture)
                    {
                        // Something short that comes late is worse than nothing; what goes on for ever can wait.
                        if (Now - r.Due > MaxWait && r.Recipe.For is not null) End(r);
                        continue;
                    }
                    try
                    {
                        // Waking up makes the emitter throw its burst again.
                        if (spent.Remove(Spot(r.Effect), out var again) && again.Slot is { IsRemoved: false } old) { (r.Slot, r.Emitter) = (old, again.Emitter); old.ActiveSelf = true; }
                        else Build(r, texture);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogWarning($"{name}: CHECK: effect '{r.Recipe.Name}' couldn't be made: {e}");
                        End(r);
                        continue;
                    }
                    if (r.Recipe.For is { } time) r.Ends = Now + time;
                    if (told.Add(r.Effect.System)) Plugin.Log.LogInfo($"{name}: first effect '{r.Recipe.Name}' at {r.Slot!.GlobalPosition}: {r.Recipe.Rate:0.#}/s, {r.Recipe.Burst[1]} at once, up to {r.Recipe.Most}, {r.Recipe.Life[0]:0.##}-{r.Recipe.Life[1]:0.##} s, {r.Recipe.Size[0] * MetersPerUnit:0.###}-{r.Recipe.Size[1] * MetersPerUnit:0.###} m");
                }
                else if (Now >= r.Ends)
                    // What was thrown out at once stays until the map takes it away, if it never dies.
                    if (r.Recipe.Life[1] > 1000) { if (r.Emitter is { IsRemoved: false } emitter) emitter.Rate.Value = 0; r.Ends = double.PositiveInfinity; }
                    else Stop(r, Now);
            }
        }

        /// <summary>The slot the effect sits on: its own axes are the control point's, by way of <c>Own</c>.</summary>
        (Slot Slot, Axes Own) Place(Effect e)
        {
            if (e.E < 0 || local is null || !slots.TryGetValue(e.E, out var rest) || rest.Slot.IsRemoved)
            {
                var free = map.AddSlot("source effect");
                free.LocalPosition = axes.Point(e.Map);
                free.LocalRotation = axes.Rotation(e.MapTurn);
                return (free, axes);
            }
            // Bones start out along the entity's own axes, so the turn counts from there in both cases.
            var point = e.Point is null ? null : rest.Slot.Children.Where(c => c.Name?.StartsWith(BoneNode, StringComparison.Ordinal) == true)
                .SelectMany(c => c.Children).FirstOrDefault(c => c.Name == AttachmentNode + e.Point);
            var slot = (point?.Parent ?? rest.Slot).AddSlot("source effect");
            slot.LocalPosition = point?.LocalPosition ?? local.Vector(e.At);
            slot.LocalRotation = local.Rotation(e.Turn);
            if (e.Stays) slot.SetParent(map);
            return (slot, local);
        }

        UnlitMaterial Look(Recipe r, StaticTexture2D texture)
        {
            if (materials.TryGetValue((r.Texture!, r.Additive), out var known) && !known.IsRemoved) return known;
            var material = texture.Slot.AttachComponent<UnlitMaterial>();
            material.Texture.Target = texture;
            material.TintColor.Value = colorX.White;
            material.BlendMode.Value = r.Additive ? BlendMode.Additive : BlendMode.Alpha;
            material.Sidedness.Value = Sidedness.Double;
            material.ZWrite.Value = ZWrite.Off;
            material.UseVertexColors.Value = true;
            return materials[(r.Texture!, r.Additive)] = material;
        }

        void Build(Running running, StaticTexture2D texture)
        {
            var r = running.Recipe;
            var (slot, own) = Place(running.Effect);
            running.Slot = slot;
            slot.PersistentSelf = false; // in a saved copy nothing would ever stop it
            var made = slot.SetupParticleSystem<UnlitMaterial>(true, false, true, false);
            var (system, style) = (made.System, made.Style);
            var look = Look(r, texture);
            made.Renderer.Material.Target = look;
            made.Renderer.Alignment.Value = BillboardAlignment.View;
            if (made.Material is { IsRemoved: false } spare && spare != look) spare.Destroy();

            system.MaxParticleCount.Value = r.Most;
            if (r.Follows) system.SimulationSpace.UseLocalSpaceOf(slot); else system.SimulationSpace.UseLocalSpaceOf(map);

            // ---- at birth ----
            const float M = MetersPerUnit;
            (made.Lifetime.MinValue.Value, made.Lifetime.MaxValue.Value) = (r.Life[0], r.Life[1]);
            (made.Size.MinValue.Value, made.Size.MaxValue.Value) = (r.Size[0] * M, r.Size[1] * M);
            (made.Speed.MinValue.Value, made.Speed.MaxValue.Value) = (r.Speed[0] * M, r.Speed[1] * M);
            (made.Colors.MinValue.Value, made.Colors.MaxValue.Value) = (Color(r.ColorA), Color(r.ColorB));
            if (made.AngularSpeed is { } spin) (spin.MinValue.Value, spin.MaxValue.Value) = (r.Spin[0], r.Spin[1]);
            if (r.Angle[0] != 0 || r.Angle[1] != 0)
            {
                var angle = style.AddModule<RotationRangeInitializer>();
                (angle.MinValue.Value, angle.MaxValue.Value) = (r.Angle[0], r.Angle[1]);
            }
            if (style.GetModule<PositionSimulatorModule>() is null) style.AddModule<PositionSimulatorModule>();

            // ---- over their life ----
            if (r.Gravity.Any(g => g != 0))
            {
                var pull = style.AddModule<LinearForce>();
                pull.OverrideForceSpace.UseLocalSpaceOf(map);
                pull.Force.Value = axes.Vector(r.Gravity);
            }
            if (r.Drag > 0) style.AddModule<VelocityDrag>().Drag.Value = r.Drag;
            if (r.Grow[0] != 1 || r.Grow[1] != 1)
            {
                var grow = style.AddModule<UniformSizeOverLifetimeStartEnd>();
                (grow.StartSize.Value, grow.EndSize.Value) = (r.Grow[0], r.Grow[1]);
            }
            if (r.Alpha.Length > 0)
            {
                var fade = style.AddModule<AlphaOverLifetimeLinearGradient>();
                fade.AlphaOverLifetime.Clear();
                foreach (var k in r.Alpha) fade.AlphaOverLifetime.InsertKey(k[0], k[1]);
            }
            if (r.Tint.Length > 0)
            {
                var tint = style.AddModule<ColorOverLifetimeLinearGradient>();
                tint.ColorOverLifetime.Clear();
                foreach (var k in r.Tint) tint.ColorOverLifetime.InsertKey(k[0], new colorX(k[1], k[2], k[3], 1, ColorProfile.sRGB));
            }
            if (r.Columns > 1 || r.Rows > 1)
            {
                var frames = style.AddModule<TextureSheetAnimator>();
                frames.TileGridSize.Value = new int2(r.Columns, r.Rows);
                frames.AnimationType.Value = TextureSheetAnimationType.SingleRow;
                frames.UseRandomRow.Value = r.Rows > 1;
                frames.RowIndex.Value = 0;
                frames.StartWithRandomOffset.Value = false;
                frames.AnimationCycleCount.Value = r.Cycles;
            }
            if (r.Trail is { } trail)
            {
                // A streak is what a particle passed through in the last moments, which is what trails are.
                var streak = style.AddModule<ParticleTrailsModule>();
                streak.Material.Target = look;
                streak.TextureMode.Value = TrailTextureMode.Stretch;
                streak.TrailsRatio.Value = 1;
                streak.MaxTrails.Value = r.Most;
                streak.MinVertexDistance.Value = 0.02f;
                streak.TrailDiesWithParticle.Value = true;
                streak.ParticleColorInheritance.Value = TrailParticleInheritance.ContinuousWholeTrail;
                streak.ParticleSizeInheritance.Value = TrailParticleInheritance.ContinuousWholeTrail;
                if (r.Follows) streak.SimulationSpace.UseLocalSpaceOf(slot); else streak.SimulationSpace.UseLocalSpaceOf(map);
                var length = style.AddModule<TrailLifetimeRangeInitializer>();
                (length.MinValue.Value, length.MaxValue.Value) = (r.Trail[0], r.Trail[1]);
                style.Renderer.Target = slot.AttachComponent<NullParticleRenderer>();
                made.Renderer.Destroy();
            }

            // ---- where from ----
            var from = slot.AddSlot("emitter");
            if (r.Turns) from.LocalPosition = own.Vector(r.Middle);
            else
            {
                // Along the map's axes, however the effect is turned.
                from.GlobalRotation = map.GlobalRotation;
                from.GlobalPosition = slot.GlobalPosition + map.LocalVectorToGlobal(axes.Vector(r.Middle));
            }
            var way = from.GlobalDirectionToLocal(slot.LocalDirectionToGlobal(own.Vector(r.Direction).Normalized));
            if (r.Radius > 0)
            {
                var sphere = system.AddEmitter<SphereEmitter>(from);
                sphere.Radius.Value = r.Radius * M;
                sphere.EmitFromShell.Value = r.Shell;
                sphere.DirectionMode.Value = r.Outward ? SphereEmitterDirection.RadialUniform : SphereEmitterDirection.Forced;
                sphere.ForcedDirection.Value = way;
                sphere.RandomDirectionWeight.Value = r.Outward ? 0 : r.Chance;
                running.Emitter = sphere;
            }
            else if (r.Box.Any(b => b > 0))
            {
                var box = system.AddEmitter<BoxEmitter>(from);
                var size = (r.Turns ? own : axes).Vector(r.Box);
                box.Size.Value = new float3(MathF.Abs(size.x), MathF.Abs(size.y), MathF.Abs(size.z));
                box.EmitFromShell.Value = false;
                box.DirectionMode.Value = BoxEmitterDirection.Fixed;
                box.Direction.Value = way;
                box.RandomDirectionWeight.Value = r.Chance;
                running.Emitter = box;
            }
            else
            {
                var point = system.AddEmitter<PointEmitter>(from);
                point.Direction.Value = way;
                point.RandomDirectionWeight.Value = r.Chance;
                running.Emitter = point;
            }
            running.Emitter.Rate.Value = r.Rate;
            (running.Emitter.BurstOnActivatedMin.Value, running.Emitter.BurstOnActivatedMax.Value) = (r.Burst[0], r.Burst[1]);
            running.Emitter.BurstOnStart.Value = r.Burst[1] > 0;
        }

        static colorX Color(float[] c) => new(c[0], c[1], c[2], c[3], ColorProfile.sRGB);
    }
}
