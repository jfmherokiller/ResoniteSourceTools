using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

/// <summary>The sky_camera room: a miniature the engine draws behind the map, <see cref="Scale"/> times larger, around <see cref="Origin"/>.</summary>
internal sealed record SkyRoom(Vector3 Origin, float Scale, Func<Vector3, bool> Contains)
{
    public static SkyRoom? Find(BspTree tree, EntityLump? lump)
    {
        if (lump?.Entities.FirstOrDefault(e => e.ClassName.Equals("sky_camera", StringComparison.OrdinalIgnoreCase)) is not { } camera || !camera.TryGetVector("origin", out var origin)) return null;
        var leaf = tree.FindLeaf(origin);
        if (leaf < 0 || tree.Leaves[leaf] is { IsSolid: true } or { Area: 0 }) return null;
        var area = tree.Leaves[leaf].Area;
        // A room joined to the map isn't a separate sky.
        if (PlayerStart(lump) is { } start && tree.FindLeaf(start.Origin) is var s && s >= 0 && tree.Leaves[s].Area == area) return null;
        var scale = float.TryParse(camera.Get("scale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 16;
        return new(origin, scale, tree.InArea(area));
    }

    static readonly string[] Starts = ["info_player_start", "info_player_deathmatch", "info_player_combine", "info_player_rebel", "info_player_teamspawn",
        "info_player_counterterrorist", "info_player_terrorist", "info_survivor_position", "info_coop_spawn"];

    /// <summary>The first player start, single-player ones first; an info_player_start flagged "master" wins. Before all of them comes the seat a map puts the player in
    /// as it begins: INFRA's office has seven starts, and none is where its story begins (owner, 2026-12-31).</summary>
    public static (Vector3 Origin, float Yaw)? PlayerStart(EntityLump? lump)
    {
        foreach (var c in (lump?.Entities ?? []).Where(e => e.ClassName.Equals("logic_auto", StringComparison.OrdinalIgnoreCase)).SelectMany(e => e.Outputs))
            if (c.Output.Equals("OnMapSpawn", StringComparison.OrdinalIgnoreCase) && c.Delay <= 0 && c.Input.StartsWith("EnterVehicle", StringComparison.OrdinalIgnoreCase)
                && lump!.Entities.FirstOrDefault(e => c.Target.Equals(e.TargetName, StringComparison.OrdinalIgnoreCase)) is { } seat && seat.Get("parentname") is not { Length: > 0 } && seat.TryGetVector("origin", out var sits))
            {
                seat.TryGetVector("angles", out var faces);
                return (sits, faces.Y);
            }
        foreach (var name in Starts)
        {
            var found = (lump?.Entities ?? []).Where(e => e.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var start = found.FirstOrDefault(e => int.TryParse(e.Get("spawnflags"), out var f) && (f & 1) != 0) ?? found.FirstOrDefault();
            if (start is null || !start.TryGetVector("origin", out var origin)) continue;
            start.TryGetVector("angles", out var angles);
            return (origin, angles.Y);
        }
        return null;
    }
}

public sealed partial class GltfExporter
{
    /// <summary>Root of the collision meshes; importers turn them into colliders and hide them.</summary>
    public const string CollisionNode = "source collision";
    /// <summary>Empty node at the player start's feet, so importers needn't know how axes were converted.</summary>
    public const string SpawnNode = "source player start";
    /// <summary>Empty nodes one meter ahead of the start, and at the height of the map's lowest drawn point.</summary>
    public const string SpawnAimNode = "source player aim", BottomNode = "source map bottom";
    const string SkyCell = "sky";

    MapSpawn? PlayerStart(EntityLump? lump)
    {
        if (SkyRoom.PlayerStart(lump) is not { } start) return null;
        var p = Pos(start.Origin);
        return new(p.X, p.Y, p.Z, start.Yaw);
    }

    Vector4 FullBright => MapLighting.FullBright(options);

    void AddMarkers(MapSpawn start, float bottom, NodeBuilder root)
    {
        void Mark(string name, Vector3 at) => scene.AddNode(Placed(root, name, Matrix4x4.CreateTranslation(at)));
        var feet = new Vector3(start.X, start.Y, start.Z);
        var (sin, cos) = MathF.SinCos(start.Yaw * MathF.PI / 180);
        Mark(SpawnNode, feet);
        Mark(SpawnAimNode, feet + Dir(new(cos, sin, 0)));
        Mark(BottomNode, feet with { Y = MathF.Min(feet.Y, bottom * options.Scale) });
    }

    /// <summary>Source-space bounds of the world's drawn faces and displacements, without the 3D sky room.</summary>
    (Vector3 Min, Vector3 Max) DrawnBounds(BspGeometry g, BspDisplacements? disps, SkyRoom? sky)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        void Grow(Vector3 p) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        foreach (var f in g.Faces)
        {
            if (!g.IsDrawn(f)) continue;
            foreach (var v in g.FaceVertices(f))
                if (sky?.Contains(g.Vertices[v] + g.Planes[f.PlaneNum].Normal) != true) Grow(g.Vertices[v]);
        }
        for (var d = 0; d < (disps?.Infos.Length ?? 0); d++)
            try
            {
                var s = disps!.Tessellate(g, d);
                if (sky?.Contains(s.Corners[0] + g.Planes[g.Faces[s.Info.MapFace].PlaneNum].Normal) == true) continue;
                foreach (var p in s.Positions) Grow(p);
            }
            catch (InvalidDataException) { } // reported with the visible mesh
        return (min, max);
    }

    // ---- merged props ----

    static Vector3 ScaleOf(in StaticProp p) => p.Scale == Vector3.Zero ? Vector3.One : p.Scale;

    /// <summary>Static props cheapest first (small models gain most from merging) while their triangles fit the budget.</summary>
    IEnumerable<(int Index, StaticProp Prop, PropModel Model, string Name)> Cheapest(StaticPropLump lump, Func<StaticProp, PropModel, bool> wanted)
    {
        long used = 0;
        var all = lump.Props.Select((p, i) => (Index: i, Prop: p, Name: lump.ModelName(p))).Where(p => p.Name.Length > 0)
            .Select(p => (p.Index, p.Prop, Model: Prop(p.Name, false), p.Name)).Where(p => p.Model is not null && wanted(p.Prop, p.Model)).OrderBy(p => p.Model!.Triangles);
        foreach (var (index, p, model, name) in all)
            if ((used += model!.Triangles) <= options.MergeTriangles) yield return (index, p, model, name);
            else yield break;
    }

    /// <summary>vrad's light for one static prop by (bodypart, model) and model vertex; null when the map has none or it doesn't fit the installed model.</summary>
    Dictionary<(int, int), Vector3[]>? BakedPropLight(int index, PropModel model, bool hdr)
    {
        using var file = PropVertexLight.FileNames(index, hdr).Select(n => fs.Open(n)).FirstOrDefault(f => f is not null);
        if (file is null) return null;
        using var bytes = new MemoryStream();
        file.CopyTo(bytes);
        var light = PropVertexLight.Read(bytes.ToArray(), model.Model, out var problem);
        if (problem is null) bakedProps++;
        else bakedProblems[problem] = bakedProblems.GetValueOrDefault(problem) + 1;
        return light;
    }

    int bakedProps;
    readonly SortedDictionary<string, int> bakedProblems = new(StringComparer.Ordinal);

    HashSet<int> MergeProps(StaticPropLump lump, PropLight light, bool hdr, SkyRoom? sky, NodeBuilder? skyRoot, NodeBuilder parent)
    {
        var done = new HashSet<int>();
        var cells = new Dictionary<string, MeshParts<VertexColor1Texture1>>(StringComparer.Ordinal);
        var resolved = new Dictionary<(string, int), IReadOnlyList<string>>();
        var lampCells = new Dictionary<(string Cell, int Style), MeshParts<VertexColor1Texture1>>();
        foreach (var (index, p, model, name) in Cheapest(lump, (p, _) => (p.Flags & StaticProp.FlagNoDraw) == 0))
        {
            done.Add(index);
            var cell = sky?.Contains(p.Origin) == true ? SkyCell : Cell(p.Origin);
            if (!cells.TryGetValue(cell, out var mesh)) cells[cell] = mesh = new($"props {cell}", materials, options.SplitTransparent);
            if (!resolved.TryGetValue((name, p.Skin), out var mats)) resolved[(name, p.Skin)] = mats = model.Model.ResolveMaterials(fs, p.Skin);
            var scale = ScaleOf(p);
            var place = Placement(p.Origin, p.Angles, scale);
            var tint = RenderColor(p);
            var shade = light.Shader((p.Flags & StaticProp.FlagUseLightingOrigin) != 0 ? p.LightingOrigin : p.Origin + Rotate(p.Angles, model.Centre * scale), p.Origin);
            var baked = (p.Flags & StaticProp.FlagNoPerVertexLighting) != 0 ? null : BakedPropLight(index, model, hdr);
            foreach (var style in cell == SkyCell ? [] : Lamps)
            {
                if (light.Lamp(p.Origin + Rotate(p.Angles, model.Centre * scale), style, LeastLamp) is not { } lamp) continue;
                foreach (var g in model.Geometry)
                    foreach (var m in g.Meshes)
                    {
                        if (m.Material < 0 || m.Material >= mats.Count || materials.IsUnlit(mats[m.Material]) || materials.GetLamp(mats[m.Material]) is not { } mat) continue;
                        if (!lampCells.TryGetValue((cell, style), out var over)) lampCells[(cell, style)] = over = new($"lamps {style} {cell}", materials, options.SplitTransparent);
                        var prim = over.UsePrimitive(mat);
                        var colour = TintOf(mats[m.Material], tint);
                        VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> Vert(int i)
                        {
                            var n = SafeNormal(Vector3.TransformNormal(Dir(g.Vertices[i].Normal), place));
                            return V<VertexColor1Texture1>(Vector3.Transform(Pos(g.Vertices[i].Position), place), n, materials.Uv(mat, g.Vertices[i].UV), lamp(new(n.X, -n.Z, n.Y)) * colour);
                        }
                        for (var i = 0; i + 2 < m.Indices.Length; i += 3) prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                        triangles += m.Indices.Length / 3;
                    }
            }
            foreach (var g in model.Geometry)
                foreach (var m in g.Meshes)
                {
                    var known = m.Material >= 0 && m.Material < mats.Count;
                    if ((known ? materials.GetBaked(mats[m.Material]) : fallback) is not { } mat) continue;
                    var fullbright = known && materials.IsUnlit(mats[m.Material]);
                    var colour = known ? TintOf(mats[m.Material], tint) : Vector4.One;
                    var prim = mesh.UsePrimitive(mat);
                    VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> Vert(int i)
                    {
                        var v = g.Vertices[i];
                        var n = SafeNormal(Vector3.TransformNormal(Dir(v.Normal), place));
                        return V<VertexColor1Texture1>(Vector3.Transform(Pos(v.Position), place), n, materials.Uv(mat, v.UV), (fullbright ? FullBright
                            : baked is not null ? light.Encode(baked[(g.BodyPartIndex, g.ModelIndex)][i]) : shade(new(n.X, -n.Z, n.Y))) * colour);
                    }
                    Add();
                    if (!known || fullbright) continue;
                    foreach (var glow in materials.Shining(mats[m.Material]))
                    {
                        (prim, fullbright) = (mesh.UsePrimitive(glow), true);
                        Add();
                    }

                    void Add()
                    {
                        for (var i = 0; i + 2 < m.Indices.Length; i += 3) prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                        triangles += m.Indices.Length / 3;
                    }
                }
        }
        foreach (var ((cell, style), mesh) in lampCells) { mesh.AddTo(scene, parent.CreateNode($"{LampNode}{style}")); meshes++; instances++; }
        foreach (var (problem, count) in bakedProblems) warnings.Add($"baked light of {count} static prop(s) not used ({problem}); lit by one sample each instead");
        foreach (var (cell, mesh) in cells)
        {
            mesh.AddTo(scene, cell == SkyCell ? skyRoot!.CreateNode("sky props") : parent.CreateNode($"props {cell}"));
            meshes++; instances++;
        }
        return done;
    }

    string Cell(Vector3 p) => options.SplitUnits <= 0 ? "" : $"{(int)MathF.Floor(p.X / options.SplitUnits)} {(int)MathF.Floor(p.Y / options.SplitUnits)}";

    // ---- collision ----

    /// <summary>Props smaller than this (units, longest side) get no collision: a player steps over them, and INFRA maps hold thousands.</summary>
    const float MinCollisionSize = 16;

    readonly MaterialBuilder collisionMaterial = new MaterialBuilder("collision").WithUnlitShader().WithBaseColor(new Vector4(0.2f, 0.6f, 1, 1));

    sealed class Hull(string name, MaterialBuilder material)
    {
        public readonly MeshBuilder<VertexPosition, VertexEmpty, VertexEmpty> Mesh = new(name);
        public int Triangles;
        public readonly List<(Vector3 A, Vector3 B, Vector3 C)> List = [];
        public Action<Vector3, Vector3, Vector3>? Seen { get; init; }

        public void Add(Vector3 a, Vector3 b, Vector3 c)
        {
            if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-14f) return; // slivers upset the physics engine
            Mesh.UsePrimitive(material).AddTriangle(new VertexPosition(a), new VertexPosition(b), new VertexPosition(c));
            Triangles++;
            Seen?.Invoke(a, b, c);
        }
    }

    /// <summary>What can be stood on, as triangles in Source units and axes: world, terrain, static props and brushes that stay put. For characters; needs <see cref="GltfExportOptions.Collision"/>.</summary>
    public IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> Floors => floors;
    readonly List<(Vector3, Vector3, Vector3)> floors = [];

    void Floor(Vector3 a, Vector3 b, Vector3 c)
    {
        var normal = Vector3.Cross(b - a, c - a);
        if (MathF.Abs(normal.Y) < 0.6f * normal.Length()) return; // too steep (NPCs' slope limit is about 50 degrees)
        Vector3 Back(Vector3 v) => new Vector3(v.X, -v.Z, v.Y) / options.Scale;
        floors.Add((Back(a), Back(b), Back(c)));
    }

    static bool StaysPut(Entity e) => e.ClassName.ToLowerInvariant() is "func_brush" or "func_wall" or "func_wall_toggle" or "func_lod" or "func_detail_blocker";

    // Entities with a brush model that a player walks through.
    static readonly HashSet<string> PassableBrushes = new(StringComparer.OrdinalIgnoreCase)
    {
        "func_illusionary", "func_areaportal", "func_areaportalwindow", "func_occluder", "func_dustmotes", "func_dustcloud", "func_smokevolume", "func_precipitation",
        "func_water", "func_water_analog", "func_ladder", "func_useableladder", "func_buyzone", "func_bomb_target", "func_hostage_rescue", "func_vehicleclip",
        "func_clip_vphysics", "func_nobuild", "func_respawnroom", "func_respawnroomvisualizer", "func_capturezone", "func_regenerate", "func_viscluster", "func_instance_io_proxy",
        "func_fish_pool", "func_combine_barrier", "func_portal_detector", "func_noportal_volume", "func_portal_bumper", "func_nogrenades", "func_nav_blocker", "func_detail_blocker",
        "prop_vehicle_choreo_generic", // whoever is put in it stands in it here
        "env_embers", "env_bubbles",
    };

    // ---- entities as movable nodes ----

    /// <summary>Collider meshes of an entity, under its node: solid, or only there to be touched and used.</summary>
    public const string ColliderNode = "source collider", TouchNode = "source touch";
    /// <summary>What only stops people (CONTENTS_PLAYERCLIP): hands, pointers and things go through. World cells start with this; an entity's own is <see cref="ColliderNode"/> + " clip".</summary>
    public const string ClipNode = "source clip";
    static bool OnlyClip(BspBrush b) => (b.Contents & BspCollision.PlayerSolid) == BspCollision.ContentsPlayerClip;
    /// <summary>Empty nodes at the map's origin and one meter along each Source axis.</summary>
    public const string AxisNode = "source axis ";

    Func<Entity, NodeBuilder>? entityNodes;
    readonly List<int> inSky = [];
    /// <summary>Entities in the 3D sky's room: drawn larger and somewhere else.</summary>
    public IReadOnlyList<int> InSky => inSky;

    NodeBuilder EntityNode(Entity e) => entityNodes!(e);

    void StartEntityNodes(EntityLump lump, SkyRoom? sky, NodeBuilder? skyRoot, NodeBuilder root)
    {
        AddAxes(root);
        var named = lump.Entities.Where(e => e.TargetName is not null).GroupBy(e => e.TargetName!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var nodes = new Dictionary<int, (NodeBuilder Node, Matrix4x4 World)>();
        var all = root.CreateNode("entities");
        (NodeBuilder Node, Matrix4x4 World) Get(Entity e, int depth)
        {
            if (nodes.TryGetValue(e.Index, out var known)) return known;
            e.TryGetVector("origin", out var origin);
            e.TryGetVector("angles", out var angles);
            var scale = e.Get("model") is { Length: > 0 } m && m[0] != '*' && float.TryParse(e.Get("modelscale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms : 1f;
            var world = Placement(origin, angles, new Vector3(scale) * Stretch(lump, e));
            var name = $"{(e.TargetName is { } tn ? $"{e.ClassName} {tn}" : e.ClassName)} #{e.Index}";
            NodeBuilder node;
            if (depth < 16 && e.Get("parentname")?.Split(',')[0] is { Length: > 0 } p && named.TryGetValue(p, out var parent) && !ReferenceEquals(parent, e)
                && Get(parent, depth + 1) is var up && !nodes.ContainsKey(e.Index) && Matrix4x4.Invert(up.World, out var inverse))
                node = Placed(up.Node, name, world * inverse);
            else if (nodes.TryGetValue(e.Index, out known)) return known; // a parenting loop built it meanwhile
            else
            {
                var far = sky?.Contains(origin) == true;
                if (far) inSky.Add(e.Index);
                node = Placed(far ? skyRoot! : all, name, world);
            }
            return nodes[e.Index] = (node, world);
        }
        entityNodes = e => Get(e, 0).Node;
        // Carriers that nothing shows or hangs on yet still need a place: bm_c0a0b's tram changes to an invisible train halfway.
        foreach (var e in LaterParents(lump)) scene.AddNode(EntityNode(e));
        foreach (var e in lump.Entities.Where(e => e.ClassName.Equals("vgui_text_display", StringComparison.OrdinalIgnoreCase))) scene.AddNode(EntityNode(e)); // the host writes on it
    }

    /// <summary>Black Mesa's prop_scalable: how far the map stretches it along its own axes when it starts. Later changes aren't followed.</summary>
    internal static Vector3 Stretch(EntityLump lump, Entity e)
    {
        var by = Vector3.One;
        if (e.TargetName is not { } name || !string.Equals(e.Get("classname"), "prop_scalable", StringComparison.OrdinalIgnoreCase)) return by;
        foreach (var o in lump.Entities.Where(x => x.ClassName.Equals("logic_auto", StringComparison.OrdinalIgnoreCase)).SelectMany(x => x.Outputs))
        {
            if (!EntityTarget.NamesMatch(o.Target, name) || !float.TryParse(o.Parameter.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !(v is > 0.01f and < 100)) continue;
            switch (o.Input.ToLowerInvariant()) { case "setscalex": by.X = v; break; case "setscaley": by.Y = v; break; case "setscalez": by.Z = v; break; }
        }
        return by;
    }

    /// <summary>Entities that others get hooked onto while the map runs (SetParent, or AddOutput "parentname x").</summary>
    internal static IEnumerable<Entity> LaterParents(EntityLump lump)
    {
        const string Key = "parentname ";
        var names = lump.Entities.SelectMany(e => e.Outputs)
            .Select(c => c.Input.Equals("SetParent", StringComparison.OrdinalIgnoreCase) ? c.Parameter
                : c.Input.Equals("AddOutput", StringComparison.OrdinalIgnoreCase) && c.Parameter.StartsWith(Key, StringComparison.OrdinalIgnoreCase) ? c.Parameter[Key.Length..] : "")
            .Select(n => n.Split(',')[0].Trim()).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return lump.Entities.Where(e => e.TargetName is { } n && names.Contains(n));
    }

    /// <summary>Whether a player can walk through a solid-looking entity because of its spawnflags (doors.h, trains.h, bmodels.cpp, buttons.cpp).</summary>
    static bool PassableByFlags(Entity e)
    {
        var flags = int.TryParse(e.Get("spawnflags"), out var f) ? f : 0;
        return e.ClassName.ToLowerInvariant() switch
        {
            "func_door" or "func_door_rotating" => (flags & (4 | 8)) != 0, // SF_DOOR_NONSOLID_TO_PLAYER, SF_DOOR_PASSABLE
            "func_tracktrain" or "func_tanktrain" => (flags & 8) != 0,
            "func_rotating" => (flags & 64) != 0,
            "func_rot_button" or "momentary_rot_button" => (flags & 1) != 0,
            "func_conveyor" => (flags & 2) != 0,
            _ => false,
        };
    }

    /// <summary>Things a player uses or bumps into to work them; they need something to touch even when they aren't solid.</summary>
    static bool IsUsable(Entity e) => e.ClassName.ToLowerInvariant() is "prop_vehicle_prisoner_pod" or "prop_vehicle_choreo_generic" or "func_button" or "func_rot_button" or "func_door" or "func_door_rotating" or "prop_door_rotating" or "infra_button" or "momentary_rot_button" or "prop_button" or "prop_under_button" or "item_suitcharger" or "item_healthcharger" || IsSmallThing(e);

    /// <summary>INFRA's papers and pickups: used, never bumped into, and mostly without a .phy.</summary>
    static bool IsSmallThing(Entity e) => e.ClassName.ToLowerInvariant() is "infra_document" or "infra_geocache" or "item_aa_batteries" or "item_d_batteries";

    /// <summary>What lies around to be picked up; touching it is walking into it, so it never stops anyone.</summary>
    static bool IsPickup(Entity e) => e.ClassName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) || !IsSmallThing(e) && e.ClassName.StartsWith("item_", StringComparison.OrdinalIgnoreCase)
        && !e.ClassName.EndsWith("charger", StringComparison.OrdinalIgnoreCase) && !e.ClassName.EndsWith("crate", StringComparison.OrdinalIgnoreCase);

    /// <summary>Models that stand in the way and can be pointed at: props, chargers, crates.</summary>
    static bool IsBody(Entity e) => e.ClassName.StartsWith("prop_", StringComparison.OrdinalIgnoreCase)
        || e.ClassName.StartsWith("item_", StringComparison.OrdinalIgnoreCase) && !IsPickup(e) && !IsSmallThing(e);

    bool IsPassable(Entity e)
    {
        var c = e.ClassName;
        if (c.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase) || c.StartsWith("fog_", StringComparison.OrdinalIgnoreCase) || PassableBrushes.Contains(c) || IsPickup(e)) return true;
        if (!options.SolidDoors && !options.EntityNodes && (c.StartsWith("func_door", StringComparison.OrdinalIgnoreCase) || c.StartsWith("prop_door", StringComparison.OrdinalIgnoreCase)
            || c.StartsWith("prop_testchamber_door", StringComparison.OrdinalIgnoreCase))) return true;
        // Whoever runs the logic turns these on and off.
        if (options.EntityNodes && c.Equals("func_brush", StringComparison.OrdinalIgnoreCase)) return e.Get("Solidity") == "1";
        if (options.EntityNodes && c.Equals("func_wall_toggle", StringComparison.OrdinalIgnoreCase)) return false;
        // func_brush: Solidity 1 = never; 0 (toggle) follows StartDisabled.
        if (c.Equals("func_brush", StringComparison.OrdinalIgnoreCase)) return e.Get("Solidity") == "1" || (e.Get("Solidity") != "2" && e.Get("StartDisabled") == "1");
        if (c.Equals("func_wall_toggle", StringComparison.OrdinalIgnoreCase)) return int.TryParse(e.Get("spawnflags"), out var f) && (f & 1) != 0;
        return false;
    }

    /// <summary>
    /// The model's own collision pieces, which the game uses: far fewer triangles than the visible mesh. Null (use the visible mesh) for jointed
    /// models, whose pieces hang on bones, and for files that can't be read or whose pieces lie outside the model.
    /// </summary>
    IReadOnlyList<Vector3[]>? ConvexHulls(string mdl, PropModel prop)
    {
        if (!options.CollisionHulls) return null;
        var path = Path.ChangeExtension(SourcePath.Normalize(mdl), ".phy");
        try
        {
            using var file = fs.Open(path);
            if (file is null) return null;
            using var bytes = new MemoryStream();
            file.CopyTo(bytes);
            var phy = PhyFile.Load(bytes.ToArray(), path);
            if (phy.SolidCount != 1) return null;
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var v in prop.Geometry.SelectMany(g => g.Vertices)) { min = Vector3.Min(min, v.Position); max = Vector3.Max(max, v.Position); }
            var slack = new Vector3(MathF.Max(8, prop.Size / 4));
            if (phy.Hulls.SelectMany(h => h).All(p => Vector3.Clamp(p, min - slack, max + slack) == p)) return phy.Hulls;
            warnings.Add($"{path}: collision pieces lie outside the model; using its visible shape");
        }
        catch (InvalidDataException e) { warnings.Add($"{e.Message}; using its visible shape for collision"); }
        return null;
    }

    void AddCollision(BspGeometry g, BspTree tree, EntityLump? lump, BspDisplacements? disps, StaticPropLump? staticProps, SkyRoom? sky, NodeBuilder parent)
    {
        // The world on a grid, so a player only ever touches a few small colliders.
        var cells = new Dictionary<(int, int, bool), Hull>();
        var size = options.SplitUnits > 0 ? options.SplitUnits : 2048;
        Hull At(Vector3 p, bool clip = false)
        {
            var key = ((int)MathF.Floor(p.X / size), (int)MathF.Floor(p.Y / size), clip);
            return cells.TryGetValue(key, out var h) ? h : cells[key] = new($"{(clip ? ClipNode : "collision")} {key.Item1} {key.Item2}", collisionMaterial) { Seen = Floor };
        }
        foreach (var b in tree.ModelBrushes(g.Models[0]))
        {
            if ((uint)b >= (uint)g.Brushes.Length || (g.Brushes[b].Contents & BspCollision.PlayerSolid) == 0) continue;
            foreach (var (normal, points) in BspCollision.BrushFaces(g, g.Brushes[b]))
            {
                var centre = points.Aggregate(Vector3.Zero, (s, p) => s + p) / points.Length;
                if (sky?.Contains(centre + normal) == true || BspCollision.IsBuried(tree, normal, points)) continue;
                AddPolygon(At(centre, OnlyClip(g.Brushes[b])), points);
            }
        }
        for (var d = 0; d < (disps?.Infos.Length ?? 0); d++)
        {
            DisplacementSurface s;
            try { s = disps!.Tessellate(g, d); }
            catch (InvalidDataException) { continue; } // reported with the visible mesh
            var centre = (s.Corners[0] + s.Corners[1] + s.Corners[2] + s.Corners[3]) / 4;
            if (sky?.Contains(centre + g.Planes[g.Faces[s.Info.MapFace].PlaneNum].Normal) == true) continue;
            var hull = At(centre);
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
                hull.Add(Pos(s.Positions[s.Indices[i]]), Pos(s.Positions[s.Indices[i + 2]]), Pos(s.Positions[s.Indices[i + 1]]));
        }
        void AddPolygon(Hull hull, Vector3[] points)
        {
            for (var i = 1; i + 1 < points.Length; i++) hull.Add(Pos(points[0]), Pos(points[i]), Pos(points[i + 1]));
        }
        void Place(Hull hull, Matrix4x4 matrix, string name)
        {
            if (hull.Triangles == 0) return;
            scene.AddRigidMesh(hull.Mesh, Placed(parent, name, matrix));
        }
        void Count(Hull? hull) => collisionTriangles += hull?.Triangles ?? 0;
        var used = new HashSet<Hull>();
        var models = new Dictionary<string, Hull?>(StringComparer.OrdinalIgnoreCase);
        Hull? ModelHull(string mdl, bool posed, string? sequence = null, bool always = false)
        {
            var key = $"{SourcePath.Normalize(mdl)}|{posed}|{sequence}|{always}";
            if (models.TryGetValue(key, out var cached)) return cached;
            Hull? hull = null;
            // Without a .phy the engine gives the model no collision.
            if ((always || fs.Find(Path.ChangeExtension(SourcePath.Normalize(mdl), ".phy")) is not null) && Prop(mdl, posed, sequence) is { } prop)
            {
                hull = new($"collision {Path.GetFileNameWithoutExtension(mdl)}", collisionMaterial);
                if (ConvexHulls(mdl, prop) is { } convex)
                {
                    foreach (var t in convex.SelectMany(h => h.Chunk(3)))
                    {
                        hull.Add(Pos(t[0]), Pos(t[1]), Pos(t[2]));
                        hull.List.Add((Pos(t[0]), Pos(t[1]), Pos(t[2])));
                    }
                    return models[key] = hull;
                }
                foreach (var part in prop.Geometry)
                    foreach (var m in part.Meshes)
                        for (var i = 0; i + 2 < m.Indices.Length; i += 3)
                        {
                            Vector3 P(int k) => Pos(part.Vertices[m.Indices[i + k]].Position);
                            hull.Add(P(0), P(2), P(1));
                            hull.List.Add((P(0), P(2), P(1)));
                        }
            }
            return models[key] = hull;
        }

        // The engine looks for something to use around where a player aims (CBasePlayer::FindUseEntity traces boxes of 32 units); a host's pointer hits one exact thing.
        // Black Mesa's lift has its button as a thin plate on a post whose own collision covers it. So buttons get a margin to point at, but never into the next one.
        const float Margin = 6;
        var pressed = new Dictionary<Entity, (Vector3 Mins, Vector3 Maxs)>();
        foreach (var e in options.EntityNodes ? lump?.Entities ?? [] : [])
            if (e.ClassName.ToLowerInvariant() is "func_button" or "func_rot_button" or "momentary_rot_button" or "infra_button" && ModelKey(e) is ['*', ..] k && int.TryParse(k.AsSpan(1), out var index) && index > 0 && index < g.Models.Count
                && (e.ClassName.StartsWith("infra", StringComparison.OrdinalIgnoreCase) || int.TryParse(e.Get("spawnflags"), out var flags) && (flags & 1024) != 0))
            {
                e.TryGetVector("origin", out var at);
                pressed[e] = (g.Models[index].Mins + at, g.Models[index].Maxs + at);
            }
        float Reach(Entity e)
        {
            if (!pressed.TryGetValue(e, out var box)) return 0;
            var reach = Margin;
            foreach (var (other, o) in pressed)
                if (other != e && Vector3.Max(Vector3.Zero, Vector3.Max(o.Mins - box.Maxs, box.Mins - o.Maxs)) is var gap) reach = MathF.Min(reach, MathF.Max(gap.X, MathF.Max(gap.Y, gap.Z)) / 2);
            return reach;
        }
        // A fuse sits right on its switch, a cover in front of it: in the game "use" finds what is behind them. Only small things: nobody works a button through a wall.
        const float Cover = 40;
        bool Covers(Entity e, PropModel prop, Vector3 origin, Vector3 angles, float scale)
        {
            if (prop.Size * scale > Cover || IsUsable(e) || IsLoose(e)) return false;
            Vector3 low = new(float.MaxValue), high = new(float.MinValue);
            for (var i = 0; i < 8; i++)
            {
                var p = origin + Rotate(angles, new Vector3((i & 1) == 0 ? prop.Mins.X : prop.Maxs.X, (i & 2) == 0 ? prop.Mins.Y : prop.Maxs.Y, (i & 4) == 0 ? prop.Mins.Z : prop.Maxs.Z) * scale);
                (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
            }
            return pressed.Values.Any(b => low.X < b.Maxs.X + 1 && high.X > b.Mins.X - 1 && low.Y < b.Maxs.Y + 1 && high.Y > b.Mins.Y - 1 && low.Z < b.Maxs.Z + 1 && high.Z > b.Mins.Z - 1);
        }
        void AddBox(Hull to, Vector3 a, Vector3 b)
        {
            Vector3 C(int i) => new((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z);
            foreach (var face in new[] { new[] { 0, 2, 3, 1 }, [4, 5, 7, 6], [0, 1, 5, 4], [2, 6, 7, 3], [0, 4, 6, 2], [1, 3, 7, 5] }) AddPolygon(to, [.. face.Select(C)]);
        }

        foreach (var e in lump?.Entities ?? [])
        {
            if (ModelKey(e) is not { Length: > 0 } key || IsPassable(e)) continue;
            var small = options.EntityNodes && IsSmallThing(e);
            e.TryGetVector("origin", out var origin);
            e.TryGetVector("angles", out var angles);
            if (sky?.Contains(origin) == true) continue;
            var name = $"collision {e.TargetName ?? e.ClassName}";
            var soft = small || options.EntityNodes && PassableByFlags(e) || IsLitter(e);
            if (soft && !IsUsable(e) && !IsLitter(e)) continue;
            var called = soft ? TouchNode : ColliderNode;
            void PlaceEntity(Hull hull, Matrix4x4 matrix)
            {
                if (!options.EntityNodes) Place(hull, matrix, name);
                else if (hull.Triangles > 0) scene.AddRigidMesh(hull.Mesh, EntityNode(e).CreateNode(called));
            }
            if (key[0] == '*')
            {
                if (!int.TryParse(key.AsSpan(1), out var index) || index <= 0 || index >= g.Models.Count) continue;
                var stand = Placement(origin, angles, Vector3.One);
                var hull = new Hull(name, collisionMaterial) { Seen = StaysPut(e) && e.Get("parentname") is not { Length: > 0 } ? (a, b, c) => Floor(Vector3.Transform(a, stand), Vector3.Transform(b, stand), Vector3.Transform(c, stand)) : null };
                var clips = new Hull(name + " clip", collisionMaterial) { Seen = hull.Seen };
                foreach (var b in tree.ModelBrushes(g.Models[index]))
                    if ((uint)b < (uint)g.Brushes.Length && (g.Brushes[b].Contents & BspCollision.PlayerSolid) != 0)
                        foreach (var (_, points) in BspCollision.BrushFaces(g, g.Brushes[b])) AddPolygon(options.EntityNodes && !soft && OnlyClip(g.Brushes[b]) ? clips : hull, points);
                Count(hull);
                Count(clips);
                if (clips.Triangles > 0) scene.AddRigidMesh(clips.Mesh, EntityNode(e).CreateNode(ColliderNode + " clip"));
                PlaceEntity(hull, Placement(origin, angles, Vector3.One));
                if (options.EntityNodes && Reach(e) is var reach and > 0)
                {
                    var m = g.Models[index];
                    var around = new Hull(name + " reach", collisionMaterial);
                    AddBox(around, m.Mins - new Vector3(reach), m.Maxs + new Vector3(reach));
                    scene.AddRigidMesh(around.Mesh, EntityNode(e).CreateNode(TouchNode));
                }
            }
            else if (options.ModelEntities && key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) && (small || IsBody(e))
                && !e.ClassName.Contains("ornament", StringComparison.OrdinalIgnoreCase) && !e.ClassName.Contains("ragdoll", StringComparison.OrdinalIgnoreCase)
                && e.Get("solid") != "0")
            {
                var scale = float.TryParse(e.Get("modelscale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms : 1f;
                var held = options.Physics && options.EntityNodes && IsLoose(e);
                if (Prop(key, true, DefaultAnim(e)) is not { } prop || (prop.Size * scale < MinCollisionSize && !(options.EntityNodes && IsUsable(e)) && !held) || ModelHull(key, true, DefaultAnim(e), small) is not { } hull) continue;
                if (held && prop.Size * scale < MinCollisionSize) soft = true; // nobody trips over a can
                if (soft) called = TouchNode;
                else if (options.EntityNodes && Covers(e, prop, origin, angles, scale)) called = ColliderNode + " clip";
                if (AddPieceCollision(e, called)) continue;
                if (used.Add(hull)) Count(hull);
                PlaceEntity(hull, Placement(origin, angles, new Vector3(scale)));
            }
        }
        bool Collides(StaticProp p, PropModel m) => p.Solid != StaticProp.SolidNone && sky?.Contains(p.Origin) != true && m.Size * MathF.Max(ScaleOf(p).X, MathF.Max(ScaleOf(p).Y, ScaleOf(p).Z)) >= MinCollisionSize;
        var merged = new HashSet<int>();
        foreach (var (index, p, _, name) in staticProps is null ? [] : Cheapest(staticProps, Collides))
        {
            merged.Add(index);
            if (ModelHull(name, false) is not { } hull) continue;
            var place = Placement(p.Origin, p.Angles, ScaleOf(p));
            var cell = At(p.Origin);
            foreach (var (a, b, c) in hull.List) cell.Add(Vector3.Transform(a, place), Vector3.Transform(b, place), Vector3.Transform(c, place));
        }
        foreach (var h in cells.OrderBy(c => c.Key).Select(c => c.Value)) { Count(h); Place(h, Matrix4x4.Identity, h.Mesh.Name); }
        for (var i = 0; i < (staticProps?.Props.Length ?? 0); i++)
        {
            var p = staticProps!.Props[i];
            if (merged.Contains(i) || p.Solid == StaticProp.SolidNone || sky?.Contains(p.Origin) == true || staticProps!.ModelName(p) is not { Length: > 0 } name ) continue;
            if (Prop(name, false) is not { } prop || !Collides(p, prop) || ModelHull(name, false) is not { } hull) continue;
            if (used.Add(hull)) Count(hull);
            var place = Placement(p.Origin, p.Angles, ScaleOf(p));
            foreach (var (a, b, c) in hull.List) Floor(Vector3.Transform(a, place), Vector3.Transform(b, place), Vector3.Transform(c, place));
            Place(hull, place, hull.Mesh.Name);
        }
    }

    // ---- 2D sky ----

    // engine gl_warp.cpp: for each side, the world direction of the texture's right (s), up (t) and the face itself; +x is "rt".
    static readonly (string Suffix, Vector3 S, Vector3 T, Vector3 Face)[] SkySides =
    [
        ("rt", -Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX),
        ("bk", Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
        ("lf", Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX),
        ("ft", -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY),
        ("up", -Vector3.UnitY, -Vector3.UnitX, Vector3.UnitZ),
        ("dn", -Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ),
    ];

    /// <summary>Half the box side: outside the map and its 3D sky, but not so far that a viewer's far plane cuts it.</summary>
    const float MaxSkyMeters = 1800;

    void AddSkyBox(string? skyName, BspGeometry g, SkyRoom? sky, (Vector3 Min, Vector3 Max) map, EntityLump? lump, NodeBuilder root)
    {
        if (string.IsNullOrWhiteSpace(skyName)) return;
        string? Material(string suffix) => new[] { skyName, skyName.EndsWith("_hdr", StringComparison.OrdinalIgnoreCase) ? skyName[..^4] : skyName }
            .Select(n => $"skybox/{n}{suffix}").FirstOrDefault(materials.Exists);
        var sides = SkySides.Where(s => Material(s.Suffix) is not null).ToList();
        if (sides.Count == 0) { warnings.Add($"sky '{skyName}': no materials found"); return; }

        var (min, max) = map;
        if (sky is not null)
            foreach (var f in g.Faces)
                if (g.IsDrawn(f))
                    foreach (var v in g.FaceVertices(f))
                        if (sky.Contains(g.Vertices[v] + g.Planes[f.PlaneNum].Normal))
                        {
                            var p = (g.Vertices[v] - sky.Origin) * sky.Scale;
                            (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
                        }
        if (min.X > max.X) return;
        var centre = (min + max) / 2;
        var half = MathF.Min(MathF.Max(MathF.Max(max.X - min.X, max.Y - min.Y), max.Z - min.Z) * 0.75f + 1024, MaxSkyMeters / options.Scale);

        var mesh = new MeshBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty>("skybox");
        foreach (var side in sides)
        {
            var name = Material(side.Suffix)!;
            if (materials.GetBaked(name) is not { } mat) continue;
            GltfMaterials.Clamp(mat);
            var size = materials.Albedo(name)?.Texture?.Levels[0];
            // Many side textures only cover the upper half and stretch their last row down ($basetexturetransform "scale 1 2").
            var stretch = TransformScaleY(materials.Parameter(name, "$basetexturetransform")) ?? (size is { } wide && side.Face.Z == 0 && wide.Width == 2 * wide.Height ? 2 : 1);
            // Half a texel in from the edge: the sampler wraps, which would draw a line along every edge.
            float eu = size is { } a ? 0.5f / a.Width : 0, ev = size is { } b ? 0.5f / b.Height : 0;
            VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> Corner(float s, float down) => V<VertexColor1Texture1>(
                Pos(centre + (side.Face + side.S * s + side.T * (1 - 2 * down)) * half), Dir(-side.Face),
                new Vector2(Math.Clamp((s + 1) / 2, eu, 1 - eu), Math.Clamp(down * stretch, ev, 1 - ev)), Vector4.One);
            var prim = mesh.UsePrimitive(mat);
            var split = stretch > 1 ? 1 / stretch : 1;
            foreach (var (top, bottom) in split < 1 ? new[] { (0f, split), (split, 1f) } : [(0f, 1f)])
            {
                // Counter-clockwise from inside: s runs to the viewer's right.
                prim.AddTriangle(Corner(-1, bottom), Corner(1, bottom), Corner(1, top));
                prim.AddTriangle(Corner(-1, bottom), Corner(1, top), Corner(-1, top));
            }
        }
        if (mesh.IsEmpty) return;
        scene.AddRigidMesh(mesh, root.CreateNode("skybox"));
        meshes++; instances++;
        if (options.Glows && lump is not null) AddSuns(lump, centre, half, root);
    }

    static float? TransformScaleY(string? transform)
    {
        var t = (transform ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var i = Array.FindIndex(t, w => w.Equals("scale", StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 2 < t.Length && float.TryParse(t[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && y > 0 ? y : null;
    }
}
