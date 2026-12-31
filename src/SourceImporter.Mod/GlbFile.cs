using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace SourceImporter.Mod;

// No game types in here: the tests compile this file too.

/// <summary>
/// Reads the converter's own .glb for <see cref="FastImport"/>, turned to Resonite's axes: left-handed (Z the other way), triangles the other way round, pictures from
/// the bottom up. Geometry is read piece by piece, by as many threads as like to.
/// </summary>
sealed class GlbFile : IDisposable
{
    public sealed record Node(string Name, int Parent, Vector3 Position, Quaternion Rotation, Vector3 Scale, int Mesh, int Skin);
    /// <param name="Color">As the file has it.</param>
    /// <param name="Image">-1 = none.</param>
    public sealed record Material(string Name, Vector4 Color, int Image, bool Clamp, bool DoubleSided, bool VertexColors);
    /// <param name="Bones">Nodes.</param>
    /// <param name="Binds">What takes a point of the mesh into each bone.</param>
    public sealed record Skin(int[] Bones, Matrix4x4[] Binds);
    public sealed record Part(int Material, int[] Indices);
    public sealed record Shape(string Name, Vector3[] Positions, Vector3[]? Normals);
    /// <param name="Weights">Four per vertex, largest first, adding up to 1; bone and weight.</param>
    public sealed record Geometry(Vector3[] Positions, Vector3[]? Normals, Vector2[]? Uvs, Vector4[]? Colors, (int Bone, float Weight)[]? Weights, Part[] Parts, Shape[] Shapes);

    /// <summary>Parents come before their children.</summary>
    public IReadOnlyList<Node> Nodes { get; }
    public IReadOnlyList<Material> Materials { get; }
    public IReadOnlyList<Skin> Skins { get; }
    public IReadOnlyList<(long Offset, int Length, string Extension)> Images { get; }
    public int MeshCount { get; }

    readonly JsonDocument json;
    readonly SafeFileHandle file;
    readonly JsonElement[] accessors, views, meshes;
    readonly long binary;

