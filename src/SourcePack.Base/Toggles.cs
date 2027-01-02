using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CTextureToggle (env_texturetoggle.cpp): which picture of their textures things show, such as Portal 2's signs by the doors and the dotted lines that lead there. Brushes and overlays only;
/// the converter makes each picture a look like a skin, numbered as the map counts them.
/// </summary>
public sealed class TextureToggleLogic : EntityLogic
{
    /// <summary>As many as are made. Whoever counts on comes round to the first again after the texture's last one; the converter knows how many it has (MapLogicData.PictureCounts).</summary>
    const int Most = 64;

    /// <summary>What a toggle may ever show on its 'target'; null = always the same.</summary>
    public static IReadOnlyCollection<int>? Shows(LogicWorld world, SimEntity toggle)
    {
        if (toggle.Logic is not TextureToggleLogic) return null;
        var found = new SortedSet<int> { 0 };
        foreach (var e in world.Entities)
            foreach (var c in e.Source?.Outputs ?? [])
            {
                if (c.Input.Equals("IncrementTextureIndex", StringComparison.OrdinalIgnoreCase)) { if (world.Find(c.Target, null, e).Contains(toggle)) return [.. Enumerable.Range(0, Most)]; }
                // Without a number the one that caused it says which (a counter, a remap).
                else if (c.Input.Equals("SetTextureIndex", StringComparison.OrdinalIgnoreCase) && world.Find(c.Target, null, e).Contains(toggle))
                    if (c.Parameter is { Length: > 0 } n) found.Add(Math.Max(0, IoValue.Atoi(n))); else return [.. Enumerable.Range(0, Most)];
            }
        return found.Count > 1 ? found : null;
    }

    protected override bool Input(string input, InputData d)
    {
        var next = input.Equals("IncrementTextureIndex", StringComparison.OrdinalIgnoreCase);
        if (!next && !input.Equals("SetTextureIndex", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var e in Key("target") is { Length: > 0 } name ? World.Find(name, null, null) : []) e.Look = next ? e.Look + 1 : Math.Max(0, d.Value.AsInt);
        Effect("picture", next ? "the next" : d.Value.ToString());
        return true;
    }
}

/// <summary>CRopeKeyframe (rope.cpp): broken, it lets go at its far end and hangs down from its near one.</summary>
public sealed class RopeLogic : EntityLogic
{
    public const int Whole = 0, Broken = 1;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "break":
                if (!Bool("Breakable") || Self.Look == Broken) return true;
                Self.Look = Broken;
                Effect("breaks");
                return true;
            case "setscrollspeed" or "setforce": return true;
        }
        return false;
    }
}

/// <summary>CPhysicsSpring: the host has the physics and reads the numbers from the keys.</summary>
public sealed class SpringLogic : EntityLogic
{
    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setspringconstant": Self.Set("constant", d.Value.ToString()); return true;
            case "setspringdamping": Self.Set("damping", d.Value.ToString()); return true;
            case "setspringlength": Self.Set("length", d.Value.ToString()); return true;
        }
        return false;
    }
}

public partial class EnvTexturetoggleHandler { public override EntityLogic CreateLogic(SimEntity entity) => new TextureToggleLogic(); }
public partial class MoveRopeHandler { public override EntityLogic CreateLogic(SimEntity entity) => new RopeLogic(); }
public partial class KeyframeRopeHandler { public override EntityLogic CreateLogic(SimEntity entity) => new RopeLogic(); }
public partial class PhysSpringHandler { public override EntityLogic CreateLogic(SimEntity entity) => new SpringLogic(); }
