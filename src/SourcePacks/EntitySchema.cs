using System.Globalization;
using SourceFormats.Fgd;

namespace SourcePacks;

/// <summary>An input or output a handler declares; <see cref="ParamType"/> uses FGD names (void, integer, float, string, bool, ...).</summary>
public sealed record IoPort(string Name, string ParamType = "void");

/// <summary>A keyvalue with its FGD type and default. Flags list their bit values; their default is the OR of the default-on bits.</summary>
public sealed record KeyValueSchema(string Name, string Type, string? Default = null, IReadOnlyList<string>? Choices = null);

/// <summary>Keyvalue/I/O schema of one class, flattened over base() (generated into handler stubs or built from a loaded FGD).</summary>
public sealed record EntitySchema(
    string ClassName, FgdClassKind Kind,
    IReadOnlyList<KeyValueSchema> KeyValues, IReadOnlyList<IoPort> Inputs, IReadOnlyList<IoPort> Outputs)
{
    public KeyValueSchema? KeyValue(string name) => KeyValues.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public IoPort? Input(string name) => Inputs.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public IoPort? Output(string name) => Outputs.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static EntitySchema FromFgd(FgdResolvedClass c) => new(
        c.Name, c.Class.Kind,
        [.. c.KeyValues.Select(k => new KeyValueSchema(k.Name, k.Type, DefaultOf(k), k.Choices.Count == 0 ? null : [.. k.Choices.Select(x => x.Value)]))],
        [.. c.Inputs.Select(i => new IoPort(i.Name, i.ParamType))],
        [.. c.Outputs.Select(o => new IoPort(o.Name, o.ParamType))]);

    static string? DefaultOf(FgdKeyValue k)
    {
        if (!k.IsFlags || k.Default is not null) return k.Default;
        var sum = 0L;
        foreach (var c in k.Choices)
            if (c.DefaultOn == true && long.TryParse(c.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bit)) sum |= bit;
        return sum.ToString(CultureInfo.InvariantCulture);
    }
}
