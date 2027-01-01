using System.Globalization;

namespace SourceImport;

/// <summary>The effects of <see cref="SourcePack.Base.EngineEffects"/> as recipes, after the client code that draws them. Sizes there count from the middle.</summary>
static class EngineRecipes
{
    /// <summary>Null = not one of the engine's own.</summary>
    public static ParticleRecipe[]? Of(string name)
    {
        var words = name.Split(' ');
        var n = words[1..].Select(w => float.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0).ToArray();
        return (words[0], n) switch
        {
            ("env_spark", [var magnitude, var trail, var glow, var directed]) => Spark(name, magnitude, trail, glow != 0, directed != 0),
            ("env_steam", [var spread, var speed, var start, var end, var rate, var length, var roll, var r, var g, var b, var a, var type, var left]) => Steam(name, spread, speed, start, end, rate, length, roll, [r / 255, g / 255, b / 255, a / 255], type, left != 0),
            ("env_explosion", [var scale, var flags]) => Explosion(name, scale / 10, (int)flags),
            // CNPC_CScanner::TakePhoto: one bright flare at its eye.
            ("scanner_flash", _) => [
                new(name) { Material = "effects/yellowflare", Most = 2, For = 0, Burst = [1, 1], Life = [0.35f, 0.35f], Size = [90, 90], Grow = [1, 0.3f], Follows = true },
                new(name) { Material = "effects/yellowflare", Most = 2, For = 0, Burst = [1, 1], Life = [0.2f, 0.2f], Size = [360, 360], Grow = [1, 0.5f], Follows = true, ColorA = [0.6f, 0.7f, 1, 1], ColorB = [0.6f, 0.7f, 1, 1] }],
            ("env_smokestack", [var spread, var wider, var speed, var start, var end, var rate, var length, var twist, var roll, var r, var g, var b, var a, _]) => Stack(name, words[^1], spread, wider, speed, start, end, rate, length, roll, [r / 255, g / 255, b / 255, a / 255]),
            ("func_dustmotes" or "func_dustcloud", [var x, var y, var z, var wide, var deep, var high, var rate, var least, var most, var speed, var fall, var young, var old, var r, var g, var b, var a, var frozen]) =>
                Dust(name, words[0] == "func_dustmotes", [x, y, z], [wide, deep, high], rate, least, most, speed, fall, young, old, [r / 255, g / 255, b / 255, a / 255], frozen != 0),
            // FX_MuzzleEffect (fx.cpp): eight flames one behind the other, smaller towards the tip.
            ("env_muzzleflash", [var scale]) => [.. Enumerable.Range(1, 4).Select(i => new ParticleRecipe(name)
            {
                Material = $"effects/muzzleflash{i}", Otherwise = "effects/yellowflare", Most = 4, For = 0, Burst = [2, 2], Life = [0.1f, 0.1f], Middle = [(4 * i - 1) * scale, 0, 0], Box = [4 * scale, 0, 0], Turns = true, Follows = true,
                Size = [2 * 6 * (12 - 2 * i) / 9f * scale, 2 * 9 * (13 - 2 * i) / 9f * scale], Angle = [0, 360], Alpha = [[0, 1], [1, 0.5f]],
            })],
            // C_AR2Explosion: 70 clouds thrown out to 240 units at once, which then hang for four to ten seconds.
            ("env_ar2explosion", _) => [new(name)
            {
                Material = words[^1], Otherwise = "particle/particle_noisesphere", Most = 140, For = 0, Burst = [70, 70], Life = [4, 10], Radius = 60, Outward = true, Speed = [100, 700], Drag = 4, Size = [70, 130], Grow = [0.5f, 1.6f],
                Angle = [0, 360], Spin = [-15, 15], ColorA = [0.35f, 0.345f, 0.33f, 0.5f], ColorB = [0.75f, 0.75f, 0.7f, 0.5f], Alpha = [[0, 0], [0.04f, 1], [1, 0]],
            }],
            // CFlare: a red glow that flickers, sparks that fall out of it, and red smoke.
            ("env_flare", [var scale, var smokeless]) => [
                new(name) { Material = "effects/redflare", Otherwise = "effects/yellowflare", Most = 6, Rate = 20, Life = [0.1f, 0.15f], Follows = true, Size = [24 * scale, 40 * scale], Angle = [0, 360], ColorA = [1, 0.12f, 0.08f, 1], ColorB = [1, 0.3f, 0.2f, 1], Alpha = [[0, 1], [1, 0.4f]] },
                new(name) { Material = "effects/spark", Otherwise = "effects/redflare", Most = 40, Rate = 12, Life = [0.3f, 0.8f], Direction = [0, 0, 1], Chance = 0.8f, Speed = [20, 90], Gravity = [0, 0, -300], Size = [1, 2], ColorA = [1, 0.3f, 0.2f, 1], ColorB = [1, 0.6f, 0.4f, 1], Alpha = [[0, 1], [1, 0]] },
                .. smokeless != 0 ? Array.Empty<ParticleRecipe>() : [new(name) { Material = "particle/particle_smokegrenade", Most = 60, Rate = 12, Life = [2, 3], Direction = [0, 0, 1], Chance = 0.3f, Speed = [10, 30], Size = [6 * scale, 12 * scale], Grow = [0.6f, 2.5f], Angle = [0, 360], Spin = [-20, 20],
                    ColorA = [0.45f, 0.1f, 0.08f, 0.35f], ColorB = [0.6f, 0.2f, 0.15f, 0.45f], Alpha = [[0, 0], [0.15f, 1], [1, 0]] }]],
            // C_CitadelEnergyCore. Charging, it grows there; here it has its full size at once.
            ("env_citadel_energy_core", [var s, var bare, var state]) => [
                .. state == 0
                    ? new[] { new ParticleRecipe(name) { Material = "effects/strider_muzzle", Otherwise = "effects/yellowflare", Most = 16, Rate = 60, Life = [0.1f, 0.1f], Follows = true, Size = [8 * s, 16 * s], Grow = [1, 2], Angle = [0, 360], Alpha = [[0, 1], [1, 0]] } }
                    : [new ParticleRecipe(name) { Material = "effects/strider_muzzle", Otherwise = "effects/yellowflare", Most = 20, Rate = 40, Life = [0.2f, 0.2f], Follows = true, Direction = [1, 0, 0], Chance = 0, Speed = [32, 32], Size = [32 * s, 32 * s], Grow = [1, 2], Angle = [0, 360], ColorA = [0.5f, 0.5f, 0.5f, 1], ColorB = [0.5f, 0.5f, 0.5f, 1], Alpha = [[0, 1], [1, 0]] },
                       new ParticleRecipe(name) { Material = "effects/combinemuzzle2", Otherwise = "effects/strider_muzzle", Most = 24, Rate = 60, Life = [0.2f, 0.2f], Follows = true, Direction = [1, 0, 0], Chance = 0, Speed = [32, 64], Size = [16 * s, 32 * s], Grow = [1, 1], Angle = [0, 360], ColorA = [0.4f, 0.4f, 0.4f, 1], ColorB = [0.4f, 0.4f, 0.4f, 1], Alpha = [[0, 1], [1, 0]] }],
                // Drawn in from in front of it.
                .. bare != 0 ? Array.Empty<ParticleRecipe>() : [new ParticleRecipe(name) { Material = "effects/strider_muzzle", Otherwise = "effects/yellowflare", Most = 90, Rate = 120, Life = [0.5f, 0.5f], Follows = true, Turns = true, Middle = [34 * s, 0, 0], Box = [60 * s, 16 * s, 16 * s], Direction = [-1, 0, 0], Chance = 0.05f, Speed = [20 * s, 68 * s], Size = [2, 4], Grow = [1, 0], Alpha = [[0, 1], [1, 0]] }]],
            // C_AlyxEmpEffect.
            ("env_alyxemp", [var state]) => state == 0
                ? [new(name) { Material = "effects/ar2_altfire1b", Otherwise = "effects/yellowflare", Most = 8, Rate = 32, Life = [0.1f, 0.1f], Follows = true, Size = [4, 4], Grow = [1, 2], Angle = [0, 360], Alpha = [[0, 1], [1, 0]] }]
                : [new(name) { Material = "effects/ar2_altfire1b", Otherwise = "effects/yellowflare", Most = 12, Rate = 32, Life = [0.25f, 0.25f], Follows = true, Size = [32, 32], Grow = [1, 0], Angle = [0, 360], ColorA = [0.25f, 0.25f, 0.25f, 1], ColorB = [0.25f, 0.25f, 0.25f, 1], Alpha = [[0, 1], [1, 0]] },
                   new(name) { Material = "effects/ar2_altfire1b", Otherwise = "effects/yellowflare", Most = 8, Rate = 32, Life = [0.1f, 0.1f], Follows = true, Size = [16, 16], Grow = [0, 1], Angle = [0, 360], ColorA = [0.5f, 0.5f, 0.5f, 1], ColorB = [0.5f, 0.5f, 0.5f, 1], Alpha = [[0, 1], [1, 0]] }],
            // One star a frame at full density, from a point 256 units ahead to somewhere within 128 of the eyes, in two seconds; it is first seen on the way.
            ("env_starfield", [var density]) => [new(name)
            {
                Material = "effects/spark_noz", Otherwise = "effects/spark", Most = Math.Clamp(Whole(150 * density), 4, 200), Rate = 60 * density, Life = [1.6f, 1.9f], Follows = true, Turns = true, Middle = [205, 0, 0], Box = [50, 50, 50], Direction = [-1, 0, 0], Chance = 0.35f,
                Speed = [128, 156], Size = [1, 3], Trail = [0.05f, 0.4f], Alpha = [[0, 0], [0.2f, 1], [0.8f, 1], [1, 0]],
            }],
            ("env_funnel", [var reversed]) => Funnel(name, reversed != 0),
            // WaterSplash (fx_water.cpp): drops thrown up, and spray that stays a moment.
            ("env_splash", [var scale]) => [
                new(name) { Material = "effects/splash2", Otherwise = "effects/spark", Most = 64, For = 0, Burst = [24, 32], Life = [0.5f, 0.9f], Radius = scale, Chance = 0.35f, Speed = [12 * scale, 30 * scale], Gravity = [0, 0, -600], Size = [0.4f * scale, scale], Trail = [0.02f, 0.05f], ColorA = [0.8f, 0.85f, 0.9f, 0.6f], ColorB = [1, 1, 1, 0.8f], Alpha = [[0, 1], [1, 0]] },
                new(name) { Material = "effects/splash1", Otherwise = "particle/particle_smokegrenade", Most = 16, For = 0, Burst = [6, 8], Life = [0.4f, 0.7f], Radius = scale, Chance = 0.5f, Speed = [4 * scale, 12 * scale], Gravity = [0, 0, -200], Size = [2 * scale, 4 * scale], Grow = [1, 2], Angle = [0, 360], ColorA = [0.8f, 0.85f, 0.9f, 0.3f], ColorB = [1, 1, 1, 0.5f], Alpha = [[0, 1], [1, 0]] }],
            ("env_dustpuff", [var scale, var speed, var r, var g, var b]) => [new(name)
            {
                Material = "particle/particle_smokegrenade", Most = 16, For = 0, Burst = [6, 8], Life = [0.5f, 1], Direction = [1, 0, 0], Chance = 0.5f, Speed = [speed * 0.5f, speed * 2], Drag = 2, Size = [2 * scale, 3 * scale], Grow = [1, 3], Angle = [0, 360], Spin = [-20, 20],
                ColorA = [r / 255, g / 255, b / 255, 0.5f], ColorB = [r / 255, g / 255, b / 255, 0.8f], Alpha = [[0, 1], [1, 0]],
            }],
            // FizzEffect (c_te_legacytempents.cpp): they rise from the bottom of the brush and are gone at its top.
            ("env_bubbles", [var x, var y, var z, var wide, var deep, var high, var rate]) => [new(name)
            {
                Material = "sprites/bubble", Otherwise = "effects/bubble", Middle = [x, y, z - high / 2], Box = [wide, deep, 0], Rate = Math.Clamp(rate, 0.1f, 100), Life = [high / 140, high / 80], Direction = [0, 0, 1], Chance = 0.05f, Speed = [80, 140],
                Most = Math.Clamp(Whole(rate * high / 80) + 4, 4, 500), Size = [1.5f, 4], Alpha = [[0, 1], [0.95f, 1], [1, 0]],
            }],
            ("env_embers", [var x, var y, var z, var wide, var deep, var high, var rate, var life, var speed, var r, var g, var b]) => [new(name)
            {
                Material = "particle/fire", Otherwise = "effects/spark", Middle = [x, y, z], Box = [wide, deep, high], Rate = Math.Clamp(rate, 0.1f, 200), Life = [MathF.Max(life, 0.1f), MathF.Max(life, 0.1f)], Direction = [1, 0, 0], Chance = 0.12f, Speed = [speed, speed * 1.1f],
                Most = Math.Clamp(Whole(rate * life * 1.2f) + 4, 4, 1000), Size = [2, 2], Grow = [1, 0], ColorA = [0.75f * r / 255, 0.75f * g / 255, 0.75f * b / 255, 1], ColorB = [r / 255, g / 255, b / 255, 1], Alpha = [[0, 1], [1, 0]],
            }],
            // C_FuncSmokeVolume: a grid of large soft clouds that wander about and never end; here each comes and goes.
            ("func_smokevolume", [var x, var y, var z, var wide, var deep, var high, var density, var width, var apart, var speed, var turn, var r, var g, var b, var r2, var g2, var b2, _]) => [new(name)
            {
                Material = words[^1], Otherwise = "particle/particle_smokegrenade", Middle = [x, y, z], Box = [wide, deep, high], Life = [Cloud * 0.8f, Cloud * 1.2f], Speed = [0, speed], Angle = [0, 360], Spin = [-turn, turn], Size = [width, width],
                Most = Clouds(wide, deep, high, apart) + 2, Rate = Clouds(wide, deep, high, apart) / Cloud, Burst = [Clouds(wide, deep, high, apart) / 2, Clouds(wide, deep, high, apart) / 2],
                ColorA = [r / 255, g / 255, b / 255, Math.Clamp(density, 0, 1)], ColorB = [r2 / 255, g2 / 255, b2 / 255, Math.Clamp(density, 0, 1)], Alpha = [[0, 0], [0.25f, 1], [0.75f, 1], [1, 0]],
            }],
            ("precipitation", [var kind, var amount, var fall]) => Falling(name, (int)kind, amount / 100, fall),
            (SourceGltf.AnimationCue.Picture, [var size, _]) => [new(name)
            {
                Material = words[^1].EndsWith(".vmt", StringComparison.Ordinal) ? words[^1][..^4] : words[^1], Otherwise = "effects/yellowflare", Most = 1, For = 0, Burst = [1, 1], Life = [ParticleRecipe.Forever, ParticleRecipe.Forever], Follows = true, Size = [2 * size, 2 * size],
            }],
            _ => null,
        };
    }

