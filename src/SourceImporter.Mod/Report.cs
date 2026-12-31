using System.Globalization;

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

    public static bool On => writer is not null;

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "ResoniteSourceTools", "logs");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var latest = Path.Combine(Folder, "latest.log");
            if (File.Exists(latest)) File.Move(latest, Path.Combine(Folder, "previous.log"), overwrite: true);
            writer = new StreamWriter(new FileStream(latest, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
            Plugin.Log.LogInfo($"writing a test report to {latest}");
            Plugin.Log.LogEvent += (_, e) => Write($"[{e.Level}] {e.Data}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Plugin.Log.LogWarning($"no test report: {e.Message}"); }
    }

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
