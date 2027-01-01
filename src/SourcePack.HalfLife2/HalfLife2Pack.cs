using SourcePack.Base;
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
        "generic_actor", "cycler_actor", "monster_generic", "npc_ichthyosaur", "npc_alyx", "npc_antlion", "npc_antlionguard", "npc_barnacle", "npc_barney", "npc_breen", "npc_citizen", "npc_combine_camera", "npc_combine_s",
        "npc_crow", "npc_cscanner", "npc_clawscanner", "npc_strider", "npc_dog", "npc_eli", "npc_fastzombie", "npc_fisherman", "npc_gman", "npc_headcrab", "npc_headcrab_black", "npc_headcrab_fast", "npc_hunter",
        "npc_helicopter", "npc_combinegunship", "npc_combinedropship",
        "npc_kleiner", "npc_magnusson", "npc_manhack", "npc_metropolice", "npc_monk", "npc_mossman", "npc_pigeon", "npc_poisonzombie", "npc_seagull", "npc_stalker", "npc_vortigaunt",
        "npc_zombie", "npc_zombie_torso", "npc_zombine",
        "npc_rollermine", "npc_puppet", "npc_furniture", // things that play scripted sequences, such as the arms that carry Breen's prisoners
    ];

    public void Register(PackRegistrar registrar)
    {
        registrar.Handle([.. Characters.Except(CharacterLogic.FlyingClasses)], new CharacterHandler());
        registrar.Handle(CharacterLogic.FlyingClasses, new FlyingHandler());
        registrar.Handle("scripted_sequence", new ScriptedSequenceHandler());
        registrar.Handle("logic_choreographed_scene", new SceneHandler());
        registrar.Handle("aiscripted_schedule", new ScheduleHandler());
        registrar.Handle("prop_vehicle_choreo_generic", new ChoreoVehicleHandler());
        registrar.Handle("ai_goal_follow", new PlainHandler<FollowLogic>([new("Activate", "void"), new("Deactivate", "void"), new("UpdateActors", "void"), new("OutsideTransition", "void")], []));
        registrar.Handle("env_headcrabcanister", new PlainHandler<CanisterLogic>([new("FireCanister", "void"), new("OpenCanister", "void"), new("SpawnHeadcrabs", "void"), new("StopSmoke", "void")], ["OnLaunched", "OnImpacted", "OnOpened"]));
        registrar.Handle("env_entity_dissolver", new PlainHandler<DissolverLogic>([new("Dissolve", "string")], []));
        registrar.Handle("phys_convert", new PlainHandler<ConvertLogic>([new("ConvertTarget", "void")], ["OnConvert"]));
        registrar.Handle("logic_playerproxy", new PlainHandler<PlayerProxyLogic>([new("RequestPlayerHealth", "void"), new("SetPlayerHealth", "integer")], ["PlayerHealth"]));
        registrar.Handle("item_item_crate", new CrateHandler());
        // Enemies, weapons in hands, and what people say by themselves.
        registrar.Handle(["npc_enemyfinder", "info_target_gunshipcrash", "ai_npc_eventresponsesystem", "point_combine_ball_launcher", "trigger_weapon_dissolve", "trigger_waterydeath", "item_dynamic_resupply", "item_ammo_crate",
            "ai_sound", "point_enable_motion_fixup", "info_radial_link_controller", "trigger_serverragdoll"], new PlainHandler<KnownLogic>([.. new[] { "Enable", "Disable", "TurnOn", "TurnOff", "Toggle", "StopSound", "InsertSound", "EmitAISound" }.Select(n => new IoPort(n, "void")),
            new("TriggerResponseEvent", "string"), new("ForceTriggerResponseEvent", "string")], ["OnUsed"]));
        registrar.Handle(PodLogic.Classes, new PlainHandler<PodLogic>([.. new[] { "EnterVehicle", "EnterVehicleImmediate", "ExitVehicle", "Lock", "Unlock", "Open", "Close" }.Select(n => new IoPort(n, "void"))], ["PlayerOn", "PlayerOff", "OnOpen", "OnClose"]));
        registrar.Handle("env_citadel_energy_core", new PlainHandler<EnergyCoreLogic>([new("StartCharge", "float"), new("StartDischarge", "void"), new("Stop", "float")], []));
        registrar.Handle("env_alyxemp", new PlainHandler<AlyxEmpLogic>([new("StartCharge", "float"), new("StartDischarge", "void"), new("Stop", "float"), new("SetTargetEnt", "string")], []));
        registrar.Handle("env_starfield", new PlainHandler<StarfieldLogic>([new("TurnOn", "void"), new("TurnOff", "void"), new("SetDensity", "float")], []));
        // The game writes this one over the picture, and the gravity gun and its balls aren't here: fields that only slow or catch those balls have nothing to do.
        registrar.Handle("info_teleporter_countdown", new PlainHandler<KnownLogic>([new("StartCountdown", "float"), new("StopCountdown", "void"), new("Enable", "void"), new("Disable", "void")], []));
        registrar.Handle("trigger_vphysics_motion", new PlainHandler<KnownLogic>([new("Enable", "void"), new("Disable", "void"), new("Toggle", "void")], []));
        registrar.Handle("func_combine_ball_spawner", new PlainHandler<KnownLogic>([new("Enable", "void"), new("Disable", "void")], ["OnBallGrabbed", "OnBallReinserted", "OnBallHitTopSide", "OnBallHitBottomSide", "OnLastBallGrabbed", "OnFirstBallReinserted"]));
        registrar.Handle(["npc_heli_avoidsphere", "npc_heli_avoidbox", "trigger_weapon_strip"], new PlainHandler<KnownLogic>([new("Enable", "void"), new("Disable", "void"), new("Toggle", "void")], []));
        registrar.Handle(VehicleLogic.Classes, new PlainHandler<VehicleLogic>([.. new[] { "TurnOn", "TurnOff", "Action", "Lock", "Unlock", "HandBrakeOn", "HandBrakeOff", "StartRemoveGuns" }.Select(n => new IoPort(n, "void"))], ["PlayerOn", "PlayerOff", "PressedAttack", "PressedAttack2"]));
        registrar.Handle("npc_vehicledriver", new PlainHandler<VehicleDriverLogic>([new("GotoPathCorner", "string"), new("SetDriversMaxSpeed", "float"), new("SetDriversMinSpeed", "float"), new("StartForward", "void"), new("Stop", "void"), new("StartFiring", "void"), new("StopFiring", "void")], []));
        registrar.Handle(ItemLogic.Classes, new ItemHandler());
        registrar.Handle(["path_corner", "path_corner_crash"], new PathCornerHandler());
        registrar.Handle("ai_goal_actbusy", new ActBusyHandler(false));
        registrar.Handle("ai_goal_actbusy_queue", new ActBusyHandler(true));
        registrar.Handle("ai_relationship", new PlainHandler<RelationshipLogic>([new("ApplyRelationship", "void"), new("RevertRelationship", "void"), new("RevertToDefaultRelationship", "void")], []));
        registrar.Handle("ai_goal_assault", new PlainHandler<AssaultLogic>([new("Activate", "void"), new("Deactivate", "void"), new("BeginAssault", "void")], []));
        registrar.Handle(["assault_rallypoint", "assault_assaultpoint"], new PlainHandler<KnownLogic>([new("SetClearOnContact", "bool"), new("SetAllowDiversion", "bool"), new("SetForceClear", "bool")], ["OnArrival", "OnAssaultClear"]));
        registrar.Handle("npc_bullseye", new PlainHandler<BullseyeLogic>([new("SetHealth", "integer"), new("SetDamageFilter", "string")], ["OnDamaged", "OnDeath"]));
        registrar.Handle("ai_goal_police", new PlainHandler<KnownLogic>([new("EnableKnockOut", "void"), new("DisableKnockOut", "void")], []));
        registrar.Handle("script_intro", new PlainHandler<ScriptIntroLogic>([new("SetCameraViewEntity", "string"), new("SetBlendMode", "integer"), new("SetNextBlendMode", "integer"), new("SetNextBlendTime", "float"), new("SetFOV", "integer"),
            new("SetNextFOV", "integer"), new("SetFOVBlendTime", "float"), new("Activate", "void"), new("Deactivate", "void"), new("FadeTo", "string"), new("SetFadeColor", "string")], []));
        registrar.Handle("logic_scene_list_manager", new PlainHandler<SceneListLogic>([new("Shutdown", "void")], []));
        registrar.Handle("env_speaker", new PlainHandler<SpeakerLogic>([new("TurnOn", "void"), new("TurnOff", "void"), new("Toggle", "void")], []));
        registrar.Handle("player_speedmod", new PlainHandler<SpeedModLogic>([new("ModifySpeed", "float")], []));
        registrar.Handle("ai_goal_lead", new PlainHandler<LeadLogic>([new("Activate", "void"), new("Deactivate", "void"), new("UpdateActors", "void"), new("SetSuccess", "void"), new("SetFailure", "void")], ["OnArrival", "OnArrivalDone", "OnSuccess", "OnFailure", "OnDone"]));
        registrar.Handle("ai_ally_manager", new PlainHandler<AllyManagerLogic>([new("SetMaxAllies", "integer"), new("SetMaxMedics", "integer"), new("Replenish", "void")],
            [.. Enumerable.Range(0, 10).Select(i => $"SpawnAlly{i}"), "SpawnMedicAlly", "OnZeroAllies", "OnZeroMedicAllies"]));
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
        "npc_strider" => "models/combine_strider.mdl",
        "npc_dog" => "models/dog.mdl",
        "npc_eli" => "models/eli.mdl",
        "npc_fastzombie" => "models/zombie/fast.mdl",
        "npc_gman" => "models/gman.mdl",
        "npc_headcrab" => "models/headcrabclassic.mdl",
        "npc_headcrab_black" => "models/headcrabblack.mdl",
        "npc_headcrab_fast" => "models/headcrab.mdl",
        "npc_hunter" => "models/hunter.mdl",
        "npc_ichthyosaur" => "models/ichthyosaur.mdl",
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
        // item_healthkit.cpp, item_battery.cpp, item_suit.cpp, item_ammo.cpp. Black Mesa has the same classes with models of its own.
        "item_healthcharger" when !BlackMesaPack.IsCharger(e) => "models/props_combine/health_charger001.mdl",
        "item_suitcharger" when !BlackMesaPack.IsCharger(e) => "models/props_combine/suit_charger001.mdl",
        "item_healthkit" => "models/items/healthkit.mdl",
        "item_healthvial" => "models/healthvial.mdl",
        "item_battery" => "models/items/battery.mdl",
        "item_suit" => "models/items/hevsuit.mdl",
        "item_ammo_pistol" or "item_ammo_pistol_large" or "item_box_srounds" => "models/items/boxsrounds.mdl",
        "item_ammo_smg1" or "item_ammo_smg1_large" or "item_box_mrounds" => "models/items/boxmrounds.mdl",
        "item_ammo_smg1_grenade" or "item_ar2_grenade" => "models/items/ar2_grenade.mdl",
        "item_ammo_ar2" or "item_ammo_ar2_large" or "item_box_lrounds" => "models/items/combine_rifle_cartridge01.mdl",
        "item_ammo_ar2_altfire" => "models/items/combine_rifle_ammo01.mdl",
        "item_ammo_357" => "models/items/357ammo.mdl",
        "item_ammo_357_large" => "models/items/357ammobox.mdl",
        "item_ammo_crossbow" => "models/items/crossbowrounds.mdl",
        "item_box_buckshot" => "models/items/boxbuckshot.mdl",
        "env_headcrabcanister" => CanisterLogic.Model,
        "npc_rollermine" => "models/roller.mdl",
        "weapon_crowbar" => "models/weapons/w_crowbar.mdl",
        "weapon_pistol" => "models/weapons/w_pistol.mdl",
        "weapon_357" => "models/weapons/w_357.mdl",
        "weapon_smg1" => "models/weapons/w_smg1.mdl",
        "weapon_ar2" => "models/weapons/w_irifle.mdl",
        "weapon_shotgun" => "models/weapons/w_shotgun.mdl",
        "weapon_crossbow" => "models/weapons/w_crossbow.mdl",
        "weapon_rpg" => "models/weapons/w_rocket_launcher.mdl",
        "weapon_frag" => "models/weapons/w_grenade.mdl",
        "weapon_physcannon" => "models/weapons/w_physics.mdl",
        "weapon_stunstick" => "models/weapons/w_stunbaton.mdl",
        "weapon_slam" => "models/weapons/w_slam.mdl",
        "weapon_bugbait" => "models/weapons/w_bugbait.mdl",
        "item_item_crate" => "models/items/item_item_crate.mdl",
        "item_ammo_crate" => e.Get("AmmoType") switch { "2" or "8" => "models/items/ammocrate_ar2.mdl", "3" => "models/items/ammocrate_rockets.mdl", "5" => "models/items/ammocrate_grenade.mdl", _ => "models/items/ammocrate_smg1.mdl" },
        "item_rpg_round" => "models/weapons/w_missile_closed.mdl",
        _ => CharacterLogic.AircraftModel(e.ClassName) ?? BlackMesaPack.DefaultModel(e),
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
        "npc_human_grenadier", "npc_human_medic", "npc_human_assassin", "npc_alien_grunt", "npc_alien_slave", "npc_alien_slave_dummy", "npc_alien_controller", "npc_bullsquid", "npc_houndeye", "npc_cockroach", "npc_rat",
        "npc_gargantua", "npc_ichthyosaur", "npc_zombie_scientist", "npc_zombie_scientist_torso", "npc_zombie_security", "npc_zombie_security_torso", "npc_zombie_grunt", "npc_zombie_grunt_torso", "npc_zombie_hev",
    ];

    public void Register(PackRegistrar registrar)
    {
        registrar.Handle(Characters, new CharacterHandler());
        registrar.Handle(ItemLogic.BlackMesaClasses, new ItemHandler());
        registrar.Handle(["env_xen_portal", "env_xen_portal_template"], new PlainHandler<XenPortalLogic>([new("StartPortal", "void"), new("Spawn", "void"), new("Enable", "void"), new("Disable", "void"), new("Toggle", "void")], ["OnStartPortal", "OnFinishPortal", "OnSpawnNPC"]));
        registrar.Handle(["newLight_Point", "newLight_Spot", "newLight_Dir"], new PlainHandler<NewLightLogic>([new("TurnOn", "void"), new("TurnOff", "void"), new("Toggle", "void"), new("SetIntensityForLight", "float"), new("TurnOnGodRays", "void"), new("TurnOffGodRays", "void")], []));
        registrar.Handle("music_track", new PlainHandler<MusicLogic>([new("Play", "void"), new("Stop", "void"), new("Fade", "void")], []));
        // Seen, and nothing more: the crystal would charge a suit, and nobody has one; the plant's own light isn't done.
        registrar.Handle(["prop_hev_charger", "npc_plantlight", "misc_dead_hev"], new PlainHandler<KnownLogic>([new("Enable", "void"), new("Disable", "void")], []));
        registrar.Handle("env_introcredits", new IntroCreditsHandler());
        registrar.Handle("env_lensflare", new LensFlareHandler());
        // The sun's shadows of what moves. Its light is baked into the map and falls on people and things by the map's light_environment; shadows on baked light can't be had in Resonite.
        registrar.Handle("env_cascade_light", new PlainHandler<KnownLogic>([new("SetCSMVolume", "void"), new("SetAngles", "string"), new("LightColor", "string"), new("Enable", "void"), new("Disable", "void")], []));
    }

    internal static bool IsCharacter(Entity e) => Array.Exists(Characters, c => c.Equals(e.ClassName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Its chargers come clean or dirty; Half-Life 2's have no such key.</summary>
    internal static bool IsCharger(Entity e) => e.Get("skintype") is not null;

    /// <summary>Only models seen in the game's own maps; the code is closed.</summary>
    internal static string? DefaultModel(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "npc_human_scientist" => "models/humans/scientist.mdl",
        "npc_human_scientist_female" => "models/humans/scientist_female.mdl",
        "npc_human_security" => "models/humans/guard.mdl",
        // Eli's name was a guess that fits. Kleiner's file is misspelt in the game; Half-Life 2's Kleiner lacks the gestures of his scenes.
        "npc_human_scientist_eli" => "models/humans/scientist_eli.mdl",
        "npc_human_scientist_kleiner" => "models/humans/scientist_kliener.mdl",
        // Files that reports and the game's scripts name.
        "npc_zombie_scientist" => "models/zombies/zombie_sci.mdl",
        "npc_zombie_scientist_torso" => "models/zombies/zombie_sci_torso.mdl",
        "npc_zombie_security" => "models/zombies/zombie_guard.mdl",
        "npc_zombie_security_torso" => "models/zombies/zombie_guard_torso.mdl",
        "npc_zombie_grunt" => "models/zombies/zombie_grunt.mdl",
        "npc_zombie_grunt_torso" => "models/zombies/zombie_grunt_torso.mdl",
        // His gestures and the scenes of the last chapters name it.
        "npc_alien_slave" or "npc_alien_slave_dummy" => "models/vortigaunt_slave.mdl",
        "item_weapon_glock" => "models/weapons/w_glock.mdl",
        // The files the same report found in the game.
        "item_healthcharger" => e.Get("skintype") == "1" ? "models/props_blackmesa/health_charger_clean.mdl" : "models/props_blackmesa/health_charger.mdl",
        "item_suitcharger" => e.Get("skintype") == "1" ? "models/props_blackmesa/hev_charger_clean.mdl" : "models/props_blackmesa/hev_charger.mdl",
        _ => null,
    };
}

public sealed class CharacterHandler : EntityHandler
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
