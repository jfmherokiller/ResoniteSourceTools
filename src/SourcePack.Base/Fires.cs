using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CFire (fire.cpp): burns until its fuel ("health") is gone, or for ever, and heats up others close by until they catch fire too. It grows in the game; here it is
/// there at once, since particles can't be scaled while they run. It hurts nobody.
/// </summary>
public sealed class FireLogic : EntityLogic
{
    const int Infinite = 1, Smokeless = 2, StartOn = 4, StartFull = 8, DiesForGood = 128;
    const float Beat = 0.1f, MostHeat = 64, FullHeight = 256, Absorbs = 3;

    bool enabled = true;
    float heat, resists, fuel;
    FireLogic[] near = [];

    public bool Burning { get; private set; }

    /// <summary>c_fire_smoke.cpp picks one of four by height; null for "plasma", which no map here has.</summary>
    public static string? EffectOf(Func<string, float> key)
    {
        if (key("firetype") != 0) return null;
        var size = (int)MathF.Floor((key("firesize") is > 0 and var s ? s : 64) / 36) switch { <= 0 => "tiny", 1 => "small", 2 => "medium", _ => "large" };
        return $"env_fire_{size}{(((int)key("spawnflags") & Smokeless) != 0 ? "" : "_smoke")}";
    }

    float Size => Float("firesize", 64) is > 0 and var s ? s : 64;
    float Most => MostHeat * Size / FullHeight;
    Vector3 At => Self.Vector("origin");

    protected override void Spawn()
    {
        enabled = !Bool("StartDisabled");
        resists = Float("ignitionpoint", 32) * 0.05f;
    }

    protected override void Activate()
    {
        near = [.. World.Entities.Select(e => e.Logic).OfType<FireLogic>().Where(f => f != this && Vector3.Distance(f.At, At) < Size + 32)];
        if (enabled && Flag(StartOn)) Ignite();
    }

    void Ignite()
    {
        if (Burning || EffectOf(k => Float(k)) is not { } effect) return;
        Burning = true;
        heat = Flag(StartFull) ? Most : 0.01f;
        fuel = Flag(Infinite) ? 0 : Float("health", 30);
        World.Particles.Enqueue(new(Self, effect, true));
        Effect("fire.starts", effect);
        Fire("OnIgnited", Self);
        if (fuel > 0) Think(fuel, () => GoOutIn(1), "fuel");
        if (near.Length > 0) Think(Beat, Burn, "burn");
    }

    void Burn()
    {
        var attack = Float("fireattack", 4);
        heat = MathF.Min(Most, heat + (attack > 0 ? Most / attack * Beat : Most));
        // GetFireDimensions, against the small box a fire that is out has.
        var reach = MathF.Max(16, heat / Most * Size * 0.5f);
        var there = near.Where(f => !f.Self.Removed && MathF.Abs(f.At.X - At.X) < reach + 8 && MathF.Abs(f.At.Y - At.Y) < reach + 8 && f.At.Z > At.Z - 8 && f.At.Z < At.Z + MathF.Max(8, Size * heat / Most)).ToList();
        foreach (var f in there.Where(f => !f.Burning)) f.Warm(heat / MostHeat * heat * Beat / there.Count);
        if (near.Any(f => !f.Burning && !f.Self.Removed)) Think(Beat, Burn, "burn");
    }

    void Warm(float by)
    {
        if (!enabled) return;
        if (resists > 0)
        {
            if (by * Absorbs <= resists) { resists -= by * Absorbs; return; }
            resists = 0;
        }
        Ignite();
    }

    void GoOutIn(double seconds) => Think(Math.Max(0, seconds), GoOut, "out");

    void GoOut()
    {
        foreach (var thought in new[] { "fuel", "burn", "out" }) CancelThink(thought);
        if (!Burning) return;
        (Burning, heat) = (false, 0);
        World.Particles.Enqueue(new(Self, EffectOf(k => Float(k))!, false));
        Effect("fire.ends");
        Fire("OnExtinguished", Self);
        if (Flag(DiesForGood)) Remove();
        // Neighbours that still burn may light it again.
        else foreach (var f in near.Where(f => f.Burning)) f.Think(Beat, f.Burn, "burn");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startfire": if (enabled) Ignite(); return true;
            case "enable": enabled = true; return true;
            case "disable": enabled = false; GoOut(); return true;
            case "extinguish" or "extinguishtemporary": if (Burning) GoOutIn(d.Value.AsFloat); return true;
        }
        return false;
    }
}

public partial class EnvFireHandler { public override EntityLogic CreateLogic(SimEntity entity) => new FireLogic(); }