    /// <summary>C_TELargeFunnel: a cloud that gathers in one point within four seconds, or comes out of it. Gathering, it is a ball here that shrinks evenly (the game's is a block above the point).</summary>
    static ParticleRecipe[] Funnel(string name, bool reversed)
    {
        ParticleRecipe Half(float size, float[] color) => new ParticleRecipe(name) { Material = "sprites/flare6", Otherwise = "effects/yellowflare", Most = 260, For = 0, Burst = [240, 240], Life = [4, 4], Size = [2 * size, 2 * size], ColorA = color, ColorB = color } is var all && reversed
            ? all with { Direction = [0, 0, 1], Chance = 0.45f, Speed = [25, 220], Alpha = [[0, 1], [1, 0]] }
            : all with { Middle = [0, 0, 450], Box = [512, 512, 700], Direction = [0, 0, -1], Chance = 0.1f, Speed = [25, 200], Alpha = [[0, 0], [1, 1]] };
        return [Half(4, [0, 1, 0, 1]), Half(15, [1, 1, 1, 1])];
    }

    const float Cloud = 12; // seconds
    static int Clouds(float wide, float deep, float high, float apart) =>
        (int)Math.Clamp(MathF.Max(1, MathF.Round(wide / MathF.Max(apart, 8))) * MathF.Max(1, MathF.Round(deep / MathF.Max(apart, 8))) * MathF.Max(1, MathF.Round(high / MathF.Max(apart, 8))), 2, 120);

