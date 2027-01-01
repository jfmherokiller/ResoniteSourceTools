using System.Numerics;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>How much of each picture shows (script_intro): the second camera's, and the one a player would see otherwise, perhaps without its colours or as a negative.</summary>
public readonly record struct IntroMix(float Scene, float Front, float Grey, float Inverted)
{
    /// <summary>IntroScreenSpaceEffect_ps2x.fxc, in terms of pictures that are added up.</summary>
    public static IntroMix Of(int mode, bool hasScene) => mode switch
    {
        0 => new(0, 1, 0, 0),         // front * (1 - grey(scene)); maps use it while there is no scene yet
        1 => new(0, 1, 0, 1),         // a negative of what is dark, and the scene where it isn't
        3 => new(0.8f, 0.75f, 1, 0),  // lerp(scene, grey(front), grey(front))
        5 => hasScene ? new(1, 0, 0, 0) : new(0, 1, 0, 0), // the front only where the scene is black
        6 => new(1, 1, 0, 0),
        7 => new(1, 0, 0, 0),
        9 => new(1, 0.7f, 0, 0),
        _ => new(0, 1, 0, 0),         // 2, 4, 8
    };

    public static IntroMix Between(IntroMix a, IntroMix b, float share) =>
        new(float.Lerp(a.Scene, b.Scene, share), float.Lerp(a.Front, b.Front, share), float.Lerp(a.Grey, b.Grey, share), float.Lerp(a.Inverted, b.Inverted, share));
}

/// <summary>CScriptIntro (script_intro.cpp, c_script_intro.cpp): lays what another camera sees over what the player sees, with fades of its own. Half-Life 2 opens with it.</summary>
public sealed class ScriptIntroLogic : EntityLogic
{
    int mode, next = -1, queued = -1, queuedNext = -1;
    double blendFrom, blendUntil, fovFrom, fovUntil, fadeFrom;
    float fov, startFov, nextFov, fadeWas, fadeTo, fadeTakes;

    public bool Active { get; private set; }
    /// <summary>What the second camera is on; null = its picture is black.</summary>
    public SimEntity? Camera { get; private set; }
    public Vector3 FadeColor { get; private set; }

    public IntroMix Mix
    {
        get
        {
            var (a, b) = (IntroMix.Of(mode, Camera is not null), IntroMix.Of(next < 0 ? mode : next, Camera is not null));
            return blendUntil <= blendFrom ? a : IntroMix.Between(a, b, (float)Math.Clamp((Now - blendFrom) / (blendUntil - blendFrom), 0, 1));
        }
    }

    /// <summary>Degrees across of the second camera; 0 = as the player's.</summary>
    public float Fov
    {
        get
        {
            if (fovUntil <= fovFrom) return fov;
            var t = (float)Math.Clamp((Now - fovFrom) / (fovUntil - fovFrom), 0, 1);
            return float.Lerp(startFov, nextFov, Bool("alternatefovchange") ? t * t * (3 - 2 * t) : t);
        }
    }

    /// <summary>0-1.</summary>
    public float Fade => fadeTakes <= 0 ? fadeTo : fadeWas + (fadeTo - fadeWas) * (float)Math.Clamp((Now - fadeFrom) / fadeTakes, 0, 1);

    void Done()
    {
        if (next >= 0) mode = next;
        (next, queued) = (-1, -1);
        blendFrom = blendUntil = Now;
        CancelThink("blend");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "activate": Active = true; return true;
            case "deactivate": Active = false; return true;
            case "setcameraviewentity": if (World.Find(d.Value.Text, d.Activator, d.Caller).FirstOrDefault() is { } e) Camera = e; return true;
            case "setblendmode": (mode, next) = (d.Value.AsInt, -1); Done(); return true;
            case "setnextblendmode": queuedNext = d.Value.AsInt; return true;
            case "setnextblendtime":
                if (queued >= 0) mode = queued;
                next = queuedNext < 0 ? mode : queuedNext;
                (queued, queuedNext) = (next, -1);
                (blendFrom, blendUntil) = (Now, Now + d.Value.AsFloat);
                Think(Math.Max(0, d.Value.AsFloat), Done, "blend");
                return true;
            case "setfov": fov = startFov = d.Value.AsFloat; fovFrom = fovUntil = Now; return true;
            case "setnextfov": nextFov = d.Value.AsFloat; return true;
            case "setfovblendtime": startFov = Fov is var f and > 0 ? f : ZoomLogic.Usual; (fovFrom, fovUntil) = (Now, Now + d.Value.AsFloat); return true;
            case "fadeto":
                if (Words.Numbers(d.Value.Text) is not [var alpha, var takes, ..]) return true;
                (fadeWas, fadeTo, fadeTakes, fadeFrom) = (Fade, Math.Clamp(alpha / 255, 0, 1), MathF.Max(takes, 0.01f), Now);
                return true;
            case "setfadecolor": FadeColor = Words.Color(d.Value.Text, Vector3.Zero); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["active"] = Active.ToString(), ["camera"] = Camera?.Name ?? "", ["fade"] = FormattableString.Invariant($"{Fade:0.00}") };
}
