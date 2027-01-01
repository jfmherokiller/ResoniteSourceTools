using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// Engine classes that maps place but no shipped FGD defines (HL2 uses them; see docs/engine-branches.md "Pack coverage"). Their
/// ports come from the SDK 2013 server datadescs.
/// </summary>
public static class EngineHandlers
{
    public static void Register(PackRegistrar r) => r
        .Handle("multisource", new MultisourceHandler())
        .Handle("env_global", new EnvGlobalHandler())
        .Handle("logic_coop_manager", new CoopManagerHandler())
        .Handle("ai_script_conditions", new ScriptConditionsHandler())
        .Handle("func_monitor", new MonitorHandler())
        .Handle("point_camera", new CameraHandler())
        .Handle("func_train", new FuncTrainHandler())
        .Handle("info_ladder", new FeatureHandler("ladder", "mins.x", "mins.y", "mins.z", "maxs.x", "maxs.y", "maxs.z"))
        .Handle("info_lighting_relative", new FeatureHandler("lighting_origin", "LightingLandmark"))
        .Handle("info_overlay_accessor", new FeatureHandler("overlay_accessor", "OverlayID"));

    /// <summary>A passive class: keeps the generic description plus one feature with the listed keyvalues.</summary>
    sealed class FeatureHandler(string feature, params string[] keys) : EntityHandler
    {
        public override SceneEntity Convert(HandlerContext context) => context.WithFeature(feature, keys);
    }

    /// <summary>logic_coop_manager (Portal 2's branch): two switches, named after its two players, and what they add up to. INFRA's lift opens its doors when both of its fuses are in.</summary>
    sealed class CoopManagerHandler : EntityHandler
    {
        static readonly string[] Ways = ["SetState{0}True", "SetState{0}False", "ToggleState{0}"];
        public override IReadOnlyList<IoPort> Inputs { get; } = [.. "AB".SelectMany(p => Ways.Select(w => new IoPort(string.Format(System.Globalization.CultureInfo.InvariantCulture, w, p), "void", "", ["OnChangeToAllTrue", "OnChangeToAnyTrue", "OnChangeToAllFalse", "OnChangeToAnyFalse"])))];
        public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnChangeToAllTrue", "void"), new("OnChangeToAnyTrue", "void"), new("OnChangeToAllFalse", "void"), new("OnChangeToAnyFalse", "void")];
        public override EntityLogic CreateLogic(SimEntity entity) => new CoopManagerLogic();
    }

    public sealed class CoopManagerLogic : EntityLogic
    {
        bool a, b;

        protected override void Spawn() => (a, b) = (Bool("DefaultPlayerStateA"), Bool("DefaultPlayerStateB"));

        protected override bool Input(string input, InputData d)
        {
            var was = (a, b);
            switch (input.ToLowerInvariant())
            {
                case "setstateatrue": a = true; break;
                case "setstateafalse": a = false; break;
                case "togglestatea": a = !a; break;
                case "setstatebtrue": b = true; break;
                case "setstatebfalse": b = false; break;
                case "togglestateb": b = !b; break;
                default: return false;
            }
            if (was != (a, b)) Fire(a && b ? "OnChangeToAllTrue" : !a && !b ? "OnChangeToAllFalse" : was.a || was.b ? "OnChangeToAnyFalse" : "OnChangeToAnyTrue", d.Activator);
            return true;
        }

        public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["a"] = a ? "1" : "0", ["b"] = b ? "1" : "0" };
    }

    /// <summary>
    /// CMultiSource (logicentities.cpp): a master. Every entity whose 'target' names it is an input; a Use from one flips its bit, and once
    /// all bits are set (and 'globalstate', if any, is on) it fires OnTrigger. Doors and buttons with this as 'master' only work then.
    /// </summary>
    sealed class MultisourceHandler : EntityHandler
    {
        public override IReadOnlyList<IoPort> Inputs { get; } = [new("Use", "void", "From a registered source: flips that source's bit; fires OnTrigger when all are set.", ["OnTrigger"])];
        public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnTrigger", "void", "Every source is on.")];
        public override EntityLogic CreateLogic(SimEntity entity) => new MultisourceLogic();
        public override SceneEntity Convert(HandlerContext context) => context.WithFeature("master", "globalstate", "spawnflags");
    }

    public sealed class MultisourceLogic : EntityLogic
    {
        readonly Dictionary<SimEntity, bool> sources = [];

        protected override void Activate()
        {
            foreach (var e in World.Entities)
                if (!e.Removed && Self.Name is { } n && string.Equals(e.Get("target"), n, StringComparison.OrdinalIgnoreCase)) sources[e] = false;
        }

        public bool Triggered => sources.Count > 0 && sources.Values.All(v => v) &&
                                 (Key("globalstate") is not { Length: > 0 } g || World.Globals.GetValueOrDefault(g));

        protected override void Use(SimEntity? activator, SimEntity? caller)
        {
            if (caller is null || !sources.ContainsKey(caller)) { Effect("warning", $"used by non-member {caller}"); return; }
            sources[caller] = !sources[caller];
            if (Triggered) Fire("OnTrigger", activator);
        }
    }

    /// <summary>
    /// CFuncTrain (trains.cpp): the HL1-style train riding path_corner/path_track nodes. Declared so the I/O compiler can wire it; its
    /// motion isn't simulated (HL2 places 6, in 2 maps).
    /// </summary>
    sealed class FuncTrainHandler : EntityHandler
    {
        public override EntityLogic CreateLogic(SimEntity entity) => new FuncTrainLogic();
        public override IReadOnlyList<IoPort> Inputs { get; } =
        [
            new("Toggle", "void", "Starts or stops the train."),
            new("Start", "void", "Starts moving toward the next node."),
            new("Stop", "void", "Stops at the current position."),
        ];
        public override SceneEntity Convert(HandlerContext context) => context.WithFeature("legacy_train", "target", "speed", "dmg", "noise1", "noise2", "spawnflags");
    }
}
