using Elements.Core;
using FrooxEngine;
using HarmonyLib;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>
/// Shakes this user's picture as CViewEffects::CalcShake does, by moving where the renderer puts the camera just before each frame is handed over. Nothing in the world moves, so nobody gets
/// pushed through a wall. Never in a headset: a picture that moves by itself makes people sick.
/// </summary>
static class ScreenShaker
{
    sealed class Jolt { public float Amplitude, Frequency, Duration; public double Ends, Next; public float3 Way; }

    const int Most = 32;
    static readonly List<Jolt> jolts = [];
    static readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    static readonly object gate = new();
    static World? where;
    static double last;
    static bool? works;

    /// <summary>Apart from the other patches: a Resonite that does this differently only loses the shaking.</summary>
    static bool Hook()
    {
        if (works is { } known) return known;
        try
        {
            var method = AccessTools.Method(typeof(RenderManager), "CollectRenderUpdate") ?? throw new MissingMethodException("RenderManager.CollectRenderUpdate");
            new Harmony("ResoniteSourceTools.ScreenShaker").Patch(method, postfix: new HarmonyMethod(typeof(ScreenShaker), nameof(Move)));
            works = true;
        }
        catch (Exception e)
        {
            works = false;
            Plugin.Log.LogWarning($"CHECK: the picture can't be shaken: {e.Message}");
        }
        return works.Value;
    }

    /// <param name="amplitude">Meters.</param>
    public static void Shake(World world, int command, float amplitude, float frequency, float duration)
    {
        if (world.InputInterface.VR_Active || !Hook()) return;
        lock (gate)
        {
            if (!ReferenceEquals(where, world)) jolts.Clear();
            where = world;
            var longest = jolts.MaxBy(j => j.Ends);
            switch (command)
            {
                case 0 when jolts.Count < Most && amplitude > 0 && frequency > 0 && duration > 0: jolts.Add(new() { Amplitude = amplitude, Frequency = frequency, Duration = duration, Ends = clock.Elapsed.TotalSeconds + duration }); break;
                case 1: jolts.Clear(); break;
                case 2 when longest is not null: longest.Amplitude = amplitude; break;
                case 3 when longest is not null: longest.Frequency = frequency; break;
            }
        }
    }

    static void Move(RenderManager __instance, RenderSpaceUpdate __result)
    {
        if (jolts.Count == 0 || __result is null) return;
        try
        {
            if (!ReferenceEquals(__instance.World, where) || where is null || where.InputInterface.VR_Active) return;
            var by = Offset();
            if (by == float3.Zero) return;
            __result.rootTransform.position = Moved(__result.rootTransform.position, by);
            __result.overridenViewTransform.position = Moved(__result.overridenViewTransform.position, by);
        }
        catch (Exception e)
        {
            lock (gate) jolts.Clear();
            works = false;
            Plugin.Log.LogWarning($"CHECK: the picture can't be shaken: {e.Message}");
        }

        static RenderVector3 Moved(RenderVector3 v, float3 by) => new(v.x + by.x, v.y + by.y, v.z + by.z);
    }

    static float3 Offset()
    {
        lock (gate)
        {
            var now = clock.Elapsed.TotalSeconds;
            var dt = (float)Math.Clamp(now - last, 0, 0.1);
            last = now;
            jolts.RemoveAll(j => now > j.Ends || j.Amplitude <= 0);
            var sum = float3.Zero;
            foreach (var j in jolts)
            {
                if (now > j.Next)
                {
                    j.Next = now + 1 / j.Frequency;
                    float One() => (Random.Shared.NextSingle() * 2 - 1) * j.Amplitude;
                    j.Way = new float3(One(), One(), One());
                }
                var left = (float)((j.Ends - now) / j.Duration);
                if (left <= 0) continue;
                sum += j.Way * (left * left * (float)Math.Sin(now * j.Frequency / left));
                j.Amplitude -= j.Amplitude * Math.Min(1, dt / (j.Duration * j.Frequency));
            }
            return sum;
        }
    }
}
