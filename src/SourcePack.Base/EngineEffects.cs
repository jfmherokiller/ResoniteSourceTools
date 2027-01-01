using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// Effects the engine draws from code instead of a particle file. Their "effect name" is the class with its numbers ("env_spark 2 1"), so whoever prepares effects
/// can read off what to make, and equal ones are made once.
/// </summary>
public static class EngineEffects
{
    /// <summary>What is left when a portal closes.</summary>
    public const string PortalBurst = "xen_portal_burst";

    /// <summary>The effect of an entity; null = the class has none.</summary>
    public static string? Name(string className, Func<string, string?> key)
    {
        float Of(string name, float otherwise) => float.TryParse(key(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;
        static string Join(string name, params ReadOnlySpan<float> numbers)
        {
            foreach (var n in numbers) name += FormattableString.Invariant($" {n:0.###}");
            return name;
        }
        var flags = (int)Of("spawnflags", 0);
        switch (className.ToLowerInvariant())
        {
            case "env_spark": return Join("env_spark", Math.Clamp(Of("Magnitude", 1), 1, 8), Math.Clamp(Of("TrailLength", 1), 0, 8), flags & 128, flags & 512);
            case "env_steam" or "env_steamjet":
                var c = (key("rendercolor") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 255).Concat([255f, 255f, 255f]).Take(3).ToArray();
                return Join("env_steam", Of("SpreadSpeed", 15), Of("Speed", 120), Of("StartSize", 10), Of("EndSize", 25), Of("Rate", 26), Of("JetLength", 80), Of("rollspeed", 8), c[0], c[1], c[2], Of("renderamt", 255), Of("type", 0),
                    className.EndsWith("jet", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            case "env_smokestack":
                var s = Words.Color(key("rendercolor"), System.Numerics.Vector3.Zero) * 255;
                return Join("env_smokestack", Of("BaseSpread", 20), Of("SpreadSpeed", 15), Of("Speed", 30), Of("StartSize", 10), Of("EndSize", 15), Of("Rate", 80), Of("JetLength", 180), Of("twist", 0), Of("roll", 0), s.X, s.Y, s.Z, Of("renderamt", 255))
                    + " " + (key("SmokeMaterial") is { Length: > 0 } m ? m : "particle/SmokeStack.vmt").Trim().Replace(' ', '_').ToLowerInvariant();
            case "env_explosion":
                // CEnvExplosion::Spawn: the fireball's scale.
                var scale = Math.Clamp((Of("iMagnitude", 100) - 50) * 0.6f, (flags & 256) != 0 ? 1 : 10, (flags & 512) != 0 ? 200 : 50);
                return Join("env_explosion", scale, flags & (4 | 128 | 1024));
            case "npc_cscanner" or "npc_clawscanner": return "scanner_flash";
            case "env_flare": return Join("env_flare", Math.Clamp(Of("scale", 1), 0.1f, 10), flags & 2);
            case "env_muzzleflash": return Join("env_muzzleflash", Math.Clamp(Of("scale", 1), 0.5f, 8));
            case "env_funnel": return Join("env_funnel", flags & 1);
            case "env_splash": return Join("env_splash", Math.Clamp(Of("scale", 8), 0.5f, 100));
            case "env_dustpuff":
                var dust = Words.Color(key("color"), new System.Numerics.Vector3(0.5f)) * 255;
                return Join("env_dustpuff", Of("scale", 8), Of("speed", 16), dust.X, dust.Y, dust.Z);
            // xenportal.pcf has three; the maps' sizes are 40, 80 and 100.
            case "env_xen_portal" or "env_xen_portal_template": return Of("size", 80) switch { <= 50 => "xen_portal", <= 90 => "xen_portal_med", _ => "xen_portal_large" };
            case "env_ar2explosion": return "env_ar2explosion " + (key("material") is { Length: > 0 } cloud ? cloud : "particle/particle_noisesphere").Trim().Replace(' ', '_').ToLowerInvariant();
            case "env_entity_igniter": return "env_fire_small_smoke";
            case "env_fire": return FireLogic.EffectOf(k => Of(k, k == "firesize" ? 64 : 0));
            default: return null;
        }
    }

    /// <summary>func_dustmotes and func_dustcloud, for the brush they are in.</summary>
    public static string Dust(string className, Func<string, string?> key, System.Numerics.Vector3 mins, System.Numerics.Vector3 maxs)
    {
        float Of(string name, float otherwise) => float.TryParse(key(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;
        var (c, at, size) = (Words.Color(key("Color"), System.Numerics.Vector3.One) * 255, (mins + maxs) / 2, maxs - mins);
        return FormattableString.Invariant($"{className.ToLowerInvariant()} {at.X:0} {at.Y:0} {at.Z:0} {size.X:0} {size.Y:0} {size.Z:0} {Of("SpawnRate", 40):0.#} {Of("SizeMin", 10):0.#} {Of("SizeMax", 20):0.#} {Of("SpeedMax", 13):0.#} {Of("FallSpeed", 0):0.#} {MathF.Floor(Of("LifetimeMin", 3)):0} {MathF.Floor(Of("LifetimeMax", 5)):0} {c.X:0} {c.Y:0} {c.Z:0} {Of("Alpha", 255):0} {Of("Frozen", 0):0}");
    }

    /// <summary>env_bubbles and env_embers, for the brush they are in.</summary>
    public static string Volume(string className, Func<string, string?> key, System.Numerics.Vector3 mins, System.Numerics.Vector3 maxs)
    {
        float Of(string name, float otherwise) => float.TryParse(key(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;
        var (at, size) = ((mins + maxs) / 2, maxs - mins);
        var box = FormattableString.Invariant($"{className.ToLowerInvariant()} {at.X:0} {at.Y:0} {at.Z:0} {size.X:0} {size.Y:0} {size.Z:0}");
        // CBubbling::FizzThink: 'density' of them every 0.5 to 2.5 seconds.
        if (className.Equals("env_bubbles", StringComparison.OrdinalIgnoreCase)) return box + FormattableString.Invariant($" {(Of("density", 2) + 1) / (Of("frequency", 2) is var f && f > 19 ? 0.5f : 2.5f - 0.1f * f):0.##}");
        if (className.Equals("func_smokevolume", StringComparison.OrdinalIgnoreCase))
        {
            System.Numerics.Vector3 one = Words.Color(key("Color1"), System.Numerics.Vector3.One) * 255, two = Words.Color(key("Color2"), System.Numerics.Vector3.One) * 255;
            return box + FormattableString.Invariant($" {Of("Density", 1):0.##} {Of("ParticleDrawWidth", 120):0} {Of("ParticleSpacingDistance", 80):0} {Of("MovementSpeed", 10):0} {Of("RotationSpeed", 10):0} {one.X:0} {one.Y:0} {one.Z:0} {two.X:0} {two.Y:0} {two.Z:0} ")
                + (key("material") is { Length: > 0 } m ? m : "particle/particle_smokegrenade").Trim().Replace(' ', '_').ToLowerInvariant();
        }
        var c = Words.Color(key("rendercolor"), System.Numerics.Vector3.One) * 255;
        return box + FormattableString.Invariant($" {Of("density", 50):0.#} {Of("lifetime", 4):0.#} {Of("speed", 32):0.#} {c.X:0} {c.Y:0} {c.Z:0}");
    }

    /// <summary>The effect of a class whose effect depends on its brush; null = another class.</summary>
    public static string? InBrush(string className, Func<string, string?> key, System.Numerics.Vector3 mins, System.Numerics.Vector3 maxs) => className.ToLowerInvariant() switch
    {
        "func_dustmotes" or "func_dustcloud" => Dust(className, key, mins, maxs), "env_bubbles" or "env_embers" or "func_smokevolume" => Volume(className, key, mins, maxs), _ => null,
    };

    /// <summary>How far what falls from the sky falls; the one that fits under the cloud is taken.</summary>
    public static readonly float[] Falls = [96, 160, 256, 400, 600, 900];

    /// <summary>func_precipitation (c_effects.cpp); later games have types of their own that are particle files there: 4 rain, 5 ash, 6 a rainstorm, 7 snow.</summary>
    public static string Rain(Func<string, string?> key, float fall)
    {
        var amount = float.TryParse(key("renderamt"), NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && a > 0 ? Math.Clamp(a, 5, 100) : 100;
        return FormattableString.Invariant($"precipitation {Kind(key)} {amount:0} {Falls.LastOrDefault(f => f <= fall, Falls[0]):0}");
    }

    static int Kind(Func<string, string?> key) => int.TryParse(key("preciptype"), out var t) ? t switch { 1 or 3 or 7 => 1, 2 or 5 => 2, 6 => 3, _ => 0 } : 0;

    /// <summary>How far to the side the wind takes it while it falls one unit, for each unit per second of wind.</summary>
    public static float Carried(Func<string, string?> key) => 1 / FallSpeed(Kind(key));
    public static float FallSpeed(int kind) => kind switch { 1 => 80, 2 => 40, _ => 600 };

    public static string? Name(SimEntity e) => Name(e.ClassName, e.Get);
}

/// <summary>CEnvSpark (effects.cpp): sparks once, or again and again after up to MaxDelay seconds.</summary>
public sealed class SparkLogic : EntityLogic, ISoundLogic
{
    const int StartOn = 64, Silent = 256;
    const string Sound = "DoSpark";
    bool on;

    public IEnumerable<string?> Sounds => Flag(Silent) ? [] : [Sound];

    protected override void Activate() { if (Flag(StartOn)) Start(1.5 * World.Random.NextDouble()); }

    void Start(double delay)
    {
        on = true;
        Think(0.1 + delay, Again, "spark");
    }

    void Again()
    {
        Spark();
        Start(Math.Max(0, Float("MaxDelay")) * World.Random.NextDouble());
    }

    void Spark()
    {
        World.Particles.Enqueue(new(Self, EngineEffects.Name(Self)!, true));
        if (!Flag(Silent)) Play("spark", Sound);
        Effect("spark");
        Fire("OnSpark", Self);
    }

    void Stop() { on = false; CancelThink("spark"); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startspark": Start(0); return true;
            case "stopspark": Stop(); return true;
            case "togglespark": if (on) Stop(); else Start(0); return true;
            case "sparkonce": Spark(); return true;
        }
        return false;
    }
}

/// <summary>CSteamJet (steamjet.cpp).</summary>
public sealed class SteamLogic : EntityLogic
{
    bool on;
    string? now;

    static string? Number(string input) => input.ToLowerInvariant() switch { "jetlength" => "JetLength", "rate" => "Rate", "speed" => "Speed", "spreadspeed" => "SpreadSpeed", _ => null };

    /// <summary>The effect after the map has changed its numbers. They come together as a rule (Kleiner's suit case lets off steam more slowly); only that is prepared, not every step between.</summary>
    public static string? Later(string className, string? name, Func<string, string?> key, IEnumerable<SourceEntities.Entity> all)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var changed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in all.SelectMany(e => e.Outputs)) if (c.Parameter is { Length: > 0 } v && Number(c.Input) is { } number && SourceEntities.EntityTarget.NamesMatch(c.Target, name)) changed[number] = v;
        return changed.Count == 0 ? null : EngineEffects.Name(className, k => changed.GetValueOrDefault(k) ?? key(k));
    }

    string Shown => now ?? EngineEffects.Name(Self)!;

    void Renew()
    {
        if (now is not null || Later(Self.ClassName, Self.Name, Self.Source is { } s ? s.Get : Self.Get, World.Entities.Select(e => e.Source).OfType<SourceEntities.Entity>()) is not { } next) return;
        if (on) { World.Particles.Enqueue(new(Self, Shown, false)); World.Particles.Enqueue(new(Self, next, true)); }
        now = next;
        Effect("steam", "changes");
    }

    protected override void Activate() { if (Bool("InitialState")) Set(true); }

    void Set(bool to)
    {
        if (on == to) return;
        on = to;
        Effect(on ? "steam.on" : "steam.off");
        World.Particles.Enqueue(new(Self, Shown, on));
    }

    protected override bool Input(string input, InputData d)
    {
        if (Number(input) is not null) { Think(0.01, Renew, "numbers"); return true; }
        switch (input.ToLowerInvariant())
        {
            case "turnon": Set(true); return true;
            case "turnoff": Set(false); return true;
            case "toggle": Set(!on); return true;
        }
        return false;
    }
}

/// <summary>CEnvExplosion (explode.cpp) without the damage, which hurts nobody here.</summary>
public sealed class ExplosionLogic : EntityLogic, ISoundLogic
{
    const int Repeats = 2, NoFireball = 4, NoSound = 64;
    const string Sound = "BaseExplosionEffect.Sound";

    public IEnumerable<string?> Sounds => Flag(NoSound) ? [] : [Sound];

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Explode", StringComparison.OrdinalIgnoreCase)) return false;
        Effect("explode");
        World.Particles.Enqueue(new(Self, EngineEffects.Name(Self)!, true));
        if (!Flag(NoSound)) Play("explosion", Sound);
        if (!Flag(Repeats)) Think(0.3, Remove, "gone");
        return true;
    }
}

/// <summary>
/// CEnvBeam (EnvBeam.cpp): a beam between two named things, for as long as it is on (life 0) or as strikes of "life" seconds with pauses in between. The host looks up
/// the ends, which may move.
/// </summary>
public sealed class BeamLogic : EntityLogic
{
    const int StartOn = 1, Random = 4;

    /// <summary>Shown the whole time; else see <see cref="Strikes"/>.</summary>
    public bool On { get; private set; }
    /// <summary>Counts up with every strike.</summary>
    public int Strikes { get; private set; }
    public float Life => Laser ? 0 : MathF.Max(0, Float("life", 1));
    /// <summary>CEnvLaser (EnvLaser.cpp): from itself towards something, and no further than the first wall. It is only ever on or off.</summary>
    public bool Laser => Self.ClassName.Equals("env_laser", StringComparison.OrdinalIgnoreCase);
    public string? From => Key("LightningStart") is { Length: > 0 } s ? s : null;
    public string? To => Key(Laser ? "LaserTarget" : "LightningEnd") is { Length: > 0 } s ? s : null;
    public float Radius => Float("Radius", 256);
    public float Width { get; private set; }
    public float Noise { get; private set; }
    /// <summary>0-1, with the brightness last.</summary>
    public Vector4 Color { get; private set; }

    bool striking;
    // CEnvBeam::ServerSide; the ring flag (8) needs client beams.
    bool Lasting => Laser || Life == 0 && !Flag(8);

    protected override void Spawn()
    {
        Width = Float(Laser ? "width" : "BoltWidth", 2);
        Noise = MathF.Min(Float("NoiseAmplitude"), 255);
        Color = new(Rgb(Key("rendercolor")), Math.Clamp(Float("renderamt", 100) / 255, 0, 1));
    }

    static Vector3 Rgb(string? text)
    {
        var v = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? Math.Clamp(f / 255, 0, 1) : 1).Concat([1f, 1f, 1f]).Take(3).ToArray();
        return new(v[0], v[1], v[2]);
    }

    protected override void Activate()
    {
        var start = string.IsNullOrEmpty(Self.Name) || Flag(StartOn);
        if (!start) return;
        if (Lasting) On = true; else { striking = true; Think(1, Strike, "strike"); }
    }

    void Set(bool to)
    {
        Effect(to ? "beam.on" : "beam.off");
        if (Lasting) { On = to; return; }
        striking = to;
        if (to) Think(0, Strike, "strike"); else CancelThink("strike");
    }

    void Strike()
    {
        Strikes++;
        // Never faster than the engine thinks, whatever the map says.
        if (Life > 0) Think(Math.Max(0.05, Life + Math.Max(0, Float("StrikeTime", 1)) * (Flag(Random) ? World.Random.NextDouble() : 1)), Strike, "strike");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": if (!(On || striking)) Set(true); return true;
            case "turnoff": if (On || striking) Set(false); return true;
            case "toggle": Set(!(On || striking)); return true;
            case "strikeonce": Effect("beam.strike"); if (Lasting) On = true; else Strikes++; return true;
            case "width": Width = d.Value.AsFloat; return true;
            case "noise" or "amplitude": Noise = Math.Clamp(d.Value.AsFloat, 0, 255); return true;
            case "color": Color = new(Rgb(d.Value.ToString()), Color.W); return true;
            case "colorredvalue": Color = Color with { X = Math.Clamp(d.Value.AsFloat / 255, 0, 1) }; return true;
            case "colorgreenvalue": Color = Color with { Y = Math.Clamp(d.Value.AsFloat / 255, 0, 1) }; return true;
            case "colorbluevalue": Color = Color with { Z = Math.Clamp(d.Value.AsFloat / 255, 0, 1) }; return true;
            case "alpha": Color = Color with { W = Math.Clamp(d.Value.AsFloat / 255, 0, 1) }; return true;
            case "scrollspeed": return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = (On || striking).ToString() };
}

public partial class EnvSparkHandler { public override EntityLogic CreateLogic(SimEntity entity) => new SparkLogic(); }
public partial class EnvSteamHandler { public override EntityLogic CreateLogic(SimEntity entity) => new SteamLogic(); }
public partial class EnvExplosionHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ExplosionLogic(); }
public partial class EnvBeamHandler { public override EntityLogic CreateLogic(SimEntity entity) => new BeamLogic(); }
