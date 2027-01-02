using SourceEntities;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Portal2;

/// <summary>Portal's own entity classes (portal.fgd). Its code isn't in the SDK: behaviour comes from the FGD and the maps' I/O.</summary>
public sealed class PortalPack : IGamePack
{
    public string Id => "portal";
    public string Name => "Portal";
    public IReadOnlyList<string> DependsOn => ["hl2"];
    public GameDetection Detection => new([400], ["PORTAL"], ["portal"]);

    public void Register(PackRegistrar registrar) => Shared(registrar);

    /// <summary>What both games have.</summary>
    internal static void Shared(PackRegistrar registrar)
    {
        registrar.Handle("prop_portal", new PlainHandler<PortalLogic>([new("SetActivatedState", "integer"), new("Fizzle", "void"), new("NewLocation", "string"), new("Resize", "string"), new("SetLinkageGroupId", "integer")],
            ["OnPlacedSuccessfully", "OnEntityTeleportFromMe", "OnPlayerTeleportFromMe", "OnEntityTeleportToMe", "OnPlayerTeleportToMe"]));
        registrar.Handle("trigger_portal_cleanser", new PlainHandler<FizzlerLogic>([.. new[] { "Enable", "Disable", "Toggle", "TouchTest", "StartTouch", "EndTouch", "FizzleTouchingPortals" }.Select(i => new IoPort(i, "void"))],
            ["OnStartTouch", "OnStartTouchAll", "OnEndTouch", "OnEndTouchAll", "OnTouching", "OnNotTouching", "OnDissolve", "OnDissolveBox", "OnFizzle"]));
        registrar.Handle("weapon_portalgun", new PlainHandler<PortalGunLogic>([new("ChargePortal1", "void"), new("ChargePortal2", "void"), new("FirePortal1", "void"), new("FirePortal2", "void")], ["OnPlayerPickup", "OnFiredPortal1", "OnFiredPortal2"]));
        registrar.Handle("func_noportal_volume", new PlainHandler<NoPortalLogic>([new("Activate", "void"), new("Deactivate", "void"), new("Toggle", "void")], []));
        registrar.Handle("func_portal_detector", new PlainHandler<PortalDetectorLogic>([new("Enable", "void"), new("Disable", "void"), new("Toggle", "void")],
            ["OnStartTouchPortal", "OnStartTouchPortal1", "OnStartTouchPortal2", "OnStartTouchLinkedPortal", "OnStartTouchBothLinkedPortals", "OnEndTouchPortal", "OnEndTouchLinkedPortal", "OnEndTouchBothLinkedPortals"]));
        registrar.Handle("point_energy_ball_launcher", new PlainHandler<PelletLauncherLogic>([new("Enable", "void"), new("Disable", "void"), new("LaunchBall", "void")], ["OnPostSpawnBall"]));
        registrar.Handle(Pellets.ClassName, new PlainHandler<PelletLogic>([new("Explode", "void")], []));
        registrar.Handle("filter_combineball_type", new PlainHandler<PelletFilterLogic>([new("TestActivator", "void")], ["OnPass", "OnFail"]));
        registrar.Handle("npc_security_camera", new PlainHandler<SecurityCameraLogic>([new("Enable", "void"), new("Disable", "void"), new("Toggle", "void"), new("Ragdoll", "void")], []));
    }
}

/// <summary>
/// prop_portal: one end of a pair. The other is an open one of the other colour in the same linkage group; the host finds the pairs, shows what is behind them and takes people and things through.
/// </summary>
public sealed class PortalLogic : EntityLogic, ISoundLogic
{
    public bool Open { get; private set; }
    public int Group { get; private set; }
    public float HalfWidth { get; private set; } = 32;
    public float HalfHeight { get; private set; } = 54;
    /// <summary>Put elsewhere by the map (NewLocation): place and angles.</summary>
    public (System.Numerics.Vector3 At, System.Numerics.Vector3 Angles)? Placed { get; private set; }
    /// <summary>The orange one.</summary>
    public bool Second => Int("PortalTwo") != 0;

    string Opens => Second ? "Portal.open_red" : "Portal.open_blue";
    string Closes => Second ? "Portal.close_red" : "Portal.close_blue";
    /// <summary>Where a gun can make them; the map has ambient_generics for its own.</summary>
    public IEnumerable<string?> Sounds => World.Entities.Any(e => e.ClassName.Equals("weapon_portalgun", StringComparison.OrdinalIgnoreCase)) ? [Opens, Closes] : [];

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["open"] = Open ? "1" : "0" };

    public void Place(System.Numerics.Vector3 at, System.Numerics.Vector3 angles, SimEntity? by)
    {
        (Placed, Open) = ((at, angles), true);
        Play("portal", Opens, level: 0);
        Fire("OnPlacedSuccessfully", by);
    }

    public void Close()
    {
        if (!Open) return;
        Open = false;
        Play("portal", Closes, level: 0);
    }

    protected override void Spawn()
    {
        Open = Int("Activated") != 0;
        Group = Int("LinkageGroupID");
        if (Float("HalfWidth") is > 0 and var w) HalfWidth = w;
        if (Float("HalfHeight") is > 0 and var h) HalfHeight = h;
    }

    public void Took(SimEntity who, bool player, PortalLogic to)
    {
        Fire(player ? "OnPlayerTeleportFromMe" : "OnEntityTeleportFromMe", who);
        to.Fire(player ? "OnPlayerTeleportToMe" : "OnEntityTeleportToMe", who);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setactivatedstate": Open = d.Value.AsInt != 0; return true;
            case "fizzle": Open = false; return true;
            case "setlinkagegroupid": Group = d.Value.AsInt; return true;
            case "newlocation":
                if (Numbers(d.Value.Text) is not [var x, var y, var z, var pitch, var yaw, var roll]) return true;
                Placed = (new(x, y, z), new(pitch, yaw, roll));
                Open = true;
                Fire("OnPlacedSuccessfully", d.Activator);
                return true;
            case "resize": if (Numbers(d.Value.Text) is [> 0 and var w, > 0 and var h]) (HalfWidth, HalfHeight) = (w, h); return true;
            default: return false;
        }
    }

    static float[] Numbers(string s) => [.. s.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(x => float.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0)];
}

