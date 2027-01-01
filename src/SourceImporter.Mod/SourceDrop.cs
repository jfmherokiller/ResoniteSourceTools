using System.Text.Json;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Store;
using FrooxEngine.Undo;
using Renderite.Shared;
using SkyFrost.Base;

namespace SourceImporter.Mod;

/// <summary>One dropped file: convert in the background behind a progress bar, then hand the .glb to Resonite's own model importer.</summary>
static class SourceDrop
{
    // Members of SourceImport.DropResult/DropItem that the mod reads.
    sealed record Item(string Name, bool IsMap, string File, bool Cached, int Triangles, int Animations, string[] Warnings, int CollisionTriangles, float? Bottom, string? Logic, int Characters, Glow[]? Glows, WaterMirror[]? Waters, string? Stages, MaterialMotion[]? Motions, MaterialShine[]? Shines, Reflection[]? Reflections, MaterialHighlight[]? Highlights, string? Textures);
    sealed record Result(string? Game, Item[] Items, string[] Notes, float[]? Landmark = null);

    /// <summary>From one map into the next: <paramref name="Mark"/>, the landmark both have, is in the old map's space.</summary>
    /// <param name="Path">The file that was dropped.</param>
    /// <param name="Said">SourceImport.MapLogic.NextMap as JSON: the next map's logic works out from it where players arrive.</param>
    public sealed record Journey(string Path, string Map, string Landmark, Slot From, float3? Mark, string Said, float? Floor);

    // Big maps take gigabytes while converting; one at a time.
    static readonly SemaphoreSlim gate = new(1);

    public static Task Import(string path, World world, float3 position, floatQ rotation) => Import(path, world, position, rotation, null);

    /// <summary>Puts the next map in the old one's place. False = it couldn't, and the old one is still there. Call from the world's thread.</summary>
    public static Task<bool> Travel(Journey journey, World world)
    {
        if (world.LocalUser?.Root is not { } user) return Task.FromResult(false);
        var rotation = user.ViewRotation;
        return Import(journey.Path, world, user.ViewPosition + rotation * (float3.Forward * 1.5f), rotation, journey);
    }