    static int Whole(float v) => (int)MathF.Round(v);

    /// <summary>CClient_Precipitation (c_effects.cpp), for a cloud of 512 by 512 units.</summary>
    /// <param name="amount">0 to 1.</param>
    static ParticleRecipe[] Falling(string name, int kind, float amount, float fall)
    {
        var speed = SourcePack.Base.EngineEffects.FallSpeed(kind);
        var life = fall / speed;
        // A storm is twice the rain. Snow and ash stay in the air so long that few at a time fill it.
        var rate = kind switch { 1 => 45, 2 => 15, 3 => 400, _ => 200 } * amount;
        var one = new ParticleRecipe(name) { Box = [512, 512, 8], Direction = [0, 0, -1], Chance = 0, Speed = [speed, speed * 1.1f], Life = [life * 0.95f, life], Rate = rate, Most = Math.Clamp(Whole(rate * life * 1.2f) + 8, 16, 1000) };
        return kind switch
        {
            1 => [one with { Material = "particle/snow", Otherwise = "particle/particle_smokegrenade", Size = [1.5f, 3], Chance = 0.08f, Alpha = [[0, 0], [0.1f, 0.9f], [0.9f, 0.9f], [1, 0]] }],
            2 => [one with { Material = "particle/snow", Otherwise = "particle/particle_smokegrenade", Size = [1, 2.5f], Chance = 0.15f, ColorA = [0.25f, 0.25f, 0.25f, 1], ColorB = [0.5f, 0.5f, 0.5f, 1], Alpha = [[0, 0], [0.1f, 0.8f], [0.9f, 0.8f], [1, 0]] }],
            _ => [one with { Material = "particle/rain", Otherwise = "effects/spark", Size = [0.5f, 0.8f], Trail = [0.03f, 0.05f], ColorA = [0.7f, 0.75f, 0.8f, 0.4f], ColorB = [0.8f, 0.85f, 0.9f, 0.4f] }],
        };
    }

