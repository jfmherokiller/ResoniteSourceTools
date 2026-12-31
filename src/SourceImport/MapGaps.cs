using System.Text;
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
        "env_spritetrail", "env_beam", "env_laser", "env_lightglow", "env_smokestack", "env_smoketrail", "env_steam", "env_spark", "env_fire", "env_explosion", "env_dustpuff", "env_splash",
        "env_bubbles", "env_embers", "env_shooter", "env_funnel", "env_particlescript", "env_sun", "env_fog_controller", "env_projectedtexture", "env_shake", "env_fade", "env_screenoverlay", "env_screeneffect", "env_message",
        "env_credits", "env_hudhint", "env_wind", "func_dustmotes", "func_dustcloud", "func_precipitation", "func_smokevolume", "func_monitor", "func_reflective_glass", "func_ladder", "func_useableladder", "func_rotating_water",
        "func_water_analog", "info_particle_system", "point_camera", "point_message", "vgui_screen", "game_text", "color_correction", "color_correction_volume",
        "prop_ragdoll", "phys_constraint", "phys_thruster", "trigger_hurt", "trigger_push", "npc_maker", "npc_template_maker",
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
        Particles(gaps, lump, fs);
        Models(gaps, lump, fs);
    }

    /// <summary>For items and people that show nothing because their model isn't known: the game's files that could be it.</summary>
    static void Models(GapList gaps, EntityLump lump, MountedFileSystem fs)
    {
        var wanted = lump.Entities.Where(e => (e.ClassName.StartsWith("item_", StringComparison.OrdinalIgnoreCase) || HalfLife2Pack.IsCharacter(e)) && e.Get("model") is not { Length: > 0 }
            && (MapLogicData.DefaultModel(e) is not { } known || fs.Find(known) is null)).GroupBy(e => e.ClassName, StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return;
        var models = fs.Enumerate("models", "mdl").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in wanted)
        {
            var word = g.Key[(g.Key.LastIndexOf('_') + 1)..].ToLowerInvariant().Replace("suitcharger", "charger").Replace("healthcharger", "charger");
            var found = models.Where(m => Path.GetFileName(m).Contains(word, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Take(12).ToList();
            gaps.Add("model not known", g.Key.ToLowerInvariant(), g.Count(), $"could be: {string.Join(" ", found)}");
        }
    }

    /// <summary>Which .pcf holds the effects a map names; the file names don't say.</summary>
    static void Particles(GapList gaps, EntityLump lump, MountedFileSystem fs)
    {
        var wanted = lump.Entities.Select(e => e.Get("effect_name")).OfType<string>().Where(n => n.Length > 0).GroupBy(n => n, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return;
        foreach (var path in fs.Enumerate("particles", "pcf").Distinct().Take(500))
        {
            if (wanted.Count == 0) return;
            using var s = fs.Open(path);
            if (s is null) continue;
            using var m = new MemoryStream();
            s.CopyTo(m);
            var text = Encoding.Latin1.GetString(m.GetBuffer(), 0, (int)m.Length);
            foreach (var name in wanted.Keys.Where(n => text.Contains(n + "\0", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                gaps.Add("particles", name.ToLowerInvariant(), wanted[name], null, path);
                wanted.Remove(name);
            }
        }
        foreach (var (name, n) in wanted) gaps.Add("particles", $"{name.ToLowerInvariant()} (in no .pcf)", n);
    }

    public static void Note(GapList gaps, string name, ChoreoScene scene, Func<string, bool> done)
    {
        foreach (var g in scene.Events.Where(e => !done(e.Type)).GroupBy(e => e.Type)) gaps.Add("scene event", g.Key, g.Count(), $"{name}: {g.First().Actor} {g.First().Param}".TrimEnd(), name);
    }
}
