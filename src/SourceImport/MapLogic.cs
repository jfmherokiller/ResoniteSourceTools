using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SourceEntities;
using SourceFormats;
using SourceFs;
using SourceGltf;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePack.Infra;
using SourcePack.Portal2;
using SourcePacks;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>What a map's logic needs once the map is converted; saved next to the .glb.</summary>
public sealed record MapLogicData(string[] Packs, string[][] Entities, Dictionary<int, MapLogicData.Brush> Brushes, int[] LeftHinged)
{
    /// <summary>One brush model: bounds, and each brush' planes as (normal, distance).</summary>
    public sealed record Brush(float[] Mins, float[] Maxs, float[][] Hulls)
    {
        /// <summary>The hulls that stop and carry characters.</summary>
        public int[] Solid { get; init; } = [];
    }

    /// <summary>A sequence for the entities whose <see cref="Animated"/> is its set. Each bone moves the node "source bone N" under the entity; keys are linear.</summary>
    /// <param name="Positions">Little-endian floats (base64 in JSON, a third of the size of digits). Per bone: time, x, y, z, ... in the entity's space (Source units and axes).</param>
    /// <param name="Rotations">Per bone: time, x, y, z, w, ...; the turn from its place in the .glb.</param>
    public sealed record Clip(string Set, string Sequence, float Duration, bool Looping, int[] Bones, byte[][] Positions, byte[][] Rotations);
    /// <param name="Travel">How far (x, y, z) one run moves a character, then the degrees it turns them.</param>
    public sealed record Length(string Model, string Sequence, float Seconds, bool Looping, float[]? Travel = null)
    {
        /// <summary>(seconds, number) of what it tells scripts.</summary>
        public float[][] Events { get; init; } = [];
        /// <summary>Effects and sounds the animation starts by itself.</summary>
        public AnimationCue[] Cues { get; init; } = [];
    }

    public Clip[] Clips { get; init; } = [];
    public Length[] Lengths { get; init; } = [];
    /// <summary>Entity → set of clips.</summary>
    public Dictionary<int, string> Animated { get; init; } = [];
    /// <summary>Entities that have more than one look in the file (<see cref="GltfExporter.SkinNode"/>).</summary>
    public int[] Skinned { get; init; } = [];
    /// <summary><see cref="GltfExporter.Pictures"/>.</summary>
    public Dictionary<int, int> PictureCounts { get; init; } = [];
    /// <summary>Surfaces of the world that take no portal, when there is a gun for them: normal and distance, then the corners.</summary>
    public float[][] NoPortal { get; init; } = [];
    /// <summary>The other way round for brushes that can move: by model, the surfaces that do take one, as the model has them.</summary>
    public Dictionary<int, float[][]> TakesPortal { get; init; } = [];
    public MapSounds Sounds { get; init; } = new();
    public MapParticles Particles { get; init; } = new();
    /// <summary>Choreographed scenes, by path.</summary>
    public Dictionary<string, SceneCue[]> Scenes { get; init; } = [];
    public MapFaces Faces { get; init; } = new();
    /// <summary>VScript files, by name under scripts/vscripts (<see cref="MapScripts"/>), and the map's own name, which they ask for.</summary>
    public Dictionary<string, string> Scripts { get; init; } = [];
    public string Map { get; init; } = "";
    /// <summary>Brushes that are ladders: bounds (mins, maxs).</summary>
    public float[][] Ladders { get; init; } = [];
    /// <summary>Entities whose glows the host shows (<see cref="Glow.Lead"/>).</summary>
    public int[] Glows { get; init; } = [];
    /// <summary>Entities in the 3D sky; the host has them elsewhere.</summary>
    public int[] Sky { get; init; } = [];
    /// <summary>What people do at the map's hint nodes.</summary>
    public BusyAct[] Acts { get; init; } = [];
    /// <summary>The world's BSP nodes (normal, distance, front, back; -1 = open, -2 = solid), to tell what is in sight. Detail brushes and props aren't in them.</summary>
    public byte[] Nodes { get; init; } = [];
    /// <summary>What can be stood on near characters, their marks and nodes: triangles, nine floats each.</summary>
    public byte[] Floors { get; init; } = [];
    /// <summary>The map's light and what it falls on as it moves; null = the map isn't lit by its baked light.</summary>
    public LightData? Light { get; init; }
    /// <summary>The game's node graph.</summary>
    public MapGraph Graph { get; init; } = MapGraph.None;
    public MadeWays Ways { get; init; } = MadeWays.None;
    public MapGrades Grades { get; init; } = MapGrades.None;
    public MapTexts Texts { get; init; } = MapTexts.None;
    public Dictionary<string, ResponseRules> Responses { get; init; } = [];
    public MapLenses Lenses { get; init; } = MapLenses.None;
    public MapPictures Pictures { get; init; } = MapPictures.None;
    /// <summary>Its light was made for automatic exposure.</summary>
    public bool HdrLight { get; init; }
    /// <summary>Light styles whose light lies on nodes of its own (<see cref="GltfExporter.LampNode"/>).</summary>
    public int[] Lamps { get; init; } = [];
    /// <summary>Pieces of rope with an end on something that may move.</summary>
    public GltfExporter.MovingRope[] Ropes { get; init; } = [];
    /// <summary>What physics needs; null = the map has nothing loose, or it's switched off.</summary>
    public PhysicsData? Physics { get; init; }
    /// <summary>Solid model entities hanging on something → bounds (mins, maxs) in their own axes, scaled: a tram can be a model on a tiny brush.</summary>
    public Dictionary<int, float[]> Attached { get; init; } = [];

