using System.Globalization;
using System.Text.RegularExpressions;

namespace SourceFormats.Materials;

/// <summary>
/// Renderer settings that pick a VMT's fallback and conditional blocks. Defaults match a DX9 PC client with HDR on
/// (`mat_dxlevel 95`, `gpu_level 3`), which is what HL2/Portal 2/INFRA/P2CE ship tuned for.
/// </summary>
public sealed record MaterialOptions
{
    public int DxLevel { get; init; } = 95;
    public bool Hdr { get; init; } = true;
    /// <summary>`gpu_level` (0-3) for Portal 2-era `GPU>=N` blocks.</summary>
    public int GpuLevel { get; init; } = 3;
    public bool Srgb { get; init; } = true;
    /// <summary>KeyValues `[$COND]` symbols that are true.</summary>
    public IReadOnlySet<string> Symbols { get; init; } = KeyValuesText.PcSymbols;

    public static readonly MaterialOptions Default = new();
}

/// <summary>A material after patch expansion and fallback selection. Parameter keys are lowercase; empty values count as unset.</summary>
public sealed class VmtMaterial
{
    public required string Shader { get; init; }
    public required IReadOnlyDictionary<string, string> Parameters { get; init; }
    /// <summary>Blocks left after fallback selection, e.g. `Proxies`.</summary>
    public IReadOnlyList<KvNode> Blocks { get; init; } = [];
    /// <summary>Materials pulled in by `patch`/`include`, outermost first.</summary>
    public IReadOnlyList<string> Includes { get; init; } = [];
    public IReadOnlyList<string> AppliedBlocks { get; init; } = [];
    public IReadOnlyList<string> SkippedBlocks { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string? this[string parameter] => Parameters.GetValueOrDefault(parameter.ToLowerInvariant());

    public bool TryGetFloat(string parameter, out float value)
    {
        value = 0;
        return this[parameter] is { } s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public bool GetBool(string parameter) => TryGetFloat(parameter, out var v) && v != 0;

    public KvNode? Block(string name) => Blocks.FirstOrDefault(b => string.Equals(b.Key, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>VMT text → <see cref="VmtMaterial"/>: `patch` (include + insert/replace), shader-named fallbacks and conditional blocks.</summary>
public static partial class Vmt
{
    const int MaxIncludeDepth = 8;

    /// <summary>Parses one VMT. <paramref name="readInclude"/> returns the text of a `materials/...vmt` path for `patch` materials.</summary>
    public static VmtMaterial Parse(string text, Func<string, string?>? readInclude = null, MaterialOptions? options = null)
    {
        options ??= MaterialOptions.Default;
        var warnings = new List<string>();
        var includes = new List<string>();
        var root = Expand(text, readInclude, options, warnings, includes, 0)
                   ?? throw new InvalidDataException(warnings.LastOrDefault() ?? "empty material");
        return Finish(root, options, warnings, includes);
    }

    /// <summary>`materials/x/y.vmt` for a material name as written in BSP texdata, MDL cdmaterials or a `patch` include.</summary>
    public static string MaterialPath(string name)
    {
        var p = SourceFs.SourcePath.Normalize(name);
        if (!p.StartsWith("materials/")) p = "materials/" + p;
        return p.EndsWith(".vmt") ? p : p + ".vmt";
    }

    /// <summary>`materials/x/y.vtf` for a texture parameter value (`$basetexture "x\y"`).</summary>
    public static string TexturePath(string value, bool hdr = false)
    {
        var p = SourceFs.SourcePath.Normalize(value);
        if (p.EndsWith(".vtf")) p = p[..^4];
        if (!p.StartsWith("materials/")) p = "materials/" + p;
        return p + (hdr ? ".hdr.vtf" : ".vtf");
    }

    static KvNode? Expand(string text, Func<string, string?>? readInclude, MaterialOptions options, List<string> warnings, List<string> includes, int depth)
    {
        var nodes = KeyValuesText.Parse(text, options.Symbols, warnings);
        var root = nodes.FirstOrDefault(n => n.IsBlock);
        if (root is null) { warnings.Add("no shader block"); return null; }
        if (!string.Equals(root.Key, "patch", StringComparison.OrdinalIgnoreCase)) return root;

        // patch { include "materials/x.vmt" insert { ... } replace { ... } } (VDC "Patch"); Portal 2/L4D2 allow patch chains.
        var include = root.Children.LastOrDefault(c => !c.IsBlock && string.Equals(c.Key, "include", StringComparison.OrdinalIgnoreCase))?.Value;
        if (string.IsNullOrWhiteSpace(include)) { warnings.Add("patch without include"); return null; }
        var path = MaterialPath(include);
        if (depth >= MaxIncludeDepth || includes.Contains(path)) { warnings.Add($"include loop at {path}"); return null; }
        includes.Add(path);
        if (readInclude?.Invoke(path) is not { } baseText) { warnings.Add($"include not found: {path}"); return null; }
        var target = Expand(baseText, readInclude, options, warnings, includes, depth + 1);
        if (target is null) return null;
        foreach (var section in root.Children.Where(c => c.IsBlock))
        {
            if (string.Equals(section.Key, "insert", StringComparison.OrdinalIgnoreCase)) Insert(target, section, replaceOnly: false);
            else if (string.Equals(section.Key, "replace", StringComparison.OrdinalIgnoreCase)) Insert(target, section, replaceOnly: true);
            else warnings.Add($"unknown patch section '{section.Key}'");
        }
        return target;
    }

    // materialsystem cmaterial.cpp InsertKeyValues: insert sets or adds (recursing into blocks); replace only sets keys that exist,
    // and also descends into every block of the target so fallback blocks get the new value too (vbsp's cubemap patches rely on it).
    static void Insert(KvNode dst, KvNode src, bool replaceOnly)
    {
        foreach (var s in src.Children)
        {
            var existing = dst.Find(s.Key);
            if (replaceOnly && existing is null) continue;
            if (!s.IsBlock)
            {
                if (existing is { IsBlock: false }) existing.Value = s.Value;
                else dst.Children.Add(s.Clone());
            }
            else if (existing is { IsBlock: true }) Insert(existing, s, replaceOnly);
            else if (!replaceOnly) dst.Children.Add(s.Clone());
        }
        if (replaceOnly)
            foreach (var block in dst.Children.Where(c => c.IsBlock).ToList())
                Insert(block, src, replaceOnly: true);
    }

    static VmtMaterial Finish(KvNode root, MaterialOptions options, List<string> warnings, List<string> includes)
    {
        var shader = root.Key;
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var blocks = new List<KvNode>();
        var conditional = new List<KvNode>();
        var fallbacks = new List<(KvNode Node, bool Hdr)>();
        var applied = new List<string>(); var skipped = new List<string>();

        foreach (var c in root.Children)
        {
            if (!c.IsBlock) { SetParameter(parameters, c, options, warnings); continue; } // later duplicates win
            switch (Classify(c.Key, shader, options))
            {
                case BlockKind.ConditionTrue: conditional.Add(c); break;
                case BlockKind.FallbackHere: fallbacks.Add((c, false)); break;
                case BlockKind.FallbackHdr: fallbacks.Add((c, true)); break;
                case BlockKind.Skip: skipped.Add(c.Key); break;
                default: blocks.Add(c); break;
            }
        }
        // Conditional blocks first (file order), then the shader's own fallback block, its _HDR variant last.
        foreach (var c in conditional.Concat(fallbacks.Where(f => !f.Hdr).Select(f => f.Node)).Concat(fallbacks.Where(f => f.Hdr).Select(f => f.Node)))
        {
            applied.Add(c.Key);
            foreach (var p in c.Children)
            {
                if (!p.IsBlock) { SetParameter(parameters, p, options, warnings); continue; }
                blocks.RemoveAll(b => string.Equals(b.Key, p.Key, StringComparison.OrdinalIgnoreCase));
                blocks.Add(p);
            }
        }
        foreach (var k in parameters.Where(p => p.Value.Length == 0).Select(p => p.Key).ToList()) parameters.Remove(k);
        return new VmtMaterial
        {
            Shader = shader, Parameters = parameters, Blocks = blocks, Includes = includes,
            AppliedBlocks = applied, SkippedBlocks = skipped, Warnings = warnings,
        };
    }

    // `cond?$param value` (Portal 2-era, also in HL2's update): `360?`, `!gameconsole?`, `srgb?`, `gpu<2?`, `lowfill?`.
    static void SetParameter(Dictionary<string, string> parameters, KvNode p, MaterialOptions o, List<string> warnings)
    {
        var key = p.Key.ToLowerInvariant();
        if (key.IndexOf('?') is var q and > 0)
        {
            var cond = key[..q];
            switch (Condition(cond, o))
            {
                case true: key = key[(q + 1)..]; break;
                case false: return;
                default: warnings.Add($"unknown condition '{cond}' on {key[(q + 1)..]}"); return;
            }
        }
        parameters[key] = p.Value!;
    }

    /// <summary>A block or parameter condition: null when it isn't one we know.</summary>
    public static bool? Condition(string condition, MaterialOptions o)
    {
        var c = condition.Trim().ToLowerInvariant();
        if (c.StartsWith('!')) return !Condition(c[1..], o);
        switch (c)
        {
            case "hdr": return o.Hdr;
            case "ldr": return !o.Hdr;
            case "srgb" or "srgb_pc": return o.Srgb;
            case "360" or "gameconsole" or "sonyps3" or "ps3" or "lowfill": return false; // console / low fill-rate paths
        }
        if (DxCondition().Match(c) is { Success: true } dx)
        {
            // dx90_20b (ps2.0b cards) sits between 90 and 95.
            var level = NormalizeDx(int.Parse(dx.Groups["level"].Value)) + (dx.Groups["b"].Success ? 2 : 0);
            return Compare(o.DxLevel, dx.Groups["op"].Value, level);
        }
        if (GpuCondition().Match(c) is { Success: true } gpu)
            return Compare(o.GpuLevel, gpu.Groups["op"].Value, int.Parse(gpu.Groups["level"].Value));
        return null;
    }

    enum BlockKind { Keep, ConditionTrue, FallbackHere, FallbackHdr, Skip }

    // Shader fallbacks: `<Shader>_DX9`, `<Shader>_HDR_DX9`, `<Shader>_NoBump_DX8`, `Water_DX81`. At DX9 the engine's shader is
    // `<Shader>_DX9`/`_DX90` (SDK 2013 DEFINE_FALLBACK_SHADER), so only DX9-class blocks merge; lower ones are for older cards.
    [GeneratedRegex(@"^(?:(?<tag>[a-z0-9]+)_)?dx(?<level>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex FallbackSuffix();

    [GeneratedRegex(@"_dx\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex OtherFallback();

    // Conditional blocks (Portal 2-era materials): `<dx90`, `>=dx90_20b`, `GPU>=1`, `hdr`, `ldr`, `srgb`, `!srgb`.
    [GeneratedRegex(@"^(?<op><=|>=|<|>|==?)\s*dx(?<level>\d+)(?<b>_20b)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DxCondition();

    [GeneratedRegex(@"^gpu\s*(?<op><=|>=|<|>|==?)\s*(?<level>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex GpuCondition();

    static BlockKind Classify(string name, string shader, MaterialOptions o)
    {
        var n = name.Trim();
        if (n.Equals("proxies", StringComparison.OrdinalIgnoreCase)) return BlockKind.Keep;
        if (Condition(n, o) is { } keep) return keep ? BlockKind.ConditionTrue : BlockKind.Skip;
        if (n.Length > shader.Length + 1 && n.StartsWith(shader + "_", StringComparison.OrdinalIgnoreCase)
            && FallbackSuffix().Match(n[(shader.Length + 1)..]) is { Success: true } fb)
        {
            if (DxClass(NormalizeDx(int.Parse(fb.Groups["level"].Value))) != DxClass(o.DxLevel)) return BlockKind.Skip;
            return fb.Groups["tag"].Value.ToLowerInvariant() switch
            {
                "" => BlockKind.FallbackHere,
                "hdr" => o.Hdr ? BlockKind.FallbackHdr : BlockKind.Skip,
                _ => BlockKind.Skip, // _NoBump_DX8 etc. depend on shader code paths we don't model
            };
        }
        if (OtherFallback().IsMatch(n)) return BlockKind.Skip; // a fallback for some other shader
        return BlockKind.Keep;
    }

    // dx6/dx7/dx8/dx9 → 60/70/80/90; dx81, dx90, dx95 stay.
    static int NormalizeDx(int level) => level < 10 ? level * 10 : level;

    static int DxClass(int level) => level >= 90 ? 90 : level;

    static bool Compare(int value, string op, int level) => op switch
    {
        "<" => value < level, "<=" => value <= level, ">" => value > level, ">=" => value >= level, _ => value == level,
    };
}
