using System.Numerics;
using SourceEntities;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourcePack.Portal2;

/// <summary>
/// point_energy_ball_launcher: sends out high energy pellets, a new one some time after the last is gone. Portal's code isn't in the SDK; this goes by the spawner it comes from
/// (CFuncCombineBallSpawner, prop_combine_ball.cpp) and by the maps.
/// </summary>
public sealed class PelletLauncherLogic : EntityLogic
{
    const int StartsOff = 0x1000;
    const double First = 0.5;
    Entity? pattern;
    SimEntity? last;
    bool off;

    protected override void Spawn() => off = Flag(StartsOff);

    protected override void Activate()
    {
        if (Self.Source is not { } s || World.Find(Pellets.Name(s.Index)) is not { } there) return;
        pattern = there.Source;
        World.Remove(there);
        if (!off) Think(First, Next, "ball");
    }

    bool Flying => last is { Removed: false };

    /// <summary>With a ballcount of 0 only the map asks for them.</summary>
    void Next()
    {
        if (!off && !Flying && Int("ballcount") > 0) Launch();
    }

    void Launch()
    {
        if (pattern is null) return;
        if (Flying) World.Remove(last!); // there's one to be seen for each launcher
        last = World.Create(pattern.KeyValues, pattern);
        if (last.Logic is PelletLogic ball) ball.From = this;
        Effect("launch");
        Fire("OnPostSpawnBall", last);
    }

    /// <summary>The host says so when its ball is gone, whatever took it.</summary>
    public void Lost()
    {
        if (!off && Float("ballrespawntime") is >= 0 and var wait) Think(wait, Next, "ball");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable":
                if (off) { off = false; Think(0, Next, "ball"); }
                return true;
            case "disable": off = true; CancelThink("ball"); return true;
            case "launchball": Launch(); return true;
            default: return false;
        }
    }
}

/// <summary>prop_energy_ball: flies straight on and bounces off walls until its time is up. The host moves it. It hurts nobody here.</summary>
public sealed class PelletLogic : EntityLogic, IPlacedLogic, ISoundLogic
{
    public const string Loop = "loop";
    public const float Radius = 12;
    public PelletLauncherLogic? From { get; set; }
    public Vector3 Position { get; private set; }
    public Vector3 Way { get; private set; }
    public Vector3 Angles => Vector3.Zero;
    public bool Moved { get; private set; }
    public bool Visible => Moved;
    /// <summary>Seconds it has left; null = for ever.</summary>
    public double? Left { get; private set; }

    public IEnumerable<string?> Sounds => ["EnergyBall.Launch", "EnergyBall.Impact", "EnergyBall.Explosion", "EnergyBall.AmbientLoop"];

    public void Launch(Vector3 at, Vector3 ahead)
    {
        var least = From?.Self.Float("minspeed") ?? 0;
        var most = Math.Max(least, From?.Self.Float("maxspeed") ?? 0);
        var speed = least + (most - least) * (float)World.Random.NextDouble();
        (Position, Way, Moved) = (at, Vector3.Normalize(ahead) * (speed > 0 ? speed : 200), true);
        Left = From?.Self.Float("BallLifetime", 12) is > 0 and var life ? life : null;
        Play("launch", "EnergyBall.Launch");
        Play(Loop, "EnergyBall.AmbientLoop");
    }

    public void Fly(Vector3 at, Vector3 way) => (Position, Way) = (at, way);
    public void Bounced() => Play("impact", "EnergyBall.Impact");

    /// <summary>A portal gives it some time again, or far walls couldn't be reached.</summary>
    public void WentThrough() { if (Left is { } left) Left = Math.Max(left, From?.Self.Float("MinLifeAfterPortal") ?? 0); }

    /// <summary>False = its time is up, and it's gone.</summary>
    public bool Ages(double seconds)
    {
        if (Left is null || (Left -= seconds) > 0) return true;
        Explode();
        return false;
    }

    void Explode()
    {
        Play("explosion", "EnergyBall.Explosion");
        Effect("explode");
        Remove();
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Explode", StringComparison.OrdinalIgnoreCase)) return false;
        Explode();
        return true;
    }
}

/// <summary>filter_combineball_type: 3 is a ball that came out of a launcher (CPropCombineBall's states); there are no others here.</summary>
public sealed class PelletFilterLogic : FilterLogic
{
    const int Launched = 3;
    protected override bool Matches(SimEntity e) => e.Logic is PelletLogic && Int("balltype") == Launched;
}
