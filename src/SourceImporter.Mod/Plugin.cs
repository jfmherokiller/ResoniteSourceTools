using BepInEx;
using BepInEx.Logging;
using BepInEx.NET.Common;
using BepInExResoniteShim;

namespace SourceImporter.Mod;

[ResonitePlugin(PluginMetadata.GUID, PluginMetadata.NAME, PluginMetadata.VERSION, PluginMetadata.AUTHORS, PluginMetadata.REPOSITORY_URL)]
[BepInDependency(BepInExResoniteShim.PluginMetadata.GUID, BepInDependency.DependencyFlags.HardDependency)]
public sealed class Plugin : BasePlugin
{
    internal static new ManualLogSource Log = null!;
    internal static Settings Settings = null!;

    // Loaded on the first drop, so a broken install shows its error in-world where the user looks, not only in the log.
    static readonly Lazy<Converter> converter = new(() => new Converter(Path.Combine(PluginDirectory, "pipeline")), LazyThreadSafetyMode.PublicationOnly);
    internal static Converter Converter => converter.Value;

    // Location is empty when a loader reads plugins from memory.
    static string PluginDirectory => typeof(Plugin).Assembly.Location is { Length: > 0 } dll ? Path.GetDirectoryName(dll)! : Path.Combine(Paths.PluginPath, "ResoniteSourceImporter");

    public override void Load()
    {
        Log = base.Log;
        Settings = new Settings(Config);
        if (Settings.Report.Value) Report.Start();
        Failures.LookBack();
        HarmonyInstance.PatchAll(typeof(ImportFilesPatch).Assembly);
        Log.LogInfo($"{PluginMetadata.NAME} {PluginMetadata.VERSION} is loaded; drop a .bsp, .mdl or .vpk to import it");
    }
}
