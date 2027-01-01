using System.Globalization;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CMaterialModifyControl: changes a value of one material, on the thing it hangs on only. Maps do it to pictures with several frames: the screens of an eye scanner or a small
/// teleporter. Those come with the prop like its skins, one look per frame (<see cref="Look"/>). Other values than $frame aren't done.
/// </summary>
public sealed class MaterialControlLogic : EntityLogic
{
    const int Most = 32;
    int first, last;
    double since;
    float rate;
    bool again;

    /// <summary>The frame it shows now.</summary>
    public int Frame
    {
        get
        {
            if (rate <= 0 || last <= first) return first;
            var (n, count) = ((long)((Now - since) * rate + 1e-6), last - first + 1);
            return first + (int)(again ? n % count : Math.Min(n, count - 1));
        }
    }

    /// <summary>The number of the look with that frame, next to the skins' own numbers.</summary>
    public static int Look(int skin, int frame) => 1000 * (skin + 1) + frame;

    /// <summary>What a map's outputs will ever have it show; null = nothing that changes.</summary>
    public static (SimEntity On, string Material, IReadOnlyCollection<int> Frames)? Shows(LogicWorld world, SimEntity control)
    {
        if (control.Logic is not MaterialControlLogic || control.Get("materialName") is not { Length: > 0 } material || control.Get("parentname")?.Split(',')[0] is not { Length: > 0 } parent || world.Find(parent) is not { } on) return null;
        var frames = new SortedSet<int> { 0 };
        foreach (var e in world.Entities)
            foreach (var c in e.Source?.Outputs ?? [])
                if (c.Parameter is { } value && world.Find(c.Target, null, e).Contains(control))
                {
                    if (c.Input.Equals("SetMaterialVar", StringComparison.OrdinalIgnoreCase) && IsFrame(control)) frames.Add(Number(value));
                    else if (c.Input.Equals("StartAnimSequence", StringComparison.OrdinalIgnoreCase) && Film(value) is var (from, to, _, _)) for (var i = from; i <= to; i++) frames.Add(i);
                }
        return frames.Count > 1 ? (on, material, [.. frames.Take(Most)]) : null;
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
            case "setmaterialvar" when IsFrame(Self):
                (first, rate) = (Number(d.Value.Text), 0);
                Effect("frame", first.ToString(CultureInfo.InvariantCulture));
                return true;
            case "startanimsequence" when Film(d.Value.Text) is var (from, to, speed, wrap):
                (first, last, rate, again, since) = (from, to, speed, wrap, Now);
                Effect("film", d.Value.Text);
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["frame"] = Frame.ToString(CultureInfo.InvariantCulture) };
}

public partial class MaterialModifyControlHandler { public override EntityLogic CreateLogic(SimEntity entity) => new MaterialControlLogic(); }
