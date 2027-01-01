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
        registrar.Handle("npc_security_camera", new PlainHandler<SecurityCameraLogic>([new("Enable", "void"), new("Disable", "void"), new("Toggle", "void"), new("Ragdoll", "void")], []));
    }
}

/// <summary>
/// prop_portal: one end of a pair. The other is an open one of the other colour in the same linkage group; the host finds the pairs, shows what is behind them and takes people and things through.
/// </summary>
public sealed class PortalLogic : EntityLogic
{
    public bool Open { get; private set; }
    public int Group { get; private set; }
    public float HalfWidth { get; private set; } = 32;
    public float HalfHeight { get; private set; } = 54;
    /// <summary>Put elsewhere by the map (NewLocation): place and angles.</summary>
    public (System.Numerics.Vector3 At, System.Numerics.Vector3 Angles)? Placed { get; private set; }
    /// <summary>The orange one.</summary>
    public bool Second => Int("PortalTwo") != 0;

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["open"] = Open ? "1" : "0" };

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

/// <summary>npc_security_camera: hangs on the wall. It doesn't follow people with its eye yet, nor fall down when a portal opens behind it.</summary>
public sealed class SecurityCameraLogic : EntityLogic
{
    protected override bool Input(string input, InputData d) => input.ToLowerInvariant() is "enable" or "disable" or "toggle" or "ragdoll";
}
