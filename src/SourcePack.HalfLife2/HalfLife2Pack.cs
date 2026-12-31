using SourceEntities;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// Characters and scripted_sequence of Half-Life 2 and its episodes (halflife2.fgd), which Portal, Garry's Mod and Black Mesa build on. Characters stand, sit, talk
/// and walk as scripts and scenes tell them; nobody thinks for themselves.
/// </summary>
public sealed class HalfLife2Pack : IGamePack
{
    public string Id => "hl2";
    public string Name => "Half-Life 2";
    public IReadOnlyList<string> DependsOn => ["base"];
    public GameDetection Detection => new([220, 380, 420, 340, 400, 4000, 243730, 243750, 362890], ["HALF-LIFE 2"], ["hl2", "episodic", "ep2"]);

    static readonly string[] Characters =
    [
        "generic_actor", "cycler_actor", "npc_alyx", "npc_antlion", "npc_antlionguard", "npc_barnacle", "npc_barney", "npc_breen", "npc_citizen", "npc_combine_camera", "npc_combine_s",
        "npc_crow", "npc_cscanner", "npc_clawscanner", "npc_dog", "npc_eli", "npc_fastzombie", "npc_fisherman", "npc_gman", "npc_headcrab", "npc_headcrab_black", "npc_headcrab_fast", "npc_hunter",
        "npc_kleiner", "npc_magnusson", "npc_manhack", "npc_metropolice", "npc_monk", "npc_mossman", "npc_pigeon", "npc_poisonzombie", "npc_seagull", "npc_stalker", "npc_vortigaunt",
        "npc_zombie", "npc_zombie_torso", "npc_zombine",
    ];

    public void Register(PackRegistrar registrar)
    {
        registrar.Handle(Characters, new CharacterHandler());
        registrar.Handle("scripted_sequence", new ScriptedSequenceHandler());
        registrar.Handle("logic_choreographed_scene", new SceneHandler());
        registrar.Handle("ai_goal_actbusy", new ActBusyHandler(false));
        registrar.Handle("ai_goal_actbusy_queue", new ActBusyHandler(true));
    }

    public static bool IsCharacter(Entity e) => Array.Exists(Characters, c => c.Equals(e.ClassName, StringComparison.OrdinalIgnoreCase)) || BlackMesaPack.IsCharacter(e);

    /// <summary>The model a class shows when the map names none (each class' Precache).</summary>
    public static string? DefaultModel(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "npc_alyx" => "models/alyx.mdl",
        "npc_antlion" => "models/antlion.mdl",
        "npc_antlionguard" => "models/antlion_guard.mdl",
        "npc_barnacle" => "models/barnacle.mdl",
        "npc_barney" => "models/barney.mdl",
        "npc_breen" => "models/breen.mdl",
        "npc_citizen" => Citizen(e),
        "npc_combine_camera" => "models/combine_camera/combine_camera.mdl",
        "npc_combine_s" => "models/combine_soldier.mdl",
        "npc_crow" => "models/crow.mdl",
        "npc_cscanner" => "models/combine_scanner.mdl",
        "npc_clawscanner" => "models/shield_scanner.mdl",
        "npc_dog" => "models/dog.mdl",
        "npc_eli" => "models/eli.mdl",
        "npc_fastzombie" => "models/zombie/fast.mdl",
        "npc_gman" => "models/gman.mdl",
        "npc_headcrab" => "models/headcrabclassic.mdl",
        "npc_headcrab_black" => "models/headcrabblack.mdl",
        "npc_headcrab_fast" => "models/headcrab.mdl",
        "npc_hunter" => "models/hunter.mdl",
        "npc_kleiner" => "models/kleiner.mdl",
        "npc_manhack" => "models/manhack.mdl",
        "npc_metropolice" => "models/police.mdl",
        "npc_monk" => "models/monk.mdl",
        "npc_mossman" => "models/mossman.mdl",
        "npc_pigeon" => "models/pigeon.mdl",
        "npc_poisonzombie" => "models/zombie/poison.mdl",
        "npc_seagull" => "models/seagull.mdl",
        "npc_stalker" => "models/stalker.mdl",
        "npc_vortigaunt" => "models/vortigaunt.mdl",
        "npc_zombie" => "models/zombie/classic.mdl",
        "npc_zombie_torso" => "models/zombie/classic_torso.mdl",
        _ => BlackMesaPack.DefaultModel(e),
    };

    /// <summary>npc_citizen17.cpp SelectModel: a head at random, clothes by 'citizentype' (2 refugee, 3 rebel). Here the head depends on the entity, so a map always looks the same.</summary>
    static string Citizen(Entity e)
    {
        string[] heads = ["male_01", "male_02", "female_01", "male_03", "female_02", "male_04", "female_03", "male_05", "female_04", "male_06", "female_06", "male_07", "female_07", "male_08", "male_09"];
        var type = (e.Get("citizentype") ?? "").ToLowerInvariant();
        var group = type is "2" or "refugee" ? 2 : type is "3" or "rebel" ? 3 : 1;
        return $"models/humans/group0{group}/{heads[e.Index % heads.Length]}.mdl";
    }
}

/// <summary>Black Mesa's own characters (bms.fgd); everything else about its people is Half-Life 2's.</summary>
public sealed class BlackMesaPack : IGamePack
{
    public string Id => "bms";
    public string Name => "Black Mesa";
    public IReadOnlyList<string> DependsOn => ["hl2"];
    public GameDetection Detection => new([362890], ["Black Mesa"], ["bms"]);

    static readonly string[] Characters =
    [
        "npc_human_scientist", "npc_human_scientist_eli", "npc_human_scientist_female", "npc_human_scientist_kleiner", "npc_human_security", "npc_human_grunt", "npc_human_commander",
        "npc_human_grenadier", "npc_human_medic", "npc_human_assassin", "npc_alien_grunt", "npc_alien_slave", "npc_alien_controller", "npc_bullsquid", "npc_houndeye", "npc_cockroach", "npc_rat",
        "npc_gargantua", "npc_ichthyosaur", "npc_zombie_scientist", "npc_zombie_scientist_torso", "npc_zombie_security", "npc_zombie_grunt", "npc_zombie_hev",
    ];

    public void Register(PackRegistrar registrar) => registrar.Handle(Characters, new CharacterHandler());

    internal static bool IsCharacter(Entity e) => Array.Exists(Characters, c => c.Equals(e.ClassName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Only models seen in the game's own maps; the code is closed.</summary>
    internal static string? DefaultModel(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "npc_human_scientist" => "models/humans/scientist.mdl",
        "npc_human_scientist_female" => "models/humans/scientist_female.mdl",
        "npc_human_security" => "models/humans/guard.mdl",
        _ => null,
    };
}

sealed class CharacterHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Wake", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [];
    public override EntityLogic CreateLogic(SimEntity entity) => new CharacterLogic();
}

sealed class SceneHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Start", "void"), new("Pause", "void"), new("Resume", "void"), new("Cancel", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnStart", "void"), new("OnCompletion", "void"), new("OnCanceled", "void"), .. Enumerable.Range(1, 16).Select(i => new IoPort($"OnTrigger{i}", "void"))];
    public override EntityLogic CreateLogic(SimEntity entity) => new SceneLogic();
}

sealed class ScriptedSequenceHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("BeginSequence", "void"), new("MoveToPosition", "void"), new("CancelSequence", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } =
        [new("OnBeginSequence", "void"), new("OnEndSequence", "void"), new("OnPostIdleEndSequence", "void"), new("OnCancelSequence", "void"), new("OnCancelFailedSequence", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new ScriptedSequenceLogic();
}
