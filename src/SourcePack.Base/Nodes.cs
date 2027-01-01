using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>Places with a hint for people (CAI_Hint): whoever looks for one leaves out those that are switched off.</summary>
public sealed class HintLogic : EntityLogic
{
    /// <summary>The key a map switches one off with from the start; the inputs write it too, so whoever looks for hints needs to know only this.</summary>
    public const string Off = "StartHintDisabled";

    public static bool IsOff(SimEntity hint) => hint.Get(Off) is { Length: > 0 } s && s != "0";

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enablehint": Self.Set(Off, "0"); return true;
            case "disablehint": Self.Set(Off, "1"); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = (!IsOff(Self)).ToString() };
}

public partial class InfoNodeHintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new HintLogic(); }
public partial class InfoNodeAirHintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new HintLogic(); }
public partial class InfoHintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new HintLogic(); }
// Which ways between nodes are open to those who think for themselves. People here go only where the map sends them, and find the way with the walls as they are.
public partial class InfoNodeLinkHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
public partial class InfoNodeLinkControllerHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
// Harm: there is no health.
public partial class PointHurtHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
// Tells the game's own code that something happened: tutorials and achievements.
public partial class InfoGameEventProxyHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
// When people may chat by themselves; they don't.
public partial class AiSpeechfilterHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
