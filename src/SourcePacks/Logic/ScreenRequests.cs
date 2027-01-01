using System.Numerics;

namespace SourcePacks.Logic;

/// <summary>Something for people's eyes only, for a host that can show it. <paramref name="Who"/> null = everybody.</summary>
public abstract record ScreenRequest(SimEntity? Who);

/// <summary>A colour over the whole picture: from nothing to <paramref name="Alpha"/> in <paramref name="Duration"/> seconds and then <paramref name="Hold"/>, or (<paramref name="In"/>) held first and then gone.</summary>
/// <param name="Stay">It doesn't go away by itself.</param>
public sealed record FadeRequest(SimEntity? Who, Vector3 Color, float Alpha, bool In, bool Stay, float Duration, float Hold) : ScreenRequest(Who);

/// <summary>People walk that many times as fast as usual; 1 = as usual.</summary>
public sealed record SpeedRequest(SimEntity? Who, float Factor) : ScreenRequest(Who);

/// <summary>A picture over the whole view, by its material, until the next; null = none.</summary>
public sealed record PictureRequest(SimEntity? Who, string? Material) : ScreenRequest(Who);

public enum ShakeCommand { Start, Stop, Amplitude, Frequency }

/// <summary>Shakes around <paramref name="Source"/>, weaker with the distance; radius 0 = the same everywhere.</summary>
/// <param name="View">The picture of people near it.</param>
/// <param name="Things">Loose things.</param>
public sealed record ShakeRequest(SimEntity Source, ShakeCommand Command, float Amplitude, float Frequency, float Duration, float Radius, bool View, bool Things) : ScreenRequest((SimEntity?)null)
{
    /// <summary>UTIL_ScreenShake's limit.</summary>
    public const float Strongest = 16;
}

/// <summary>How a text looks and for how long (client_textmessage_t). X and Y: 0 to 1 from the left and the top, below 0 from the other side, -1 = in the middle.</summary>
/// <param name="Effect">0 = fades in and out, 1 = the same, flickering, 2 = written letter by letter (<paramref name="FadeIn"/> seconds each), the newest in <paramref name="Color2"/>.</param>
/// <param name="Size">Height of a line, of the picture's height.</param>
public sealed record ScreenTitle(string Text, float X, float Y, float[] Color, float[] Color2, int Effect, float FadeIn, float FadeOut, float Hold, float Fx, float Size = ScreenTitle.Normal)
{
    public const float Normal = 0.05f;
}

/// <summary>A text; the next on the same <paramref name="Channel"/> takes its place. <paramref name="Title"/> null = take it away.</summary>
public sealed record TextRequest(SimEntity? Who, string Channel, ScreenTitle? Title) : ScreenRequest(Who);

/// <summary>scripts/credits.txt.</summary>
public sealed record GameCredits(string Logo, string Logo2, float[] Color, float FadeIn, float Hold, float FadeOut, float Next, float Pause, float LogoTime, float X, float Y, float Scroll, string[] Intro, string[] Outro)
{
    /// <summary>Black Mesa's "IntroCredits": map (small letters) → names and the seconds for all of them.</summary>
    public Dictionary<string, MapCredits> Maps { get; init; } = [];
}

public sealed record MapCredits(float Seconds, string[] Names);
