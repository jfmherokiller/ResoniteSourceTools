using System.Globalization;
using Elements.Core;

namespace SourceImporter.Mod;

/// <summary>
/// One file per run of Resonite with everything this mod logs and everything the maps do, for finding bugs: logs/latest.log next to the cache; the run before is
/// previous.log. It holds file paths and player positions of this machine's session and is never sent anywhere.
/// </summary>
static class Report
{
    const long Most = 50L << 20;

    static readonly Lock gate = new();
    static StreamWriter? writer;
    static long written;
    static long flushed;
    static Timer? idle;

    public static bool On => writer is not null;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "ResoniteSourceTools", "logs");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var latest = Path.Combine(Folder, "latest.log");
            if (File.Exists(latest)) File.Move(latest, Path.Combine(Folder, "previous.log"), overwrite: true);
            if (Directory.Exists(Path.Combine(Folder, "cameras"))) Directory.Delete(Path.Combine(Folder, "cameras"), recursive: true);
            writer = new StreamWriter(new FileStream(latest, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
            // What was logged last matters most when something hangs, and then nothing more comes to push it out.
            idle = new Timer(_ => { lock (gate) try { writer?.Flush(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { writer = null; } }, null, 1000, 1000);
            Plugin.Log.LogInfo($"writing a test report to {latest}");
            Plugin.Log.LogEvent += (_, e) => Write($"[{e.Level}] {e.Data}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Plugin.Log.LogWarning($"no test report: {e.Message}"); }
    }

    /// <summary>Resonite's own errors go into the report until this is disposed: its importer tells only its own log what went wrong.</summary>
    /// <param name="seen">Called with each error, on whatever thread it came from.</param>
    public static IDisposable EngineErrors(Action<string> seen)
    {
        var left = 50; // an error on every update shouldn't fill the report
        void Note(string text) { seen(text); if (Interlocked.Decrement(ref left) >= 0) Write($"[Resonite] {text}"); }
        UniLog.OnError += Note;
        return new Ending(() => UniLog.OnError -= Note);
    }

    sealed class Ending(Action end) : IDisposable { public void Dispose() => end(); }

    public static void Write(string line)
    {
        lock (gate)
        {
            if (writer is null) return;
            try
            {
                var text = $"{DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)} {line}";
                writer.WriteLine(text);
                written += text.Length;
                // Little is lost in a crash, without a disk write for every line.
                if (Environment.TickCount64 - flushed > 500 || line.StartsWith("[Error", StringComparison.Ordinal)) { writer.Flush(); flushed = Environment.TickCount64; }
                if (written < Most) return;
                writer.WriteLine("the report is full");
                writer.Dispose();
                writer = null;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { writer = null; }
        }
    }
}
