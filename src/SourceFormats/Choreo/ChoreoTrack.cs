namespace SourceFormats.Choreo;

/// <param name="Curve">Interpolators into and out of it (interpolatortypes.h): left in the high byte, right in the low one; 0 = the usual spline.</param>
public readonly record struct ChoreoSample(float Time, float Value, int Curve);

/// <summary>
/// CFlexAnimationTrack: how one slider of a face moves during an event. Times count from the event's start, values are shares of <paramref name="Low"/> to <paramref name="High"/>.
/// </summary>
/// <param name="Balance">Both sides of the face ("right_" and "left_" in front of the name) and how it is spread over them; null = one slider.</param>
public sealed record ChoreoTrack(string Name, float Low, float High, ChoreoSample[] Samples, ChoreoSample[]? Balance)
{
    /// <summary>The slider's value; <paramref name="side"/> 0 = right, 1 = left.</summary>
    public float At(float time, float duration, int side = 0)
    {
        var zero = Low != High ? -Low / (High - Low) : 0;
        var value = time < 0 || time > duration ? zero : Sample(Samples, time, duration, zero);
        if (Low != High) value = value * (High - Low) + Low;
        if (Balance is null) return value;
        var balance = time < 0 || time > duration ? 0.5f : Sample(Balance, time, duration, 0.5f);
        return value * (side == 0 ? balance > 0.5f ? (1 - balance) / 0.5f : 1 : balance < 0.5f ? balance / 0.5f : 1);
    }

    /// <summary>CChoreoEvent::GetIntensity: how much of an event shows. <paramref name="ramp"/> = (time, value), ...; none = all of it.</summary>
    public static float Intensity(float[] ramp, float time, float duration)
    {
        if (ramp.Length < 2) return 1;
        var samples = new ChoreoSample[ramp.Length / 2];
        for (var i = 0; i < samples.Length; i++) samples[i] = new(ramp[2 * i], ramp[2 * i + 1], 0);
        return Sample(samples, time, duration, 0, clamped: true);
    }

    /// <summary>GetFracIntensity. Before the first and after the last sample it goes to <paramref name="zero"/> at the ends of the event.</summary>
    static float Sample(ChoreoSample[] samples, float time, float duration, float zero, bool clamped = false)
    {
        if (samples.Length == 0) return zero;
        ChoreoSample Get(int i) => i < 0 ? new(0, zero, 0) : i >= samples.Length ? new(duration, zero, 0) : samples[i];
        var i = -1;
        while (i + 1 < samples.Length && samples[i + 1].Time <= time) i++;
        ChoreoSample a = Get(i), b = Get(i + 1), before = Get(Math.Max(-1, i - 1)), after = Get(Math.Min(samples.Length, i + 2));
        // CCurveData leaves out how far away the ends are.
        if (clamped && i - 1 < 0) before = before with { Time = a.Time };
        if (clamped && i + 2 >= samples.Length) after = after with { Time = b.Time };
        var f = b.Time > a.Time ? Math.Clamp((time - a.Time) / (b.Time - a.Time), 0, 1) : 0;
        int early = a.Curve & 0xff, late = b.Curve >> 8 & 0xff;
        var value = early == Hold ? a.Value : late == Hold ? b.Value : early == late ? Curve(late, before, a, b, after, f)
            : Curve(early, before, a, b, after, f) is var x ? x + (Curve(late, before, a, b, after, f) - x) * f : 0;
        return Math.Clamp(value, 0, 1);
    }

    const int Hold = 15;
    static readonly string[] Names =
        ["default", "catmullrom_normalize_x", "easein", "easeout", "easeinout", "bspline", "linear_interp", "kochanek", "kochanek_early", "kochanek_late", "simple_cubic", "catmullrom", "catmullrom_normalize",
            "catmullrom_tangent", "exponential_decay", "hold"];

    /// <summary>"curve_easein_to_curve_easeout" → its number.</summary>
    internal static int Curve(string name)
    {
        if (!name.StartsWith("curve_", StringComparison.OrdinalIgnoreCase) || name.IndexOf("_to_curve_", StringComparison.OrdinalIgnoreCase) is not (> 5 and var middle)) return 0;
        static int Find(string s) => Math.Max(0, Array.FindIndex(Names, n => n.Equals(s, StringComparison.OrdinalIgnoreCase)));
        return Find(name[6..middle]) << 8 | Find(name[(middle + 10)..]);
    }

    /// <summary>Interpolator_CurveInterpolate. The Kochanek ones, the cubic and the tangent spline (one sample in thousands) go as the usual spline.</summary>
    static float Curve(int type, ChoreoSample a, ChoreoSample b, ChoreoSample c, ChoreoSample d, float f)
    {
        float Lerp(float t) => b.Value + (c.Value - b.Value) * t;
        switch (type)
        {
            case 2: return Lerp(MathF.Sin(MathF.PI * f / 2));
            case 3: return Lerp(1 - MathF.Sin(MathF.PI * f / 2 + MathF.PI / 2));
            case 4: return Lerp(f * f * (3 - 2 * f));
            case 5: return (a.Value * (1 - f) * (1 - f) * (1 - f) + b.Value * (3 * f * f * f - 6 * f * f + 4) + c.Value * (-3 * f * f * f + 3 * f * f + 3 * f + 1) + d.Value * f * f * f) / 6;
            case 6: return Lerp(f);
            case 14: return Lerp(1 - MathF.Pow(0.001f, f));
        }
        float dt = c.Time - b.Time, from = a.Value, to = d.Value;
        if (type != 11 && dt != 0)
        {
            // Spline_Normalize: as if the neighbours were as far away as these two are from each other.
            if (a.Time != b.Time) from = b.Value + (a.Value - b.Value) * (dt / (b.Time - a.Time));
            if (d.Time != c.Time) to = c.Value + (d.Value - c.Value) * (dt / (d.Time - c.Time));
        }
        return Spline(from, b.Value, c.Value, to, f);
    }

    /// <summary>Catmull_Rom_Spline.</summary>
    public static float Spline(float a, float b, float c, float d, float t) =>
        0.5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (-a + 3 * b - 3 * c + d) * t * t * t);
}
