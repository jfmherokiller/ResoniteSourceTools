using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>CBaseAnimating::Ignite with CEntityFlame: flames on a prop or a person for a time. They hurt nobody and set nothing else on fire.</summary>
public static class Burning
{
    public const string Flames = "env_fire_small_smoke", ThingSound = "General.BurningObject", PersonSound = "General.BurningFlesh";
    const double Lifetime = 30;

    /// <summary>Whether a map ever sends such an input.</summary>
    public static bool Is(string input) => input.ToLowerInvariant() is "ignite" or "ignitelifetime" or "ignitenumhitboxfires" or "ignitehitboxfirescale";

    /// <summary>The inputs every model has for it. False = it was another one.</summary>
    public static bool Takes(LogicWorld world, SimEntity who, string input, InputData d, bool person)
    {
        if (!Is(input)) return false;
        if (who.Removed) return true;
        var seconds = input.Equals("IgniteLifetime", StringComparison.OrdinalIgnoreCase) && d.Value.AsFloat is > 0 and var given ? given : Lifetime;
        world.Particles.Enqueue(new(who, Flames, true));
        world.Sounds.Enqueue(new(who, "flames", SoundAction.Play, person ? PersonSound : ThingSound));
        world.Effect(who, "ignite", FormattableString.Invariant($"{seconds:0.#} s"));
        world.FireOutput(who, "OnIgnite", IoValue.Void, who);
        world.Schedule(who, seconds, "burns", () =>
        {
            world.Particles.Enqueue(new(who, Flames, false));
            world.Sounds.Enqueue(new(who, "flames", SoundAction.Stop));
        });
        return true;
    }
}

/// <summary>CFlare (weapon_flaregun.cpp): a red light that glows and smokes until it is burnt out.</summary>
public sealed class FlareLogic : EntityLogic, ISoundLogic
{
    const int Infinite = 4, StartOff = 8;
    const string Burn = "Weapon_FlareGun.Burn";
    public IEnumerable<string?> Sounds => [Burn];
    public bool On { get; private set; }

    protected override void Activate() { if (!Flag(StartOff)) Start(Flag(Infinite) ? 0 : 30); }

    void Start(float seconds)
    {
        if (EngineEffects.Name(Self) is not { } effect) return;
        if (!On) { World.Particles.Enqueue(new(Self, effect, true)); Play("burn", Burn, 0.8f); }
        On = true;
        Effect("flare", "burns");
        if (seconds > 0) Think(seconds, GoOut, "flare"); else CancelThink("flare");
    }

    void GoOut()
    {
        if (!On) return;
        On = false;
        if (EngineEffects.Name(Self) is { } effect) World.Particles.Enqueue(new(Self, effect, false));
        StopSound("burn");
        Effect("flare", "is out");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "start": Start(d.Value.AsFloat); return true;
            case "die": Think(Math.Max(0, d.Value.AsFloat), GoOut, "flare"); return true;
            case "launch": Start(8); return true; // it would fly off; nobody has a flare gun here
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = On.ToString() };
}
