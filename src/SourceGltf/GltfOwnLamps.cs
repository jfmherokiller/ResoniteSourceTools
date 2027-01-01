using System.Globalization;
using System.Numerics;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;

namespace SourceGltf;

/// <summary>
/// Black Mesa's newLight_Point and newLight_Spot: lamps that the game adds while it draws, so nothing of them is in the map's own light, and rooms that count on them come out dark.
/// On the map's surfaces they are additive layers like env_projectedtexture's; for props and people they are added to the lights vrad left, where everything else already looks.
/// The game's code is closed. That 'Intensity' falls with the square of the distance and ends at 'Range' is a guess: it gives every lamp of the five maps at hand a light between dim and full where it
/// hits the nearest wall. That a pitch of -90 is down, as with light_spot, can be seen: those lamps sit under ceilings.
/// </summary>
public sealed partial class GltfExporter
{
    static readonly string[] OwnInputs = ["TurnOn", "TurnOff", "Toggle", "SetIntensityForLight", "Kill"];
    /// <summary>A lamp this close doesn't get any brighter.</summary>
    const float NoNearer = 24;
    const float OwnArea = 1024;

    /// <summary>Lamps that go on and off together, or never do.</summary>
    sealed record OwnLamps(int Style, bool Switched, WorldLight[] Lights);

    /// <summary>Their style is <see cref="ProjectedStyles"/> plus the number of the group's first one, which says whether they are on.</summary>
    List<OwnLamps> FindOwnLamps(EntityLump lump)
    {
        var commands = lump.Entities.SelectMany(e => e.Outputs).Where(o => OwnInputs.Contains(o.Input, StringComparer.OrdinalIgnoreCase)).ToList();
        var groups = new Dictionary<string, (int Style, bool Switched, List<WorldLight> Lights)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in lump.Entities)
        {
            var isSpot = e.ClassName.Equals("newLight_Spot", StringComparison.OrdinalIgnoreCase);
            if (!isSpot && !e.ClassName.Equals("newLight_Point", StringComparison.OrdinalIgnoreCase) || !e.TryGetVector("origin", out var at)) continue;
            float Number(string key, float otherwise) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;
            if (e.Get("parentname") is { Length: > 0 }) { Gaps.Add("lamp", "carried along by something else", $"{e}"); continue; }
            var own = e.TargetName is { } name ? commands.Where(o => EntityTarget.NamesMatch(o.Target, name)).ToList() : [];
            var on = Number("Enabled", 1) != 0;
            // Some are at 0 until the map turns them up.
            var strong = Number("Intensity", 0);
            if (strong <= 0) strong = own.Where(o => o.Input.Equals("SetIntensityForLight", StringComparison.OrdinalIgnoreCase)).Select(o => (float.TryParse(o.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0)).DefaultIfEmpty(0).Max();
            var range = Math.Clamp(Number("Range", 0), 0, 4000);
            if (strong <= 0 || range < 8 || !on && own.Count == 0) continue;
            var words = (e.Get("LightColor") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => float.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 255) / 255 : 1).ToArray();
            var color = words is [var r, var g, var b, ..] ? new Vector3(MapLighting.SrgbToLinear(r), MapLighting.SrgbToLinear(g), MapLighting.SrgbToLinear(b)) : Vector3.One;
            e.TryGetVector("angles", out var angles);
            var key = own.Count > 0 ? $"{e.TargetName} {on}" : $" {MathF.Floor(at.X / OwnArea)} {MathF.Floor(at.Y / OwnArea)}";
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = (ProjectedStyles + e.Index, own.Count > 0, []);
            static float Cone(float degrees) => MathF.Cos(Math.Clamp(degrees, 1, 179) * MathF.PI / 360);
            group.Lights.Add(new(at, color * strong, Rotate(angles with { X = -angles.X }, Vector3.UnitX), isSpot ? WorldLightType.Spot : WorldLightType.Point, group.Style,
                Cone(Number("theta", 45)), Cone(Number("phi", 60)), 1, range, NoNearer * NoNearer, 0, 1, false));
        }
        return [.. groups.Values.Select(g => new OwnLamps(g.Style, g.Switched, [.. g.Lights]))];
    }

    sealed class Bulbs(WorldLight[] lights, BspTree tree, Vector3 offset) : IBeam
    {
        public float Side { get; } = Math.Clamp(lights.Min(l => l.Radius) / 5, 20, 80);
        public Vector3 On(Vector3 p, Vector3 normal)
        {
            var sum = Vector3.Zero;
            foreach (var l in lights) sum += tree.LightOn(l, p + offset, normal);
            return MathF.Max(sum.X, MathF.Max(sum.Y, sum.Z)) < LeastSpot ? Vector3.Zero : sum;
        }
        public bool Reaches(Vector3 p, float radius) => Array.Exists(lights, l => Vector3.Distance(l.Origin, p + offset) < l.Radius + radius);
        public bool Before(Vector3 point, Vector3 normal) => Array.Exists(lights, l => Vector3.Dot(l.Origin - point - offset, normal) > 0);
    }

    List<OwnLamps> ownLamps = [];

    /// <summary>On the world and on what is built of its brushes, where that stands when the map starts.</summary>
    void AddOwnLamps(EntityLump lump, BspGeometry g, MapLighting light, BspTree tree, BspDisplacements? disps, SkyRoom? sky, NodeBuilder root)
    {
        void Add(OwnLamps lamps, int model, Vector3 offset, string name, Func<NodeBuilder> parent)
        {
            if (Spotlight(new Bulbs(lamps.Lights, tree, offset), g, light, disps, name, model) is not { } mesh) return;
            mesh.AddTo(scene, parent().CreateNode(lamps.Switched ? $"{LampNode}{lamps.Style}" : "lamps"));
            meshes++; instances++;
        }
        foreach (var lamps in ownLamps)
        {
            if (lamps.Lights.All(l => sky?.Contains(l.Origin) == true)) continue;
            Add(lamps, 0, default, $"own lamps {lamps.Style}", () => root);
            foreach (var e in lump.Entities)
            {
                if (ModelKey(e) is not ['*', .. var number] || !int.TryParse(number, out var model) || model <= 0 || model >= g.Models.Count || !IsSolidLook(e, lump)) continue;
                e.TryGetVector("origin", out var origin);
                e.TryGetVector("angles", out var angles);
                if (angles != Vector3.Zero) continue;
                Add(lamps, model, origin, $"own lamps {lamps.Style} {e.Index}", () => EntityNode(e));
            }
        }
    }

    static bool IsSolidLook(Entity e, EntityLump lump) => e.Get("rendermode") is null or "" or "0" && !IsClear(e, lump);
}
