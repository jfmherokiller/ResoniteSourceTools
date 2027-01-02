using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>vgui_text_display (Mapbase, server/mapbase/vgui_text_display.cpp): a text that stands in the map.</summary>
public sealed class WorldTextLogic : EntityLogic
{
    const int StartsOff = 1;
    public const string Class = "vgui_text_display";

    public bool On { get; private set; }
    public string Message { get; private set; } = "";
    public string Font { get; private set; } = "";
    /// <summary>vgui's: 0 to 8, row by row from the top left. 7 = at the bottom, centred.</summary>
    public int Alignment { get; private set; }
    /// <summary>Units across, and how many of the font's pixels that is.</summary>
    public float Across { get; private set; }
    public int Resolution { get; private set; }
    public Vector3 Color => Words.Color(Key("rendercolor"), Vector3.One);
    public float Alpha => Math.Clamp(Int("renderamt", 255), 0, 255) / 255f;

    protected override void Spawn() =>
        (On, Message, Font, Alignment, Across, Resolution) = (!Flag(StartsOff), Key("message") ?? "", Key("font") ?? "", Int("alignment", 7), Float("textsize", 100), Int("resolution", 200));

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": On = true; return true;
            case "disable": On = false; return true;
            case "toggle": On = !On; return true;
            case "setmessage": Message = d.Value.ToString(); return true;
            case "setfont": Font = d.Value.ToString(); return true;
            case "settextalignment": Alignment = (int)d.Value.AsFloat; return true;
            case "setresolution": Resolution = (int)d.Value.AsFloat; return true;
            case "setpanelsize": Across = d.Value.AsFloat; return true;
        }
        return false;
    }

    internal static void Register(PackRegistrar r) => r.Handle(Class, new PlainHandler<WorldTextLogic>(
        [new("Enable", "void"), new("Disable", "void"), new("Toggle", "void"), new("SetMessage", "string"), new("SetFont", "string"), new("SetTextAlignment", "integer"), new("SetResolution", "integer"), new("SetPanelSize", "float")], []));
}
