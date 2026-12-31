using System.Text.Json;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Undo;
using Renderite.Shared;
using SkyFrost.Base;

namespace SourceImporter.Mod;

/// <summary>One dropped file: convert in the background behind a progress bar, then hand the .glb to Resonite's own model importer.</summary>
static class SourceDrop
{
    // Members of SourceImport.DropResult/DropItem that the mod reads.
    sealed record Item(string Name, bool IsMap, string File, bool Cached, int Triangles, int Animations, string[] Warnings, int CollisionTriangles, float? Bottom, string? Logic, int Characters);
    sealed record Result(string? Game, Item[] Items, string[] Notes);

    // Big maps take gigabytes while converting; one at a time.
    static readonly SemaphoreSlim gate = new(1);

    public static Task Import(string path, World world, float3 position, floatQ rotation)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.RunSynchronously(() =>
        {
            var indicator = world.AddSlot("Source import", persistent: false);
            indicator.GlobalPosition = position;
            indicator.GlobalRotation = rotation;
            indicator.StartGlobalTask(async () =>
            {
                try { await Run(path, world, position, rotation, indicator); }
                catch (Exception e) { Plugin.Log.LogError($"{path}: {e}"); }
                finally { done.TrySetResult(); }
            });
        });
        return done.Task;
    }

    static async Task Run(string path, World world, float3 position, floatQ rotation, Slot indicator)
    {
        var name = Path.GetFileName(path);
        var progress = await indicator.SpawnEntity<ProgressBarInterface, LegacySegmentCircleProgress>(FavoriteEntity.ProgressBar);
        progress?.Initialize(canBeHidden: true);
        progress?.UpdateProgress(0, $"Waiting to convert {name}", "");
        try
        {
            var options = Plugin.Settings.ToJson();
            await default(ToBackground);
            gate.Wait(); // blocking on purpose: awaiting here would leave the engine's coroutine context, which ToWorld needs
            Result result;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { result = JsonSerializer.Deserialize<Result>(Plugin.Converter.Convert(path, options, (p, step) => progress?.UpdateProgress(p * 0.5f, $"Converting {name}", step)))!; }
            finally { gate.Release(); }

            foreach (var n in result.Notes) Plugin.Log.LogWarning($"{name}: {n}");
            await default(ToWorld);
            for (var i = 0; i < result.Items.Length; i++)
            {
                var item = result.Items[i];
                foreach (var w in item.Warnings) Plugin.Log.LogWarning($"{item.Name}: {w}");
                Plugin.Log.LogInfo($"{item.Name}: {item.Triangles} triangles, {item.CollisionTriangles} for collision{(result.Game is null ? "" : $" ({result.Game})")}{(item.Cached ? " (cached)" : "")}, ready after {clock.Elapsed.TotalSeconds:F0} s → {item.File}");
                var at = position + rotation * (float3.Right * (1.5f * i));
                if (Plugin.Settings.UseImportDialog.Value) await UniversalImporter.Import(item.File, world, at, rotation);
                else await ImportGlb(item, world, at, rotation, progress);
                await default(ToWorld);
                Plugin.Log.LogInfo($"{item.Name}: in the world after {clock.Elapsed.TotalSeconds:F0} s");
            }
            progress?.ProgressDone(Summary(result));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"{path}: {e}");
            await default(ToWorld);
            progress?.ProgressFail($"{name}: {e.Message}");
            indicator.RunInSeconds(20, indicator.Destroy);
            return;
        }
        indicator.RunInSeconds(4, indicator.Destroy);
    }

    static string Summary(Result r)
    {
        var warnings = r.Items.Sum(i => i.Warnings.Length) + r.Notes.Length;
        var what = r.Items.Length == 1 ? r.Items[0].Name : $"{r.Items.Length} models";
        return $"Imported {what}{(r.Game is null ? "" : $" ({r.Game})")}{(warnings == 0 ? "" : $", {warnings} warning(s) in the log")}";
    }

    static async Task ImportGlb(Item item, World world, float3 position, floatQ rotation, IProgressIndicator? progress)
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

        var slot = world.AddSlot(item.Name);
        slot.GlobalPosition = position;
        // Big maps take minutes and show up piece by piece: at least at their final height (PlaceAtSpawn).
        if (item.IsMap && s.PlaceAtSpawn.Value && item.Bottom is { } low && world.LocalUser?.Root is { } user)
            slot.GlobalPosition = new float3(position.x, user.FeetPosition.y + 0.1f - low, position.z);
        // Maps stay level; a model faces the way the drop does.
        slot.GlobalRotation = item.IsMap ? floatQ.Identity : rotation;
        try
        {
            await ModelImporter.ImportModelAsync(item.File, slot, settings, null!, progress!);
            await default(ToWorld);
        }
        catch { await default(ToWorld); slot.Destroy(); throw; }
        if (slot.IsRemoved) return;
        if (item.IsMap)
        {
            if (item.CollisionTriangles > 0) SetupCollision(slot, item.Name);
            SetBlends(slot, item.Name);
            if (baked) SetupMaterials(slot, item.Name, s.LightHeadroom);
            if (s.PlaceAtSpawn.Value) PlaceAtSpawn(slot, item.Name, world);
            if (item.Characters > 0) SetupCharacters(slot, item);
            if (item.Logic is { } logic) MapLogicRunner.Start(slot, item.Name, world, logic);
        }
        else
        {
            SetBlends(slot, item.Name);
            slot.AttachComponent<ObjectRoot>();
            slot.AttachComponent<Grabbable>().Scalable.Value = true;
        }
        slot.CreateSpawnUndoPoint($"Import {item.Name}");
    }

    // Node names written by SourceGltf.GltfExporter.
    const string CollisionNode = "source collision", ColliderNode = "source collider", TouchNode = "source touch", SpawnNode = "source player start", SpawnAimNode = "source player aim",
        BottomNode = "source map bottom", SkyNode = "skybox",
        CutoutNode = "source cutout", BlendedNode = "source blend", AdditiveNode = "source additive", CharacterNode = "source character ";

    /// <summary>Turns the converter's collision meshes into invisible colliders that stop players (CharacterCollider is off by default).</summary>
    static void SetupCollision(Slot map, string name)
    {
        var root = map.FindChildInHierarchy(CollisionNode);
        if (root is null) Plugin.Log.LogWarning($"{name}: the importer dropped the '{CollisionNode}' node; using the visible meshes as colliders");
        var count = 0;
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
            if (root is not null) renderer.Destroy();
            count++;
        }
        Plugin.Log.LogInfo($"{name}: {count} colliders");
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
    /// Puts the map's lowest point just above the ground you stand on, so the world's own floor doesn't cut through it, then moves you to the player start.
    /// </summary>
    static void PlaceAtSpawn(Slot map, string name, World world)
    {
        if (world.LocalUser?.Root is not { } user) return;
        if (map.FindChildInHierarchy(SpawnNode) is not { } start) { Plugin.Log.LogInfo($"{name}: no player start; placed at the drop point"); return; }
        var bottom = map.FindChildInHierarchy(BottomNode) ?? start;
        map.GlobalPosition += user.FeetPosition + float3.Up * 0.1f - bottom.GlobalPosition;
        var feet = start.GlobalPosition + float3.Up * 0.05f;
        var ahead = map.FindChildInHierarchy(SpawnAimNode) is { } aim ? aim.GlobalPosition - start.GlobalPosition : float3.Zero;
        user.PositionReliably(() =>
        {
            if (ahead.Magnitude > 0.5f) user.FeetRotation = floatQ.LookRotation(ahead, float3.Up);
            user.FeetPosition = feet;
        });
        Plugin.Log.LogInfo($"{name}: player start {feet}, {start.GlobalPosition.y - bottom.GlobalPosition.y:F1} m above the map's lowest point");
    }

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
            foreach (var r in slot.GetComponentsInChildren<MeshRenderer>())
                for (var i = 0; i < r.Materials.Count; i++)
                {
                    if (r.Materials[i] is not { } material || !done.Add(material)) continue;
                    // Leaves and fences are single sheets, so both sides; decals and terrain layers lie on a surface, so they win depth ties.
                    if (material is UnlitMaterial unlit)
                    {
                        unlit.BlendMode.Value = mode;
                        if (mode == BlendMode.Cutout) unlit.AlphaCutoff.Value = 0.5f;
                        unlit.Sidedness.Value = Sidedness.Double;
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
