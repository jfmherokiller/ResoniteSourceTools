using System.Text;
using SourceEntities;
using SourceFormats;
using SourceFormats.Materials;
using SourceFormats.Particles;
using SourceFs;
using SourceGltf;
using SourcePack.Base;
using SourcePack.HalfLife2;

namespace SourceImport;

/// <summary>The particle effects a map can start: by its entities, or by the animations of its models.</summary>
public sealed record MapParticles
{
    /// <summary>One part of an effect: a system and when it joins in.</summary>
    public sealed record Part(int System, float Delay);

    public ParticleRecipe[] Systems { get; init; } = [];
    /// <summary>Lower-case name → its system and those it carries along.</summary>
    public Dictionary<string, Part[]> Effects { get; init; } = [];
    public string[] Missing { get; init; } = [];

    const int MostSystems = 400, MostParts = 24, MostFiles = 1000, MaxTexture = 1024;

    public static string Key(string name) => name.Trim().ToLowerInvariant();

    /// <summary>The names a map's entities and animations use.</summary>
    public static IEnumerable<string> Wanted(MapLogicData data) =>
        data.Lump().Entities.SelectMany(e => new[] { e.Get("effect_name"), EngineEffects.Name(e.ClassName, e.Get), BreakingProp.Blast(e.ClassName, e.Get), e.ClassName.StartsWith("env_steam", StringComparison.OrdinalIgnoreCase) ? SteamLogic.Later(e.ClassName, e.TargetName, e.Get, data.Lump().Entities) : null }).OfType<string>()
            .Concat(data.Lump().Entities.Where(e => e.ClassName.Equals("func_precipitation", StringComparison.OrdinalIgnoreCase)).SelectMany(e => EngineEffects.Falls.Select(f => EngineEffects.Rain(e.Get, f))))
            .Concat(data.Lump().Entities.Where(e => e.ClassName.StartsWith("func_dust", StringComparison.OrdinalIgnoreCase) || e.ClassName.ToLowerInvariant() is "env_bubbles" or "env_embers" or "func_smokevolume").Select(e => e.Get("model") is ['*', ..] m && int.TryParse(m.AsSpan(1), out var i) && data.Brushes.TryGetValue(i, out var b)
                ? EngineEffects.InBrush(e.ClassName, e.Get, new(b.Mins), new(b.Maxs)) ?? "" : ""))
            .Concat(data.Lump().Entities.Any(e => e.ClassName.StartsWith("env_xen_portal", StringComparison.OrdinalIgnoreCase)) ? [EngineEffects.PortalBurst] : [])
            .Concat(data.Lump().Entities.Any(e => e.Outputs.Any(c => Burning.Is(c.Input))) ? [Burning.Flames] : [])
            .Concat(data.Lump().Entities.SelectMany(e => e.ClassName.ToLowerInvariant() switch { "env_citadel_energy_core" => EnergyCoreLogic.Names(e.Get), "env_alyxemp" => AlyxEmpLogic.Names, "env_headcrabcanister" => [CanisterLogic.Blast], "env_starfield" => StarfieldLogic.Steps.Select(StarfieldLogic.Name), _ => [] }))
            .Concat(data.Lengths.SelectMany(l => l.Cues).Where(c => c.Kind == AnimationCue.Particles).Select(c => c.What)).Where(n => n.Trim().Length > 0).Select(Key).Distinct();