    public MapLogicData With(GltfExporter e) => this with
    {
        Clips = [.. e.Clips.Select(c => new Clip(c.Set, c.Sequence, c.Duration, c.Looping, [.. c.Bones.Select(b => b.Bone)],
            [.. c.Bones.Select(b => b.Position.SelectMany(k => new[] { k.Time, k.Value.X, k.Value.Y, k.Value.Z }).ToArray()).Select(Bytes)],
            [.. c.Bones.Select(b => b.Rotation.SelectMany(k => new[] { k.Time, k.Value.X, k.Value.Y, k.Value.Z, k.Value.W }).ToArray()).Select(Bytes)]))],
        Lengths = [.. e.SequenceLengths.Select(l => new Length(l.Key.Model, l.Key.Sequence, l.Value.Seconds, l.Value.Looping, [l.Value.Travel.X, l.Value.Travel.Y, l.Value.Travel.Z, l.Value.Turn]) { Events = [.. l.Value.Events.Select(x => new[] { x.At, x.Number })], Cues = l.Value.Cues })],
        Animated = new(e.Animated),
        Floors = FloorsNear(Lump(), e.Floors),
        Sky = [.. e.InSky],
        Glows = [.. e.Glows.Select(g => g.Lead).Distinct()],
        Ropes = [.. e.MovingRopes],
        Skinned = [.. e.Skinned.Order()],
        PictureCounts = new(e.Pictures),
        Light = e.LightSource is { } source ? LightData.Of(source.Tree, source.StyleOn, e.Movable) : null,
        HdrLight = e.HdrLight,
        Lamps = [.. e.Lamps, .. e.Projected],
        Physics = e.Solids is { } solids ? PhysicsData.Of(solids) : null,
        Attached = Lump().Entities.Where(x => x.Get("parentname") is { Length: > 0 } && x.Get("solid") != "0").Select(x => (x.Index, Bounds: e.ModelBounds(x), Scale: float.TryParse(x.Get("modelscale"), System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1f))
            .Where(x => x.Bounds is not null).ToDictionary(x => x.Index, x => new[] { x.Bounds!.Value.Mins, x.Bounds.Value.Maxs }.SelectMany(v => new[] { v.X * x.Scale, v.Y * x.Scale, v.Z * x.Scale }).ToArray()),
    };

    /// <summary>Where people are, are sent or could walk, as the map marks it.</summary>
    public static IEnumerable<Vector3> Marks(EntityLump lump)
    {
        foreach (var e in lump.Entities)
            if ((IsCharacter(e) || e.ClassName.ToLowerInvariant() is "scripted_sequence" or "aiscripted_schedule" or "info_target" or "info_node" or "info_node_hint" or "info_hint" or "path_corner") && e.TryGetVector("origin", out var p)) yield return p;
    }

    static bool IsVehicle(Entity e) => VehicleLogic.Classes.Contains(e.ClassName, StringComparer.OrdinalIgnoreCase);

    /// <summary>Where vehicles stand and could be driven.</summary>
    static IEnumerable<Vector3> Roads(EntityLump lump)
    {
        if (!lump.Entities.Any(IsVehicle)) yield break;
        foreach (var e in lump.Entities)
            if ((IsVehicle(e) || e.ClassName.Equals("path_track", StringComparison.OrdinalIgnoreCase)) && e.TryGetVector("origin", out var p)) yield return p;
    }

    /// <summary>Only what people could get to: the ground around them, their marks and the nodes, as far as a link between two nodes.</summary>
    static byte[] FloorsNear(EntityLump lump, IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> floors)
    {
        const float Side = 512;
        if (floors.Count == 0 || !lump.Entities.Any(e => IsCharacter(e) || IsVehicle(e))) return [];
        var near = new HashSet<(int, int)>();
        // Without nodes nothing marks the halls between two places.
        var wide = lump.Entities.Any(e => e.ClassName.StartsWith("info_node", StringComparison.OrdinalIgnoreCase)) ? 1 : 3;
        foreach (var p in Marks(lump).Concat(Roads(lump)))
        {
            for (var x = -wide; x <= wide; x++) for (var y = -wide; y <= wide; y++) near.Add(((int)MathF.Floor(p.X / Side) + x, (int)MathF.Floor(p.Y / Side) + y));
        }
        var kept = new List<float>();
        foreach (var (a, b, c) in floors)
        {
            Vector3 low = Vector3.Min(a, Vector3.Min(b, c)) / Side, high = Vector3.Max(a, Vector3.Max(b, c)) / Side;
            var found = false;
            for (var x = (int)MathF.Floor(low.X); x <= (int)MathF.Floor(high.X) && !found; x++)
                for (var y = (int)MathF.Floor(low.Y); y <= (int)MathF.Floor(high.Y) && !found; y++) found = near.Contains((x, y));
            if (found) foreach (var v in new[] { a, b, c }) kept.AddRange([v.X, v.Y, v.Z]);
        }
        return Bytes([.. kept]);
    }

    internal static byte[] Bytes(float[] v) => MemoryMarshal.AsBytes<float>(v).ToArray();

    public static PackSet PacksOf(IEnumerable<string> ids) => PackSet.Create(KnownPacks.Where(p => p.Id == "base" || ids.Contains(p.Id)), KnownPacks);

    public static readonly IGamePack[] KnownPacks = [new BasePack(), new HalfLife2Pack(), new BlackMesaPack(), new InfraPack(), new PortalPack(), new Portal2Pack()];

    /// <param name="modelCentre">Middle of a model in its own space; tells which side a door's hinge is on.</param>
    public static MapLogicData Create(BspFile bsp, EntityLump lump, IEnumerable<string> packs, Func<string, Vector3?> modelCentre)
    {
        var g = BspGeometry.Read(bsp);
        BspTree? tree = null;
        try { tree = BspTree.Read(bsp, g); }
        catch (InvalidDataException) { } // no trigger volumes then; the exporter reports it
        var brushes = new Dictionary<int, Brush>();
        foreach (var e in lump.Entities)
        {
            if (e.Get("model") is not ['*', ..] key || !int.TryParse(key.AsSpan(1), out var i) || i <= 0 || i >= g.Models.Count || brushes.ContainsKey(i)) continue;
            var m = g.Models[i];
            var hulls = new List<float[]>();
            var solid = new List<int>();
            foreach (var b in tree?.ModelBrushes(m) ?? [])
            {
                if ((uint)b >= (uint)g.Brushes.Length) continue;
                var planes = new List<float>();
                var brush = g.Brushes[b];
                for (var s = Math.Max(0, brush.FirstSide); s < brush.FirstSide + brush.NumSides && s < g.BrushSides.Length; s++)
                    if ((uint)g.BrushSides[s].PlaneNum < (uint)g.Planes.Length && g.Planes[g.BrushSides[s].PlaneNum] is var p) planes.AddRange([p.Normal.X, p.Normal.Y, p.Normal.Z, p.Distance]);
                if (planes.Count == 0) continue;
                if ((brush.Contents & BspCollision.NpcSolid) != 0) solid.Add(hulls.Count);
                hulls.Add([.. planes]);
            }
            brushes[i] = new([m.Mins.X, m.Mins.Y, m.Mins.Z], [m.Maxs.X, m.Maxs.Y, m.Maxs.Z], [.. hulls]) { Solid = [.. solid] };
        }
        var left = lump.Entities.Where(e => e.ClassName.Equals("prop_door_rotating", StringComparison.OrdinalIgnoreCase) && e.Get("model") is { } model && modelCentre(model) is { Y: < 0 }).Select(e => e.Index);
        const int LadderContents = 0x20000000;
        var ladders = new List<float[]>();
        foreach (var b in g.Brushes)
            if ((b.Contents & LadderContents) != 0 && BspCollision.BrushFaces(g, b).SelectMany(f => f.Points).ToList() is { Count: > 0 } points
                && points.Aggregate(Vector3.Min) is var low && points.Aggregate(Vector3.Max) is var high && high.Z - low.Z > 16) ladders.Add([low.X, low.Y, low.Z, high.X, high.Y, high.Z]);
        // The gun moves the map's own portals, and makes those the map doesn't have (CProp_Portal::FindPortal). Those come after all others, so that the rest keep their numbers.
        var armed = lump.Entities.Any(e => e.ClassName.Equals("weapon_portalgun", StringComparison.OrdinalIgnoreCase));
        string[][] made = !armed ? [] : [.. new[] { "0", "1" }
            .Where(second => !lump.Entities.Any(e => e.ClassName.Equals("prop_portal", StringComparison.OrdinalIgnoreCase) && (e.Get("PortalTwo") ?? "0") == second && (e.Get("LinkageGroupID") ?? "0") == "0"))
            .Select(second => new[] { "classname", "prop_portal", "origin", "0 0 0", "PortalTwo", second, "Activated", "0" })];
        return new([.. packs], [.. lump.Entities.Select(Strings), .. made], brushes, [.. left]) { NoPortal = armed ? [.. WithoutPortals(g)] : [], TakesPortal = armed && tree is not null ? WithPortals(g, tree, brushes.Keys) : [], Nodes = tree is null ? [] : Pack(tree), Ladders = [.. ladders] };
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Node(float X, float Y, float Z, float Distance, int Front, int Back);

    static byte[] Pack(BspTree tree)
    {
        int Child(int n) => n >= 0 ? n : -(n + 1) < tree.Leaves.Length && tree.Leaves[-(n + 1)].IsSolid ? -2 : -1;
        return MemoryMarshal.AsBytes<Node>(tree.Nodes.Select(n => (uint)n.PlaneNum < (uint)tree.Planes.Length && tree.Planes[n.PlaneNum] is var p
            ? new Node(p.Normal.X, p.Normal.Y, p.Normal.Z, p.Distance, Child(n.Front), Child(n.Back)) : new Node(1, 0, 0, 0, -1, -1)).ToArray()).ToArray();
    }

    /// <summary>The saved nodes as a tree that can only tell whether something solid is in the way; null = not known.</summary>
    const int SurfNoPortal = 0x20, SurfTranslucent = 0x10;

    static float[] Surface(BspGeometry g, BspFace f)
    {
        var p = g.Planes[f.PlaneNum];
        return [p.Normal.X, p.Normal.Y, p.Normal.Z, p.Distance, .. g.FaceVertices(f).Select(v => g.Vertices[v]).SelectMany(v => new[] { v.X, v.Y, v.Z })];
    }

    static IEnumerable<BspFace> FacesWith(BspGeometry g, int model, Func<int, bool> flags)
    {
        if (model >= g.Models.Count) yield break;
        var m = g.Models[model];
        for (var i = Math.Max(0, m.FirstFace); i < m.FirstFace + m.NumFaces && i < g.Faces.Length; i++)
            if ((uint)g.Faces[i].TexInfo < (uint)g.TexInfos.Length && flags(g.TexInfos[g.Faces[i].TexInfo].Flags)) yield return g.Faces[i];
    }

    static IEnumerable<float[]> WithoutPortals(BspGeometry g) => FacesWith(g, 0, f => (f & (SurfNoPortal | BspTexInfo.SurfSky | BspTexInfo.SurfSky2D)) != 0).Select(f => Surface(g, f));

    static Dictionary<int, float[][]> WithPortals(BspGeometry g, BspTree tree, IEnumerable<int> models)
    {
        var found = new Dictionary<int, float[][]>();
        foreach (var i in models)
        {
            // Not glass, grates and what can be walked through.
            if (!tree.ModelBrushes(g.Models[i]).Any(b => (uint)b < (uint)g.Brushes.Length && (g.Brushes[b].Contents & BspCollision.ContentsSolid) != 0)) continue;
            float[][] faces = [.. FacesWith(g, i, f => (f & (SurfNoPortal | SurfTranslucent | BspTexInfo.SurfSky | BspTexInfo.SurfSky2D | BspTexInfo.SurfNoDraw)) == 0).Select(f => Surface(g, f))];
            if (faces.Length > 0) found[i] = faces;
        }
        return found;
    }

    internal BspTree? Walls()
    {
        if (Nodes.Length == 0) return null;
        var nodes = MemoryMarshal.Cast<byte, Node>(Nodes).ToArray();
        BspLeaf Leaf(int contents) => new(contents, 0, 0, default, default, 0, 0);
        return new()
        {
            Planes = [.. nodes.Select(n => new BspPlane(new(n.X, n.Y, n.Z), n.Distance, 0))], Nodes = [.. nodes.Select((n, i) => new BspNode(i, n.Front, n.Back))],
            Leaves = [Leaf(0), Leaf(BspLeaf.ContentsSolid)], LeafBrushes = [], Lights = [], Ambient = [], SkyFaces = [],
        };
    }

    /// <summary>The model the game's code picks for an entity that names none.</summary>
    public static bool IsCharacter(Entity e) => HalfLife2Pack.IsCharacter(e) || InfraPack.IsCharacter(e);
    public static string? DefaultModel(Entity e) => Portal2Pack.DefaultModel(e) ?? InfraPack.DefaultModel(e) ?? HalfLife2Pack.DefaultModel(e);

    static string[] Strings(Entity e)
    {
        var all = e.KeyValues.SelectMany(kv => new[] { kv.Key, kv.Value });
        return [.. e.Get("model") is not { Length: > 0 } && DefaultModel(e) is { } model ? all.Append("model").Append(model) : all];
    }

    public EntityLump Lump()
    {
        var text = new StringBuilder();
        foreach (var e in Entities)
        {
            text.Append("{\n");
            for (var i = 0; i + 1 < e.Length; i += 2) text.Append('"').Append(e[i]).Append("\" \"").Append(e[i + 1]).Append("\"\n");
            text.Append("}\n");
        }
        return EntityLump.Parse(text.ToString());
    }
}

/// <summary>
/// Runs a dropped map's entity logic (<see cref="LogicWorld"/>) for a host that shows it: the host says where players are and what they used, and gets back which
/// entities moved, appeared or vanished. Everything is in Source units and axes.
/// </summary>
public sealed partial class MapLogic
{
    /// <summary>Entities are lump indices, as in the node names. Uses: (entity, player).</summary>
    /// <param name="Report">Wants <see cref="Output.Report"/>.</param>
    /// <param name="Pressed">Of <see cref="Setup.Holds"/>, those somebody keeps pressed; null = the host can't tell.</param>
    /// <param name="Places">Now and then, where the host has the entities of <see cref="Setup.Check"/>: (entity, x, y, z).</param>
    /// <param name="Aboard">(player, the <see cref="Ride"/> they're carried by, or -1).</param>
    public sealed record Input(double Dt, float[][] Players, int[][] Uses, bool Report = false, float[][]? Places = null, int[][]? Aboard = null, int[]? Pressed = null)
    {
        /// <summary>Loose things in somebody's hand: (entity, player, place x, y, z, turn from where the map put it x, y, z, w).</summary>
        public float[][] Held { get; init; } = [];
        /// <summary>Where people look, when <see cref="Setup.Looks"/> asks for it: (player, eyes x, y, z, direction x, y, z).</summary>
        public float[][] Views { get; init; } = [];
        /// <summary>Whoever sees through an entity's own <see cref="IViewLogic.EyePoint"/>, and where that is: (player, x, y, z).</summary>
        public float[][] Riders { get; init; } = [];
        /// <summary>Those the host can put on ladders, unless they fly or hold on with their hands.</summary>
        public Walker[] Walkers { get; init; } = [];
        /// <summary>Of portal guns: (player, 0 = blue or 1 = orange, from x, y, z, direction x, y, z).</summary>
        public float[][] Shots { get; init; } = [];
        /// <summary>Of crowbars and gravity guns: (player, what as in <see cref="Act"/>, from x, y, z, direction x, y, z, how far; 0 = as in the game).</summary>
        public float[][] Swings { get; init; } = [];
        /// <summary>Where gravity guns in hands point: (player, from x, y, z, direction x, y, z).</summary>
        public float[][] Aims { get; init; } = [];
    }
    // Hide takes an entity away with everything on it; Undraw only stops drawing it, so it stays solid.
    /// <summary>T = offset from where the map put it, R = rotation (x y z w) about its origin, both in map space with its parent at rest.</summary>
    public sealed record Move(int E, float[] T, float[] R);
    /// <param name="Style">As in <see cref="Output.Lamps"/>.</param>
    public sealed record LampColor(int Style, float[] Color);
    public sealed record Jump(int Player, float[] To, float? Yaw)
    {
        /// <summary>To where this camera is now, below its eye, facing as it does; 'To' is only the floor there then. Comes when the camera rides on a bone.</summary>
        public View? From { get; init; }
    }
    /// <summary>Start a clip (index into <see cref="Setup.Clips"/>), or only change the rate of what plays; 0 = pause.</summary>
    public sealed record Animate(int E, int Clip, float Rate, bool Start, float From = 0);
    /// <summary>Put an entity's node under another's (-1 = none), at an attachment ("source attachment name") if given; Snap = exactly onto it, else it stays where it is.</summary>
    /// <param name="FromRest">Tie it as if both were still where the map put them; its place now comes with <see cref="Output.Moves"/>.</param>
    public sealed record Attach(int E, int To, string? Point, bool Snap, bool FromRest = false);
    public sealed record Output(List<Move> Moves, List<int> Show, List<int> Hide, List<int> Draw, List<int> Undraw, List<Jump> Jumps, List<string> Log)
    {
        public List<Attach> Attached { get; init; } = [];
        public List<Animate> Animated { get; init; } = [];
        public List<Sound> Sounds { get; init; } = [];
        public List<Effect> Effects { get; init; } = [];
        public List<Beam> Beams { get; init; } = [];
        public List<Tint> Tints { get; init; } = [];
        /// <summary>Glows that went on or off, by their <see cref="Glow.Lead"/>.</summary>
        public List<int> Lit { get; init; } = [];
        public List<int> Unlit { get; init; } = [];
        /// <summary>Loose things that can (1) or can't (0) be picked up any more: (entity, can).</summary>
        public List<int[]> Grabs { get; init; } = [];
        /// <summary>Where things in hands got to, as <see cref="Input.Held"/> without the player, and whether (1) that is at the hand.</summary>
        public List<float[]> Holds { get; init; } = [];
        /// <summary>Loose things to make another one of, before anything else here: (its new number, the entity it's like). It starts where the map had that one.</summary>
        public List<int[]> Copies { get; init; } = [];
        /// <summary>(entity, skin) of what looks different from now on.</summary>
        public List<int[]> Skins { get; init; } = [];
        /// <summary>(screen, the camera it shows from now on or -1).</summary>
        public List<int[]> Screens { get; init; } = [];
        /// <summary>(camera, degrees across): it films with that angle; 0 = it stops and its last picture stays.</summary>
        public List<float[]> Films { get; init; } = [];
        public List<Face> Faces { get; init; } = [];
        public List<Climbing> Climbs { get; init; } = [];
        public List<Shade> Shades { get; init; } = [];
        /// <summary>What can be used here: (entity, 0 = off, 1 = someone is near, 2 = someone looks at it).</summary>
        public List<int[]> Highlights { get; init; } = [];
        public List<Fog> Fogs { get; init; } = [];
        public List<Grade> Grades { get; init; } = [];
        public List<Veil> Veils { get; init; } = [];
        public List<Caption> Captions { get; init; } = [];
        public List<Sign> Signs { get; init; } = [];
        public List<Shake> Shakes { get; init; } = [];
        /// <summary>(player, how many times as fast as usual they walk from now on).</summary>
        public List<float[]> Speeds { get; init; } = [];
        public List<Lens> Lenses { get; init; } = [];
        /// <summary>(player, index into <see cref="Setup.Pictures"/> or -1).</summary>
        public List<int[]> Pictures { get; init; } = [];
        /// <summary>Who sees the map from somewhere else, or no longer does.</summary>
        public List<View> Views { get; init; } = [];
        /// <summary><see cref="Setup.Pushes"/> that were switched: (entity, 0 or 1).</summary>
        public List<int[]> Pushes { get; init; } = [];
        /// <summary>Lamps that were switched: (light style, 0 or 1).</summary>
        public List<int[]> Lamps { get; init; } = [];
        /// <summary>Lamps with another colour: linear, against how they were made.</summary>
        public List<LampColor> LampColors { get; init; } = [];
        public List<RopeMove> Ropes { get; init; } = [];
        /// <summary>How much brighter everything is to be shown than it was baked; null = as before.</summary>
        public float? Exposure { get; set; }
        /// <summary>Ladders that were switched on (1) or off (0): (index into <see cref="Setup.Ladders"/>, on).</summary>
        public List<int[]> Ladders { get; init; } = [];
        public List<Portal> Portals { get; init; } = [];
        /// <summary>Who has a portal gun from now on: (player, colours as in <see cref="NextMap.Gun"/>, an entity that looks like it or -1, how that is turned on the map x, y, z, w).</summary>
        public List<float[]> Guns { get; init; } = [];
        /// <summary>The same for a crowbar (1) or a gravity gun (2): (player, which, an entity that looks like it or -1, its turn).</summary>
        public List<float[]> Weapons { get; init; } = [];
        public NextMap? Next { get; set; }
        /// <summary>Lines for a test report.</summary>
        public List<string> Report { get; init; } = [];
        internal bool Empty => Signs.Count + Guns.Count + Weapons.Count + Holds.Count + Portals.Count + Pictures.Count + Views.Count + Speeds.Count + Lenses.Count + Veils.Count + Captions.Count + Shakes.Count + Lamps.Count + LampColors.Count + Highlights.Count + Fogs.Count + Grades.Count + Pushes.Count == 0 && Next is null && Report.Count == 0 && Screens.Count + Films.Count + Faces.Count + Climbs.Count + Ladders.Count + Shades.Count + Ropes.Count == 0 && Exposure is null && Moves.Count + Show.Count + Hide.Count + Draw.Count + Undraw.Count + Jumps.Count + Log.Count + Attached.Count + Animated.Count + Sounds.Count + Effects.Count + Beams.Count + Tints.Count + Lit.Count + Unlit.Count + Grabs.Count + Copies.Count + Skins.Count == 0;
    }
    /// <summary>The map wants to go on in another one. The host should stop stepping this one while it loads that, as the engine does.</summary>
    /// <param name="Mark">Where the landmark both maps share is in this one; null = it has none.</param>
    /// <param name="Player">Who walked into it; -1 = nobody, the map decided.</param>
    /// <param name="Offset">Where they stood, from the landmark; it's the same spot in the next map.</param>
    /// <param name="Vehicle">The "globalname" of what they rode on, if it goes on in the next map; <paramref name="Seat"/> is their place in its own axes.</param>
    public sealed record NextMap(string Map, string Landmark, float[]? Mark, int Player, float[]? Offset = null, string? Vehicle = null, float[]? Seat = null)
    {
        /// <summary>How things with a "globalname" sit on others with one ("child on parent" → x, y, z and a turn x, y, z, w in the parent's axes): the engine carries that over.</summary>
        public Dictionary<string, float[]> Carried { get; init; } = [];
        /// <summary>People near whoever left, by "class name": place from the landmark and yaw. They walk over into the next map, which has a pattern of whoever it expects.</summary>
        public Dictionary<string, float[]> People { get; init; } = [];
        /// <summary>It starts as a new game.</summary>
        public bool Fresh { get; init; }
        /// <summary>The portals people with a portal gun can make: 1 = blue, 2 = orange.</summary>
        public int Gun { get; init; }
        /// <summary>Other weapons people have: 1 = crowbar, 2 = gravity gun.</summary>
        public int Weapons { get; init; }
    }
    /// <summary>The first answer: what players can press, and the animations.</summary>
    public sealed record Setup(int[] Usable, int Entities, int Simulated, MapLogicData.Clip[] Clips, Dictionary<int, string> Animated, Ride[] Rides, string SoundFolder, MapSounds.File[] SoundFiles)
    {
        /// <summary>Where players coming from another map start; null = nobody does, or this map doesn't have the landmark.</summary>
        public float[]? Arrive { get; init; }
        /// <summary>What faces do in scenes, and who has such a face: entity → <see cref="MapFaces.Clip.Model"/>.</summary>
        public MapFaces.Clip[] Faces { get; init; } = [];
        public Dictionary<int, string> Faced { get; init; } = [];
        /// <summary>What isn't where the map put it even before the first step: a train turns to its track.</summary>
        public Move[] Moves { get; init; } = [];
        /// <summary>Entities whose places the host can report back, to find out when it shows something else than the logic means.</summary>
        public int[] Check { get; init; } = [];
        /// <summary>Of <see cref="Usable"/>, those that work as long as they are held down.</summary>
        public int[] Holds { get; init; } = [];
        /// <summary>Ropes to draw between two points; <see cref="Output.Ropes"/> moves those that don't hang on one thing altogether.</summary>
        public Rope[] Ropes { get; init; } = [];
        /// <summary>Loose things people can pick up, now (1) or perhaps later (0): (entity, now).</summary>
        public int[][] Grabs { get; init; } = [];
        /// <summary>Entities with several looks, and the skin they start with.</summary>
        public int[][] Skins { get; init; } = [];
        /// <summary>The particle systems <see cref="Output.Effects"/> refers to; their textures are in <see cref="SoundFolder"/>.</summary>
        public ParticleRecipe[] Particles { get; init; } = [];
        public Ladder[] Ladders { get; init; } = [];
        /// <summary>As <see cref="Output.Lamps"/>, for all of them.</summary>
        public int[][] Lamps { get; init; } = [];
        public Push[] Pushes { get; init; } = [];
        /// <summary>Colour tables (.raw) in <see cref="SoundFolder"/>.</summary>
        public string[] Grades { get; init; } = [];
        /// <summary>What lens flares are made of, by entity; the pictures are in <see cref="SoundFolder"/>.</summary>
        public Dictionary<int, MapLenses.Part[]> Lenses { get; init; } = [];
        /// <summary>What may lie over somebody's view (<see cref="Output.Pictures"/>).</summary>
        public MapPictures.Picture[] Pictures { get; init; } = [];
        /// <summary>There is fog somewhere on the map.</summary>
        public bool Fog { get; init; }
        /// <summary>Cameras that screens show; <see cref="Output.Films"/> says when they film.</summary>
        public Film[] Films { get; init; } = [];
        /// <summary>(screen, the camera it shows or -1).</summary>
        public int[][] Screens { get; init; } = [];
        /// <summary>The map wants to know what people look at.</summary>
        public bool Looks { get; init; }
        /// <summary>Maps this one leads to, for getting them ready in advance.</summary>
        public string[] Next { get; init; } = [];
    }
    /// <summary>Space in and just above something that carries players, in the entity's own axes from its origin.</summary>
    public sealed record Ride(int E, float[] Mins, float[] Maxs);

    readonly record struct Pose(Vector3 Offset, Quaternion Turn, bool Visible, bool Drawn = true)
    {
        public static readonly Pose Rest = new(Vector3.Zero, Quaternion.Identity, true);
    }

    sealed class Tracked
    {
        public required SimEntity Sim { get; set; }
        public Vector3 Origin, Angles;
        public Tracked? Parent;
        public Pose Pose = Pose.Rest;
        public double Sign = 1, Last;
        public bool Moves;
        /// <summary>Where something that doesn't move by itself belongs on its parent.</summary>
        public Pose Set = Pose.Rest;
        /// <summary>A script put it there (<see cref="Set"/>), and where what moves by itself would have been then: it stays put until it moves on.</summary>
        public bool Put;
        public Pose? Under;
        /// <summary>The angles a script gave it, as it wrote them.</summary>
        public Vector3? Told;
        /// <summary>For what moves by itself and was hooked onto something else on the way: its own pose, and where it and its new parent were at that moment. Its moves count on from there.</summary>
        public (Pose Pose, Vector3 At, Quaternion Turn, Vector3 ParentAt, Quaternion ParentTurn)? Hooked;
        public int Plays;
        public float Rate = 1;
        public int Clip = -1;
    }

    readonly LogicWorld world;
    readonly MapLogicData data;
    readonly Dictionary<int, Tracked> tracked = [];
    readonly List<Tracked> watched = [];
    readonly List<(Tracked E, MapLogicData.Brush Volume, float Margin)> volumes = [];
    readonly Dictionary<int, SimEntity> players = [];
    readonly HashSet<(SimEntity Trigger, int Player)> inside = [];
    readonly HashSet<string> told = new(StringComparer.Ordinal);
    readonly HashSet<int> left;
    readonly Dictionary<(string Set, string Sequence), int> clips = [];
    readonly Dictionary<(string Model, string Sequence), MapLogicData.Length> lengths = [];
    readonly List<Tracked> animated = [];
    readonly List<Attach> attach = [];

    /// <param name="from">What the map players come from said; null = they start here.</param>
    public MapLogic(MapLogicData data, NextMap? from = null)
    {
        this.data = data;
        walls = data.Walls();
        ReadFloors();
        ReadWays();
        left = [.. data.LeftHinged];
        for (var i = 0; i < data.Clips.Length; i++) clips[(data.Clips[i].Set, data.Clips[i].Sequence.ToLowerInvariant())] = i;
        foreach (var l in data.Lengths) lengths[(l.Model, l.Sequence)] = l;
        var packs = MapLogicData.PacksOf(data.Packs);
        var lump = data.Lump();
        // From JSON they come back minding capitals.
        var (titles, words) = (new Dictionary<string, ScreenTitle>(data.Texts.Titles, StringComparer.OrdinalIgnoreCase), new Dictionary<string, string>(data.Texts.Words, StringComparer.OrdinalIgnoreCase));
        world = new LogicWorld(lump, packs, new LogicOptions
        {
            SequenceDuration = (model, sequence) => lengths.TryGetValue((SourcePath.Normalize(model), sequence.ToLowerInvariant()), out var l) && !l.Looping ? l.Seconds : null,
            Sequence = (model, sequence) => lengths.TryGetValue((SourcePath.Normalize(model), sequence.ToLowerInvariant()), out var l)
                ? new(l.Seconds, l.Looping, l.Travel is [var x, var y, var z, ..] ? new(x, y, z) : default, l.Travel is [_, _, _, var turn] ? turn : 0) { Events = [.. l.Events.Select(x => (x[0], (int)x[1]))] } : null,
            Load = from is { Fresh: false } ? MapLoadKind.Transition : MapLoadKind.NewGame,
            Route = Route,
            Reaches = Reaches,
            FlyRoute = FlyRoute,
            AirNodes = () => airNodes,
            Floor = FloorUnder,
            Place = PlaceOf,
            Facing = FacingOf,
            Put = Put,
            Motion = MotionOf,
            Drive = Drive,
            Script = name => data.Scripts.GetValueOrDefault(name),
            MapName = data.Map,
            Title = titles.GetValueOrDefault,
            Words = name => words.GetValueOrDefault(name.Trim().TrimStart('#')),
            Credits = data.Texts.Credits,
            Rules = name => MapResponses.Find(data.Responses, name),
            Clear = (a, b) => walls is null || walls.Trace(a, b) >= 0.99f,
            Scene = name => MapScenes.Find(data.Scenes, name),
            Act = name => MapActs.Find(data.Acts, name),
            BrushBounds = i => data.Brushes.TryGetValue(i, out var b) ? (new(b.Mins), new Vector3(b.Maxs)) : null,
        });
        var named = new Dictionary<string, Tracked>(StringComparer.OrdinalIgnoreCase);
        foreach (var sim in world.Entities.ToList())
        {
            if (sim.Source is not { } e) continue;
            e.TryGetVector("origin", out var origin);
            e.TryGetVector("angles", out var angles);
            var t = tracked[e.Index] = new() { Sim = sim, Origin = origin, Angles = angles, Moves = Moves(sim.Logic) };
            if (e.TargetName is { } n) named.TryAdd(n, t);
            if (HasShape(sim) || t.Moves || sim is { Logic: DecalLogic, Name: not null }) watched.Add(t);
            if (sim.Logic is SoundscapeLogic { ByTrigger: false }) soundscapes.Add(sim);
            if (sim.Logic is ConveyorLogic belt) belts.Add((t, belt));
            if (sim.Logic is PushTriggerLogic push) pushes.Add((t, push));
            if (sim.Logic is LightGlowLogic flare && data.Glows.Contains(e.Index)) flares.Add((t, flare));
            if (sim.Logic is ColorCorrectionLogic { File: { } table } grade && data.Grades.Of.TryGetValue(MapGrades.Key(table), out var number)) grades.Add((grade, number));
            if (sim.Logic is LensFlareLogic lens && data.Lenses.Of.ContainsKey(e.Index)) lenses.Add((t, lens));
            if (sim.Logic is MicrophoneLogic) microphones.Add(sim);
            if (sim.Logic is WorldTextLogic) { signs[t] = new(e.Index, null, 0, 0, 0, []); if (!watched.Contains(t)) watched.Add(t); }
            if (sim.Logic is IAnimatedLogic && data.Animated.ContainsKey(e.Index)) animated.Add(t);
            if (sim.Logic is IAnimatedLogic) acting.Add(t);
            if (sim.Logic is TeslaLogic tesla) teslas.Add(tesla);
            if (sim.Logic is BeamLogic beam && beams.Count < MostBeams) beams.Add((t, beam));
            if (sim.Logic is FloorButtonLogic) volumes.Add((t, FloorButton, 0));
            if (sim.Get("model") is not ['*', ..] key || !int.TryParse(key.AsSpan(1), out var i) || !data.Brushes.TryGetValue(i, out var brush)) continue;
            // Touch-operated doors and buttons are solid, so players stand next to them, not in them.
            if (sim.Logic is TriggerLogic) volumes.Add((t, brush, IsHandle(sim) ? 8 : 0));
            else if ((sim.Logic is DoorLogic && sim.HasSpawnFlag(1024)) || (sim.Logic is ButtonLogic && sim.HasSpawnFlag(256)) || sim.Logic is PlatLogic { ByTouch: true }) volumes.Add((t, brush, 4));
        }
        foreach (var t in tracked.Values)
            if (t.Sim.Get("parentname")?.Split(',')[0] is { Length: > 0 } p && named.TryGetValue(p, out var parent) && !Chain(parent).Contains(t))
            {
                t.Parent = parent;
                // "name,attachment": tied to that point from the start, keeping its distance.
                if (t.Sim.Get("parentname")!.Split(',').ElementAtOrDefault(1) is { Length: > 0 } point && unsure.Add(t)) attach.Add(new(t.Sim.Source!.Index, parent.Sim.Source!.Index, point.ToLowerInvariant(), false));
            }
        foreach (var i in data.Glows) if (tracked.TryGetValue(i, out var lead)) glowing.Add((lead, Shines(lead)));
        ReadNodes(lump);
        LetLive();
        world.Start();
        foreach (var e in world.Entities)
            if (MaterialControlLogic.Shows(world, e) is var (on, _, _, _) && on.Source is { } screen && tracked.TryGetValue(screen.Index, out var shown) && !TakesSkins(on)) framed.TryAdd(shown, (MaterialControlLogic)e.Logic!);
        foreach (var i in data.Skinned) if (tracked.TryGetValue(i, out var t) && LookOf(t) is { } look) skins[t] = look;
        ReadPhysics();
        world.Another = Another;
        ReadLadders();
        ReadPortals();
        ReadGuns(from);
        ReadWeapons(from);
        ReadHinges();
        ReadLight();
        foreach (var (e, t) in tracked) if (t.Sim.Logic is IHeldLogic { CanHold: true } b) holds.Add((e, b));
        if (from is not null) SitAsBefore(from);
        if (from is not null) WalkOver(from);
        arrival = from is null ? null : Arrival(from);
    }

    /// <summary>
    /// A cart that rolls while someone stands at its handle. The host's bodies aren't as slim as the game's: they were stopped by the cart right at the edge of its
    /// trigger, and it went a frame at a time (bm_c1a0b, 2026-12-31).
    /// </summary>
    static bool IsHandle(SimEntity e) => e.Get("parentname")?.Split(',')[0] is { Length: > 0 } on
        && e.Connections.Any(c => c.Output.Equals("OnStartTouch", StringComparison.OrdinalIgnoreCase) && c.Target.Equals(on, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whoever dawdles in Black Mesa's test chamber is killed by a relay that also switches the rest of the map off; the game then loads the last save. Nobody dies
    /// here and there is no save, so that would be the end of the map (bm_c1a0b, 2026-12-31). Relays that kill the player stay out of it.
    /// </summary>
    void LetLive()
    {
        foreach (var relay in world.Entities.Where(e => e.Logic is LogicRelayLogic))
            if (relay.Connections.Any(c => c.Input.Equals("Command", StringComparison.OrdinalIgnoreCase) && c.Parameter.Trim().Equals("kill", StringComparison.OrdinalIgnoreCase)))
            {
                relay.Connections.Clear();
                lost.Add($"{relay.Source} would kill the player and end the map: left out");
            }
    }

    static readonly MapLogicData.Brush FloorButton = new([-FloorButtonLogic.HalfWidth, -FloorButtonLogic.HalfWidth, 0], [FloorButtonLogic.HalfWidth, FloorButtonLogic.HalfWidth, FloorButtonLogic.Height], [[0, 0, 1, FloorButtonLogic.Height]]);

    readonly Dictionary<Tracked, int> skins = [];
    readonly List<(Tracked Lead, bool On)> glowing = [];
    readonly List<(int Entity, IHeldLogic Button)> holds = [];
    bool Shines(Tracked t) => !t.Sim.Removed && (t.Sim.Logic is LightGlowLogic ? flared.TryGetValue(t, out var f) && f.Fade > 0 : t.Sim.Logic is not (EffectLogic { On: false } or NewLightLogic { On: false } or ProjectorLogic { On: false }));

    static IEnumerable<Tracked> Chain(Tracked? t) { for (; t is not null; t = t.Parent) yield return t; }

    static bool HasShape(SimEntity e) => e.Get("model") is { Length: > 0 } m && (m[0] == '*' || m.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) && e.Logic is not TriggerLogic;
    static bool Moves(EntityLogic? l) => l is ICharacterLogic or DoorLogic or PropDoorLogic or ButtonLogic or MoveLinearLogic or RotatingLogic or TrackTrainLogic or FuncTrainLogic or PlatLogic or ValveLogic or IPlacedLogic;

    static bool Usable(SimEntity e) => e.Logic switch
    {
        ButtonLogic => e.HasSpawnFlag(1024), DoorLogic => e.HasSpawnFlag(256) && !e.HasSpawnFlag(32768), PropDoorLogic => !e.HasSpawnFlag(32768), InfraButtonLogic b => b.Usable, ValveLogic v => v.Usable, PedestalButtonLogic or IInfraUsable or ChargerLogic => true, _ => false,
    };

    /// <summary>For tests.</summary>
    internal LogicWorld World => world;
    internal MapLogicData Data => data;

    public Setup Describe()
    {
        foreach (var t in watched)
            if (Current(t) is var p && (p.Offset != Vector3.Zero || p.Turn != Quaternion.Identity)) t.Pose = t.Pose with { Offset = p.Offset, Turn = p.Turn };
        var (films, screens) = DescribeScreens();
        return new([.. tracked.Where(t => Usable(t.Value.Sim)).Select(t => t.Key)], tracked.Count, world.Entities.Count(e => e.Logic is not null), data.Clips, data.Animated, [.. Rides()], data.Sounds.Folder, data.Sounds.Files)
        {
            Moves = [.. watched.Where(t => t.Pose != Pose.Rest).Select(t => new Move(t.Sim.Source!.Index, [t.Pose.Offset.X, t.Pose.Offset.Y, t.Pose.Offset.Z], [t.Pose.Turn.X, t.Pose.Turn.Y, t.Pose.Turn.Z, t.Pose.Turn.W]))],
            Check = [.. watched.Where(t => (t.Moves || t.Parent is not null) && !Chain(t).Any(up => data.Sky.Contains(up.Sim.Source!.Index))).Select(t => t.Sim.Source!.Index)],
            Holds = [.. holds.Where(h => Usable(tracked[h.Entity].Sim)).Select(h => h.Entity)],
            Films = films,
            Screens = screens,
            Faces = data.Faces.Clips,
            Faced = Faced(),
            Ropes = DescribeRopes(),
            Grabs = [.. Grabbables()],
            Skins = [.. skins.Select(s => new[] { s.Key.Sim.Source!.Index, s.Value })],
            Particles = data.Particles.Systems,
            Ladders = DescribeLadders(),
            Lamps = DescribeLamps(),
            Pushes = DescribePushes(),
            Grades = data.Grades.Files,
            Lenses = data.Lenses.Of,
            Pictures = [.. data.Pictures.Of.Values],
            Fog = world.Entities.Any(e => e.Logic is FogLogic),
            Looks = volumes.Any(v => v.E.Sim.Logic is LookTriggerLogic) || world.Entities.Any(e => e.Logic is ScriptConditionsLogic) || (lit ??= FindLit()).Count > 0 || TwoColouredFog || lenses.Count > 0,
            Arrive = arrival?.Invoke() is { } at ? [at.X, at.Y, at.Z] : null,
            Next = [.. world.Entities.Where(e => e.Logic is ChangeLevelLogic).Select(e => e.Get("map")?.ToLowerInvariant()).Concat(world.Entities.SelectMany(e => e.Source?.Outputs ?? []).Where(c => c.Input.Equals("Command", StringComparison.OrdinalIgnoreCase)).Select(c => CommandLogic.MapOf(c.Parameter))).OfType<string>().Where(m => m.Length > 0).Distinct()],
        };
    }

    // ---- from map to map ----

    readonly Func<Vector3>? arrival;
    const double Settling = 4; // seconds in which a fall means the floor wasn't there yet
    const float Fallen = 60;

    /// <summary>Where someone arriving belongs, right now: in the seat they had when their vehicle goes on here, else at the same distance from the landmark.</summary>
    Func<Vector3>? Arrival(NextMap from)
    {
        static Vector3 V(float[] v) => new(v[0], v[1], v[2]);
        if (from is { Vehicle: { } name, Seat: { } seat } && tracked.Values.FirstOrDefault(t => name.Equals(t.Sim.Get("globalname"), StringComparison.OrdinalIgnoreCase)) is { } vehicle)
            return () => Now(vehicle) is var (at, turn) ? at + Vector3.Transform(V(seat), turn) : default;
        if (from.Offset is { } offset && Landmark(from.Landmark) is { } mark) return () => mark + V(offset);
        return null;
    }

    /// <summary>Where an entity is on the map right now, with everything it hangs on.</summary>
    (Vector3 At, Quaternion Turn) Now(Tracked t)
    {
        var pose = t.Put ? Current(t) : t.Pose; // a script may ask right after it has put it there
        if (t.Hooked is not { } h) return Carried(t.Parent, t.Origin + pose.Offset, pose.Turn * Rotation(t.Angles));
        // The same as the host does: Reparent keeps its place and takes back the moves so far.
        var (at, turn) = (h.At + t.Pose.Offset - h.Pose.Offset, t.Pose.Turn * Quaternion.Conjugate(h.Pose.Turn) * h.Turn);
        if (t.Parent is null) return (at, turn);
        var (on, under) = Now(t.Parent);
        var since = under * Quaternion.Conjugate(h.ParentTurn);
        return (on + Vector3.Transform(at - h.ParentAt, since), since * turn);
    }

    /// <summary>A place given as if everything were still where the map put it, taken along by what it hangs on.</summary>
    (Vector3 At, Quaternion Turn) Carried(Tracked? by, Vector3 at, Quaternion turn)
    {
        if (by is null) return (at, turn);
        var (on, under) = Now(by);
        var since = under * Quaternion.Conjugate(Rotation(by.Angles));
        return (on + Vector3.Transform(at - by.Origin, since), since * turn);
    }

    /// <summary>The other way round.</summary>
    (Vector3 At, Quaternion Turn) Uncarried(Tracked? by, Vector3 at, Quaternion turn)
    {
        if (by is null) return (at, turn);
        var (on, under) = Now(by);
        var back = Rotation(by.Angles) * Quaternion.Conjugate(under);
        return (by.Origin + Vector3.Transform(at - on, back), back * turn);
    }

    static string? Global(Tracked? t) => t?.Sim.Get("globalname") is { Length: > 0 } g ? g.ToLowerInvariant() : null;

    void SitAsBefore(NextMap from)
    {
        foreach (var t in tracked.Values.Where(t => !t.Moves))
            if (Global(t) is { } name && t.Parent is { } on && Global(on) is { } under && from.Carried.TryGetValue($"{name} on {under}", out var c))
            {
                var rest = Rotation(on.Angles);
                t.Set = Pose.Rest with { Offset = on.Origin + Vector3.Transform(new(c[0], c[1], c[2]), rest) - t.Origin, Turn = rest * new Quaternion(c[3], c[4], c[5], c[6]) * Quaternion.Conjugate(Rotation(t.Angles)) };
            }
    }

    /// <summary>CChangeLevel::BuildChangeList takes everybody the landmark can see along. Only those the next map has a body for can be shown: its patterns (NpcTemplateMakerLogic), whose makers wait for a new game.</summary>
    void WalkOver(NextMap from)
    {
        if (Landmark(from.Landmark) is not { } mark) return;
        foreach (var pattern in world.Entities.Where(e => e.Logic is CharacterLogic).Select(e => e.Source).OfType<Entity>().Where(NpcTemplateMakerLogic.IsTemplate).ToList())
            if (Person(pattern.ClassName, pattern.TargetName) is { } who && from.People.TryGetValue(who, out var p))
                NpcTemplateMakerLogic.Make(world, pattern, mark + new Vector3(p[0], p[1], p[2]), p[3]);
    }

    static string? Person(string className, string? name) => name is { Length: > 0 } ? $"{className} {name}".ToLowerInvariant() : null;

    Dictionary<string, float[]> Around(Vector3 feet, Vector3 mark)
    {
        const float Far = 2000;
        var found = new Dictionary<string, float[]>();
        foreach (var t in tracked.Values)
            if (!t.Sim.Removed && t.Sim.Logic is CharacterLogic { Visible: true } && Person(t.Sim.ClassName, t.Sim.Name) is { } who && Now(t) is var (at, turn) && Vector3.Distance(at, feet) < Far)
            {
                var ahead = Vector3.Transform(Vector3.UnitX, turn);
                found[who] = [at.X - mark.X, at.Y - mark.Y, at.Z - mark.Z, MathF.Atan2(ahead.Y, ahead.X) * 180 / MathF.PI];
            }
        return found;
    }

    Dictionary<string, float[]> Sitting()
    {
        var found = new Dictionary<string, float[]>();
        foreach (var t in tracked.Values.Where(t => !t.Moves))
            if (Global(t) is { } name && t.Parent is { } on && Global(on) is { } under)
            {
                var ((at, turn), (from, under_)) = (Now(t), Now(on));
                var back = Quaternion.Conjugate(under_);
                var (p, q) = (Vector3.Transform(at - from, back), back * turn);
                found[$"{name} on {under}"] = [p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W];
            }
        return found;
    }

    Vector3? Landmark(string name, bool leaving = false) => name.Length == 0 ? null
        : name == PointChangeLevelLogic.Entry ? world.Entities.FirstOrDefault(e => e.ClassName.Equals(leaving ? PointChangeLevelLogic.Exit : name, StringComparison.OrdinalIgnoreCase))?.Vector("origin")
        : world.Entities.FirstOrDefault(e => e.ClassName.Equals("info_landmark", StringComparison.OrdinalIgnoreCase) && name.Equals(e.Get("targetname"), StringComparison.OrdinalIgnoreCase))?.Vector("origin");

    NextMap Next(string map, string landmark, SimEntity? by)
    {
        static float[] A(Vector3 v) => [v.X, v.Y, v.Z];
        var (id, who) = players.FirstOrDefault(p => ReferenceEquals(p.Value, by)) is { Value: not null } walked ? (walked.Key, walked.Value) : (-1, players.Values.FirstOrDefault());
        var mark = Landmark(landmark, leaving: true);
        var next = new NextMap(map, landmark, mark is { } m ? A(m) : null, id) { Carried = Sitting(), Fresh = world.StartsOver, Gun = armed.Values.Aggregate(0, (a, b) => a | b), Weapons = weapons.Values.Aggregate(0, (a, b) => a | b) };
        if (who is null) return next;
        var feet = who.Vector("origin");
        next = next with { Offset = mark is { } from ? A(feet - from) : null, People = mark is { } here ? Around(feet, here) : [] };
        // CTrackTrain and others with a "globalname" cross over with their passengers; the next map has its own, which may stand elsewhere.
        foreach (var ride in Rides())
        {
            var t = tracked[ride.E];
            Vector3 In(Tracked v) => Now(v) is var (at, turn) ? Vector3.Transform(feet - at, Quaternion.Conjugate(turn)) : default;
            var seat = In(t);
            const float Wall = 24; // the box is that much smaller than the vehicle
            if (seat.X < ride.Mins[0] - Wall || seat.Y < ride.Mins[1] - Wall || seat.Z < ride.Mins[2] - Wall || seat.X > ride.Maxs[0] + Wall || seat.Y > ride.Maxs[1] + Wall || seat.Z > ride.Maxs[2]) continue;
            if (Chain(t).FirstOrDefault(v => Global(v) is not null) is { } vehicle) return next with { Vehicle = Global(vehicle), Seat = A(In(vehicle)) };
        }
        return next;
    }

    /// <summary>Trains, lifts and platforms: movers with room to stand on, together with every brush and solid model attached to them.</summary>
    IEnumerable<Ride> Rides()
    {
        const float Room = 40, Above = 80;
        static bool Carries(Tracked t) => t.Sim.Logic is TrackTrainLogic or FuncTrainLogic or MoveLinearLogic or PlatLogic or DoorLogic { Rotating: false };
        var found = new HashSet<Tracked>();
        foreach (var t in tracked.Values.Where(Carries).OrderBy(t => Chain(t).Count()))
        {
            if (Chain(t.Parent).Any(found.Contains)) continue; // the lift carries, not its door
            // Models only when the brushes alone leave no room (Black Mesa's tram): a lift's cable is a model too, and would stretch the box up its shaft.
            if (Space(t, false) is not var (mins, maxs) || !Fits(mins, maxs))
                if (Space(t, true) is not { } whole || !Fits(whole.Mins, whole.Maxs)) continue;
                // A model that is the vehicle all by itself: passengers go where it goes, also when the map hooks it to another train (Black Mesa's tram, at its elevator).
                else if (tracked.Values.Where(p => p != t && Chain(p).Contains(t) && BrushOf(p) is null && ShapeOf(p) is { } own && Fits(new(own.Mins), new(own.Maxs)) && p.Sim.Get("modelscale") is null or "1" or "1.0")
                    .MaxBy(p => ShapeOf(p) is var (a, b) ? (b[0] - a[0]) * (b[1] - a[1]) : 0) is { } body)
                {
                    found.Add(t);
                    yield return Box(body, new(ShapeOf(body)!.Value.Mins), new(ShapeOf(body)!.Value.Maxs));
                    continue;
                }
                else (mins, maxs) = whole;
            found.Add(t);
            yield return Box(t, mins, maxs);
        }

        static Ride Box(Tracked t, Vector3 mins, Vector3 maxs)
        {
            // Well inside the walls: whoever only gets brushed by a passing train mustn't be taken along.
            Vector3 In(Vector3 size) => new(MathF.Min(20, size.X / 4), MathF.Min(20, size.Y / 4), 0);
            var inset = In(maxs - mins);
            (mins, maxs) = (mins + inset + new Vector3(0, 0, 16), maxs - inset);
            return new(t.Sim.Source!.Index, [mins.X, mins.Y, mins.Z], [maxs.X, maxs.Y, maxs.Z + Above]);
        }

        static bool Fits(Vector3 mins, Vector3 maxs) => maxs.X - mins.X >= Room && maxs.Y - mins.Y >= Room;
        (Vector3 Mins, Vector3 Maxs)? Space(Tracked t, bool models)
        {
            Vector3 mins = new(float.MaxValue), maxs = new(float.MinValue);
            var back = Quaternion.Conjugate(Rotation(t.Angles));
            foreach (var part in tracked.Values)
            {
                if (!Chain(part).Contains(t) || part.Sim.Logic is TriggerLogic || (models ? ShapeOf(part) : BrushOf(part) is { } brush ? (brush.Mins, brush.Maxs) : null) is not { } b) continue;
                for (var i = 0; i < 8; i++)
                {
                    var corner = new Vector3((i & 1) == 0 ? b.Mins[0] : b.Maxs[0], (i & 2) == 0 ? b.Mins[1] : b.Maxs[1], (i & 4) == 0 ? b.Mins[2] : b.Maxs[2]);
                    var p = Vector3.Transform(Vector3.Transform(corner, Rotation(part.Angles)) + part.Origin - t.Origin, back);
                    (mins, maxs) = (Vector3.Min(mins, p), Vector3.Max(maxs, p));
                }
            }
            return mins.X <= maxs.X ? (mins, maxs) : null;
        }
    }

    // ---- one step ----

    /// <summary>Where a teleport put each player last.</summary>
    readonly Dictionary<int, Vector3> setDown = [];
    const float Aside = 200;

    public Output Step(Input input)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var o = new Output([], [], [], [], [], [], []);
        CheckHost(input, o);
        input = WithRiders(input);
        o.Attached.AddRange(attach);
        attach.Clear();
        var here = new HashSet<int>();
        foreach (var p in input.Players)
        {
            var id = (int)p[0];
            here.Add(id);
            if (!players.TryGetValue(id, out var sim)) players[id] = sim = players.Values.Contains(world.Player) ? world.NewPlayer() : world.Player;
            var at = new Vector3(p[1], p[2], p[3]);
            sim.Set("origin", FormattableString.Invariant($"{at.X} {at.Y} {at.Z}"));
            foreach (var (t, volume, margin) in volumes)
            {
                var key = (t.Sim, id);
                var isIn = !t.Sim.Removed && (Inside(t, volume, at, margin, inside.Contains(key))
                    // A teleport that was to take them on from where the last one set them down, when they have only stepped aside: Kleiner's (d1_trainstation_05) works for three seconds in a box
                    // of 1.4 m. In the game they can hardly walk meanwhile.
                    || t.Sim.Logic is TeleportTriggerLogic && setDown.TryGetValue(id, out var landed) && Vector3.Distance(landed, at) < Aside && Inside(t, volume, landed, margin));
                // Whoever arrives inside the way back would be sent there at once.
                if (isIn && t.Sim.Logic is ChangeLevelLogic && world.Time < 3) inside.Add(key);
                else if (isIn && inside.Add(key)) world.StartTouch(t.Sim, sim);
                else if (!isIn && inside.Remove(key)) world.EndTouch(t.Sim, sim);
            }
        }
        world.Watchers.Clear();
        foreach (var p in input.Players)
        {
            var feet = new Vector3(p[1], p[2], p[3]);
            var view = Array.Find(input.Views, v => (int)v[0] == (int)p[0]);
            world.Watchers.Add((players[(int)p[0]], feet, view is null ? feet + new Vector3(0, 0, 64) : new(view[1], view[2], view[3]), view is null ? default : new(view[4], view[5], view[6])));
        }
        Looks(input);
        foreach (var (trigger, id) in inside.Where(i => i.Player >= 0 && !here.Contains(i.Player)).ToList())
        {
            inside.Remove((trigger, id));
            world.EndTouch(trigger, players[id]);
        }
        TouchByCharacters();
        TouchByMovers();
        foreach (var gone in players.Keys.Where(k => !here.Contains(k)).ToList()) players.Remove(gone);
        foreach (var (e, button) in holds)
        {
            button.HostHolds = input.Pressed is not null;
            // The press itself may come a moment before the news that it lasts.
            if (button is { HostHolds: true, HeldSince: { } since } && !input.Pressed!.Contains(e) && world.Time - since > 0.15) button.LetGo();
        }
        foreach (var use in input.Uses)
            if (tracked.TryGetValue(use[0], out var t) && players.TryGetValue(use[1], out var by))
            {
                var locked = t.Sim.Logic is DoorLogic { IsLocked: true } or PropDoorLogic { IsLocked: true } or ButtonLogic { IsLocked: true } or InfraButtonLogic { IsLocked: true } or ValveLogic { IsLocked: true } or PedestalButtonLogic { IsLocked: true };
                o.Log.Add($"{t.Sim.Source} used{(locked ? ", but it's locked" : t.Sim.Logic is ChargerLogic { Refuses: { } why } ? $", but {why}" : "")}");
                world.Use(t.Sim, by);
            }

        StepLadders(input, o);
        world.RunFor(Math.Clamp(input.Dt, 0, 0.25));
        // Spawned from a template: from here on that is the map's entity.
        while (world.Returned.TryDequeue(out var copy))
            if (copy.Source is { } original && tracked.TryGetValue(original.Index, out var back)) 
            {
                (back.Sim, back.Plays, back.Clip) = (copy, 0, -1);
                StartOver(back);
                // By a spawner somewhere else. People have gone there by themselves.
                Vector3 there = copy.Vector("origin"), faces = copy.Vector("angles");
                if (copy.Logic is not ICharacterLogic && (Vector3.Distance(there, back.Origin) > 0.1f || Vector3.Distance(faces, back.Angles) > 0.1f)) Put(copy, there, faces);
            }
        o.Copies.AddRange(copied);
        copied.Clear();
        input = StepWeapons(input, o);
        if (physics is null) Swing(Math.Clamp(input.Dt, 0, 0.25)); else StepPhysics(input, o);
        StepGuns(input, o);
        StepPortals(input, o);
        StepPellets(input.Dt, o);
        foreach (var t in watched) Update(t, o);
        StepPassengers(o);
        foreach (var t in animated) UpdateAnimation(t, o);
        PlayCues(Math.Clamp(input.Dt, 0, 0.25), o);
        for (var i = 0; i < glowing.Count; i++)
            if (Shines(glowing[i].Lead) is var on && on != glowing[i].On)
            {
                (on ? o.Lit : o.Unlit).Add(glowing[i].Lead.Sim.Source!.Index);
                glowing[i] = (glowing[i].Lead, on);
            }
        while (world.Attachments.TryDequeue(out var a))
            if (a.Child.Source is { } child && tracked.TryGetValue(child.Index, out var t))
            {
                var to = a.Parent?.Source is { } p ? tracked.GetValueOrDefault(p.Index) : null;
                if (Chain(to).Contains(t)) continue;
                if (to is null && t.Sim.Logic is ICharacterLogic off && t.Parent is not null)
                {
                    // They were counted from where the vehicle started; let off, they stay where it has taken them.
                    var (place, turned) = Carried(t.Parent, off.Position, Rotation(new(0, off.Yaw, 0)));
                    var facing = Vector3.Transform(Vector3.UnitX, turned);
                    off.Place(place, MathF.Atan2(facing.Y, facing.X) * 180 / MathF.PI);
                    t.Parent = null;
                    t.Pose = Current(t);
                    o.Moves.RemoveAll(m => m.E == child.Index);
                }
                boxes = null;
                if (a.Attachment is not null) unsure.Add(t);
                if (a.Attachment is { Length: > 0 } knob && a.Snap && to is not null) pinned[t] = knob.ToLowerInvariant(); else pinned.Remove(t);
                if (!t.Moves && a.Attachment is null)
                {
                    // It stays where it is and goes along from there, wherever its new parent has got to.
                    var (at, turn) = Now(t);
                    t.Parent = to;
                    (at, turn) = Uncarried(to, at, turn);
                    t.Set = Pose.Rest with { Offset = at - t.Origin, Turn = turn * Quaternion.Conjugate(Rotation(t.Angles)) };
                    t.Pose = t.Pose with { Offset = t.Set.Offset, Turn = t.Set.Turn }; // nothing to tell: the host keeps its place too
                }
                else if (t.Moves && t.Sim.Logic is not ICharacterLogic && a.Attachment is null)
                {
                    var ((at, turn), (on, under)) = (Now(t), to is null ? (Vector3.Zero, Quaternion.Identity) : Now(to));
                    t.Parent = to;
                    t.Hooked = (t.Pose, at, turn, on, under);
                }
                if (to is not null) t.Parent = to;
                var walks = t.Sim.Logic is ICharacterLogic;
                o.Attached.Add(new(child.Index, to?.Sim.Source!.Index ?? -1, a.Attachment?.ToLowerInvariant(), a.Snap, walks));
                if (walks && o.Moves.All(m => m.E != child.Index))
                    o.Moves.Add(new(child.Index, [t.Pose.Offset.X, t.Pose.Offset.Y, t.Pose.Offset.Z], [t.Pose.Turn.X, t.Pose.Turn.Y, t.Pose.Turn.Z, t.Pose.Turn.W]));
            }
        (SimEntity Who, Vector3 Origin, Vector3? Angles)? later = null;
        while (world.Teleports.TryDequeue(out var j))
            if (players.FirstOrDefault(p => ReferenceEquals(p.Value, j.Who)) is { Value: not null } who)
            {
                var seen = viewing.TryGetValue(who.Key, out var through) && tracked.TryGetValue(through.View.Camera, out var lens) && lens.Sim.Logic is IViewLogic { Landing: true } ? through.View : null;
                if (inPod.TryGetValue(who.Key, out var ridden)) j.Origin = ridden;
                if (seen is not null)
                {
                    // Not into the floor, where the camera lies lower than somebody's eyes.
                    var eyes = j.Origin + new Vector3(0, 0, SourcePack.Base.Views.EyeHeight);
                    const float Deep = 160;
                    if (walls?.Trace(eyes, eyes - new Vector3(0, 0, Deep)) is < 1 and var share && (eyes.Z - Deep * share is var floor) && (floor > j.Origin.Z || seen.Point is not null)) j.Origin.Z = floor + 1;
                }
                o.Jumps.Add(new(who.Key, [j.Origin.X, j.Origin.Y, j.Origin.Z], j.Angles?.Y) { From = seen?.Point is null ? null : seen });
                setDown[who.Key] = j.Origin;
                o.Log.Add(FormattableString.Invariant($"player {who.Key} is sent to {At(j.Origin)}"));
            }
            // Nobody is there to be moved (joining, or dead): whoever comes next goes there. Sending the player would only put them back in this queue, for ever.
            else if (j.Who.ClassName == "player") { if (ReferenceEquals(j.Who, world.Player)) later = (j.Who, j.Origin, j.Angles); }
            else Send(j.Who, j.Origin, j.Angles);
        if (later is { } waits) world.Teleports.Enqueue(waits);
        foreach (var e in world.Entities) if (e.Logic is IViewLogic { Landing: true } landed) landed.Landing = false;
        o.Log.AddRange(lost);
        lost.Clear();
        UpdateSounds(input, o);
        UpdateEffects(input, o);
        UpdateBeams(o);
        UpdateLamps(o);
        UpdateLight((float)input.Dt, o);
        UpdatePaint(o);
        UpdateViews(o);
        if (world.Scripts is { } scripts)
        {
            while (scripts.Notes.TryDequeue(out var note)) o.Log.Add(note);
            while (scripts.Printed.TryDequeue(out var line)) if (++printed <= 200) o.Log.Add($"script says: {(line.Length > 200 ? line[..200] : line)}");
        }
        foreach (var (t, was) in skins)
            if (LookOf(t) is { } look && look != was) o.Skins.Add([t.Sim.Source!.Index, skins[t] = look]);
        UpdateScreens(input, o);
        UpdateFaces(o);
        UpdateRopes(o);
        UpdateExposure(input, o);
        UpdateHighlights(input, o);
        UpdateAir(input, o);
        UpdateScreen(input, o);
        UpdateSigns(o);
        UpdateSubtitles(o);
        UpdateLenses(input, o);
        UpdatePushes(input, o);
        UpdateFlares(input, o);
        UpdateRain(input, o);
        while (world.LevelChanges.TryDequeue(out var next)) o.Next ??= Next(next.Map, next.Landmark, next.By);
        if (arrival is not null && world.Time < Settling && arrival() is var spot)
            foreach (var p in input.Players)
                if (spot.Z - p[3] > Fallen) o.Jumps.Add(new((int)p[0], [spot.X, spot.Y, spot.Z], null));
        // The trace is for tests; here it only says once per kind what the map asked for that nothing does yet.
        foreach (var e in world.Trace)
            if (e.Kind == TraceKind.Unhandled && told.Count < 200 && told.Add($"{e.Entity.Split(' ')[^1]}.{e.Name}")) o.Log.Add($"not done yet: {e.Entity}.{e.Name}");
            else if (e.Kind == TraceKind.Effect && e.Name.StartsWith("scene.", StringComparison.Ordinal) && told.Add($"{e.Entity} {e.Name} {e.Detail}")) o.Log.Add($"{e.Entity} {e.Name[6..]}: {e.Detail}");
        NoteGaps(o);
        Tell(input, o, clock.Elapsed.TotalMilliseconds);
        world.Trace.Clear();
        return o;
    }

    void UpdateAnimation(Tracked t, Output o)
    {
        var logic = (IAnimatedLogic)t.Sim.Logic!;
        var index = t.Sim.Source!.Index;
        if (logic.Plays != t.Plays)
        {
            t.Plays = logic.Plays;
            if (logic.Sequence is not { } name || !clips.TryGetValue((data.Animated[index], name.ToLowerInvariant()), out var clip))
            {
                if (told.Add($"{index} {logic.Sequence}")) o.Log.Add($"{t.Sim.Source} has no animation '{logic.Sequence}'");
                return;
            }
            // A one-frame default sequence "restarts" for ever.
            var still = clip == t.Clip && data.Clips[clip].Duration < 0.1f;
            t.Clip = clip;
            t.Rate = logic.PlaybackRate;
            if (!still) o.Animated.Add(new(index, clip, t.Rate, true, logic.From));
        }
        else if (t.Clip >= 0 && logic.PlaybackRate != t.Rate) o.Animated.Add(new(index, t.Clip, t.Rate = logic.PlaybackRate, false));
    }

    readonly Dictionary<Tracked, MaterialControlLogic> framed = [];
    /// <summary>Its skins come before its screen's frames, as in MapSequences.</summary>
    bool TakesSkins(SimEntity to) => world.Entities.Any(e => e.Source is { } s && s.Outputs.Any(c => c.Input.Equals("skin", StringComparison.OrdinalIgnoreCase) && world.Find(c.Target, null, e).Contains(to)));
    int? LookOf(Tracked t)
    {
        if (data.PictureCounts.TryGetValue(t.Sim.Source!.Index, out var count) && count > 0) return t.Sim.Look % count;
        var look = t.Sim.Logic as ISkinnedLogic;
        return framed.TryGetValue(t, out var control) ? MaterialControlLogic.Look(look?.Skin ?? 0, control.Shown) : look?.Skin ?? t.Sim.Look;
    }

    void Update(Tracked t, Output o)
    {
        var pose = Current(t) with { Drawn = t.Sim.Drawn };
        if (pose == t.Pose) return;
        if (Rests(t, pose)) return;
        // Clock hands and fans never stop: every report is network traffic, so spinning things report whole degrees.
        if (t.Sim.Logic is RotatingLogic && !steady.Contains(t) && pose.Visible == t.Pose.Visible && pose.Drawn == t.Pose.Drawn && MathF.Abs(Quaternion.Dot(pose.Turn, t.Pose.Turn)) > 0.99996f) return;
        var index = t.Sim.Source!.Index;
        if (pose.Visible != t.Pose.Visible) (pose.Visible ? o.Show : o.Hide).Add(index);
        if (pose.Drawn != t.Pose.Drawn) (pose.Drawn ? o.Draw : o.Undraw).Add(index);
        if (pose.Offset != t.Pose.Offset || pose.Turn != t.Pose.Turn)
            o.Moves.Add(new(index, [pose.Offset.X, pose.Offset.Y, pose.Offset.Z], [pose.Turn.X, pose.Turn.Y, pose.Turn.Z, pose.Turn.W]));
        t.Pose = pose;
    }

    bool CanPlay(Tracked t, string sequence) => data.Animated.TryGetValue(t.Sim.Source!.Index, out var set) && clips.ContainsKey((set, sequence));

    Pose Current(Tracked t)
    {
        var pose = Raw(t);
        if (!t.Put || !t.Moves || t.Sim.Removed) return pose;
        if (t.Under is { } was && Vector3.DistanceSquared(was.Offset, pose.Offset) < 1e-4f && MathF.Abs(Quaternion.Dot(was.Turn, pose.Turn)) > 0.999999f) return t.Set with { Visible = pose.Visible };
        t.Put = false;
        return pose;
    }

    int printed;

    Pose Raw(Tracked t)
    {
        var e = t.Sim;
        if (e.Removed) return t.Pose with { Visible = false };
        if (LoosePose(t) is { } lies) return lies;
        if (hinges.TryGetValue(t, out var hinge)) return hinge.Pose(t) with { Visible = true };
        var visible = e.Logic switch { DynamicPropLogic p => p.Visible, ToggleBrushLogic b => b.On, MonitorLogic m => m.On, TestChamberDoorLogic door => !door.IsOpen || CanPlay(t, "open"), DecalLogic d => d.On, _ => true };
        if (!t.Moves) return t.Set with { Visible = visible };
        Vector3 Slide(double distance) => EntityLogic.Forward(e.Vector("movedir")) * (float)distance;
        Quaternion Swing(Vector3 axis, double degrees) => Between(t.Angles, t.Angles + axis * (float)degrees);
        // doors.cpp and buttons.cpp AxisDir: yaw unless flagged roll (64) or pitch (128); 2 = backwards.
        Vector3 DoorAxis() => (e.HasSpawnFlag(64) ? Vector3.UnitZ : e.HasSpawnFlag(128) ? Vector3.UnitX : Vector3.UnitY) * (e.HasSpawnFlag(2) ? -1 : 1);
        switch (e.Logic)
        {
            case ICharacterLogic c: return new(c.Position - t.Origin, Between(t.Angles, t.Angles with { Y = c.Yaw }), c.Visible);
            case DoorLogic { Rotating: false } d: return new(Slide(d.Position), Quaternion.Identity, visible);
            case DoorLogic d:
                if (t.Last == 0 && d.Position > 0) t.Sign = AwaySign(t, d);
                t.Last = d.Position;
                return new(Vector3.Zero, Swing(DoorAxis(), e.HasSpawnFlag(1) ? d.Distance - d.Position : d.Position * t.Sign), visible);
            case PropDoorLogic { DoorStateName: "Ajar" }: return new(Vector3.Zero, Between(t.Angles, e.Vector("ajarangles")), visible);
            case PropDoorLogic d:
                if (t.Last == 0 && d.Position > 0) t.Sign = PropDoorSign(t, d);
                t.Last = d.Position;
                return new(Vector3.Zero, Swing(Vector3.UnitY, d.Position * t.Sign), visible);
            case ButtonLogic b: return b.Rotating ? new(Vector3.Zero, Swing(DoorAxis(), b.Position), visible) : new(Slide(b.Position), Quaternion.Identity, visible);
            case PlatLogic p: return new(new(0, 0, (float)p.Offset), Between(t.Angles, DoorAxis() * (float)p.Turn), visible);
            case ValveLogic v: return new(Vector3.Zero, Swing(e.HasSpawnFlag(64) ? Vector3.UnitZ : e.HasSpawnFlag(128) ? Vector3.UnitX : Vector3.UnitY, v.Turned), visible);
            case IPlacedLogic self: return self.Moved ? new(self.Position - t.Origin, Between(t.Angles, self.Angles), self.Visible) : new(Vector3.Zero, Quaternion.Identity, self.Visible);
            case MoveLinearLogic m: return new(Slide(m.Position), Quaternion.Identity, visible);
            case RotatingLogic r:
                // bmodels.cpp: 4 = roll, 8 = pitch, else yaw. The logic's speed already carries the direction.
                return new(Vector3.Zero, Swing(e.HasSpawnFlag(4) ? Vector3.UnitZ : e.HasSpawnFlag(8) ? Vector3.UnitX : Vector3.UnitY, r.Angle), visible);
            case FuncTrainLogic old: return new(old.Position is { } there ? there - t.Origin : Vector3.Zero, Quaternion.Identity, visible);
            case TrackTrainLogic train:
                if (train.Position is not { } at) return new(Vector3.Zero, Quaternion.Identity, visible);
                var turn = Quaternion.Identity;
                if (e.HasSpawnFlag(16) || e.Get("orientationtype") == "0") { } // fixed
                else if (train.Blended is { } between) turn = Quaternion.Normalize(between * Quaternion.Conjugate(Rotation(t.Angles)));
                else if (train.Ahead(e.Float("wheels") is var w and > 0 ? w : 100) is { } ahead && (ahead - at) is var f && (MathF.Abs(f.X) > 0.01f || MathF.Abs(f.Y) > 0.01f))
                    turn = Between(t.Angles, new(e.HasSpawnFlag(1) ? 0 : -MathF.Atan2(f.Z, MathF.Sqrt(f.X * f.X + f.Y * f.Y)) * 180 / MathF.PI, MathF.Atan2(f.Y, f.X) * 180 / MathF.PI, 0));
                else turn = t.Pose.Turn;
                return new(at + new Vector3(0, 0, e.Float("height")) - t.Origin, turn, visible);
            default: return new(Vector3.Zero, Quaternion.Identity, visible);
        }
    }

    /// <summary>CBaseDoor::DoorGoUp: yaw doors swing away from whoever opened them, unless flagged one-way (16).</summary>
    double AwaySign(Tracked t, DoorLogic d)
    {
        if (t.Sim.HasSpawnFlag(16) || t.Sim.HasSpawnFlag(64) || t.Sim.HasSpawnFlag(128) || d.Opener is not { } by || !players.Values.Contains(by) || BrushOf(t) is not { } b) return 1;
        var p = ToRest(t, by.Vector("origin"));
        Vector3 mins = t.Origin + new Vector3(b.Mins), maxs = t.Origin + new Vector3(b.Maxs);
        Vector3 nearest = Vector3.Clamp(p, mins, maxs) - p, hinge = t.Origin - p;
        return hinge.X * nearest.Y - hinge.Y * nearest.X > 0 ? -1 : 1;
    }

    /// <summary>CPropDoorRotating: "forward" is toward the model's +x, which is -yaw, or +yaw for doors hinged on the left; 'opendir' 1/2 force a side.</summary>
    double PropDoorSign(Tracked t, PropDoorLogic d)
    {
        var forward = left.Contains(t.Sim.Source!.Index) ? 1 : -1;
        var back = t.Sim.Int("opendir") switch
        {
            1 => false, 2 => true,
            _ => d.Opener is { } by && players.Values.Contains(by) ? Vector3.Dot(EntityLogic.Forward(t.Angles), ToRest(t, by.Vector("origin")) - t.Origin) > 0 : t.Sim.Int("spawnpos") == 2,
        };
        return back ? -forward : forward;
    }

    (float[] Mins, float[] Maxs)? ShapeOf(Tracked t) =>
        BrushOf(t) is { } b ? (b.Mins, b.Maxs) : data.Attached.TryGetValue(t.Sim.Source!.Index, out var m) ? (m[..3], m[3..]) : null;

    MapLogicData.Brush? BrushOf(Tracked t) => t.Sim.Get("model") is ['*', ..] k && int.TryParse(k.AsSpan(1), out var i) ? data.Brushes.GetValueOrDefault(i) : null;

    /// <summary>A point as it would be if everything <paramref name="t"/> is attached to were still where the map put it.</summary>
    Vector3 ToRest(Tracked t, Vector3 p) => Uncarried(t.Parent, p, Quaternion.Identity).At;

    /// <summary>A standing player (32 x 32 x 72 units, feet at <paramref name="feet"/>) against the volume's brushes.</summary>
    bool Inside(Tracked t, MapLogicData.Brush volume, Vector3 feet, float margin, bool already = false)
    {
        // A host's floor isn't the engine's to the hair, and Portal's buttons feel only what is less than 1 above theirs. Stepping onto something lifts people 3 or so for a moment in Resonite.
        var sole = already ? 6f : 2f;
        return Meets(t, volume, feet + new Vector3(0, 0, 36 - sole / 2), new Vector3(16 + margin, 16 + margin, 36 + sole / 2 + margin));
    }

    bool Meets(Tracked t, MapLogicData.Brush volume, Vector3 centre, Vector3 half)
    {
        var c = ToRest(t, centre) - t.Origin;
        if (t.Pose.Offset != Vector3.Zero) c -= t.Pose.Offset;
        if (t.Angles != Vector3.Zero) c = Vector3.Transform(c, Quaternion.Conjugate(Rotation(t.Angles)));
        for (var i = 0; i < 3; i++) if (c[i] + half[i] < volume.Mins[i] || c[i] - half[i] > volume.Maxs[i]) return false;
        foreach (var hull in volume.Hulls)
        {
            var outside = false;
            for (var i = 0; i + 3 < hull.Length && !outside; i += 4)
            {
                var n = new Vector3(hull[i], hull[i + 1], hull[i + 2]);
                outside = Vector3.Dot(n, c) - hull[i + 3] > Vector3.Dot(Vector3.Abs(n), half);
            }
            if (!outside) return true;
        }
        return false;
    }

    /// <summary>mathlib AngleQuaternion: roll about x, then pitch about y, then yaw about z, right-handed.</summary>
    internal static Quaternion Rotation(Vector3 angles)
    {
        Quaternion About(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
        return About(Vector3.UnitZ, angles.Y) * About(Vector3.UnitY, angles.X) * About(Vector3.UnitX, angles.Z);
    }

    /// <summary>The map-space turn that takes one set of angles to another.</summary>
    static Quaternion Between(Vector3 from, Vector3 to) => from == to ? Quaternion.Identity : Quaternion.Normalize(Rotation(to) * Quaternion.Conjugate(Rotation(from)));

    // ---- crossing the mod's load context: strings and delegates only ----

    public const string FileSuffix = ".logic.json";
    /// <summary>Where the sounds of the logic saved at <paramref name="path"/> are: one folder for all maps next to it.</summary>
    public static string SoundFolder(string path) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "sounds");

    /// <summary>Starts the logic saved at <paramref name="path"/>. The result takes <see cref="Input"/> as JSON and returns <see cref="Output"/>, or "" when nothing changed; an empty string asks for <see cref="Setup"/>.</summary>
    /// <param name="from"><see cref="NextMap"/> as the previous map gave it, when players come from there.</param>
    public static Func<string, string> Open(string path, string? from = null)
    {
        var folder = CoverageLog.FolderFor(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var label = $"while running {(Path.GetFileName(path) is var f && f.LastIndexOf('-') is > 0 and var dash ? f[..dash] : f).ToLowerInvariant()}";
        var (written, nextWrite) = (0, 30.0);
        var data = JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(path)) ?? throw new InvalidDataException($"{path}: empty");
        var logic = new MapLogic(data with { Sounds = data.Sounds with { Folder = SoundFolder(path) } }, from is null ? null : JsonSerializer.Deserialize<NextMap>(from));
        return json =>
        {
            if (json.Length == 0) return JsonSerializer.Serialize(logic.Describe());
            var o = logic.Step(JsonSerializer.Deserialize<Input>(json)!);
            if (logic.kinds > written && logic.world.Time >= nextWrite || o.Next is not null)
            {
                (written, nextWrite) = (logic.kinds, logic.world.Time + 30);
                CoverageLog.Add(folder, label, logic.gaps.All);
            }
            return o.Empty ? "" : JsonSerializer.Serialize(o);
        };
    }
}