    /// <summary>FX_ElectricSpark (fx_sparks.cpp).</summary>
    static ParticleRecipe[] Spark(string name, float magnitude, float trail, bool glow, bool directed)
    {
        // Straight ahead with a good deal of chance, or everywhere.
        float[] ahead = directed ? [1, 0, 0] : [0, 0, 1];
        var one = new ParticleRecipe(name)
        {
            Material = "effects/spark", Most = 200, For = 0, Direction = ahead, Speed = [64, 300], Gravity = [0, 0, -800], Drag = 1, Life = [magnitude, 2 * magnitude], Burst = [Whole(2 * magnitude * magnitude), Whole(4 * magnitude * magnitude)],
            Chance = 0.6f, Size = [2, 5], Trail = [MathF.Max(trail, 0.5f) * 0.02f, MathF.Max(trail, 0.5f) * 0.05f], Alpha = [[0, 1], [0.5f, 1], [1, 0]],
        };
        var many = one with { Gravity = [0, 0, -400], Speed = [128, 256], Life = [0.1f * magnitude, 0.2f * magnitude], Burst = [Whole(16 * magnitude), Whole(32 * magnitude)], Chance = directed ? 0.6f : 1, Size = [2, 4], Trail = [one.Trail![0], MathF.Max(trail, 0.5f) * 0.03f] };
        var flash = new ParticleRecipe(name) { Material = "effects/yellowflare", Most = 2, For = 0, Burst = [1, 1], Life = [0.2f, 0.2f], Size = [8 * magnitude, 16 * magnitude], Grow = [1, 0], Angle = [0, 360] };
        var halo = flash with { Size = [64 * magnitude, 128 * magnitude], ColorA = [0.13f, 0.13f, 0.13f, 1], ColorB = [0.25f, 0.25f, 0.25f, 1] };
        return glow ? [one, many, flash, halo] : [one, many, flash];
    }

