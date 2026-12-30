using sourcepp.vtfpp;
using SourceFormats;
using SourceFormats.Textures;
using SourceFs;

/// <summary>VTF decode through sourcepp vtfpp; installed-game cases return early when the game is missing.</summary>
public class VtfTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static MountedFileSystem? Mount(string gameDir, string key)
    {
        var gi = Path.Combine(Common, gameDir, "gameinfo.txt");
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.ByKey(key));
    }

    static VtfTexture Open(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(path) ?? throw new FileNotFoundException(path);
        return VtfTexture.Load(s, path);
    }

    [Fact]
    public void NativeLibraryLoadsOnSupportedPlatforms()
    {
        // The sourcepp package ships runtimes/{win-x64,linux-x64,osx-arm64}/native.
        var x64 = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;
        if (!x64 || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) return;
        // sourcepp 2026.11.1's linux-x64 vtfppc is linked against glibc 2.43; older systems use ManagedVtf.
        if (OperatingSystem.IsLinux() && GlibcVersion() is { } glibc && glibc < new Version(2, 43)) return;
        Assert.True(VtfTexture.NativeAvailable);
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "gnu_get_libc_version")]
    static extern nint GnuGetLibcVersion();

    static Version? GlibcVersion()
    {
        try { return Version.TryParse(System.Runtime.InteropServices.Marshal.PtrToStringAnsi(GnuGetLibcVersion()), out var v) ? v : null; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; } // musl
    }

    [Fact]
    public void RejectsNonVtfData()
    {
        Assert.Throws<InvalidDataException>(() => VtfTexture.Load("VMT\0garbage-garbage"u8));
        Assert.Throws<InvalidDataException>(() => VtfTexture.Load("VTF\0\x07\0\0\0\x05\0\0\0"u8)); // header cut short
    }

    // vtfpp aborts the process on a short read (uncaught std::overflow_error), so truncated files must be rejected up front.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/nature/snowwall004a.vtf")]              // 7.0
    [InlineData("Half-Life 2/hl2", "hl2", "materials/glass/reflectiveglass002_normal.vtf")] // 7.2
    [InlineData("Half-Life 2/hl2", "hl2", "materials/skybox/sky_day01_08up.vtf")]           // 7.4, resources
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "materials/effects/countdown_timer_num_02.vtf")] // 7.6
    public void TruncatedFilesThrowInsteadOfCrashing(string gameDir, string key, string path)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        using var s = fs.Open(path)!;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        var data = ms.ToArray();
        var lengths = Enumerable.Range(0, Math.Min(data.Length, 300)).Concat(Enumerable.Range(1, 64).Select(i => (int)((long)data.Length * i / 65)));
        foreach (var len in lengths.Append(data.Length - 1))
        {
            try
            {
                using var vtf = VtfTexture.Load(data.AsSpan(0, len));
                for (var mip = 0; mip < vtf.MipCount; mip++) vtf.DecodeRgba8(mip);
            }
            catch (InvalidDataException) { }
        }
        using var whole = VtfTexture.Load(data);
        Assert.True(whole.HasImageData);
    }

    // One sample per observed version/format (docs/engine-branches.md "VTF").
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/nature/snowwall004a.vtf", 0, ImageFormat.DXT1, 512, 512)]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/models/monk/grigori_head.vtf", 1, ImageFormat.BGR888, 512, 256)]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/models/shadertest/shieldnoise0_dudv.vtf", 1, ImageFormat.UV88, 128, 128)]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/models/weapons/v_stunstick/v_stunstick_normal.vtf", 1, ImageFormat.DXT5, 512, 1024)]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/glass/reflectiveglass002_normal.vtf", 2, ImageFormat.BGR888, 1024, 1024)]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/skybox/sky_day01_09_hdrrt.vtf", 3, ImageFormat.RGBA16161616F, 512, 256)]
    [InlineData("Half-Life 2/hl2", "hl2", "materials/skybox/sky_day01_08up.vtf", 4, ImageFormat.BGRX8888, 512, 512)]
    [InlineData("Portal 2/portal2", "portal2", "materials/logo/logo_aperture.vtf", 5, ImageFormat.DXT5, 512, 128)]
    [InlineData("Portal 2/portal2", "portal2", "materials/vgui/store/store_button_focus_anim.vtf", 5, ImageFormat.BGRA8888, 64, 64)]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "materials/effects/countdown_timer_num_02.vtf", 6, ImageFormat.DXT1, 512, 512)]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "materials/console/portal2_product_2.vtf", 6, ImageFormat.STRATA_BC7, 1440, 1080)]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "materials/editor/ficool2/path_track.vtf", 2, ImageFormat.DXT3, 64, 64)]
    [InlineData("infra/infra", "infra", "materials/whiprock_dlc/wood/woodwall_015_snow.vtf", 2, ImageFormat.DXT5, 1024, 1024)]
    [InlineData("infra/infra", "infra", "materials/models/props_watertreatment/keycardreader_wrp.vtf", 2, ImageFormat.I8, 256, 16)]
    [InlineData("infra/infra", "infra", "materials/vgui/spinner.vtf", 2, ImageFormat.IA88, 256, 256)]
    [InlineData("infra/infra", "infra", "materials/particle/infra_snow/fx_snow.vtf", 5, ImageFormat.DXT5, 512, 512)]
    public void DecodesSample(string gameDir, string key, string path, int minor, ImageFormat format, int width, int height)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        using var vtf = Open(fs, path);
        Assert.Equal((minor, format, width, height), (vtf.MinorVersion, vtf.Format, vtf.Width, vtf.Height));
        using (var s = fs.Open(path)!) { var h = new byte[12]; s.ReadExactly(h); Assert.Equal((7, minor), HeaderProbes.VtfVersion(h)); }

        var rgba = vtf.DecodeRgba8();
        Assert.Equal(width * height * 4, rgba.Length);
        Assert.Contains(rgba, b => b != 0);
        var last = vtf.MipCount - 1;
        Assert.Equal(vtf.MipWidth(last) * vtf.MipHeight(last) * 4, vtf.DecodeRgba8(mip: last).Length);
        if (vtf.FrameCount > 1) Assert.Equal(rgba.Length, vtf.DecodeRgba8(frame: vtf.FrameCount - 1).Length);
        if (vtf.IsHdr)
        {
            var f = vtf.DecodeRgbaFloat();
            Assert.All(f, v => Assert.True(float.IsFinite(v)));
            Assert.Contains(f, v => v > 0);
        }
    }

    // Channel order and DXT alpha: the HL2 tool textures have known colours (green, orange 40% alpha, sky blue, red).
    [Theory]
    [InlineData("materials/tools/toolsgreen.vtf", 0, 255, 0, 255)]
    [InlineData("materials/tools/toolstrigger.vtf", 245, 150, 0, 105)]
    [InlineData("materials/tools/toolsskybox.vtf", 173, 221, 250, 255)]
    [InlineData("materials/tools/toolsclip.vtf", 211, 61, 36, 101)]
    public void DecodesKnownColours(string path, int r, int g, int b, int a)
    {
        using var fs = Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        using var vtf = Open(fs, path);
        var d = vtf.DecodeRgba8();
        var avg = new long[4];
        for (var i = 0; i < d.Length; i++) avg[i % 4] += d[i];
        var n = d.Length / 4;
        Assert.Equal([r, g, b, a], avg.Select(v => (int)(v / n)));
    }

    [Fact]
    public void AnimatedSheetsHaveFrames()
    {
        using var fs = Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        using var vtf = Open(fs, "materials/models/shadertest/shieldnoise0_dudv.vtf");
        Assert.Equal(29, vtf.FrameCount);
    }

    // Map cubemaps live in the BSP pakfile; `.hdr.vtf` copies are HDR-compressed and need the hdr flag (set from the name).
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_trainstation_01.bsp")]
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a1_intro1.bsp")]
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp")]
    public void DecodesMapCubemaps(string gameDir, string key, string map)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        using var pak = BspPakfileProvider.MountMap(fs, map);
        Assert.NotNull(pak);
        var dir = "materials/maps/" + Path.GetFileNameWithoutExtension(map);
        var cubes = fs.Enumerate(dir, "vtf").Where(f => Path.GetFileName(f).StartsWith('c')).ToList();
        Assert.NotEmpty(cubes);
        var hdrSeen = false;
        foreach (var path in cubes.Take(6).Append(dir + "/cubemapdefault.vtf").Concat(cubes.Where(VtfTexture.IsHdrName).Take(2)))
        {
            using var vtf = Open(fs, path);
            Assert.True(vtf.IsCubemap, $"{path}: {vtf}");
            // Pre-7.5 cubemaps carry a 7th spheremap face (HL2's 7.4 maps); Portal 2/INFRA's 7.5 ones have 6.
            Assert.Equal(vtf.MinorVersion < 5 ? 7 : 6, vtf.FaceCount);
            for (var face = 0; face < vtf.FaceCount; face++) Assert.Equal(vtf.Width * vtf.Height * 4, vtf.DecodeRgba8(face: face).Length);
            if (VtfTexture.IsHdrName(path))
            {
                hdrSeen = true;
                Assert.True(vtf.IsHdr, $"{path}: {vtf}");
                // vbsp leaves junk in the alpha channel of RGBA16161616F cubemaps (NaN/inf halfs); colour must be sane.
                var f = vtf.DecodeRgbaFloat(face: 0);
                Assert.All(f.Where((_, i) => i % 4 != 3), v => Assert.True(float.IsFinite(v) && v >= 0, $"{path}: {v}"));
            }
        }
        Assert.True(hdrSeen || !cubes.Any(VtfTexture.IsHdrName));
    }

    // Every 10th VTF a game can see decodes (smallest mip, all faces and frames' first slice) without a vtfpp failure.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2")]
    [InlineData("Portal 2/portal2", "portal2")]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce")]
    [InlineData("infra/infra", "infra")]
    public void SampledTexturesDecode(string gameDir, string key)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        var all = fs.Enumerate("materials", "vtf").ToList();
        var failures = new List<string>();
        var decoded = 0;
        foreach (var path in all.Where((_, i) => i % 10 == 0))
        {
            try
            {
                using var vtf = Open(fs, path);
                if (!vtf.HasImageData) continue;
                var mip = vtf.MipCount - 1;
                for (var face = 0; face < vtf.FaceCount; face++) vtf.DecodeRgba8(mip, 0, face);
                decoded++;
            }
            catch (InvalidDataException e) { failures.Add($"{path}: {e.Message}"); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
        Assert.True(decoded > all.Count / 20, $"{decoded} of {all.Count}");
    }
}
