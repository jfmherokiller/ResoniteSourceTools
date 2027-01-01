using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CNewRecharge and CNewWallHealth (func_recharge.cpp, item_healthcharger): chargers on a wall that give a little for as long as they are held, until they are empty. Nobody has health or a battery
/// here, but maps wait for what they say. One for suits wants a suit: where the map has one lying about, somebody must have taken it.
/// </summary>
public sealed class ChargerLogic : EntityLogic, IHeldLogic, ISoundLogic
{
    const int Citadel = 0x2000, Kleiner = 0x4000;
    const double Beat = 0.1, ShortPress = 3;

    bool Suit => Self.ClassName.Equals("item_suitcharger", StringComparison.OrdinalIgnoreCase);
    string Voice => Suit ? "SuitRecharge" : "WallHealth";
    string Loop => Suit ? "SuitRecharge.ChargingLoop" : "WallHealth.LoopingContinueCharge";
    public IEnumerable<string?> Sounds => [$"{Voice}.Start", $"{Voice}.Deny", Loop];

    int most;
    public int Left { get; private set; }
    public bool CanHold => true;
    public bool HostHolds { get; set; }
    public double? HeldSince { get; private set; }

    protected override void Spawn() => Left = most = !Suit ? 50 : Flag(Kleiner) ? 25 : Flag(Citadel) ? 500 : 75;

    bool HasSuit => !Suit || !World.Entities.Any(e => !e.Removed && e.ClassName.Equals("item_suit", StringComparison.OrdinalIgnoreCase));

    /// <summary>Why it gives nothing now; null = it does.</summary>
    public string? Refuses => Left <= 0 ? "it's empty" : !HasSuit ? "nobody has taken the suit yet" : null;

    protected override void Use(SimEntity? by, SimEntity? caller)
    {
        if (HeldSince is not null) return;
        if (Refuses is not null) { Play("charge", $"{Voice}.Deny"); return; }
        HeldSince = Now;
        Play("start", $"{Voice}.Start");
        Play("charge", Loop);
        Fire("OnPlayerUse", by);
        Think(Beat, () => Give(by), "give");
        if (!HostHolds) Think(ShortPress, LetGo, "press");
    }

    void Give(SimEntity? by)
    {
        var before = Left;
        Left = Math.Max(0, Left - (Flag(Citadel) && Suit ? 10 : 1));
        if (Left <= most / 2 && before > most / 2) Fire("OnHalfEmpty", Self);
        Fire(Suit ? "OutRemainingCharge" : "OutRemainingHealth", by, IoValue.Float((double)Left / most));
        if (Left > 0) { Think(Beat, () => Give(by), "give"); return; }
        Fire("OnEmpty", Self);
        LetGo();
        Play("charge", $"{Voice}.Deny");
    }

    public void LetGo()
    {
        if (HeldSince is null) return;
        HeldSince = null;
        CancelThink("give");
        CancelThink("press");
        StopSound("charge");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "recharge": if (Left != most) { Left = most; Fire("OnFull", Self); } return true;
            case "setcharge": Left = most = Math.Max(0, d.Value.AsInt); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["left"] = Left.ToString() };
}

/// <summary>CTesla: arcs from a point to what is around it, every now and then. The host draws one bundle for each count of <see cref="Bundles"/>.</summary>
public sealed class TeslaLogic : EntityLogic, ISoundLogic
{
    bool on;
    public int Bundles { get; private set; }
    public IEnumerable<string?> Sounds => [Key("m_SoundName")];
    public float Radius => Float("m_flRadius", 200);
    public Vector3 Color => Words.Color(Key("m_Color"), Vector3.One);
    public SimEntity From => Key("m_SourceEntityName") is { Length: > 0 } n && World.Find(n) is { } e ? e : Self;
    public int Arcs => (int)Between("beamcount", 6, 6);
    public float Width => Between("thick", 5, 5);
    public float Life => Math.Max(0.05f, Between("lifetime", 0.3f, 0.55f));

