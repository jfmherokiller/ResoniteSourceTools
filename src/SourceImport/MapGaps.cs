using SourceEntities;
using SourceFormats;
using SourceFormats.Choreo;
using SourceFs;
using SourcePack.HalfLife2;
using SourcePacks;

namespace SourceImport;

/// <summary>What a map's entities need that nothing does yet.</summary>
static class MapGaps
{
    /// <summary>Classes that are read and maybe simulated but that nobody sees or hears yet. Take them out as they get done.</summary>
    static readonly HashSet<string> NotShown = new(StringComparer.OrdinalIgnoreCase)
    {
        "env_spritetrail", "env_laser", "env_lightglow", "env_smokestack", "env_smoketrail", "env_dustpuff", "env_splash",
        "env_bubbles", "env_embers", "env_shooter", "env_funnel", "env_particlescript", "env_fog_controller", "env_projectedtexture", "env_shake", "env_fade", "env_screenoverlay", "env_screeneffect", "env_message",
        "env_credits", "env_hudhint", "env_wind", "func_dustmotes", "func_dustcloud", "func_precipitation", "func_smokevolume", "func_rotating_water",
        "func_water_analog", "point_message", "vgui_screen", "game_text", "color_correction", "color_correction_volume",
        "phys_constraint", "phys_thruster", "trigger_hurt", "trigger_push", "npc_maker",
    };

    public static void Note(GapList gaps, EntityLump lump, PackSet packs, MountedFileSystem fs)
    {
        foreach (var g in lump.Entities.GroupBy(e => e.ClassName, StringComparer.OrdinalIgnoreCase))
        {
            if (g.Key.Equals("env_cubemap", StringComparison.OrdinalIgnoreCase)) continue; // its picture is in the map; counted as $envmap
            var known = packs.Handlers.ContainsKey(g.Key);
            if (known && !NotShown.Contains(g.Key)) continue;
            var first = g.First();
            var keys = first.KeyValues.Where(k => k.Value.Length is > 0 and < 80 && k.Key is not ("classname" or "hammerid" or "origin")).Take(14).Select(k => $"{k.Key}={k.Value}");
            gaps.Add(known ? "entity not shown" : "entity unknown", g.Key.ToLowerInvariant(), g.Count(), string.Join(" ", keys), first.Get("model") is ['m', ..] m ? m.ToLowerInvariant() : null);
        }
        Models(gaps, lump, fs);
        Panels(gaps, lump, fs);
        Clothes(gaps, lump, fs);
    }

    /// <summary>INFRA: who wears what. The files named by the map, and those that look like the appearance scripts its .fgd mentions.</summary>
    static void Clothes(GapList gaps, EntityLump lump, MountedFileSystem fs)
    {
        var people = lump.Entities.Where(e => e.Get("shirtcolorfile") is { Length: > 0 } || e.Get("customization") is { Length: > 0 }).ToList();
        if (people.Count == 0) return;
        var files = people.SelectMany(e => new[] { "shirtcolorfile", "haircolorfile", "eyecolorfile" }.Select(e.Get)).OfType<string>().Where(f => f.Length > 0).Select(f => f.Replace('\\', '/').ToLowerInvariant())
            .Concat(fs.Enumerate("scripts", "txt").Where(f => Path.GetFileName(f) is var n && (n.Contains("appearance", StringComparison.OrdinalIgnoreCase) || n.Contains("person", StringComparison.OrdinalIgnoreCase) || n.Contains("customiz", StringComparison.OrdinalIgnoreCase))))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(20);
        foreach (var f in files) gaps.Add("clothes", f, string.Join(" ", people.Select(e => e.TargetName).OfType<string>().Distinct().Take(8)), f);
    }

    /// <summary>Pictures the game's code shows on a screen in the map, such as the slides of INFRA's meeting: which file is which isn't in the map.</summary>
    static void Panels(GapList gaps, EntityLump lump, MountedFileSystem fs)
    {
        var panels = lump.Entities.Where(e => e.ClassName.Equals("vgui_screen", StringComparison.OrdinalIgnoreCase)).Select(e => e.Get("panelname")).OfType<string>().Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (panels.Count == 0) return;
        var files = fs.Enumerate("materials", "vmt").Concat(fs.Enumerate("resource", "res")).Concat(fs.Enumerate("scripts", "res")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var panel in panels)
        {
            var word = panel.ToLowerInvariant().Split('_').Last().TrimEnd('s');
            var found = word.Length < 4 ? [] : files.Where(f => Path.GetFileName(f).Contains(word, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Take(40).ToList();
            gaps.Add("panel not shown", panel.ToLowerInvariant(), $"could be: {string.Join(" ", found)}", fs.Find("scripts/vgui_screens.txt") is null ? null : "scripts/vgui_screens.txt", found.FirstOrDefault(f => f.EndsWith($"/{panel}.res", StringComparison.OrdinalIgnoreCase)) ?? found.FirstOrDefault(f => f.EndsWith(".res", StringComparison.OrdinalIgnoreCase)) ?? found.FirstOrDefault());
        }
    }

    /// <summary>For items and people that show nothing because their model isn't known: the game's files that could be it.</summary>
    static void Models(GapList gaps, EntityLump lump, MountedFileSystem fs)
    {
        var wanted = lump.Entities.Where(e => (e.ClassName.StartsWith("item_", StringComparison.OrdinalIgnoreCase) || MapLogicData.IsCharacter(e)) && e.Get("model") is not { Length: > 0 }
            && (MapLogicData.DefaultModel(e) is not { } known || fs.Find(known) is null)).GroupBy(e => e.ClassName, StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return;
        var models = fs.Enumerate("models", "mdl").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in wanted)
        {
            // "npc_zombie_security" is models/zombies/zombie_guard.mdl or the like: the more of the words, the better.
            var words = g.Key.ToLowerInvariant().Replace("suitcharger", "charger").Replace("healthcharger", "charger").Split('_')[1..];
            var found = models.Where(m => !m.Contains("/gibs/", StringComparison.OrdinalIgnoreCase)).Select(m => (Model: m, Fits: words.Count(w => m.Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Where(m => m.Fits > 0).OrderByDescending(m => m.Fits).ThenBy(m => m.Model, StringComparer.Ordinal).Take(20).Select(m => m.Model).ToList();
            gaps.Add("model not known", g.Key.ToLowerInvariant(), g.Count(), $"could be: {string.Join(" ", found)}");
        }
    }

    public static void Note(GapList gaps, string name, ChoreoScene scene, Func<string, bool> done)
    {
        foreach (var g in scene.Events.Where(e => !done(e.Type)).GroupBy(e => e.Type)) gaps.Add("scene event", g.Key, g.Count(), $"{name}: {g.First().Actor} {g.First().Param}".TrimEnd(), name);
    }
}
