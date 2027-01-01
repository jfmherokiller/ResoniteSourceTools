using System.Globalization;
using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceFormats.Materials;
using SourceFs;
using SourceGltf;
using SourcePack.Base;

namespace SourceImport;

/// <summary>
/// The screens of scripts/vgui_screens.txt whose layout is a file (type "infra_screen_panel"): pictures (MaterialImage) and plain boxes (Panel). Text and buttons aren't shown. Screens of other
/// types are drawn by the game's code.
/// </summary>
public sealed class MapPanels
{
    const string FromFile = "infra_screen_panel", White = "vgui/white";
    readonly Dictionary<int, (ScreenPanels Screen, string Names)> of = [];
    public ScreenPanels? Of(Entity e) => of.TryGetValue(e.Index, out var s) ? s.Screen : null;

    public static MapPanels Read(EntityLump lump, MountedFileSystem fs, string map, GapList? gaps)
    {
        var found = new MapPanels();
        List<KvNode>? list = null;
        foreach (var e in lump.Entities)
        {
            if (!e.ClassName.Equals("vgui_screen", StringComparison.OrdinalIgnoreCase) || e.Get("panelname") is not { Length: > 0 } name) continue;
            list ??= Parse(fs, "scripts/vgui_screens.txt").SelectMany(n => n.Children).ToList();
            if (list.FirstOrDefault(n => n.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } screen || !string.Equals(screen.Find("type")?.Value, FromFile, StringComparison.OrdinalIgnoreCase) || screen.Find("resfile")?.Value is not { Length: > 0 } file) continue;
            var told = lump.Entities.SelectMany(x => x.Outputs).Where(c => c.Input.Equals("ShowPanel", StringComparison.OrdinalIgnoreCase) || c.Input.Equals("HidePanel", StringComparison.OrdinalIgnoreCase))
                .Where(c => c.Target.Equals(e.TargetName, StringComparison.OrdinalIgnoreCase)).Select(c => c.Parameter?.Trim() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parts = new List<(string Name, float Depth, bool Visible, ScreenPanels.Part Part)>();
            var left = new SortedSet<string>();
            foreach (var p in Parse(fs, file).SelectMany(n => n.Children).Where(n => n.IsBlock))
            {
                float Number(string key) => float.TryParse(p.Find(key)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
                var box = Color(p.Find("bgColor_override")?.Value);
                var (material, color) = p.Find("ControlName")?.Value?.ToLowerInvariant() switch
                {
                    "materialimage" => (p.Find("material")?.Value?.Replace('\\', '/'), Color(p.Find("drawcolor")?.Value) ?? Vector4.One),
                    "panel" when box is not null && p.Find("paintBackground")?.Value != "0" => (White, box.Value),
                    _ => (null, default),
                };
                if (material is not { Length: > 0 }) { if (p.Find("ControlName")?.Value is { } kind) left.Add(kind.ToLowerInvariant()); continue; }
                parts.Add((p.Key, Number("zpos"), p.Find("visible")?.Value != "0", new(material, Number("xpos"), Number("ypos"), Number("wide"), Number("tall"), color)));
            }
            if (left.Count > 0) gaps?.Add("screen", $"parts that aren't shown: {string.Join(", ", left)}", $"{map}: {name}", file);
            parts = [.. parts.OrderBy(p => p.Depth)];
            var changing = parts.Where(p => told.Contains(p.Name)).ToList();
            List<ScreenPanels.Part> Look(string? on) => [.. parts.Where(p => told.Contains(p.Name) ? p.Name == on : p.Visible).Select(p => p.Part)];
            if (parts.Count == 0) continue;
            float Pixels(string key, float otherwise) => float.TryParse(screen.Find(key)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : otherwise;
            found.of[e.Index] = (new(Pixels("pixelswide", 240), Pixels("pixelshigh", 160), [.. changing.Select(p => Look(p.Name)), Look(null)]), string.Join(' ', changing.Select(p => (p.Visible ? "+" : "") + p.Name)));
        }
        return found;
    }

    public string[][] Fill(string[][] entities, EntityLump lump) =>
        [.. entities.Select((e, i) => i < lump.Entities.Count && of.TryGetValue(lump.Entities[i].Index, out var s) ? [.. e, PanelScreenLogic.PanelsKey, s.Names] : e)];

    static List<KvNode> Parse(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(SourcePath.Normalize(path));
        return s is null ? [] : KeyValuesText.Parse(new StreamReader(s).ReadToEnd());
    }

    static Vector4? Color(string? text)
    {
        var v = (text ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(t => float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f / 255 : -1).ToArray();
        return v.Length >= 3 && v.All(f => f >= 0) ? new(v[0], v[1], v[2], v.Length > 3 ? v[3] : 1) : null;
    }
}
