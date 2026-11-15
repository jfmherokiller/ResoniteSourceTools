using System.Globalization;

namespace SourceEntities;

/// <summary>
/// One output connection: "target,input,parameter,delay,times" stored as a keyvalue named after the output.
/// The Portal 2 branch separates fields with ESC (0x1B) when the value contains one, so parameters may hold commas
/// (game/server/cbase.cpp CEventAction::CEventAction, VMF_IOPARAM_STRING_DELIMITER).
/// </summary>
public sealed record EntityConnection(
    Entity Source,
    string Output,
    string Target,
    string Input,
    string Parameter,
    float Delay,
    int TimesToFire,
    char Separator)
{
    public const char Escape = '\x1B';
    /// <summary>EVENT_FIRE_ALWAYS; a times field of 0 also means always.</summary>
    public const int FireAlways = -1;

    public bool FiresOnce => TimesToFire == 1;
    public EntityTarget TargetKind => EntityTarget.Classify(Target);

    /// <summary>
    /// Parses <paramref name="value"/> as a connection when it looks like one: the key starts with a letter and the value contains
    /// ESC or splits on commas into five fields with a numeric delay and times (what vbsp writes). Whether a key is an output really
    /// depends on the class's datamap, so other comma values count only under On*/Out* keys. Those, and ESC values without five
    /// fields, parse the way the engine does (missing fields default) and set <paramref name="problem"/>.
    /// </summary>
    public static bool TryParse(Entity source, string key, string value, out EntityConnection? connection, out string? problem)
    {
        connection = null;
        problem = null;
        // Output names are C identifiers from the datamap; mappers disable outputs by renaming the key ("_OnTrigger", "//OnPass", "").
        if (key.Length == 0 || !char.IsAsciiLetter(key[0])) return false;
        var separator = value.Contains(Escape) ? Escape : ',';
        var fields = value.Split(separator);
        var vbspShape = fields.Length == 5 && (separator == Escape || (IsNumber(fields[3]) && IsInteger(fields[4])));
        if (!vbspShape)
        {
            // Off-shape values only count when the key is named like an output; the engine then fills missing fields with defaults.
            if (separator == ',' && !(LooksLikeOutputName(key) && fields.Length > 1)) return false;
            problem = $"{key} \"{value.Replace(Escape, ',')}\" has {fields.Length} fields, not target,input,parameter,delay,times";
        }

        string F(int i) => i < fields.Length ? fields[i] : "";
        var times = (int)Atof(F(4));
        connection = new EntityConnection(source, key, F(0), F(1).Length == 0 ? "Use" : F(1), F(2), Atof(F(3)),
            times == 0 ? FireAlways : times, separator);
        return true;
    }

    static bool LooksLikeOutputName(string key) =>
        (key.StartsWith("On", StringComparison.Ordinal) && key.Length > 2 && char.IsUpper(key[2])) ||
        (key.StartsWith("Out", StringComparison.Ordinal) && key.Length > 3 && char.IsUpper(key[3]));

    // Empty delay/times are valid (the engine keeps its defaults).
    static bool IsNumber(string s) => s.Trim().Length == 0 || float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);
    static bool IsInteger(string s) => s.Trim().Length == 0 || int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

    /// <summary>C atof/atoi: leading numeric prefix, 0 when there is none.</summary>
    static float Atof(string s)
    {
        s = s.TrimStart();
        var end = 0;
        while (end < s.Length && (char.IsAsciiDigit(s[end]) || s[end] is '.' or '-' or '+' or 'e' or 'E')) end++;
        for (; end > 0; end--)
            if (float.TryParse(s.AsSpan(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) return f;
        return 0;
    }

    public override string ToString()
    {
        var times = TimesToFire == FireAlways ? "" : $" x{TimesToFire}";
        var delay = Delay != 0 ? $" +{Delay.ToString(CultureInfo.InvariantCulture)}s" : "";
        var param = Parameter.Length > 0 ? $"({Parameter})" : "";
        return $"{Source} {Output} -> {Target}.{Input}{param}{delay}{times}";
    }
}