    /// <summary>Converts neighbouring maps into the cache while people look around; only the import is left when they get there.</summary>
    public static void Prepare(string path, string[] maps, Slot from)
    {
        var jobs = maps.Select(m => (Map: m, Options: Plugin.Settings.ToJson(m))).ToList();
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(15)); // the map is still settling in
            foreach (var (map, options) in jobs)
            {
                if (from.IsRemoved) return;
                gate.Wait();
                var watch = Failures.Begin(path, options, map);
                try
                {
                    watch.Step("converting it in advance, while another map was open");
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var item = JsonSerializer.Deserialize<Result>(Plugin.Converter.Convert(path, options, null))!.Items[0];
                    if (!item.Cached) Plugin.Log.LogInfo($"{map}: converted in advance, {clock.Elapsed.TotalSeconds:F0} s");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogInfo($"{map}: not converted in advance: {e.Message}");
                    if (Failures.IsMaps(e)) Failures.Keep(path, options, $"converting it in advance failed: {e}");
                }
                finally { gate.Release(); watch.End(); }
            }
        });
    }

    static Task<bool> Import(string path, World world, float3 position, floatQ rotation, Journey? journey)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        world.RunSynchronously(() =>
        {
            var indicator = world.AddSlot("Source import", persistent: false);
            indicator.GlobalPosition = position;
            indicator.GlobalRotation = rotation;
            indicator.StartGlobalTask(async () =>
            {
                var ok = false;
                try { ok = await Run(path, world, position, rotation, indicator, journey); }
                catch (Exception e) { Plugin.Log.LogError($"{path}: {e}"); }
                finally { done.TrySetResult(ok); }
            });
        });
        return done.Task;
    }

    /// <summary>Resonite may show textures smaller than they are; that's the user's own choice in its settings.</summary>
    static string OwnLimit()
    {
        try
        {
            if (FrooxEngine.Settings.GetActiveSetting<TextureQualitySettings>() is not { } own) return "";
            return own.GetMaxSize(4096) is { } most && most < Plugin.Settings.MaxTextureSize.Value ? $"; but Resonite's own texture quality setting shows at most {most}" : "; Resonite's own texture quality setting doesn't limit that";
        }
        catch (Exception e) { return $"; Resonite's own setting can't be read: {e.Message}"; }
    }

    static async Task<bool> Run(string path, World world, float3 position, floatQ rotation, Slot indicator, Journey? journey)
    {
        var name = journey is null ? Path.GetFileName(path) : journey.Map + ".bsp";
        var progress = await indicator.SpawnEntity<ProgressBarInterface, LegacySegmentCircleProgress>(FavoriteEntity.ProgressBar);
        progress?.Initialize(canBeHidden: true);
        progress?.UpdateProgress(0, $"Waiting to convert {name}", "");
        var options = journey is null ? Plugin.Settings.ToJson() : Plugin.Settings.ToJson(journey.Map, journey.Landmark);
        var watch = Failures.Begin(path, options, name);
        var step = "converting";
        world.WorldDestroyed += _ => watch.End(); // closing the world ends this without another word
        try
        {
            await default(ToBackground);
            gate.Wait(); // blocking on purpose: awaiting here would leave the engine's coroutine context, which ToWorld needs
            Result result;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            watch.Step("converting");
            try { result = JsonSerializer.Deserialize<Result>(Plugin.Converter.Convert(path, options, (p, what) => progress?.UpdateProgress(p * 0.5f, $"Converting {name}", what)))!; }
            finally { gate.Release(); }

            watch.Step(step = "importing into Resonite");
            foreach (var n in result.Notes) Plugin.Log.LogWarning($"{name}: {n}");
            await default(ToWorld);
            for (var i = 0; i < result.Items.Length; i++)
            {
                var item = result.Items[i];
                foreach (var w in item.Warnings) Plugin.Log.LogWarning($"{item.Name}: {w}");
                Plugin.Log.LogInfo($"{item.Name}: {item.Triangles} triangles, {item.CollisionTriangles} for collision{(result.Game is null ? "" : $" ({result.Game})")}{(item.Cached ? " (cached)" : "")}, ready after {clock.Elapsed.TotalSeconds:F0} s → {item.File}");
                if (!item.Cached && item.Stages is { Length: > 0 } stages) Plugin.Log.LogInfo($"{item.Name}: conversion: {stages}");
                if (item.Textures is { Length: > 0 } sizes) Plugin.Log.LogInfo($"{item.Name}: {sizes}{OwnLimit()}");
                var at = position + rotation * (float3.Right * (1.5f * i));
                if (Plugin.Settings.UseImportDialog.Value) await UniversalImporter.Import(item.File, world, at, rotation);
                else await ImportGlb(item, world, at, rotation, progress, path, options, journey, result.Landmark);
                await default(ToWorld);
                Plugin.Log.LogInfo($"{item.Name}: in the world after {clock.Elapsed.TotalSeconds:F0} s");
            }
            progress?.ProgressDone(Summary(result));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"{path}: {e}");
            watch.End();
            if (Failures.IsMaps(e)) Failures.Keep(path, options, $"{step} failed: {e}");
            await default(ToWorld);
            progress?.ProgressFail($"{name}: {e.Message}");
            indicator.RunInSeconds(20, indicator.Destroy);
            return false;
        }
        watch.EndSoon();
        indicator.RunInSeconds(4, indicator.Destroy);
        return true;
    }

    /// <summary>Somebody ended it; nothing is wrong with the map.</summary>
    public sealed class CancelledException(string message) : Exception(message);

    static string Summary(Result r)
    {
        var warnings = r.Items.Sum(i => i.Warnings.Length) + r.Notes.Length;
        var what = r.Items.Length == 1 ? r.Items[0].Name : $"{r.Items.Length} models";
        return $"Imported {what}{(r.Game is null ? "" : $" ({r.Game})")}{(warnings == 0 ? "" : $", {warnings} warning(s) in the log")}";
    }

    /// <summary>
    /// Resonite's importer runs as a chain of coroutines; when one of them dies, its task never ends. The one death seen (twice, on bm_c1a0a) was in the function that sets up a
    /// material, which <see cref="GuardMaterials"/> now catches. For any other: an error in its coroutines or no sign of life for a while = start over with a fresh slot, and give up after
    /// the third time.
    /// </summary>
    static async Task<Slot> ImportWatched(Item item, ModelImportSettings settings, IProgressIndicator? progress, Func<Slot> place)
    {
        GuardMaterials(item, settings);
        for (var attempt = 1; ; attempt++)
        {
            var slot = place();
            var watch = new WatchedProgress(progress);
            using var errors = Report.EngineErrors(watch.Heard);
            try
            {
                var import = ModelImporter.ImportModelAsync(item.File, slot, settings, null!, watch);
                _ = import.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // seen, also when it was given up on
                double idle = 0;
                var again = false;
                var (seen, slots, last) = (-1, 0, Environment.TickCount64);
                while (!import.IsCompleted)
                {
                    await default(NextUpdate);
                    if (slot.IsRemoved) { watch.Stop(); return slot; }
                    var now = Environment.TickCount64;
                    // Only time in which the world really ran counts: not a long hitch, not an unfocused world.
                    idle += Math.Min(now - last, 250) / 1000.0;
                    last = now;
                    if (watch.Count == seen && slot.ChildrenCount == slots) { if (idle < (watch.Died ? AfterError : slots == 0 ? FirstSign : NextSign)) continue; }
                    else { (seen, slots, idle) = (watch.Count, slot.ChildrenCount, 0); continue; }
                    watch.Stop();
                    var what = $"Resonite's importer stopped at \"{watch.Last}\"";
                    if (attempt == Attempts) throw new TimeoutException($"{what} {Attempts} times");
                    Plugin.Log.LogWarning($"{item.Name}: {what} and showed no sign of life for {idle:F0} s; trying again ({attempt + 1} of {Attempts})");
                    slot.Destroy();
                    again = true;
                    break;
                }
                if (again) continue;
                await import;
                await default(ToWorld);
                return slot;
            }
            catch { watch.Stop(); await default(ToWorld); slot.Destroy(); throw; }
        }
    }

    const int Attempts = 3;
    // Seconds. Reading a big file comes before anything shows up.
    const double FirstSign = 240, NextSign = 90, AfterError = 5;

    /// <summary>
    /// Resonite's MaterialMapper sometimes throws a NullReferenceException (ModelImportSettings.Unlit, at a different texture every time), which would end the whole import. The material is
    /// set up here instead then, with its colour and picture straight from the .glb.
    /// </summary>
    static void GuardMaterials(Item item, ModelImportSettings settings)
    {
        // By name: the delegate's type needs AssimpNet, which the reference package doesn't have.
        var field = typeof(ModelImportSettings).GetField("MaterialMapper");
        if (field?.GetValue(settings) is not Delegate mapper) { Plugin.Log.LogInfo("this Resonite has no MaterialMapper to guard"); return; }
        GlbMaterials? file = null;
        try { field.SetValue(settings, Rescue.Guard(mapper, Repair)); }
        catch (Exception e) { Plugin.Log.LogWarning($"materials aren't guarded against Resonite's importer: {e.Message}"); }

        // Runs where the mapper does: on the world's thread.
        object? Repair(object?[] arguments, Exception error)
        {
            var slot = (Slot)arguments[0]!;
            var name = arguments[1]?.GetType().GetProperty("Name")?.GetValue(arguments[1]) as string;
            var given = (arguments[2] as System.Collections.IEnumerable)?.Cast<object>().Select(t => t.GetType().GetField("engineProvider")?.GetValue(t) as IAssetProvider<ITexture2D>).ToList();
            Plugin.Log.LogWarning($"{item.Name}: Resonite couldn't set up material '{name ?? "?"}' ({(given is null ? "no texture list" : $"{given.Count} textures, {given.Count(g => g is null)} of them missing")}: "
                + $"{error.GetType().Name}); done here instead");
            file ??= new(item.File);
            var known = file.Find(name);
            var texture = given?.FirstOrDefault(g => g is not null) ?? (known is { Offset: > 0 } ? Fetch(slot, known) : null);
            var color = known?.Color ?? System.Numerics.Vector4.One;
            var tint = new colorX(color.X, color.Y, color.Z, color.W, ColorProfile.Linear);
            if (item.IsMap && Plugin.Settings.Lighting.Value != MapLighting.None)
            {
                var unlit = slot.GetComponent<UnlitMaterial>() ?? slot.AttachComponent<UnlitMaterial>();
                unlit.TintColor.Value = tint;
                if (texture is not null) unlit.Texture.Target = texture;
                return unlit;
            }
            var pbs = slot.GetComponent<PBS_Metallic>() ?? slot.AttachComponent<PBS_Metallic>();
            pbs.AlbedoColor.Value = tint;
            if (texture is not null) pbs.AlbedoTexture.Target = texture;
            return pbs;
        }

        StaticTexture2D Fetch(Slot slot, GlbMaterials.Entry material)
        {
            var texture = slot.AttachComponent<StaticTexture2D>();
            slot.StartGlobalTask(async () =>
            {
                var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}{material.Extension}");
                try
                {
                    var db = slot.Engine.LocalDB;
                    await default(ToBackground);
                    File.WriteAllBytes(path, file!.Picture(material));
                    var url = await db.ImportLocalAssetAsync(path, LocalDB.ImportLocation.Copy).ConfigureAwait(false);
                    await default(ToWorld);
                    if (!texture.IsRemoved) texture.URL.Value = url;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"{item.Name}: a texture couldn't be loaded: {e.Message}"); }
                finally { File.Delete(path); }
            });
            return texture;
        }
    }

    sealed class WatchedProgress(IProgressIndicator? to) : IProgressIndicator
    {
        volatile int count;
        volatile string last = "the start";
        volatile bool stopped, died;

        public int Count => count;
        /// <summary>One of the importer's coroutines threw (it could be another import's, so silence has to follow).</summary>
        public bool Died => died;
        public void Heard(string error) { if (error.Contains("RunningCoroutine", StringComparison.Ordinal) && error.Contains("ModelImporter", StringComparison.Ordinal)) died = true; }
        public string Last => last;
        public void Stop() => stopped = true;

        public void UpdateProgress(float percent, LocaleString info, LocaleString detail)
        {
            if (stopped) return;
            last = $"{info.content} / {detail.content}";
            Interlocked.Increment(ref count);
            to?.UpdateProgress(percent, info, detail);
        }

        // The import isn't over for whoever dropped the file: Run says when.
        public void ProgressDone(LocaleString message) => Interlocked.Increment(ref count);
        public void ProgressFail(LocaleString message) { last = $"{last} ({message.content})"; Interlocked.Increment(ref count); if (!stopped) Plugin.Log.LogWarning($"Resonite's importer failed at \"{last}\""); }
    }

    static async Task ImportGlb(Item item, World world, float3 position, floatQ rotation, IProgressIndicator? progress, string path, string options, Journey? journey, float[]? landmark)
    {
        var s = Plugin.Settings;
        var baked = item.IsMap && s.Lighting.Value != MapLighting.None;
        var settings = baked
            ? ModelImportSettings.Unlit(s.Colliders.Value && !item.IsMap, importBones: item.Characters > 0, importAnimations: false)
            : ModelImportSettings.PBS(s.Colliders.Value && !item.IsMap, importBones: !item.IsMap || item.Characters > 0, importAnimations: item.Animations > 0);
        // The file is already in meters and Y-up; keep every map vertex and texture where it is.
        settings.Scale = 1;
        settings.Rescale = settings.RescaleByHeightOnly = settings.Center = settings.Ground = false;
        settings.MaxTextureSize = s.MaxTextureSize.Value;
        settings.ImportVertexColors = baked;
        settings.ImportLights = item.IsMap && s.Lights.Value;
        settings.SetupIK = settings.ForceTpose = false;
        // Keep the converter's node tree: collision and see-through parts are found by name below.
        settings.OptimizeModel = false;

        Slot? direct = null;
        var shines = baked && s.Reflections.Value && item.Shines is { Length: > 0 } ? new Shines(item.Name, item.Shines, item.Reflections ?? []) : null;
        var highlights = s.UseHighlights.Value && item.Highlights is { Length: > 0 } lighting ? new Highlights(item.Name, lighting) : null;
        // Hundreds of lights are rare enough to leave to Resonite, and so is everything lit in real time.
        if (baked && s.FastImport.Value && !settings.ImportLights)
        {
            try { direct = await FastImport.Import(item.Name, item.File, Place, progress, shines, highlights); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{item.Name}: CHECK: building it directly failed, so Resonite's importer does it, which takes longer: {e}");
                await default(ToWorld);
            }
        }
        var slot = direct ?? await ImportWatched(item, settings, progress, Place);
        if (slot.IsRemoved) return;
        if (journey is not null)
        {
            // The floor has to be there when the old one goes.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!slot.IsRemoved && clock.Elapsed.TotalSeconds < 20 && slot.FindChildInHierarchy(CollisionNode) is { } floors && floors.GetComponentsInChildren<MeshRenderer>().Any(r => !r.Mesh.IsAssetAvailable)) await default(NextUpdate);
            if (clock.Elapsed.TotalSeconds >= 20) Plugin.Log.LogWarning($"{item.Name}: its collision took too long to load; going on without waiting");
            if (journey.From.IsRemoved || slot.IsRemoved) { slot.Destroy(); throw new CancelledException("the map it follows was deleted"); }
            slot.ActiveSelf = true;
        }
        if (item.IsMap)
        {
            var solid = item.CollisionTriangles > 0 ? SetupCollision(slot, item.Name) : [];
            SetBlends(slot, item.Name);
            if (baked) SetupMaterials(slot, item.Name, s.LightHeadroom);
            var glows = Glows.Setup(slot, item.Name, item.Glows ?? []);
            if (s.WaterReflections.Value > 0) Waters.Setup(slot, item.Name, item.Waters ?? [], s.WaterReflections.Value);
            var floor = journey is not null ? journey.Floor : s.PlaceAtSpawn.Value ? world.LocalUser?.Root?.FeetPosition.y : null;
            if (baked && s.MovingTextures.Value) await Motions.Setup(slot, item.Name, item.Motions ?? [], Path.Combine(Path.GetDirectoryName(item.File)!, "sounds"));
            if (direct is not null && highlights is not null) await highlights.Setup(slot, Path.Combine(Path.GetDirectoryName(item.File)!, "sounds"));
            if (direct is not null && shines is not null) await shines.Setup(slot, Path.Combine(Path.GetDirectoryName(item.File)!, "sounds"));
            if (slot.IsRemoved) return;
            // Nobody may stand on a floor that isn't solid yet, and the map's logic can move people in its first moments (INFRA's meeting).
            if (journey is not null) await Arrive(slot, item.Name, world, journey, landmark, () => Solid(slot, item.Name, solid, world.LocalUser?.Root?.FeetPosition, progress));
            else if (s.PlaceAtSpawn.Value) await PlaceAtSpawn(slot, item.Name, world, floor, at => Solid(slot, item.Name, solid, at, progress));
            else await Solid(slot, item.Name, solid, null, progress);
            if (slot.IsRemoved) return;
            if (item.Characters > 0) SetupCharacters(slot, item);
            // The map itself is fine, and the one before it is gone already: better without its logic than nothing at all.
            if (item.Logic is { } logic)
                try { MapLogicRunner.Start(slot, item.Name, world, logic, path, options, floor, journey?.Said, glows, item.Glows ?? [], highlights); }
                catch (Exception e) when (!slot.IsRemoved)
                {
                    Plugin.Log.LogError($"{item.Name}: CHECK: the map is there, but its logic didn't start: {e}");
                    Failures.Keep(path, options, $"its logic didn't start: {e}");
                }
        }
        else
        {
            SetBlends(slot, item.Name);
            slot.AttachComponent<ObjectRoot>();
            slot.AttachComponent<Grabbable>().Scalable.Value = true;
        }
        slot.CreateSpawnUndoPoint($"Import {item.Name}");

        Slot Place()
        {
            var slot = world.AddSlot(item.Name);
            slot.GlobalPosition = position;
            // Big maps take minutes and show up piece by piece: at least at their final height (PlaceAtSpawn).
            if (item.IsMap && s.PlaceAtSpawn.Value && item.Bottom is { } low && world.LocalUser?.Root is { } user)
                slot.GlobalPosition = new float3(position.x, user.FeetPosition.y + 0.1f - low, position.z);
            // The next map stays out of sight until it's whole: it overlaps the one people stand in.
            if (journey is not null) slot.ActiveSelf = false;
            // Maps stay level; a model faces the way the drop does.
            slot.GlobalRotation = item.IsMap ? floatQ.Identity : rotation;
            return slot;
        }
    }

    // Node names written by SourceGltf.GltfExporter.
    const string CollisionNode = "source collision", ColliderNode = "source collider", ClipNode = "source clip", TouchNode = "source touch", SpawnNode = "source player start", SpawnAimNode = "source player aim",
        BottomNode = "source map bottom", SkyNode = "skybox",
        CutoutNode = "source cutout", BlendedNode = "source blend", AdditiveNode = "source additive", WaterBlendNode = "source blend water", CharacterNode = "source character ";

    /// <summary>Turns the converter's collision meshes into invisible colliders that stop players (CharacterCollider is off by default).</summary>
    static List<Collider> SetupCollision(Slot map, string name)
    {
        var root = map.FindChildInHierarchy(CollisionNode);
        if (root is null) Plugin.Log.LogWarning($"{name}: the importer dropped the '{CollisionNode}' node; using the visible meshes as colliders");
        var made = new List<Collider>();
        var clips = 0;
        var renderers = (root ?? map).GetComponentsInChildren<MeshRenderer>();
        // Entities that move carry their own.
        if (root is not null)
            foreach (var slot in map.GetAllChildren())
                if (slot.Name is { } n && (n.StartsWith(ColliderNode, StringComparison.Ordinal) || n.StartsWith(TouchNode, StringComparison.Ordinal))) renderers.AddRange(slot.GetComponentsInChildren<MeshRenderer>());
        foreach (var renderer in renderers.Distinct().ToList())
        {
            // By name: MeshCollider's own members come from a base class that needs BepuPhysics, which the reference package doesn't have.
            if (renderer.Slot.AttachComponent(typeof(MeshCollider)) is not Collider collider || collider.GetSyncMember("Mesh") is not AssetRef<Mesh> mesh) continue;
            mesh.Target = renderer.Mesh.Target;
            if (collider.GetSyncMember("Sidedness") is Sync<MeshColliderSidedness> sides) sides.Value = MeshColliderSidedness.DualSided;
            collider.Type.Value = ColliderType.Static;
            collider.CharacterCollider.Value = renderer.Slot.Name?.StartsWith(TouchNode, StringComparison.Ordinal) != true; // only there to be pressed
            // Blocks that only stop people: the can in a soda machine lies inside one, and a pointer has to get at it.
            if (renderer.Slot.Name is { } called && (called.StartsWith(ClipNode, StringComparison.Ordinal) || called.StartsWith(ColliderNode + " clip", StringComparison.Ordinal))) { collider.IgnoreRaycasts.Value = true; clips++; }
            if (root is not null) renderer.Destroy();
            made.Add(collider);
        }
        Plugin.Log.LogInfo($"{name}: {made.Count} colliders, {clips} of them only stop people");
        return made;
    }

    /// <summary>
    /// The importer leaves skinned meshes where the file has them, at the top. Under their entity they are hidden with it, and their bounds travel along.
    /// </summary>
    static void SetupCharacters(Slot map, Item item)
    {
        var entities = new Dictionary<string, Slot>();
        foreach (var s in map.GetAllChildren())
            if (s.Name is { } n && n.LastIndexOf('#') is var at && at > 0) entities.TryAdd(n[(at + 1)..], s);
        int parts = 0, bones = 0, broken = 0, plain = 0;
        foreach (var renderer in map.GetComponentsInChildren<MeshRenderer>())
        {
            // Depending on the importer the name is on the renderer's slot or the one above.
            var name = new[] { renderer.Slot, renderer.Slot.Parent }.Select(s => s?.Name).FirstOrDefault(n => n?.Contains(CharacterNode, StringComparison.Ordinal) == true);
            if (name is null) continue;
            var number = new string([.. name[(name.IndexOf(CharacterNode, StringComparison.Ordinal) + CharacterNode.Length)..].TakeWhile(char.IsAsciiDigit)]);
            if (!entities.TryGetValue(number, out var entity)) continue;
            if (renderer is not SkinnedMeshRenderer skinned) { plain++; continue; }
            parts++;
            bones += skinned.Bones.Count;
            if (skinned.Bones.Count == 0 || skinned.Bones.Any(b => b is null)) broken++;
            skinned.BoundsComputeMethod.Value = SkinnedBounds.FastDisjointRootApproximate;
            renderer.Slot.SetParent(entity, keepGlobalTransform: false);
        }
        var text = $"{item.Name}: {item.Characters} characters, {parts} skinned meshes, {bones} bones";
        if (parts == 0 || broken + plain > 0) Plugin.Log.LogWarning($"{text}; {broken} meshes miss bones, {plain} were imported without a skeleton");
        else Plugin.Log.LogInfo(text);
    }

    /// <summary>
    /// Lines the next map up with the old one by the landmark they share, so whoever stands at the change stands in the same spot of the next map, and removes the old
    /// one. The map's logic then puts the importer where they belong, and again if they fall because the new floor isn't solid yet.
    /// </summary>
    static async Task Arrive(Slot map, string name, World world, Journey journey, float[]? landmark, Func<Task> solid)
    {
        var old = journey.From;
        MapLogicRunner.LetOff(old, world);
        map.GlobalRotation = old.GlobalRotation;
        if (journey.Mark is { } from && landmark is { } to && MapLogicRunner.Place(map, to) is { } mark)
        {
            map.GlobalPosition += old.LocalPointToGlobal(from) - mark;
            // The next map may go deeper: lift it, or the world's own ground would cut through it.
            if (journey.Floor is { } floor && map.FindChildInHierarchy(BottomNode) is { } bottom && floor + 0.1f - bottom.GlobalPosition.y is > 0 and var lift)
                map.GlobalPosition += float3.Up * lift;
            Plugin.Log.LogInfo($"{name}: lined up with {old.Name} by landmark '{journey.Landmark}'");
            // Around the landmark both maps look the same.
            await solid();
            old.Destroy();
            return;
        }
        Plugin.Log.LogWarning($"{name}: no landmark '{journey.Landmark}' in both maps; starting at its player start");
        await PlaceAtSpawn(map, name, world, journey.Floor, _ => solid());
        old.Destroy();
    }

    /// <summary>
    /// Puts the map's lowest point just above the ground you stand on, so the world's own floor doesn't cut through it, then moves you to the player start.
    /// </summary>
    static async Task PlaceAtSpawn(Slot map, string name, World world, float? floor, Func<float3, Task> solid)
    {
        if (world.LocalUser?.Root is not { } user) return;
        if (map.FindChildInHierarchy(SpawnNode) is not { } start) { Plugin.Log.LogInfo($"{name}: no player start; placed at the drop point"); await solid(user.FeetPosition); return; }
        var bottom = map.FindChildInHierarchy(BottomNode) ?? start;
        map.GlobalPosition += new float3(user.FeetPosition.x, floor ?? user.FeetPosition.y, user.FeetPosition.z) + float3.Up * 0.1f - bottom.GlobalPosition;
        var feet = start.GlobalPosition + float3.Up * 0.05f;
        var ahead = map.FindChildInHierarchy(SpawnAimNode) is { } aim ? aim.GlobalPosition - start.GlobalPosition : float3.Zero;
        await solid(feet);
        if (map.IsRemoved || world.LocalUser?.Root is not { } now) return;
        user = now;
        user.PositionReliably(() =>
        {
            if (ahead.Magnitude > 0.5f) user.FeetRotation = floatQ.LookRotation(ahead, float3.Up);
            user.FeetPosition = feet;
        });
        Plugin.Log.LogInfo($"{name}: player start {feet}, {start.GlobalPosition.y - bottom.GlobalPosition.y:F1} m above the map's lowest point");
    }

    // What a collider is known as to the physics engine; it says "nothing" until its mesh is loaded and taken in.
    static readonly System.Reflection.FieldInfo? Registered = typeof(Collider).GetField("_registeredType", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <summary>
    /// Waits until the map's collision works: its meshes load and get prepared in the background, which takes longer than building the map does. Asks the physics engine what it has, and whether
    /// there is a floor at <paramref name="feet"/>. Gives up when nothing more happens; the map is usable then, only maybe not solid everywhere.
    /// </summary>
    static async Task Solid(Slot map, string name, List<Collider> colliders, float3? feet, IProgressIndicator? progress)
    {
        if (colliders.Count == 0) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double quiet = 0, before = 0;
        var (left, floor, first) = (colliders.Count, false, colliders.Count);
        while (true)
        {
            var now = colliders.Count(c => !c.IsRemoved && c.Enabled && c.Slot.IsActive && !Ready(c));
            floor = feet is not { } at || Floor(at);
            var t = clock.Elapsed.TotalSeconds;
            quiet = now < left ? 0 : quiet + Math.Min(t - before, 0.25);
            (left, before) = (now, t);
            // No floor at all is possible too, such as a start in mid-air or on something that moves.
            if (left == 0 && (floor || quiet > 3) || quiet > (floor ? 5 : 20) || t > 120) break;
            progress?.UpdateProgress(0.99f, $"Placing {name}", $"making the floor solid: {colliders.Count - left} of {colliders.Count}");
            for (var i = 0; i < 5; i++) await default(NextUpdate);
            if (map.IsRemoved) return;
        }
        var text = FormattableString.Invariant($"{name}: collision ready after {clock.Elapsed.TotalSeconds:F1} s ({first - left} of {first}{(feet is null ? "" : floor ? ", floor found" : ", no floor below the start")})");
        if (left > 0) Plugin.Log.LogWarning($"{text}; CHECK: went on without {string.Join(", ", colliders.Where(c => !c.IsRemoved && !Ready(c)).Select(c => c.Slot.Name).Distinct().Take(5))}");
        else Plugin.Log.LogInfo(text);

        static bool Ready(Collider c) => Registered?.GetValue(c) is ColliderType type ? type != ColliderType.NoCollision : c.IsBoundingBoxAvailable;
        bool Floor(float3 at) => map.World.Physics.RaycastOne(at + float3.Up * 0.5f, float3.Down, 3f, c => c.Slot.IsChildOf(map)) is not null;
    }

    /// <summary>What shows the map's baked light: not the sky, and not the glows, which are lights themselves.</summary>
    public static IEnumerable<UnlitMaterial> Lit(Slot map)
    {
        if (Plugin.Settings.Lighting.Value == MapLighting.None) return [];
        var sky = map.FindChildInHierarchy(SkyNode) is { } box ? Materials(box) : [];
        return Materials(map).Where(m => !m.UseBillboardGeometry.Value).Except(sky).ToList();
    }

    public static IEnumerable<UnlitMaterial> SkyMaterials(Slot map) => map.FindChildInHierarchy(SkyNode) is { } box ? Materials(box).Distinct() : [];

    /// <summary>Undoes the converter's LightHeadroom on lit materials and stops the sky's textures from wrapping at the box edges.</summary>
    static void SetupMaterials(Slot map, string name, float headroom)
    {
        var sky = new HashSet<UnlitMaterial>();
        if (map.FindChildInHierarchy(SkyNode) is { } box)
            foreach (var m in Materials(box))
                if (sky.Add(m) && m.Texture.Target is StaticTexture2D texture) texture.WrapMode = TextureWrapMode.Clamp;
        var lit = 0;
        var seen = new HashSet<UnlitMaterial>(sky);
        foreach (var m in Materials(map))
        {
            if (!seen.Add(m)) continue;
            // The renderer gamma-corrects tints: a linear-profile 4 reached the screen as 4^2.2 = 21 (measured from in-game screenshots). Give it the sRGB value of 4.
            var c = m.TintColor.Value.ToProfile(ColorProfile.Linear);
            m.TintColor.Value = new colorX(Srgb(c.r * headroom), Srgb(c.g * headroom), Srgb(c.b * headroom), c.a, ColorProfile.sRGB);
            lit++;
        }
        if (lit == 0) Plugin.Log.LogWarning($"{name}: no unlit materials found, so the map will look {headroom:0.#} times too dark");
        else Plugin.Log.LogInfo($"{name}: {lit} lit and {sky.Count} sky materials");
    }

    // The curve isn't cut off at 1.
    static float Srgb(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

    /// <summary>Resonite imports every material opaque; the converter groups the see-through ones under named slots (importers may add a suffix).</summary>
    static void SetBlends(Slot root, string name)
    {
        var count = SetBlend(root, CutoutNode, BlendMode.Cutout) + SetBlend(root, BlendedNode, BlendMode.Alpha) + SetBlend(root, AdditiveNode, BlendMode.Additive);
        Plugin.Log.LogInfo($"{name}: {count} see-through materials");
    }

    static int SetBlend(Slot root, string node, BlendMode mode)
    {
        var done = new HashSet<IWorldElement>();
        foreach (var slot in root.GetAllChildren())
        {
            if (slot.Name?.StartsWith(node, StringComparison.Ordinal) != true) continue;
            // Maps lay a second surface facing down at the same height; seen from both sides the two fight, square by square.
            var water = slot.Name.StartsWith(WaterBlendNode, StringComparison.Ordinal);
            foreach (var r in slot.GetComponentsInChildren<MeshRenderer>())
                for (var i = 0; i < r.Materials.Count; i++)
                {
                    if (r.Materials[i] is not { } material || !done.Add(material)) continue;
                    // Leaves and fences are single sheets, so both sides; decals and terrain layers lie on a surface, so they win depth ties.
                    if (material is UnlitMaterial unlit)
                    {
                        unlit.BlendMode.Value = mode;
                        if (mode == BlendMode.Cutout) unlit.AlphaCutoff.Value = 0.5f;
                        unlit.Sidedness.Value = water ? Sidedness.Front : Sidedness.Double;
                        (unlit.OffsetFactor.Value, unlit.OffsetUnits.Value) = (-1, -1);
                    }
                    else if (material is PBS_Material pbs)
                    {
                        pbs.BlendMode.Value = mode;
                        if (mode == BlendMode.Cutout) pbs.AlphaCutoff.Value = 0.5f;
                    }
                }
        }
        return done.Count;
    }

    static List<UnlitMaterial> Materials(Slot root)
    {
        var found = new List<UnlitMaterial>();
        foreach (var r in root.GetComponentsInChildren<MeshRenderer>())
            for (var i = 0; i < r.Materials.Count; i++)
                if (r.Materials[i] is UnlitMaterial m) found.Add(m);
        return found;
    }
}