    /// <summary>C_SteamJet (c_steamjet.cpp).</summary>
    static ParticleRecipe[] Steam(string name, float spread, float speed, float start, float end, float rate, float length, float roll, float[] color, float type, bool left)
    {
        if (type == 1) return []; // hot air: it only bends what is behind it
        var life = Math.Clamp(length / MathF.Max(speed, 1), 0.05f, 30);
        start = MathF.Max(start, 0.5f);
        return [new(name)
        {
            Material = "particle/particle_smokegrenade", Most = Math.Clamp(Whole(rate * life * 1.2f) + 4, 4, 1000), Rate = Math.Clamp(rate, 0, 200), Life = [life, life],
            Direction = left ? [0, 1, 0] : [1, 0, 0], Speed = [speed, speed], Chance = Math.Clamp(spread / MathF.Max(speed + spread, 1), 0, 1),
            Size = [2 * start, 2 * start], Grow = [1, end / start], Angle = [0, 360], Spin = [-roll, roll], ColorA = color, ColorB = color, Alpha = [[0, 0], [0.5f, 1], [1, 0]], // sin(pi t)
        }];
    }

    /// <summary>C_SmokeStack (c_smokestack.cpp). It twists about its middle there, which is left out.</summary>
    static ParticleRecipe[] Stack(string name, string material, float spread, float wider, float speed, float start, float end, float rate, float length, float roll, float[] color)
    {
        var life = Math.Clamp(length / MathF.Max(speed, 1), 0.05f, 30);
        start = MathF.Max(start, 0.5f);
        // Without lamps near it, it is lit from below a little (the constructor's ambient light).
        float[] lit = [Math.Min(color[0] + 0.06f, 1), Math.Min(color[1] + 0.06f, 1), Math.Min(color[2] + 0.06f, 1), color[3]];
        return [new(name)
        {
            Material = material.EndsWith(".vmt", StringComparison.Ordinal) ? material[..^4] : material, Otherwise = "particle/particle_smokegrenade",
            Most = Math.Clamp(Whole(rate * life * 1.2f) + 4, 4, 1000), Rate = Math.Clamp(rate, 0, 200), Life = [life, life], Radius = MathF.Max(spread, 0.1f), Turns = true,
            Direction = [0, 0, 1], Speed = [speed, speed], Chance = Math.Clamp(wider / MathF.Max(speed + wider, 1), 0, 1),
            Size = [2 * start, 2 * start], Grow = [1, end / start], Angle = [0, 360], Spin = [-roll, roll], ColorA = lit, ColorB = lit, Alpha = [[0, 0], [0.25f, 0.5f], [0.5f, 1], [0.75f, 0.25f], [1, 0]],
        }];
    }

