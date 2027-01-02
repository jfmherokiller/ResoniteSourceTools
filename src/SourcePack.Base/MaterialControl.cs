using System.Globalization;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CMaterialModifyControl: changes a value of one material, on the thing it hangs on only. Maps do it to pictures with several frames: the screens of an eye scanner or a small
/// teleporter. Those come with the prop like its skins, one look per frame (<see cref="Look"/>). Of the other values only $warpparam does something: the vortigaunts of
/// Episode One bend out of sight with it (0 = there, 1 = gone), and here they come and go halfway through.
/// </summary>
public sealed class MaterialControlLogic : EntityLogic
{
    const int Most = 64;
    int first, last;
    double since;
    float rate;
    bool again;
    (int Number, double Seconds)? film;

    /// <summary>Pictures that follow each other too fast to tell every player of each. They come as one look that plays by itself, over and over.</summary>
    public readonly record struct Run(int First, int Last, float Rate);
    const float Fast = 20;
    /// <summary>Looks from here on are <see cref="Run"/>s.</summary>
    public const int FirstRun = 500;

    /// <summary>What is to be seen now: a frame, or a film.</summary>
    public int Shown => film is var (number, seconds) && Now - since < seconds ? number : Frame;

    /// <summary>The frame it shows now.</summary>
    public int Frame
    {
        get
        {
            if (rate <= 0 || last == first) return first;
            var (n, count) = ((long)((Now - since) * rate + 1e-6), Math.Abs(last - first) + 1);
            return first + Math.Sign(last - first) * (int)(again ? n % count : Math.Min(n, count - 1));
        }
    }

    /// <summary>The number of the look with that frame, next to the skins' own numbers.</summary>
    public static int Look(int skin, int frame) => 1000 * (skin + 1) + frame;

    /// <summary>What a map's outputs will ever have it show; null = nothing that changes.</summary>
    public static (SimEntity On, string Material, IReadOnlyCollection<int> Frames, IReadOnlyList<Run> Runs)? Shows(LogicWorld world, SimEntity control)
    {
        if (control.Logic is not MaterialControlLogic || !IsFrame(control) || control.Get("materialName") is not { Length: > 0 } material || control.Get("parentname")?.Split(',')[0] is not { Length: > 0 } parent || world.Find(parent) is not { } on) return null;
        var frames = new SortedSet<int> { 0 };
        var runs = Runs(world, control);
        foreach (var (input, value) in Asked(world, control))
            if (input == "setmaterialvar") frames.Add(Number(value));
            else if (Parse(input, value) is var (from, to, rate, again))
            {
                if (IsFast(input, from, to, rate, again)) { frames.Add(from); frames.Add(to); }
                else for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++) frames.Add(i);
            }
        return frames.Count > 1 || runs.Count > 0 ? (on, material, [.. frames.Take(Most)], runs) : null;
    }

    /// <summary>What the map's outputs will tell it.</summary>
    static IEnumerable<(string Input, string Value)> Asked(LogicWorld world, SimEntity control)
    {
        foreach (var e in world.Entities)
            foreach (var c in e.Source?.Outputs ?? [])
                if (c.Parameter is { } value && c.Input.ToLowerInvariant() is "setmaterialvar" or "startanimsequence" or "startfloatlerp" && world.Find(c.Target, null, e).Contains(control)) yield return (c.Input.ToLowerInvariant(), c.Parameter!);
    }

    static List<Run> Runs(LogicWorld world, SimEntity control)
    {
        var found = new List<Run>();
        foreach (var (input, value) in Asked(world, control))
            if (Parse(input, value) is var (from, to, rate, again) && IsFast(input, from, to, rate, again) && !found.Contains(new(from, to, rate))) found.Add(new(from, to, rate));
        return found;
    }

    /// <summary>A sequence that plays once has to start at its start, so it's told frame by frame. Lerps are started over by a timer as soon as they end (Portal's clock).</summary>
    static bool IsFast(string input, int from, int to, float rate, bool again) => rate > Fast && from != to && (again || input == "startfloatlerp");

    static (int First, int Last, float Rate, bool Again)? Parse(string input, string value) => input switch { "startanimsequence" => Film(value), "startfloatlerp" => Lerp(value), _ => null };

    /// <summary>"from to seconds wrap"; the engine doesn't do the last one (MaterialModifyControl.cpp).</summary>
    static (int First, int Last, float Rate, bool Again)? Lerp(string s)
    {
        if (s.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not [var a, var b, var c, _, ..]) return null;
        var from = Number(a);
        var to = Math.Clamp(Number(b), Math.Max(0, from - Most + 1), from + Most - 1);
        return (from, to, (Math.Abs(to - from) + 1) / Math.Max((float)IoValue.Atof(c), 0.01f), false);
    }

    bool Warps => "$warpparam".Equals(Key("materialVar"), StringComparison.OrdinalIgnoreCase);

    void Bend(bool gone)
    {
        if (Key("parentname")?.Split(',')[0] is not { Length: > 0 } name || World.Find(name) is not { } on) return;
        World.Accept(on, gone ? "DisableDraw" : "EnableDraw", IoValue.Void, null, null);
        Effect("warp", $"{on} {(gone ? "gone" : "there")}");
    }

    static bool IsFrame(SimEntity e) => e.Get("materialVar") is "$frame";
    static int Number(string s) => Math.Clamp((int)IoValue.Atof(s), 0, 999);

    /// <summary>"first last frames-a-second wrap".</summary>
    static (int First, int Last, float Rate, bool Again)? Film(string s) =>
        s.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var a, var b, var c, var d, ..] && Number(a) is var from ? (from, Math.Clamp(Number(b), from, from + Most - 1), (float)IoValue.Atof(c), Number(d) != 0) : null;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startfloatlerp": // "from to seconds wrap"
                if (Warps && d.Value.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var target, var time, ..])
                {
                    var gone = IoValue.Atof(target) >= 0.5;
                    Think(Math.Clamp(IoValue.Atof(time), 0, 60) / 2, () => Bend(gone), "warp");
                }
                else if (IsFrame(Self)) Play("startfloatlerp", d.Value.Text);
                return true;
            // Alyx is at 1 while she is held, and seen all the same: only a 0 says something.
            case "setmaterialvar" when Warps && IoValue.Atof(d.Value.Text) == 0: CancelThink("warp"); Bend(false); return true;
            case "setmaterialvar" when !IsFrame(Self): return true;
            case "setmaterialvar" when IsFrame(Self):
                (first, rate, film) = (Number(d.Value.Text), 0, null);
                Effect("frame", first.ToString(CultureInfo.InvariantCulture));
                return true;
            case "startanimsequence" when Film(d.Value.Text) is not null:
                Play("startanimsequence", d.Value.Text);
                return true;
        }
        return false;
    }

    List<Run>? runs;
    string? told;

    void Play(string input, string value)
    {
        if (Parse(input, value) is not var (from, to, speed, wrap)) return;
        (first, last, rate, again, since, film) = (from, to, speed, wrap, Now, null);
        // A moment longer than it takes, so that it goes on when a timer starts it over.
        if (IsFast(input, from, to, speed, wrap) && (runs ??= Runs(World, Self)).IndexOf(new(from, to, speed)) is >= 0 and var number)
            film = (FirstRun + number, wrap ? double.PositiveInfinity : (Math.Abs(to - from) + 1) / speed + 0.15);
        if (told != value) Effect("film", told = value);
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["frame"] = Frame.ToString(CultureInfo.InvariantCulture) };
}

public partial class MaterialModifyControlHandler { public override EntityLogic CreateLogic(SimEntity entity) => new MaterialControlLogic(); }
