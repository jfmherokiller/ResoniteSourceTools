using System.Globalization;
using SourceFormats.Fgd;

namespace SourcePacks;

/// <summary>
/// An input or output a handler declares; <see cref="ParamType"/> uses FGD names (void, integer, float, string, bool, ...).
/// <see cref="Description"/> says what an input does or when an output fires; <see cref="Fires"/> lists the outputs an input can fire
/// directly, so an I/O compiler can order the graph without running it.
/// </summary>
public sealed record IoPort(string Name, string ParamType = "void", string? Description = null, IReadOnlyList<string>? Fires = null);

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

    /// <summary>
    /// Adds the keyvalues, flag bits and ports of <paramref name="other"/> that this schema lacks (by name), keeping this one's types and
    /// defaults. Used for packs that serve several FGD branches (the Base pack covers SDK 2013 and Portal 2-branch base.fgd).
    /// </summary>
    public EntitySchema Union(EntitySchema other)
    {
        var kvs = KeyValues.ToList();
        foreach (var k in other.KeyValues)
        {
            var i = kvs.FindIndex(x => x.Name.Equals(k.Name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) kvs.Add(k);
            else if (kvs[i].Type == "flags" && k.Type == "flags" && k.Choices is { } more)
                kvs[i] = kvs[i] with { Choices = [.. (kvs[i].Choices ?? []).Union(more)] };
        }
        return this with
        {
            KeyValues = kvs,
            Inputs = [.. Inputs, .. other.Inputs.Where(p => Input(p.Name) is null)],
            Outputs = [.. Outputs, .. other.Outputs.Where(p => Output(p.Name) is null)],
        };
    }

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