/// <summary>
/// weapon_portalgun: taken by walking up to it. Until then the map can have it shoot by itself, as on its pedestal in testchmb_a_01. Where a shot ends and whether a portal fits there is up to the host.
/// </summary>
public sealed class PortalGunLogic : EntityLogic, ISoundLogic
{
    public const int Blue = 1, Orange = 2;
    const float Reach = 56, Above = 72 + 24, Below = 40; // it stands on pedestals that keep people away
    const double Step = 0.1;

    public int Colours => (Int("CanFirePortal1", 1) != 0 ? Blue : 0) | (Int("CanFirePortal2", 1) != 0 ? Orange : 0);
    public SimEntity? Taken { get; private set; }
    /// <summary>Shots the map asks for: true = orange.</summary>
    public Queue<bool> Shots { get; } = [];
    public IEnumerable<string?> Sounds => ["Weapon_Portalgun.fire_blue", "Weapon_Portalgun.fire_red", "Portal.fizzle_invalid_surface", "Weapon_Portalgun.powerup"];

    protected override void Activate() => Think(Step, Look, "touch");

    void Look()
    {
        var at = World.Options.Place?.Invoke(Self) ?? Self.Vector("origin");
        foreach (var (who, feet, _, _) in World.Watchers)
        {
            var d = at - feet;
            if (new System.Numerics.Vector2(d.X, d.Y).Length() > Reach || d.Z > Above || d.Z < -Below) continue;
            Taken = who;
            Effect("item", "taken");
            Play("gun", "Weapon_Portalgun.powerup", level: 0);
            Fire("OnPlayerPickup", who);
            Remove();
            return;
        }
        Think(Step, Look, "touch");
    }

    public void Fired(bool second) { Play("gun", second ? "Weapon_Portalgun.fire_red" : "Weapon_Portalgun.fire_blue", level: 0); Fire(second ? "OnFiredPortal2" : "OnFiredPortal1", Self); }
    public void Missed() => Play("miss", "Portal.fizzle_invalid_surface", level: 0);

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "chargeportal1" or "chargeportal2": return true;
            case "fireportal1": Shots.Enqueue(false); return true;
            case "fireportal2": Shots.Enqueue(true); return true;
            default: return false;
        }
    }
}

/// <summary>func_noportal_volume: no portal fits where it is.</summary>
public sealed class NoPortalLogic : EntityLogic
{
    public bool Active { get; private set; }
    protected override void Spawn() => Active = Int("StartActive", 1) != 0;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "activate": Active = true; return true;
            case "deactivate": Active = false; return true;
            case "toggle": Active = !Active; return true;
            default: return false;
        }
    }
}

/// <summary>func_portal_detector: tells when a portal is made where it is, and when that leads somewhere.</summary>
public sealed class PortalDetectorLogic : EntityLogic
{
    bool off;
    int portals, linked;

    protected override void Spawn() => off = Bool("StartDisabled");

    /// <summary>The open portals it touches: orange or not, and whether they lead somewhere.</summary>
    public void See(IReadOnlyCollection<(bool Second, bool Linked)> now)
    {
        if (off) now = [];
        int Bits(bool linkedOnly) => now.Where(p => p.Linked || !linkedOnly).Aggregate(0, (b, p) => b | (p.Second ? 2 : 1));
        var (were, led) = (portals, linked);
        (portals, linked) = (Bits(false), Bits(true));
        if (portals == were && linked == led) return;
        if ((portals & ~were) != 0) Fire("OnStartTouchPortal", Self);
        if ((portals & ~were & 1) != 0) Fire("OnStartTouchPortal1", Self);
        if ((portals & ~were & 2) != 0) Fire("OnStartTouchPortal2", Self);
        if ((linked & ~led) != 0) Fire("OnStartTouchLinkedPortal", Self);
        if (linked == 3 && led != 3) Fire("OnStartTouchBothLinkedPortals", Self);
        if (led == 3 && linked != 3) Fire("OnEndTouchBothLinkedPortals", Self);
        if (led != 0 && linked == 0) Fire("OnEndTouchLinkedPortal", Self);
        if (were != 0 && portals == 0) Fire("OnEndTouchPortal", Self);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": off = false; return true;
            case "disable": off = true; return true;
            case "toggle": off = !off; return true;
            default: return false;
        }
    }
}

/// <summary>npc_security_camera: hangs on the wall. It doesn't follow people with its eye yet, nor fall down when a portal opens behind it.</summary>
public sealed class SecurityCameraLogic : EntityLogic
{
    protected override bool Input(string input, InputData d) => input.ToLowerInvariant() is "enable" or "disable" or "toggle" or "ragdoll";
}
