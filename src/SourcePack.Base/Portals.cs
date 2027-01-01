using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// Black Mesa's env_xen_portal: a flash of green that leaves somebody behind, or only a flash. Its code is closed; that it takes one and a half seconds is from a map that lights a lamp for as long as
/// its portal (bm_c1a1a). StartPortal always works. Enable starts one right away and then one every 'SpawnFrequency' seconds, as with npc_maker, which it has its keys from.
/// </summary>
public sealed class XenPortalLogic : EntityLogic, ISoundLogic
{
    const double Lasts = 1.5;
    int left;
    bool open, told;
    public bool Enabled { get; private set; }
    public IEnumerable<string?> Sounds => [Key("sound")];

    string Look => EngineEffects.Name(Self)!;

    protected override void Spawn()
    {
        Enabled = !Bool("StartDisabled");
        left = Key("MaxNPCCount") is null ? 1 : Int("MaxNPCCount");
        if (Enabled) Think(0.1, Turn, "portal");
    }

    void Turn()
    {
        Start();
        if (Enabled && left > 0) Think(Math.Max(Lasts + 0.1, Float("SpawnFrequency", 5)), Turn, "portal");
    }

    void Start()
    {
        if (open) return;
        open = true;
        Effect("portal.start");
        World.Particles.Enqueue(new(Self, Look, true));
        Play("portal", Key("sound"));
        Fire("OnStartPortal", Self);
        Think(Lasts, Finish, "finish");
    }

    void Finish()
    {
        open = false;
        World.Particles.Enqueue(new(Self, Look, false));
        World.Particles.Enqueue(new(Self, EngineEffects.PortalBurst, true));
        Arrive();
        Effect("portal.finish");
        Fire("OnFinishPortal", Self);
    }

    void Arrive()
    {
        if (left <= 0 || NpcTemplateMakerLogic.PatternOf(World, Self) is not { } pattern) return;
        if (NpcTemplateMakerLogic.Make(World, pattern, Self.Vector("origin"), Self.Vector("angles").Y) is not { } child)
        {
            if (!told) Effect("warning", $"'{pattern.TargetName ?? pattern.ClassName}' is still there; one at a time");
            told = true;
            return;
        }
        left--;
        Fire("OnSpawnNPC", child);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startportal" or "spawn": Start(); return true;
            case "enable": Enabled = true; Think(0, Turn, "portal"); return true;
            case "disable": Enabled = false; CancelThink("portal"); return true;
            case "toggle": if (Enabled) { Enabled = false; CancelThink("portal"); } else { Enabled = true; Think(0, Turn, "portal"); } return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["open"] = open.ToString() };
}

/// <summary>infra_music ('sound') and Black Mesa's music_track ('track_script_sound'): heard everywhere, one piece at a time each.</summary>
public sealed class MusicLogic : EntityLogic, ISoundLogic
{
    const string Channel = "music";
    string? Piece => Key("sound") ?? Key("track_script_sound");
    public bool Playing { get; private set; }
    public IEnumerable<string?> Sounds => [Piece];

    void Start(float fade)
    {
        Playing = true;
        Effect("sound.play", Piece ?? "");
        Play(Channel, Piece, level: 0, fade: fade);
    }

    void Stop(float fade)
    {
        if (!Playing) return;
        Playing = false;
        Effect("sound.stop", Piece ?? "");
        StopSound(Channel, fade);
    }

    protected override bool Input(string input, InputData d)
    {
        const float Fade = 3; // where a map doesn't say
        switch (input.ToLowerInvariant())
        {
            case "start" or "play": Start(0); return true;
            case "stop": Stop(0); return true;
            case "fadein": Start(d.Value.AsFloat); return true;
            case "fadeout" or "fade": Stop(d.Value.AsFloat is > 0 and var s ? s : Fade); return true;
        }
        return false;
    }

    protected override void OnRemove() => Stop(0);
    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["playing"] = Playing.ToString() };
}

/// <summary>INFRA's filter_activator_model: only what has this model, such as the fuse that a fuse box takes.</summary>
public sealed class ModelFilterLogic : FilterLogic
{
    static string Same(string? path) => (path ?? "").Trim().Replace('\\', '/').ToLowerInvariant();
    protected override bool Matches(SimEntity e) => Same(Key("model")) is { Length: > 0 } wanted && Same(e.Get("model")) == wanted;
}
