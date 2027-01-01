using System.Globalization;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>CSceneListManager: scenes (and lists of them) in their order. Once one starts, those before it are gone for good.</summary>
public sealed class SceneListLogic : EntityLogic
{
    const int Most = 16;

    IEnumerable<SimEntity?> Listed => Enumerable.Range(0, Most).Select(i => Key(string.Create(CultureInfo.InvariantCulture, $"scene{i}")) is { Length: > 0 } n ? World.Find(n) : null);

    public void Started(SimEntity scene)
    {
        var listed = Listed.ToList();
        var at = listed.LastIndexOf(scene);
        if (at < 0) return;
        foreach (var e in listed.Take(at)) End(e, scene);
        foreach (var list in World.Entities.Where(e => !e.Removed && e != Self).Select(e => e.Logic).OfType<SceneListLogic>().ToList()) list.Started(Self);
    }

    void End(SimEntity? e, SimEntity? but = null)
    {
        if (e is null || e.Removed || e == but) return;
        if (e.Logic is SceneListLogic list) list.Shutdown(); else if (e.Logic is SceneLogic) World.Remove(e);
    }

    void Shutdown()
    {
        foreach (var e in Listed.ToList()) if (e != Self) End(e);
        Remove();
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Shutdown", StringComparison.OrdinalIgnoreCase)) return false;
        Shutdown();
        return true;
    }
}
