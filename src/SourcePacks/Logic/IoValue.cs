using System.Globalization;

namespace SourcePacks.Logic;

/// <summary>variant_t field types that travel through the I/O system (game/server/variant_t.h).</summary>
public enum IoValueKind { Void, String, Integer, Float, Boolean, Vector, Color }

/// <summary>
/// The value an output carries or an input receives (variant_t). Conversions follow <c>variant_t::Convert</c> in game/server/cbase.cpp:
/// strings parse with atoi/atof, numbers convert between each other, a void value only becomes an empty string, and anything else fails,
/// in which case the engine rejects the input ("bad input/output link").
/// </summary>
public readonly record struct IoValue(IoValueKind Kind, string? RawText = null, double Number = 0)
{
    /// <summary>The string payload ("" for default values).</summary>
    public string Text => RawText ?? "";

    public static readonly IoValue Void = new(IoValueKind.Void);
    public static IoValue String(string s) => new(IoValueKind.String, s);
    public static IoValue Float(double f) => new(IoValueKind.Float, Number: (float)f);
    public static IoValue Integer(int i) => new(IoValueKind.Integer, Number: i);
    public static IoValue Bool(bool b) => new(IoValueKind.Boolean, Number: b ? 1 : 0);

    public float AsFloat => Kind switch
    {
        IoValueKind.String => (float)Atof(Text),
        IoValueKind.Void or IoValueKind.Vector or IoValueKind.Color => 0,
        _ => (float)Number,
    };
    public int AsInt => Kind == IoValueKind.String ? Atoi(Text) : (int)AsFloat;
    public bool AsBool => AsInt != 0 || (Kind == IoValueKind.Float && Number != 0);

    /// <summary>Converts to an FGD parameter type; false when the engine would reject the link.</summary>
    public bool TryConvert(string fgdType, out IoValue value)
    {
        value = this;
        var target = KindOf(fgdType);
        if (target is null || target == Kind) return true; // unknown types behave like FIELD_INPUT (accept anything)
        if (target == IoValueKind.Void) { value = Void; return true; }
        if (Kind == IoValueKind.Void && target == IoValueKind.String) { value = String(""); return true; }
        switch (Kind, target)
        {
            case (IoValueKind.Integer or IoValueKind.Float or IoValueKind.Boolean, IoValueKind.Float): value = Float(Number); return true;
            case (IoValueKind.Integer or IoValueKind.Float or IoValueKind.Boolean, IoValueKind.Integer): value = Integer((int)Number); return true;
            case (IoValueKind.Integer or IoValueKind.Float, IoValueKind.Boolean): value = Bool(Number != 0); return true;
            case (IoValueKind.String, IoValueKind.Integer): value = Integer(Atoi(Text)); return true;
            case (IoValueKind.String, IoValueKind.Float): value = Float(Atof(Text)); return true;
            case (IoValueKind.String, IoValueKind.Boolean): value = Bool(Atoi(Text) != 0); return true;
            case (IoValueKind.String, IoValueKind.Vector or IoValueKind.Color): value = new IoValue(target.Value, Text); return true;
            default: return false;
        }
    }

    /// <summary>FGD parameter type → variant kind; null for types the engine declares as FIELD_INPUT or that FGDs name loosely.</summary>
    public static IoValueKind? KindOf(string fgdType) => fgdType.ToLowerInvariant() switch
    {
        "void" => IoValueKind.Void,
        "integer" or "int" => IoValueKind.Integer,
        "float" => IoValueKind.Float,
        "bool" or "boolean" => IoValueKind.Boolean,
        "string" or "target_destination" or "target_name" or "target_source" => IoValueKind.String,
        "vector" => IoValueKind.Vector,
        "color255" or "color32" => IoValueKind.Color,
        _ => null,
    };

    /// <summary>variant_t::ToString: %i for integers, %g for floats.</summary>
    public override string ToString() => Kind switch
    {
        IoValueKind.Void => "",
        IoValueKind.Integer => ((int)Number).ToString(CultureInfo.InvariantCulture),
        IoValueKind.Float => ((float)Number).ToString("G6", CultureInfo.InvariantCulture),
        IoValueKind.Boolean => Number != 0 ? "true" : "false",
        _ => Text,
    };

    /// <summary>C atof: the longest numeric prefix, 0 when there is none.</summary>
    public static double Atof(string s)
    {
        s = s.TrimStart();
        var end = 0;
        while (end < s.Length && (char.IsAsciiDigit(s[end]) || s[end] is '.' or '-' or '+' or 'e' or 'E')) end++;
        for (; end > 0; end--)
            if (double.TryParse(s.AsSpan(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) return f;
        return 0;
    }

    /// <summary>C atoi: optional sign and leading digits.</summary>
    public static int Atoi(string s)
    {
        s = s.TrimStart();
        var end = s.Length > 0 && s[0] is '-' or '+' ? 1 : 0;
        while (end < s.Length && char.IsAsciiDigit(s[end])) end++;
        return int.TryParse(s.AsSpan(0, end), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) ? i : 0;
    }
}