    float Between(string key, float least, float most) => float.Lerp(Float(key + "_min", least), Float(key + "_max", most), (float)World.Random.NextDouble());

    protected override void Activate() { on = Bool("m_bOn"); if (on) Next(); }
    void Next() => Think(Math.Max(0.05, Between("interval", 0.5f, 0.5f)), () => { Spark(); Next(); }, "arc");
    void Spark() { Bundles++; Play("arc", Key("m_SoundName")); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": on = true; Next(); return true;
            case "turnoff": on = false; CancelThink("arc"); return true;
            case "dospark": Spark(); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = on.ToString() };
}

/// <summary>CEnvScreenOverlay: pictures over everybody's view, one after the other; a time of -1 means until it is told.</summary>
public sealed class ScreenOverlayLogic : EntityLogic
{
    const int Most = 10;
    bool on;

    /// <summary>The materials it may show.</summary>
    public static IEnumerable<string> Pictures(Func<string, string?> key) => Enumerable.Range(1, Most).Select(i => key($"OverlayName{i}")).OfType<string>().Where(n => n.Trim().Length > 0);

    void Show(int i)
    {
        if (Key($"OverlayName{i}") is not { Length: > 0 } name || name.Trim().Length == 0) { Stop(); return; }
        World.Screen.Enqueue(new PictureRequest(null, name));
        CancelThink("next");
        if (Float($"OverlayTime{i}", 1) is >= 0 and var time) Think(Math.Max(0.05, time), () => { if (i < Most) Show(i + 1); else Stop(); }, "next");
    }

    void Stop()
    {
        CancelThink("next");
        if (!on) return;
        on = false;
        World.Screen.Enqueue(new PictureRequest(null, null));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startoverlays":
                foreach (var e in World.Entities) if (e.Logic is ScreenOverlayLogic other && other != this) { other.on = false; other.CancelThink("next"); }
                on = true;
                Show(1);
                return true;
            case "stopoverlays": Stop(); return true;
            case "switchoverlay": if (on) Show(Math.Clamp(d.Value.AsInt, 1, Most)); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = on.ToString() };
}

/// <summary>CPointPlayerMoveConstraint: while it is on, whoever was nearest then shouldn't go farther than 'radius'. Nobody is held back here; it only tells when they have gone too far.</summary>
public sealed class MoveConstraintLogic : EntityLogic
{
    SimEntity? who;

    void Watch()
    {
        var at = Self.Vector("origin");
        if (World.Watchers.FirstOrDefault(w => ReferenceEquals(w.Who, who)) is not { Who: not null } now) { who = null; return; }
        if (Vector3.Distance(now.Feet, at) > Float("radius", 256) + Float("width", 75)) { who = null; Fire("OnConstraintBroken", now.Who); return; }
        Think(0.1, Watch, "watch");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon":
                who = d.Activator is { ClassName: "player" } p ? p : World.Watchers.OrderBy(w => Vector3.Distance(w.Feet, Self.Vector("origin"))).FirstOrDefault().Who;
                if (who is not null) Think(0.1, Watch, "watch");
                return true;
            case "turnoff": who = null; CancelThink("watch"); return true;
        }
        return false;
    }
}

public partial class PointTeslaHandler { public override EntityLogic CreateLogic(SimEntity entity) => new TeslaLogic(); }
public partial class EnvScreenoverlayHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ScreenOverlayLogic(); }
public partial class PointPlayermoveconstraintHandler { public override EntityLogic CreateLogic(SimEntity entity) => new MoveConstraintLogic(); }
public partial class FuncSmokevolumeHandler { public override EntityLogic CreateLogic(SimEntity entity) => new VolumeEffectLogic(); }
/// <summary>Trails of light that a text file of the game describes.</summary>
public partial class EnvEffectscriptHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }
