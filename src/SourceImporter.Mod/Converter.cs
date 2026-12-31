using System.Reflection;
using System.Runtime.Loader;

namespace SourceImporter.Mod;

/// <summary>
/// The converter (SourceImport and its packages) in its own load context, so its library versions can't clash with Resonite's or another mod's.
/// Only strings and a delegate cross over.
/// </summary>
sealed class Converter
{
    sealed class Context(string main) : AssemblyLoadContext("ResoniteSourceImporter")
    {
        readonly AssemblyDependencyResolver resolver = new(main);

        protected override Assembly? Load(AssemblyName name) => resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;

        // 0 = not found: the converter then falls back to its managed texture decoder instead of failing the import.
        protected override nint LoadUnmanagedDll(string name)
        {
            try { return resolver.ResolveUnmanagedDllToPath(name) is { } path ? LoadUnmanagedDllFromPath(path) : 0; }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException) { return 0; }
        }
    }

    readonly Func<string, string?, Action<float, string>?, string> convert;
    readonly Func<string, string?, Func<string, string>> openLogic;
    readonly Func<string, string?, string, string> keepMap;

    public Converter(string pipelineDirectory)
    {
        var main = Path.Combine(pipelineDirectory, "SourceImport.dll");
        if (!File.Exists(main)) throw new FileNotFoundException("The converter is missing; reinstall the mod with its pipeline folder", main);
        var context = new Context(main);
        var assembly = context.LoadFromAssemblyPath(main);
        convert = assembly.GetType("SourceImport.DropImporter", true)!.GetMethod("ConvertJson")!.CreateDelegate<Func<string, string?, Action<float, string>?, string>>();
        openLogic = assembly.GetType("SourceImport.MapLogic", true)!.GetMethod("Open")!.CreateDelegate<Func<string, string?, Func<string, string>>>();
        keepMap = assembly.GetType("SourceImport.FailedMaps", true)!.GetMethod("Keep", [typeof(string), typeof(string), typeof(string)])!.CreateDelegate<Func<string, string?, string, string>>();
    }

    /// <summary>Starts a converted map's logic (SourceImport.MapLogic.Open): JSON in, JSON out, once per update.</summary>
    public Func<string, string> OpenLogic(string file, string? from = null) => openLogic(file, from);

    /// <summary>Copies a map that broke into the report's samples (SourceImport.FailedMaps); returns a line for the log, or "".</summary>
    public string KeepMap(string path, string options, string cause) => keepMap(path, options, cause);

    /// <summary>Converts a dropped file; returns DropResult JSON. Slow: call it off the engine's threads.</summary>
    public string Convert(string path, string options, Action<float, string>? progress) => convert(path, options, progress);
}