    /// <summary>Reads the effects and writes their textures to <paramref name="folder"/>, which is only made when there are any.</summary>
    public static MapParticles Read(IEnumerable<string> wanted, MountedFileSystem fs, string map, string folder, int maxTexture, GapList gaps)
    {
        var library = new Library(fs, map, gaps);
        var loader = new MaterialLoader(fs);
        var systems = new List<ParticleRecipe>();
        var made = new Dictionary<string, int?>(StringComparer.Ordinal);
        var textures = new Dictionary<string, (ParticleTexture Look, string File)?>(StringComparer.Ordinal);
        var effects = new Dictionary<string, Part[]>(StringComparer.Ordinal);
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var names = wanted.ToList();
        library.Fetch([.. names.Where(n => EngineRecipes.Of(n) is null)]);

        int? Make(string key, ParticleDefinition d, string file)
        {
            if (made.TryGetValue(key, out var index)) return index;
            made[key] = null;
            if (systems.Count >= MostSystems) { gaps.Add("particle part", "more systems than are taken along", d.Name); return null; }
            return ParticleRecipe.Read(d, part => gaps.Add("particle part", part, d.Name, file)) is { } r ? made[key] = Finish(r) : null;
        }

        int? Finish(ParticleRecipe r)
        {
            var picture = $"{r.Material.ToLowerInvariant()}|{r.Sequences[0]}|{r.Sequences[1]}";
            if (!textures.TryGetValue(picture, out var found))
            {
                string? problem;
                try
                {
                    var look = ParticleTexture.Load(loader, r.Material, r.Sequences[0], r.Sequences[1], Math.Min(maxTexture, MaxTexture), out problem);
                    if (look is not null) found = (look, MapSounds.Store(look.Png, ".png", folder));
                }
                catch (Exception e) when (e is InvalidDataException or IOException or OverflowException or ArgumentException or NotSupportedException) { problem = e.Message; }
                textures[picture] = found;
                if (problem is not null && r.Otherwise is null) gaps.Add("particle part", $"material: {problem}", r.Name, Vmt.MaterialPath(r.Material));
            }
            if (found is not var (t, stored)) return r.Otherwise is { } other ? Finish(r with { Material = other, Otherwise = null }) : null;
            if (t.FadesNear) gaps.Add("particle part", "fades out when near ($endfadesize)", r.Name, Vmt.MaterialPath(r.Material));
            float[] Bright(float[] c) => [c[0] * t.Bright, c[1] * t.Bright, c[2] * t.Bright, c[3] * t.Opacity];
            var life = (r.Life[0] + r.Life[1]) / 2;
            var runs = t.Columns == 1 ? 0 : r.FramesPerSecond ? r.Cycles / t.Columns : r.Cycles;
            systems.Add(r with
            {
                Texture = stored, Additive = t.Additive, Columns = t.Columns, Rows = t.Rows, Cycles = t.Stops ? Math.Min(runs, 1) : Math.Min(runs, life * 60 / t.Columns),
                ColorA = Bright(r.ColorA), ColorB = Bright(r.ColorB),
            });
            return systems.Count - 1;
        }

        foreach (var name in names)
        {
            var parts = new List<Part>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Add(string key, float delay)
            {
                if (parts.Count >= MostParts || !seen.Add(key)) return;
                if (library.Find(key) is not var (d, file)) { missing.Add(key); return; }
                if (Make(key, d, file) is { } i) parts.Add(new(i, delay));
                foreach (var (child, later) in d.Children) Add(Key(child), delay + MathF.Max(0, later));
            }
            if (EngineRecipes.Of(name) is { } own) parts.AddRange(own.Select(Finish).OfType<int>().Select(i => new Part(i, 0)));
            else Add(name, 0);
            if (parts.Count > 0 || EngineRecipes.Of(name) is not null) effects[name] = [.. parts];
        }
        foreach (var m in missing) gaps.Add("particles", $"{m} (in no .pcf)");
        return new() { Systems = [.. systems], Effects = effects, Missing = [.. missing] };
    }

    /// <summary>Finds systems by name. The game's lists come first, then every other file: which one has it isn't written anywhere.</summary>
    sealed class Library(MountedFileSystem fs, string map, GapList gaps)
    {
        readonly Dictionary<string, (ParticleDefinition, string)> known = new(StringComparer.Ordinal);
        readonly HashSet<string> sought = new(StringComparer.Ordinal);
        List<string>? files;

        public (ParticleDefinition, string)? Find(string key)
        {
            if (!known.ContainsKey(key)) Fetch([key]);
            return known.TryGetValue(key, out var d) ? d : null;
        }

        public void Fetch(IReadOnlyCollection<string> keys)
        {
            var open = keys.Where(k => !known.ContainsKey(k) && sought.Add(k)).ToHashSet(StringComparer.Ordinal); // one that is nowhere isn't looked for twice
            if (open.Count == 0) return;
            foreach (var path in files ??= Files())
            {
                if (open.Count == 0) return;
                using var s = fs.Open(path);
                if (s is null) continue;
                using var m = new MemoryStream();
                s.CopyTo(m);
                var bytes = m.GetBuffer().AsSpan(0, (int)m.Length);
                var text = Encoding.Latin1.GetString(bytes);
                if (!open.Any(n => text.Contains(n + "\0", StringComparison.OrdinalIgnoreCase))) continue;
                try
                {
                    foreach (var d in ParticleFile.Read(bytes))
                    {
                        known.TryAdd(Key(d.Name), (d, path));
                        open.Remove(Key(d.Name));
                    }
                }
                catch (InvalidDataException e) { gaps.Add("particle file", e.Message, path, path); }
            }
        }

        List<string> Files()
        {
            var listed = new List<string>();
            foreach (var list in new[] { $"maps/{map}_particles.txt", "particles/particles_manifest.txt" })
            {
                using var s = fs.Open(list);
                if (s is null) continue;
                using var r = new StreamReader(s);
                try { listed.AddRange(KeyValuesText.Parse(r.ReadToEnd()).SelectMany(n => n.Children).Select(c => c.Value?.Trim().TrimStart('!').Replace('\\', '/').ToLowerInvariant()).OfType<string>()); }
                catch (Exception e) when (e is InvalidDataException or FormatException) { } // every file is looked at anyway
            }
            return [.. listed.Concat(fs.Enumerate("particles", "pcf")).Distinct(StringComparer.OrdinalIgnoreCase).Take(MostFiles)];
        }
    }
}
