using SourceEntities;
using SourceFormats;
using SourceFormats.Materials;
using SourceFs;
using SourceGltf;
using SourcePack.Base;

namespace SourceImport;

/// <summary>What env_screenoverlay may lay over people's views, by material.</summary>
public sealed record MapPictures(Dictionary<string, MapPictures.Picture> Of)
{
    public static readonly MapPictures None = new([]);
    const int MaxTexture = 2048;
    /// <param name="File">In the folder of the sounds.</param>
    /// <param name="Columns">Pictures side by side that follow each other.</param>
    public sealed record Picture(string File, int Columns, bool Additive);

    public static MapPictures Read(EntityLump lump, MountedFileSystem fs, string map, string folder, int maxTexture, GapList gaps)
    {
        var of = new Dictionary<string, Picture>(StringComparer.OrdinalIgnoreCase);
        MaterialLoader? loader = null;
        foreach (var name in lump.Entities.Where(e => e.ClassName.Equals("env_screenoverlay", StringComparison.OrdinalIgnoreCase)).SelectMany(e => ScreenOverlayLogic.Pictures(e.Get)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string? problem;
            try
            {
                if (ParticleTexture.Load(loader ??= new(fs), name, 0, 0, Math.Min(maxTexture, MaxTexture), out problem) is { } look)
                {
                    of[name] = new(MapSounds.Store(look.Png, ".png", folder), Math.Max(1, look.Columns), look.Additive);
                    continue;
                }
            }
            catch (Exception x) when (x is InvalidDataException or IOException or OverflowException or ArgumentException or NotSupportedException) { problem = x.Message; }
            gaps.Add("screen overlay", $"picture: {problem}", map, Vmt.MaterialPath(name));
        }
        return new(of);
    }
}