    /// <summary>C_Func_Dust (c_func_dust.cpp). Motes look equally small from everywhere there; here they are as large as they'd look from some steps away.</summary>
    static ParticleRecipe[] Dust(string name, bool motes, float[] at, float[] box, float rate, float least, float most, float speed, float fall, float young, float old, float[] color, bool frozen)
    {
        const float Steps = 150, Smallest = 0.3f;
        const int Many = 600;
        var by = motes ? 2 * Steps / 10000 : 2;
        var life = frozen ? [ParticleRecipe.Forever, ParticleRecipe.Forever] : new[] { MathF.Max(young, 0.5f), MathF.Max(old, 1) };
        var fast = MathF.Sqrt(speed * speed + fall * fall);
        return [new(name)
        {
            Material = "particle/sparkles", Otherwise = "effects/spark", Middle = at, Box = box, Most = frozen ? Math.Clamp(Whole(rate), 1, Many) : Math.Clamp(Whole(rate * (life[0] + life[1]) / 2 * 1.2f) + 4, 4, Many),
            Rate = frozen ? 0 : Math.Clamp(rate, 0, 2 * Many / (life[0] + life[1])), Burst = frozen ? [Math.Clamp(Whole(rate), 1, Many), Math.Clamp(Whole(rate), 1, Many)] : [0, 0], For = frozen ? 0 : null, Life = life,
            Direction = [0, 0, -1], Chance = Math.Clamp(1 - fall / MathF.Max(fast, 0.01f), 0, 1), Speed = frozen ? [0, 0] : [0, fast],
            Size = [MathF.Max(least * by, Smallest), MathF.Max(most * by, Smallest)], ColorA = color, ColorB = color, Alpha = frozen ? [] : [[0, 0], [0.5f, 1], [1, 0]],
        }];
    }

    /// <summary>C_BaseExplosionEffect (fx_explosion.cpp).</summary>
    /// <param name="scale">Of the fireball; 5 is the most without a special flag.</param>
    static ParticleRecipe[] Explosion(string name, float scale, int flags)
    {
        const int NoFireball = 4, NoSmoke = 1024;
        if ((flags & NoFireball) != 0) return [];
        var size = MathF.Sqrt(Math.Clamp(scale, 0.5f, 20) / 3); // the client draws nearly the same for all; small ones shouldn't fill a room
        ParticleRecipe Puff(string material) => new(name) { Material = material, Most = 64, For = 0, Angle = [0, 360], Radius = 32 * size, Chance = 1 };
        var fire = Puff("effects/fire_cloud2") with { Burst = [32, 32], Life = [0.2f, 0.4f], Speed = [100 * size, 500 * size], Drag = 4, Size = [64 * size, 128 * size], Grow = [1, 1.5f], Radius = 48 * size, Alpha = [[0, 1], [1, 0]], Spin = [-60, 60] };
        var embers = Puff("effects/fire_embers1") with { Burst = [16, 16], Life = [2, 3], Speed = [20, 300], Gravity = [0, 0, -200], Drag = 1, Size = [16, 32], Alpha = [[0, 1], [1, 0]], Spin = [-90, 90] };
        var smoke = Puff("particle/particle_noisesphere") with { Burst = [12, 12], Life = [1, 3], Speed = [10, 250 * size], Drag = 3, Size = [96 * size, 144 * size], Grow = [1, 2], ColorA = [0.25f, 0.25f, 0.25f, 0.6f], ColorB = [0.45f, 0.45f, 0.45f, 0.9f], Alpha = [[0, 1], [1, 0]], Spin = [-20, 20] };
        return (flags & NoSmoke) != 0 ? [fire, embers] : [smoke, fire, embers];
    }
}
