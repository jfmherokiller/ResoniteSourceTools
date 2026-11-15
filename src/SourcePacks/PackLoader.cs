using System.Reflection;
using System.Runtime.Loader;

namespace SourcePacks;

/// <summary>Packs found in a folder, plus problems (bad DLLs, types that failed to construct) as text.</summary>
public sealed record PackLoadResult(IReadOnlyList<IGamePack> Packs, IReadOnlyList<string> Diagnostics);

/// <summary>
/// Loads pack DLLs from a folder for the CLI (the BepisLoader host loads them as plugins instead). Every DLL in the folder shares one
/// load context, so an INFRA pack can reference the HL2 pack next to it; assemblies the host already has (SourcePacks, SourceEntities,
/// ...) always come from the host so the contract types stay identical.
/// </summary>
public static class PackLoader
{
    public static PackLoadResult LoadFolder(string dir)
    {
        var packs = new List<IGamePack>();
        var diagnostics = new List<string>();
        if (!Directory.Exists(dir)) return new(packs, [$"pack folder {dir} not found"]);
        var context = new PackLoadContext(Path.GetFullPath(dir));
        foreach (var path in Directory.EnumerateFiles(dir, "*.dll").Order(StringComparer.OrdinalIgnoreCase))
        {
            AssemblyName name;
            try { name = AssemblyName.GetAssemblyName(path); }
            catch (BadImageFormatException) { continue; } // native library
            // A pack's build output may carry copies of the contract DLLs; the host's copies win.
            if (PackLoadContext.FromHost(name) is not null) continue;
            Assembly asm;
            try { asm = context.LoadFromAssemblyName(name); }
            catch (Exception e) when (e is FileLoadException or BadImageFormatException or FileNotFoundException)
            { diagnostics.Add($"{Path.GetFileName(path)}: {e.Message}"); continue; }
            packs.AddRange(Instantiate(asm, diagnostics));
        }
        return new(packs, diagnostics);
    }

    /// <summary>Every public, non-abstract <see cref="IGamePack"/> with a parameterless constructor in <paramref name="asm"/>.</summary>
    public static IEnumerable<IGamePack> Instantiate(Assembly asm, List<string>? diagnostics = null)
    {
        Type[] types;
        try { types = asm.GetExportedTypes(); }
        catch (ReflectionTypeLoadException e)
        {
            diagnostics?.Add($"{asm.GetName().Name}: {e.LoaderExceptions.FirstOrDefault()?.Message ?? e.Message}");
            types = [.. e.Types.OfType<Type>()];
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException)
        { diagnostics?.Add($"{asm.GetName().Name}: {e.Message}"); yield break; }
        foreach (var t in types.Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IGamePack).IsAssignableFrom(t)).OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            if (t.GetConstructor(Type.EmptyTypes) is null) { diagnostics?.Add($"{t.FullName}: no public parameterless constructor"); continue; }
            IGamePack? pack = null;
            try { pack = (IGamePack)Activator.CreateInstance(t)!; }
            catch (TargetInvocationException e) { diagnostics?.Add($"{t.FullName}: {e.InnerException?.Message ?? e.Message}"); }
            if (pack is not null) yield return pack;
        }
    }

    sealed class PackLoadContext(string dir) : AssemblyLoadContext($"SourcePacks:{dir}")
    {
        protected override Assembly? Load(AssemblyName name)
        {
            if (FromHost(name) is not null) return null; // fall back to the default context
            var path = Path.Combine(dir, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }

        /// <summary>The host's copy of <paramref name="name"/> when the default context can resolve it (deps.json / TPA), else null.</summary>
        public static Assembly? FromHost(AssemblyName name)
        {
            var loaded = Default.Assemblies.FirstOrDefault(a => AssemblyName.ReferenceMatchesDefinition(name, a.GetName()));
            if (loaded is not null) return loaded;
            var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string)?.Split(Path.PathSeparator) ?? [];
            return tpa.Any(p => Path.GetFileNameWithoutExtension(p).Equals(name.Name, StringComparison.OrdinalIgnoreCase))
                ? Default.LoadFromAssemblyName(name)
                : null;
        }
    }
}