    public GlbFile(string path)
    {
        file = File.OpenHandle(path);
        try
        {
            var head = new byte[20];
            Read(0, head);
            if (!head.AsSpan(0, 4).SequenceEqual("glTF"u8) || !head.AsSpan(16, 4).SequenceEqual("JSON"u8)) throw new InvalidDataException($"{path} isn't a .glb");
            var text = new byte[BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(12))];
            Read(20, text);
            binary = 20L + text.Length + 8; // the second chunk's data
            json = JsonDocument.Parse(text);
            var root = json.RootElement;
            if (root.TryGetProperty("extensionsRequired", out var needed) && needed.GetArrayLength() > 0) throw new NotSupportedException($"needs {needed}");
            (accessors, views, meshes) = (Items(root, "accessors"), Items(root, "bufferViews"), Items(root, "meshes"));
            MeshCount = meshes.Length;
            Images = [.. Items(root, "images").Select(i =>
            {
                var v = views[i.GetProperty("bufferView").GetInt32()];
                return (binary + Long(v, "byteOffset"), v.GetProperty("byteLength").GetInt32(), i.TryGetProperty("mimeType", out var mime) && mime.GetString() == "image/png" ? ".png" : ".jpg");
            })];
            Materials = ReadMaterials(root);
            var raw = Items(root, "nodes");
            var order = Order(root, raw);
            var place = new int[raw.Length];
            Array.Fill(place, -1);
            for (var i = 0; i < order.Count; i++) place[order[i].Node] = i;
            Nodes = [.. order.Select(o => ReadNode(raw[o.Node], o.Node, o.Parent < 0 ? -1 : place[o.Parent]))];
            Skins = [.. Items(root, "skins").Select(s =>
            {
                var bones = s.GetProperty("joints").EnumerateArray().Select(j => place[j.GetInt32()]).ToArray();
                if (bones.Contains(-1)) throw new InvalidDataException("a bone is outside the scene");
                var binds = new Matrix4x4[bones.Length];
                Array.Fill(binds, Matrix4x4.Identity);
                if (s.TryGetProperty("inverseBindMatrices", out var a))
                {
                    var f = Floats(a.GetInt32(), 16);
                    // Columns in the file are rows here (System.Numerics multiplies from the left).
                    for (var i = 0; i < binds.Length; i++) binds[i] = Mirror(ToMatrix(f.AsSpan(i * 16, 16)));
                }
                return new Skin(bones, binds);
            })];
        }
        catch { Dispose(); throw; }
    }

    public void Dispose() { file.Dispose(); json?.Dispose(); }

    static JsonElement[] Items(JsonElement at, string name) => at.TryGetProperty(name, out var list) ? [.. list.EnumerateArray()] : [];
    static int Int(JsonElement at, string name, int otherwise) => at.TryGetProperty(name, out var v) ? v.GetInt32() : otherwise;
    static long Long(JsonElement at, string name) => at.TryGetProperty(name, out var v) ? v.GetInt64() : 0;

    void Read(long at, Span<byte> to)
    {
        while (to.Length > 0)
        {
            var got = RandomAccess.Read(file, to, at);
            if (got == 0) throw new EndOfStreamException("the .glb is cut off");
            to = to[got..];
            at += got;
        }
    }

    public byte[] Image(int index)
    {
        var bytes = new byte[Images[index].Length];
        Read(Images[index].Offset, bytes);
        return bytes;
    }

    Material[] ReadMaterials(JsonElement root)
    {
        var lit = new HashSet<int>();
        foreach (var m in meshes)
            foreach (var p in Items(m, "primitives"))
                if (p.GetProperty("attributes").TryGetProperty("COLOR_0", out _)) lit.Add(Int(p, "material", -1));
        var (textures, samplers) = (Items(root, "textures"), Items(root, "samplers"));
        return [.. Items(root, "materials").Select((m, index) =>
        {
            var (color, image, clamp) = (Vector4.One, -1, false);
            if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
            {
                if (pbr.TryGetProperty("baseColorFactor", out var f)) color = new(f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(), f[3].GetSingle());
                if (pbr.TryGetProperty("baseColorTexture", out var t))
                {
                    var texture = textures[t.GetProperty("index").GetInt32()];
                    image = Int(texture, "source", -1);
                    clamp = texture.TryGetProperty("sampler", out var s) && Int(samplers[s.GetInt32()], "wrapS", 10497) == 33071;
                }
            }
            return new Material(m.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "", color, image, clamp, m.TryGetProperty("doubleSided", out var d) && d.GetBoolean(), lit.Contains(index));
        })];
    }

    static List<(int Node, int Parent)> Order(JsonElement root, JsonElement[] nodes)
    {
        var scene = Items(root, "scenes")[Int(root, "scene", 0)];
        var order = Items(scene, "nodes").Select(n => (Node: n.GetInt32(), Parent: -1)).ToList();
        for (var i = 0; i < order.Count; i++)
        {
            if (order.Count > nodes.Length) throw new InvalidDataException("the nodes go in circles");
            foreach (var c in Items(nodes[order[i].Node], "children")) order.Add((c.GetInt32(), order[i].Node));
        }
        return order;
    }

    static Node ReadNode(JsonElement n, int index, int parent)
    {
        var (position, rotation, scale) = (Vector3.Zero, Quaternion.Identity, Vector3.One);
        if (n.TryGetProperty("matrix", out var m))
        {
            var f = m.EnumerateArray().Select(v => v.GetSingle()).ToArray();
            if (!Matrix4x4.Decompose(ToMatrix(f), out scale, out rotation, out position)) throw new NotSupportedException($"node {index} is skewed");
        }
        if (n.TryGetProperty("translation", out var t)) position = new(t[0].GetSingle(), t[1].GetSingle(), t[2].GetSingle());
        if (n.TryGetProperty("rotation", out var r)) rotation = new(r[0].GetSingle(), r[1].GetSingle(), r[2].GetSingle(), r[3].GetSingle());
        if (n.TryGetProperty("scale", out var s)) scale = new(s[0].GetSingle(), s[1].GetSingle(), s[2].GetSingle());
        return new(n.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } called ? called : $"node {index}", parent,
            Mirror(position), new(-rotation.X, -rotation.Y, rotation.Z, rotation.W), scale, Int(n, "mesh", -1), Int(n, "skin", -1));
    }

    static Vector3 Mirror(Vector3 v) => new(v.X, v.Y, -v.Z);

    static Matrix4x4 Mirror(Matrix4x4 m)
    {
        (m.M13, m.M23, m.M43) = (-m.M13, -m.M23, -m.M43);
        (m.M31, m.M32, m.M34) = (-m.M31, -m.M32, -m.M34);
        return m;
    }

    static Matrix4x4 ToMatrix(ReadOnlySpan<float> f) => new(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);

    /// <summary>The mesh's parts share one list of vertices.</summary>
    public Geometry Mesh(int index)
    {
        var mesh = meshes[index];
        var primitives = Items(mesh, "primitives");
        // Parts with the same vertices are common; each set is read once.
        var starts = new Dictionary<string, int>();
        var sets = new List<(JsonElement Primitive, int Start, int Count)>();
        var total = 0;
        var parts = new List<Part>();
        foreach (var p in primitives)
        {
            if (Int(p, "mode", 4) != 4) throw new NotSupportedException($"mesh {index} isn't made of triangles");
            var attributes = p.GetProperty("attributes");
            var count = accessors[attributes.GetProperty("POSITION").GetInt32()].GetProperty("count").GetInt32();
            var key = attributes.GetRawText() + (p.TryGetProperty("targets", out var targets) ? targets.GetRawText() : "");
            if (!starts.TryGetValue(key, out var start))
            {
                starts[key] = start = total;
                sets.Add((p, start, count));
                total += count;
            }
            var indices = p.TryGetProperty("indices", out var i) ? Indices(i.GetInt32()) : [.. Enumerable.Range(0, count)];
            for (var t = 0; t + 2 < indices.Length; t += 3)
            {
                if ((uint)indices[t] >= count || (uint)indices[t + 1] >= count || (uint)indices[t + 2] >= count) throw new InvalidDataException($"mesh {index} has a corner that isn't there");
                (indices[t], indices[t + 1], indices[t + 2]) = (start + indices[t], start + indices[t + 2], start + indices[t + 1]);
            }
            parts.Add(new(Int(p, "material", -1), indices));
        }

        bool Any(string name) => sets.Exists(s => s.Primitive.GetProperty("attributes").TryGetProperty(name, out _));
        var positions = new Vector3[total];
        var normals = Any("NORMAL") ? new Vector3[total] : null;
        var uvs = Any("TEXCOORD_0") ? new Vector2[total] : null;
        var colors = Any("COLOR_0") ? new Vector4[total] : null;
        var weights = Any("JOINTS_0") ? new (int, float)[total * 4] : null;
        if (colors is not null) Array.Fill(colors, Vector4.One);
        var names = mesh.TryGetProperty("extras", out var extras) ? Items(extras, "targetNames").Select(n => n.GetString() ?? "").ToArray() : [];
        var most = primitives.Max(p => Items(p, "targets").Length);
        var shapes = Enumerable.Range(0, most).Select(s => new Shape(s < names.Length ? names[s] : $"shape {s}", new Vector3[total],
            sets.Exists(p => Items(p.Primitive, "targets") is var t && s < t.Length && t[s].TryGetProperty("NORMAL", out _)) ? new Vector3[total] : null)).ToArray();

        foreach (var (primitive, start, count) in sets)
        {
            var attributes = primitive.GetProperty("attributes");
            Vectors(attributes, "POSITION", positions, start);
            if (normals is not null) Vectors(attributes, "NORMAL", normals, start);
            if (uvs is not null && attributes.TryGetProperty("TEXCOORD_0", out var a))
            {
                var f = Floats(a.GetInt32(), 2);
                for (var i = 0; i < count; i++) uvs[start + i] = new(f[i * 2], 1 - f[i * 2 + 1]);
            }
            if (colors is not null && attributes.TryGetProperty("COLOR_0", out a))
            {
                var size = Size(a.GetInt32());
                var f = Floats(a.GetInt32(), size);
                for (var i = 0; i < count; i++) colors[start + i] = new(f[i * size], f[i * size + 1], f[i * size + 2], size > 3 ? f[i * size + 3] : 1);
            }
            if (weights is not null && attributes.TryGetProperty("JOINTS_0", out a))
            {
                var (joints, by) = (Floats(a.GetInt32(), 4, plain: true), Floats(attributes.GetProperty("WEIGHTS_0").GetInt32(), 4));
                for (var i = 0; i < count; i++)
                {
                    var four = weights.AsSpan((start + i) * 4, 4);
                    for (var b = 0; b < 4; b++) four[b] = ((int)joints[i * 4 + b], by[i * 4 + b]);
                    four.Sort((x, y) => y.Item2.CompareTo(x.Item2));
                    var sum = four[0].Item2 + four[1].Item2 + four[2].Item2 + four[3].Item2;
                    if (sum > 0) foreach (ref var w in four) w.Item2 /= sum; else four[0].Item2 = 1;
                }
            }
            var moved = Items(primitive, "targets");
            for (var s = 0; s < moved.Length; s++)
            {
                Vectors(moved[s], "POSITION", shapes[s].Positions, start);
                if (shapes[s].Normals is { } n) Vectors(moved[s], "NORMAL", n, start);
            }
        }
        return new(positions, normals, uvs, colors, weights, [.. parts], shapes);
    }

    void Vectors(JsonElement attributes, string name, Vector3[] to, int start)
    {
        if (!attributes.TryGetProperty(name, out var a)) return;
        var f = Floats(a.GetInt32(), 3);
        for (var i = 0; i * 3 < f.Length; i++) to[start + i] = new(f[i * 3], f[i * 3 + 1], -f[i * 3 + 2]);
    }

    int Size(int accessor) => accessors[accessor].GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, var t => throw new NotSupportedException($"accessor of {t}") };

    int[] Indices(int accessor)
    {
        var a = accessors[accessor];
        var type = a.GetProperty("componentType").GetInt32();
        var count = a.GetProperty("count").GetInt32();
        if (a.TryGetProperty("sparse", out _)) throw new NotSupportedException("sparse indices");
        return Whole(a.GetProperty("bufferView").GetInt32(), Long(a, "byteOffset"), type, count);
    }

    int[] Whole(int view, long offset, int type, int count)
    {
        var width = Width(type);
        var bytes = new byte[count * width];
        Read(binary + Long(views[view], "byteOffset") + offset, bytes);
        var result = new int[count];
        for (var i = 0; i < count; i++)
            result[i] = type switch
            {
                5121 => bytes[i], 5123 => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(i * 2)), 5125 => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i * 4)),
                _ => throw new NotSupportedException($"indices of type {type}"),
            };
        return result;
    }

    static int Width(int type) => type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new NotSupportedException($"numbers of type {type}") };

    /// <param name="plain">Whole numbers stay what they are, whether the file calls them normalized or not.</param>
    float[] Floats(int accessor, int size, bool plain = false)
    {
        var a = accessors[accessor];
        if (Size(accessor) != size) throw new NotSupportedException($"accessor {accessor} has {Size(accessor)} numbers instead of {size}");
        var type = a.GetProperty("componentType").GetInt32();
        var normalized = !plain && a.TryGetProperty("normalized", out var n) && n.GetBoolean();
        var count = a.GetProperty("count").GetInt32();
        var result = new float[count * size];
        if (a.TryGetProperty("bufferView", out var v)) Fill(result, v.GetInt32(), Long(a, "byteOffset"), type, normalized, size);
        if (a.TryGetProperty("sparse", out var sparse))
        {
            var (at, values) = (sparse.GetProperty("indices"), sparse.GetProperty("values"));
            var where = Whole(at.GetProperty("bufferView").GetInt32(), Long(at, "byteOffset"), at.GetProperty("componentType").GetInt32(), sparse.GetProperty("count").GetInt32());
            var some = new float[where.Length * size];
            Fill(some, values.GetProperty("bufferView").GetInt32(), Long(values, "byteOffset"), type, normalized, size);
            for (var i = 0; i < where.Length; i++) some.AsSpan(i * size, size).CopyTo(result.AsSpan(where[i] * size));
        }
        return result;
    }

    void Fill(float[] to, int view, long offset, int type, bool normalized, int size)
    {
        if (to.Length == 0) return;
        var width = Width(type);
        var stride = Int(views[view], "byteStride", width * size);
        var count = to.Length / size;
        var bytes = new byte[(count - 1L) * stride + width * size];
        Read(binary + Long(views[view], "byteOffset") + offset, bytes);
        for (var i = 0; i < count; i++)
            for (var c = 0; c < size; c++)
            {
                var at = bytes.AsSpan(i * stride + c * width);
                to[i * size + c] = type switch
                {
                    5126 => BinaryPrimitives.ReadSingleLittleEndian(at),
                    5121 => normalized ? at[0] / 255f : at[0],
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(at) is var u && normalized ? u / 65535f : u,
                    5120 => normalized ? MathF.Max((sbyte)at[0] / 127f, -1) : (sbyte)at[0],
                    5122 => BinaryPrimitives.ReadInt16LittleEndian(at) is var s && normalized ? MathF.Max(s / 32767f, -1) : s,
                    _ => BinaryPrimitives.ReadUInt32LittleEndian(at),
                };
            }
    }
}
