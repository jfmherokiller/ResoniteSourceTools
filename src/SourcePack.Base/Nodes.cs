using System.Numerics;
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

/// <summary>CAI_ChangeHintGroup: from now on people take hints of another group.</summary>
public sealed class ChangeHintGroupLogic : EntityLogic
{
    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Activate", StringComparison.OrdinalIgnoreCase)) return false;
        var (name, radius) = (Key("SearchName") ?? "", Float("Radius"));
        var (at, group) = (Self.Vector("origin"), Key("NewHintGroup") ?? "");
        var who = (Int("SearchType") == 0 ? World.Find(name, d.Activator, d.Caller) : World.Entities.Where(e => !e.Removed && (Int("SearchType") == 2 || e.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase))))
            .Where(e => e.Logic is ICharacterLogic && (radius <= 0 || Vector3.Distance(World.Options.Place?.Invoke(e) ?? e.Vector("origin"), at) <= radius)).ToList();
        if (Int("SearchType") == 2) who = [.. who.OrderBy(e => Vector3.Distance(World.Options.Place?.Invoke(e) ?? e.Vector("origin"), at)).Take(1)];
        foreach (var e in who) e.Set("hintgroup", group);
        Effect("hintgroup", $"{group} for {who.Count}");
        return true;
    }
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
