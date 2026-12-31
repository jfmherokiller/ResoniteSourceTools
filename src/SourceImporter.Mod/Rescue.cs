using System.Buffers.Binary;
using System.Linq.Expressions;
using System.Numerics;
using System.Text.Json;

namespace SourceImporter.Mod;

// No game types in here: the tests compile this file too.

static class Rescue
{
    /// <summary>
    /// <paramref name="inner"/>, but when it throws, <paramref name="rescue"/> gets the arguments and the exception and answers instead. Built at run time because
    /// Resonite's MaterialMapper has a parameter from a library (AssimpNet) that the reference package doesn't have.
    /// </summary>
    public static Delegate Guard(Delegate inner, Func<object?[], Exception, object?> rescue)
    {
        var type = inner.GetType();
        var invoke = type.GetMethod("Invoke")!;
        var arguments = invoke.GetParameters().Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();
        var error = Expression.Parameter(typeof(Exception));
        var saved = Expression.Invoke(Expression.Constant(rescue), Expression.NewArrayInit(typeof(object), arguments.Select(a => Expression.Convert(a, typeof(object)))), error);
        var body = Expression.TryCatch(Expression.Invoke(Expression.Constant(inner, type), arguments), Expression.Catch(error, Expression.Convert(saved, invoke.ReturnType)));
        return Expression.Lambda(type, body, arguments).Compile();
    }
}

/// <summary>What a .glb says about its materials' colour and picture, without reading its geometry.</summary>
sealed class GlbMaterials
{
    /// <param name="Color">Linear.</param>
    /// <param name="Offset">Where the picture is in the file; 0 = the material has none.</param>
    public sealed record Entry(Vector4 Color, long Offset, int Length, string Extension);

    readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    readonly string path;

    public GlbMaterials(string path)
    {
        this.path = path;
        using var file = File.OpenRead(path);
        var head = new byte[20];
        file.ReadExactly(head);
        if (!head.AsSpan(0, 4).SequenceEqual("glTF"u8) || !head.AsSpan(16, 4).SequenceEqual("JSON"u8)) throw new InvalidDataException($"{path} isn't a .glb");
        var length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(12));
        var text = new byte[length];
        file.ReadExactly(text);
        var binary = 20L + length + 8; // the second chunk's data
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        foreach (var m in Items(root, "materials"))
        {
            if (!m.TryGetProperty("name", out var name) || name.GetString() is not { } key || entries.ContainsKey(key)) continue;
            var (color, offset, size, extension) = (Vector4.One, 0L, 0, "");
            if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
            {
                if (pbr.TryGetProperty("baseColorFactor", out var f)) color = new(f[0].GetSingle(), f[1].GetSingle(), f[2].GetSingle(), f[3].GetSingle());
                if (pbr.TryGetProperty("baseColorTexture", out var t) && root.GetProperty("textures")[t.GetProperty("index").GetInt32()].TryGetProperty("source", out var source)
                    && root.GetProperty("images")[source.GetInt32()] is var image && image.TryGetProperty("bufferView", out var v))
                {
                    var view = root.GetProperty("bufferViews")[v.GetInt32()];
                    offset = binary + (view.TryGetProperty("byteOffset", out var o) ? o.GetInt64() : 0);
                    size = view.GetProperty("byteLength").GetInt32();
                    extension = image.TryGetProperty("mimeType", out var mime) && mime.GetString() == "image/png" ? ".png" : ".jpg";
                }
            }
            entries[key] = new(color, offset, size, extension);
        }
    }

    static IEnumerable<JsonElement> Items(JsonElement root, string name) => root.TryGetProperty(name, out var list) ? list.EnumerateArray() : [];

    public Entry? Find(string? material) => material is not null && entries.TryGetValue(material, out var e) ? e : null;

    public byte[] Picture(Entry e)
    {
        using var file = File.OpenRead(path);
        file.Position = e.Offset;
        var bytes = new byte[e.Length];
        file.ReadExactly(bytes);
        return bytes;
    }
}
