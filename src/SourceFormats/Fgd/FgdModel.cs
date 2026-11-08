namespace SourceFormats.Fgd;

/// <summary>FGD class kinds (VDC "FGD"); the raw <c>@...Class</c> word is kept on <see cref="FgdClass.ClassType"/>.</summary>
public enum FgdClassKind { Base, Point, Solid, Npc, KeyFrame, Move, Filter, Other }

/// <summary>Editor helper on a class header, e.g. <c>studio("x.mdl")</c>, <c>size(-8 -8 -8, 8 8 8)</c>, <c>halfgridsnap</c>.</summary>
/// <remarks>Args are split on top-level commas; words inside one arg are joined with a space.</remarks>
public sealed record FgdHelper(string Name, IReadOnlyList<string> Args);

/// <summary>A <c>choices</c>/<c>flags</c> entry. <see cref="DefaultOn"/> is the third field of a flags entry.</summary>
public sealed record FgdChoice(string Value, string Display, bool? DefaultOn = null);

/// <summary>A keyvalue declaration. <see cref="Type"/> is the lower-cased FGD type (string, integer, choices, flags, studio, ...).</summary>
public sealed record FgdKeyValue(
    string Name, string Type, string? DisplayName, string? Default, string? Description,
    bool ReadOnly, bool Report, IReadOnlyList<FgdChoice> Choices)
{
    public bool IsFlags => Type == "flags";
}

/// <summary>An <c>input</c> or <c>output</c> declaration; <see cref="ParamType"/> is lower-cased (void, integer, string, ...).</summary>
public sealed record FgdIo(string Name, string ParamType, string? Description);

/// <summary>One class as declared in one file (own members only; see <see cref="FgdSchema.Resolve"/> for the flattened view).</summary>
public sealed record FgdClass(
    FgdClassKind Kind, string ClassType, string Name, string? Description,
    IReadOnlyList<string> Bases, IReadOnlyList<FgdHelper> Helpers,
    IReadOnlyList<FgdKeyValue> KeyValues, IReadOnlyList<FgdIo> Inputs, IReadOnlyList<FgdIo> Outputs,
    string SourceFile, int Line)
{
    public IEnumerable<FgdHelper> HelpersNamed(string name) =>
        Helpers.Where(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal static FgdClassKind KindOf(string classType) => classType.ToLowerInvariant() switch
    {
        "baseclass" => FgdClassKind.Base,
        "pointclass" => FgdClassKind.Point,
        "solidclass" => FgdClassKind.Solid,
        "npcclass" => FgdClassKind.Npc,
        "keyframeclass" => FgdClassKind.KeyFrame,
        "moveclass" => FgdClassKind.Move,
        "filterclass" => FgdClassKind.Filter,
        _ => FgdClassKind.Other,
    };
}

/// <summary>A class flattened over its base() chain: inherited keyvalues/IO first, own members override, spawnflags merged.</summary>
public sealed record FgdResolvedClass(
    FgdClass Class, IReadOnlyList<FgdClass> Ancestors, IReadOnlyList<string> MissingBases,
    IReadOnlyList<FgdHelper> Helpers, IReadOnlyList<FgdKeyValue> KeyValues,
    IReadOnlyList<FgdIo> Inputs, IReadOnlyList<FgdIo> Outputs)
{
    public string Name => Class.Name;
    public FgdKeyValue? KeyValue(string name) => KeyValues.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public FgdIo? Input(string name) => Inputs.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public FgdIo? Output(string name) => Outputs.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public bool InheritsFrom(string name) => Ancestors.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>A class defined again by a later file (later wins, as in Hammer's GameData::Load).</summary>
public sealed record FgdOverride(string Name, string PreviousFile, string File);

/// <summary>A parse problem; the parser skips to the next <c>@</c> and keeps going.</summary>
public sealed record FgdDiagnostic(string File, int Line, string Message);

/// <summary>Result of <see cref="FgdSchema.Coverage"/>: which classnames the schema knows.</summary>
public sealed record FgdCoverageReport(IReadOnlyList<string> Resolved, IReadOnlyList<string> Missing, IReadOnlyList<string> BaseOnly);
