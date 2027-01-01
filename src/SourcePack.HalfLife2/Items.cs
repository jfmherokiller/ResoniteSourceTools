using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// CItem (item_world.cpp): taken by walking into it. There is no health, armour or ammunition here, so only what the map waits for is taken: the suit, and whatever has something
/// connected to it. The rest stays lying around to look at.
/// </summary>
public sealed class ItemLogic : EntityLogic
{
    public static readonly string[] Classes =
    [
        "item_suit", "item_battery", "item_healthkit", "item_healthvial", "item_ammo_pistol", "item_ammo_pistol_large", "item_ammo_smg1", "item_ammo_smg1_large", "item_ammo_smg1_grenade", "item_ammo_ar2",
        "item_ammo_ar2_large", "item_ammo_ar2_altfire", "item_ammo_357", "item_ammo_357_large", "item_ammo_crossbow", "item_box_buckshot", "item_rpg_round",
        "weapon_crowbar", "weapon_pistol", "weapon_357", "weapon_smg1", "weapon_ar2", "weapon_shotgun", "weapon_crossbow", "weapon_rpg", "weapon_frag", "weapon_physcannon", "weapon_stunstick", "weapon_slam", "weapon_bugbait",
    ];
    public static readonly string[] BlackMesaClasses = ["item_weapon_glock", "item_weapon_crowbar", "item_weapon_357", "item_weapon_mp5", "item_weapon_shotgun", "item_ammo_glock", "item_ammo_mp5", "item_longjump"];

    // Half a player and the 24 units an item's box is larger than its model. The suit stands in the middle of a container whose shell here doesn't open as far as its picture.
    const float Reach = 44, SuitReach = 72, Above = 72 + 24, Below = 40;
    const double Step = 0.1;

    bool IsSuit => Self.ClassName.Equals("item_suit", StringComparison.OrdinalIgnoreCase);

    protected override void Activate()
    {
        if (IsSuit || Self.Connections.Exists(c => c.Output.StartsWith("OnPlayer", StringComparison.OrdinalIgnoreCase) || c.Output.Equals("OnCacheInteraction", StringComparison.OrdinalIgnoreCase))) Think(Step, Look, "touch");
    }

    void Look()
    {
        var at = Self.Vector("origin");
        foreach (var (who, feet, _, _) in World.Watchers)
        {
            var d = at - feet;
            if (new Vector2(d.X, d.Y).Length() > (IsSuit ? SuitReach : Reach) || d.Z > Above || d.Z < -Below) continue;
            Fire("OnCacheInteraction", who);
            Effect("item", "taken");
            Fire("OnPlayerTouch", who);
            Fire("OnPlayerPickup", who); // Black Mesa's name for it
            Remove();
            return;
        }
        Think(Step, Look, "touch");
    }
}

sealed class ItemHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnPlayerTouch", "void"), new("OnPlayerPickup", "void"), new("OnCacheInteraction", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new ItemLogic();
}

/// <summary>path_corner (pathcorner.cpp): a point of a path. People who have one as their 'target' walk along it from the start, others when an aiscripted_schedule sends them.</summary>
public sealed class PathCornerLogic : EntityLogic
{
    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setnextpathcorner": Self.Set("target", d.Value.Text ?? ""); return true;
            case "inpass": Fire("OnPass", d.Activator); return true;
        }
        return false;
    }

    /// <summary>
    /// Sends somebody to a corner and on to the ones after it, for as long as there are any: a ring is walked for ever. The next one is looked up on arrival, since maps change it. The engine ignores
    /// 'wait' for people.
    /// </summary>
    internal static void Send(CharacterLogic c, SimEntity goal, string movement, bool path)
    {
        if (c.Self.ClassName.EndsWith("scanner", StringComparison.OrdinalIgnoreCase)) c.FlySent(goal, path); else Send(c, goal, movement, path, c.World.Time, 0);
    }

    static void Send(CharacterLogic c, SimEntity goal, string movement, bool path, double since, int stops)
    {
        var at = goal.Vector("origin");
        if (!c.Flying && c.World.Options.Floor?.Invoke(at, 160) is { } ground) at.Z = ground;
        c.GoTo(at, movement, movement == CharacterLogic.Run, () =>
        {
            // Corners that lie in one place take no time; a ring of those would never end.
            stops = c.World.Time > since ? 0 : stops + 1;
            // The next stretch comes first: what the corner does may take them away.
            if (path && stops < 16 && goal.Get("target") is { Length: > 0 } t && c.World.Find(t) is { } next) Send(c, next, movement, true, c.World.Time, stops);
            else c.Keep(CharacterLogic.Idle);
            if (path) c.World.FireOutput(goal, "OnPass", IoValue.Void, c.Self);
        });
    }
}

sealed class PathCornerHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("SetNextPathCorner", "string"), new("InPass", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnPass", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new PathCornerLogic();
}
