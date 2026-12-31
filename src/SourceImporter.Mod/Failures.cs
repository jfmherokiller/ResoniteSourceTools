using System.Diagnostics;
using System.Text.Json;
using FrooxEngine;

namespace SourceImporter.Mod;

/// <summary>
/// Maps that break badly are kept for the report (SourceImport.FailedMaps). Resonite dying can't be caught, so a small file says what is being imported; one that is still there at
/// the next start belongs to a session that didn't get to the end.
/// </summary>
static class Failures
{
    sealed record Mark(string Path, string Options, string Name, string Step, int Process, DateTime Started);

    const string Prefix = "importing-";
    const int Settle = 30; // seconds after a map is in the world: assets still load, and the logic has just started

    static readonly Lock gate = new();
    static readonly List<Watch> watches = [];
    static bool listening;

    static bool On => Plugin.Settings.KeepFailedMaps.Value && Plugin.Settings.Report.Value;

    /// <summary>Copies the map in the background.</summary>
    public static void Keep(string path, string options, string cause)
    {
        if (!On) return;
        Task.Run(() =>
        {
            try { if (Plugin.Converter.KeepMap(path, options, cause) is { Length: > 0 } note) Plugin.Log.LogInfo(note); }
            catch (Exception e) { Plugin.Log.LogInfo($"the map couldn't be kept for the report: {e.Message}"); }
        });
    }

    /// <summary>For what somebody did, or a file that isn't there, the map can't be blamed.</summary>
    public static bool IsMaps(Exception e) => e is not (FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or OperationCanceledException or SourceDrop.CancelledException);

    public static Watch Begin(string path, string options, string name) => new(path, options, name);

    /// <summary>Until it ends, an import counts as unfinished.</summary>
    public sealed class Watch
    {
        readonly string file = System.IO.Path.Combine(Report.Folder, $"{Prefix}{Guid.NewGuid():N}.json");
        Mark mark;
        bool ended;
        public bool Settling { get; private set; }

        public Watch(string path, string options, string name)
        {
            using var me = Process.GetCurrentProcess();
            mark = new(path, options, name, "", me.Id, me.StartTime);
            // Models are small and quick; only maps are kept.
            if (!On || path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) { ended = true; return; }
            lock (gate)
            {
                watches.Add(this);
                if (!listening && Engine.Current is { } engine)
                {
                    listening = true;
                    // Closing Resonite when the map is there is nobody's fault. Before that it may be because it hangs.
                    engine.OnShutdown += () => { lock (gate) foreach (var w in watches.Where(w => w.Settling).ToList()) w.End(); };
                }
            }
            Step("starting");
        }

        public void Step(string what)
        {
            lock (gate)
            {
                if (ended) return;
                mark = mark with { Step = what };
                try { Directory.CreateDirectory(Report.Folder); File.WriteAllText(file, JsonSerializer.Serialize(mark)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        public void EndSoon()
        {
            Step("in the world, first seconds");
            Settling = true;
            _ = Task.Delay(TimeSpan.FromSeconds(Settle)).ContinueWith(_ => End());
        }

        public void End()
        {
            lock (gate)
            {
                ended = true;
                watches.Remove(this);
                try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>At the start: what did the last session leave unfinished?</summary>
    public static void LookBack()
    {
        if (!On || !Directory.Exists(Report.Folder)) return;
        foreach (var file in Directory.GetFiles(Report.Folder, Prefix + "*.json"))
        {
            try
            {
                var mark = JsonSerializer.Deserialize<Mark>(File.ReadAllText(file));
                if (mark is not null && Runs(mark)) continue; // another Resonite is still at it
                File.Delete(file);
                if (mark is null) continue;
                Plugin.Log.LogWarning($"{mark.Name}: Resonite ended the last time while this was going on: {mark.Step}");
                Keep(mark.Path, mark.Options, $"Resonite ended (crashed, or was closed) during: {mark.Step}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Plugin.Log.LogInfo($"{System.IO.Path.GetFileName(file)}: {e.Message}"); }
        }
    }

    static bool Runs(Mark mark)
    {
        try { using var p = Process.GetProcessById(mark.Process); return Math.Abs((p.StartTime - mark.Started).TotalSeconds) < 5; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}
