using System.Text.Json;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Undo;
using SkyFrost.Base;

namespace SourceImporter.Mod;

/// <summary>One dropped file: convert in the background behind a progress bar, then hand the .glb to Resonite's own model importer.</summary>
static class SourceDrop
{
    // Members of SourceImport.DropResult/DropItem that the mod reads.
    sealed record Item(string Name, bool IsMap, string File, bool Cached, int Triangles, int Animations, string[] Warnings);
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
            try { result = JsonSerializer.Deserialize<Result>(Plugin.Converter.Convert(path, options, (p, step) => progress?.UpdateProgress(p * 0.5f, $"Converting {name}", step)))!; }
            finally { gate.Release(); }

            foreach (var n in result.Notes) Plugin.Log.LogWarning($"{name}: {n}");
            await default(ToWorld);
            for (var i = 0; i < result.Items.Length; i++)
            {
                var item = result.Items[i];
                foreach (var w in item.Warnings) Plugin.Log.LogWarning($"{item.Name}: {w}");
                Plugin.Log.LogInfo($"{item.Name}: {item.Triangles} triangles{(item.Cached ? " (cached)" : "")} → {item.File}");
                var at = position + rotation * (float3.Right * (1.5f * i));
                if (Plugin.Settings.UseImportDialog.Value) await UniversalImporter.Import(item.File, world, at, rotation);
                else await ImportGlb(item, world, at, rotation, progress);
                await default(ToWorld);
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
            ? ModelImportSettings.Unlit(s.Colliders.Value, importBones: false, importAnimations: false)
            : ModelImportSettings.PBS(s.Colliders.Value, importBones: !item.IsMap, importAnimations: item.Animations > 0);
        // The file is already in meters and Y-up; keep every map vertex and texture where it is.
        settings.Scale = 1;
        settings.Rescale = settings.RescaleByHeightOnly = settings.Center = settings.Ground = false;
        settings.MaxTextureSize = s.MaxTextureSize.Value;
        settings.ImportVertexColors = baked;
        settings.ImportLights = item.IsMap && s.Lights.Value;
        settings.SetupIK = settings.ForceTpose = false;

        var slot = world.AddSlot(item.Name);
        slot.GlobalPosition = position;
        // Maps stay level; a model faces the way the drop does.
        slot.GlobalRotation = item.IsMap ? floatQ.Identity : rotation;
        try
        {
            await ModelImporter.ImportModelAsync(item.File, slot, settings, null!, progress!);
            await default(ToWorld);
        }
        catch { await default(ToWorld); slot.Destroy(); throw; }
        if (slot.IsRemoved) return;
        if (!item.IsMap)
        {
            slot.AttachComponent<ObjectRoot>();
            slot.AttachComponent<Grabbable>().Scalable.Value = true;
        }
        slot.CreateSpawnUndoPoint($"Import {item.Name}");
    }
}
