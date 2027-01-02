using System.Globalization;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>Damage done by people's weapons and by things that were thrown (CBreakable::OnTakeDamage, CBreakableProp::OnTakeDamage).</summary>
public static class Damage
{
    public const int Crush = 0x1, Club = 0x80, PhysGun = 0x800000;
    /// <summary>func_breakdmg_club, for what has no model to say so.</summary>
    const float ClubOnBrushes = 1.5f;

    /// <summary>Whether it can be broken at all by what hits it.</summary>
    public static bool Breaks(SimEntity e) => !e.Removed && e.Logic is BreakableLogic or PhysicsPropLogic or DynamicPropLogic;

    /// <summary>Whether it goes by gGlassImpactDamageTable: scripts/propdata.txt gives that to Glass.Small, Pottery.Small and Glass.Window, which brushes name by number (pFGDPropData).</summary>
    public static bool IsGlass(SimEntity e) => e.ClassName.StartsWith("func_", StringComparison.OrdinalIgnoreCase) ? e.Int("propdata") is 16 or 20 or 24 : "glass".Equals(e.Get(BreakingProp.TableKey), StringComparison.OrdinalIgnoreCase);

    /// <param name="force">How hard it was hit, in kg x units/s: some things are only held until then ('forcetoenablemotion').</param>
    public static bool Deal(LogicWorld world, SimEntity target, float points, int kind, SimEntity by, float force = 0)
    {
        if (!Breaks(target) || points < target.Int("minhealthdmg")) return false;
        if (target.Get("damagefilter") is { Length: > 0 } name && world.Find(name)?.Logic is FilterLogic filter && !(filter is DamageTypeFilterLogic type ? type.Lets(kind) : filter.Passes(by))) return false;
        if ((kind & Club) != 0) points *= target.ClassName.StartsWith("func_", StringComparison.OrdinalIgnoreCase) ? ClubOnBrushes : target.Float(BreakingProp.ClubKey) is > 0 and var times ? times : 1;
        world.Signal(target, string.Create(CultureInfo.InvariantCulture, $"Damage:{points:0.##} {force:0}"), by);
        return true;
    }

    internal static (int Points, float Force)? Read(string signal)
    {
        if (!signal.StartsWith("Damage:", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = signal[7..].Split(' ');
        return ((int)IoValue.Atof(parts[0]), parts.Length > 1 ? (float)IoValue.Atof(parts[1]) : 0);
    }
}
