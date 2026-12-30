using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using HarmonyLib;

namespace SourceImporter.Mod;

// UniversalImporter's two public entry points: drops and pastes arrive as a batch, other callers (file browser, code) as single paths. Files that
// aren't ours continue to the stock importer untouched.

[HarmonyPatch(typeof(UniversalImporter), nameof(UniversalImporter.Import), typeof(AssetClass), typeof(IEnumerable<string>), typeof(World), typeof(float3), typeof(floatQ), typeof(bool))]
static class ImportFilesPatch
{
    static bool Prefix(ref IEnumerable<string> files, World world, float3 position, floatQ rotation)
    {
        if (!Plugin.Settings.Enabled.Value || files is null) return true;
        var all = files.ToList();
        files = all; // a lazy sequence may only enumerate once
        // Dropping pak01_dir.vpk together with its numbered volumes is one archive.
        var ours = all.Where(f => DropSnifferOk(f)).Select(SourceImport.DropSniffer.DirectoryVpk).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ours.Count == 0) return true;
        for (var i = 0; i < ours.Count; i++)
        {
            var offset = rotation * (float3.Right * (1.5f * i));
            _ = SourceDrop.Import(ours[i], world, position + offset, rotation);
        }
        var others = all.Where(f => !DropSnifferOk(f)).ToList();
        files = others;
        return others.Count > 0;
    }

    static bool DropSnifferOk(string file) => SourceImport.DropSniffer.Classify(file) != SourceImport.DropKind.None;
}

[HarmonyPatch(typeof(UniversalImporter), nameof(UniversalImporter.Import), typeof(string), typeof(World), typeof(float3), typeof(floatQ), typeof(bool), typeof(bool))]
static class ImportFilePatch
{
    static bool Prefix(string path, World world, float3 position, floatQ rotation, bool rawFile, ref Task __result)
    {
        // rawFile: the user asked for the file itself, not its contents.
        if (rawFile || !Plugin.Settings.Enabled.Value || SourceImport.DropSniffer.Classify(path) == SourceImport.DropKind.None) return true;
        __result = SourceDrop.Import(path, world, position, rotation);
        return false;
    }
}
