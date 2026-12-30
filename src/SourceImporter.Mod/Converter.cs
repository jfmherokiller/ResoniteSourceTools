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

    public Converter(string pipelineDirectory)
    {
        var main = Path.Combine(pipelineDirectory, "SourceImport.dll");
        if (!File.Exists(main)) throw new FileNotFoundException("The converter is missing; reinstall the mod with its pipeline folder", main);
        var context = new Context(main);
        var assembly = context.LoadFromAssemblyPath(main);
        convert = assembly.GetType("SourceImport.DropImporter", true)!.GetMethod("ConvertJson")!.CreateDelegate<Func<string, string?, Action<float, string>?, string>>();
    }

    /// <summary>Converts a dropped file; returns DropResult JSON. Slow: call it off the engine's threads.</summary>
    public string Convert(string path, string options, Action<float, string>? progress) => convert(path, options, progress);
}
