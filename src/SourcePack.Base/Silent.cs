using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>An entity that is known and has nothing to do here; its inputs are no news.</summary>
public sealed class KnownLogic : EntityLogic { protected override bool Input(string input, InputData d) => true; }

/// <summary>point_clientcommand, point_servercommand: some stories go on with the console's "map x" (ez2_intro). That starts x as a new game.</summary>
public sealed class CommandLogic : EntityLogic
{
    public static string? MapOf(string? command) =>
        command?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var what, var map] && what.ToLowerInvariant() is "map" or "changelevel" && map.All(c => char.IsLetterOrDigit(c) || c is '_' or '-') ? map.ToLowerInvariant() : null;

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Command", StringComparison.OrdinalIgnoreCase) || MapOf(d.Value.Text) is not { } map) return true;
        Effect("changelevel", map);
        World.StartsOver = true;
        World.LevelChanges.Enqueue((map, "", d.Activator));
        return true;
    }
}

/// <summary>CNullEntity: gone as soon as the map runs.</summary>
public sealed class NullLogic : EntityLogic { protected override void Activate() => Remove(); }

/// <summary>A class with its inputs and outputs, and the behaviour that goes with it.</summary>
public sealed class PlainHandler<T>(IoPort[] inputs, string[] outputs) : EntityHandler where T : EntityLogic, new()
{
    public override IReadOnlyList<IoPort> Inputs { get; } = inputs;
    public override IReadOnlyList<IoPort> Outputs { get; } = [.. outputs.Select(o => new IoPort(o, "void"))];
    public override EntityLogic CreateLogic(SimEntity entity) => new T();
}

// Classes with an FGD entry that have nothing to do in Resonite, each with the reason.

// Saved games: there are none.
public partial class LogicAutosaveHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
public partial class TriggerAutosaveHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
// Console commands written by whoever made the map: there is no console, and a map shouldn't run things on anyone's computer. Only "map x" is obeyed.
public partial class PointClientcommandHandler { public override EntityLogic CreateLogic(SimEntity entity) => new CommandLogic(); }
public partial class PointServercommandHandler { public override EntityLogic CreateLogic(SimEntity entity) => new CommandLogic(); }
// What the engine leaves out or draws more simply to be quick.
public partial class FuncOccluderHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
public partial class WaterLodControlHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
public partial class GameRagdollManagerHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
public partial class GameGibManagerHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
// The soft shadows under things that move: Resonite casts its own.
public partial class ShadowControlHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
// Weapons: there are none.
public partial class GameWeaponManagerHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }

static class SilentClasses
{
    public static void Register(PackRegistrar r)
    {
        // Weapons, scores, teams and rounds of games between players; saved games; music from a CD; developers' commentary and tests.
        r.Handle(["player_weaponstrip", "game_player_equip", "game_player_team", "game_score", "game_end", "team_manager", "info_intermission", "player_loadsaved", "trigger_togglesave",
            "target_cdaudio", "trigger_cdaudio", "commentary_auto", "point_commentary_node", "test_effect", "test_proxytoggle", "test_traceline", "te_tester", "handle_test", "handle_dummy"],
            new PlainHandler<KnownLogic>([], []));
        r.Handle("info_projecteddecal", new PlainHandler<DecalLogic>([new("Activate", "void")], []));
        r.Handle("info_null", new PlainHandler<NullLogic>([], []));
        WorldTextLogic.Register(r);
    }
}
public partial class InfoCameraLinkHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); } // a prop that shows what a camera sees: props have no screens here
