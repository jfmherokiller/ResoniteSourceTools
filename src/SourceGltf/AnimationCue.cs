using SourceFormats.Models;

namespace SourceGltf;

/// <summary>Something a model's animation starts by itself while it plays: an effect or a sound.</summary>
/// <param name="At">Seconds into the sequence.</param>
/// <param name="What">Name of the effect or sound.</param>
/// <param name="Point">Attachment it belongs to; null = the model itself.</param>
/// <param name="Follows">It goes where that goes, instead of staying where it started.</param>
/// <param name="Place">Where the attachment is when nothing plays, in the model's space: x, y, z and a turn x, y, z, w.</param>
public sealed record AnimationCue(float At, string Kind, string What, string? Point = null, bool Follows = true, float[]? Place = null)
{
    public const string Particles = "particles", StopParticles = "stop particles", Sound = "sound", StopSound = "stop sound";

    /// <summary>What an animation event does here; null = nothing yet. Newer models write the names, older ones numbers (npcevent.h, scriptevent.h, cl_animevent.h).</summary>
    internal static AnimationCue? Of(StudioEvent e, float at, StudioModel model)
    {
        var options = e.Options.Trim();
        if (options.Length == 0) return null;
        const int NewStyle = 1 << 10;
        var name = (e.Type & NewStyle) != 0 || e.Event == 0 ? e.Name.Trim().ToUpperInvariant() : "";
        var kind = name switch
        {
            "AE_CL_CREATE_PARTICLE_EFFECT" => Particles,
            "AE_CL_REMOVE_PARTICLE_EFFECT" or "AE_CL_STOP_PARTICLE_EFFECT" => StopParticles,
            "AE_CL_PLAYSOUND" or "AE_SV_PLAYSOUND" => Sound,
            "AE_CL_STOPSOUND" => StopSound,
            "" => e.Event is 1004 or 1008 or 5004 ? Sound : null, // SCRIPT_EVENT_SOUND, SCRIPT_EVENT_SOUND_VOICE, CL_EVENT_SOUND
            _ => null,
        };
        if (kind is null) return null;
        if (kind is Sound or StopSound) return new(at, kind, options);
        // "effect follow_attachment name" or "effect start_at_origin"; the point can also be a number, counted from 1.
        var words = options.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (kind == StopParticles) return new(at, kind, words[0]);
        var how = words.ElementAtOrDefault(1)?.ToLowerInvariant() ?? "";
        var point = how.EndsWith("attachment", StringComparison.Ordinal) || how.StartsWith("point", StringComparison.Ordinal) ? words.ElementAtOrDefault(2) : null;
        if (point is not null && int.TryParse(point, out var n)) point = n >= 1 && n <= model.Attachments.Count ? model.Attachments[n - 1].Name : null;
        return new(at, kind, words[0], point?.ToLowerInvariant(), !how.StartsWith("start", StringComparison.Ordinal));
    }
}
