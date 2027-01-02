using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceImport;
using SourcePack.Base;
using SourcePacks.Logic;

/// <summary>env_fade, env_message, env_hudhint, env_credits, env_shake and game_text (owner's coverage.md, 2026-12-31).</summary>
public class OnScreenTests(Xunit.Abstractions.ITestOutputHelper output)
{
    const string Titles = """
        // comment
        $position -1 0.58
        $effect 2
        $color 100 100 100
        $color2 240 110 0
        $fadein 0.01
        $holdtime 3.5
        CHAPTER
        {
        #T_Chapter
        }
        $effect 0
        $position 0.1 -1 // here
        PLAIN
        {
        Two
        lines
        }
        """;

    static GameCredits Credits => MapTexts.ReadCredits("""
        "credits.txt"
        {
            "CreditsParams" { "logo" "BL@CK" "fadeintime" "1" "fadeholdtime" "3" "fadeouttime" "2" "logotime" "2" "scrolltime" "20" "color" "255 0 0 128" "posx" "64" }
            "IntroCreditsNames" { "A" "F" "B" "F" "C" "F" "D" "F" }
            "OutroCreditsNames" { "X" "F" "#Nobody" "F" "Y" "F" }
        }
        """)!;

    static MapLogic Logic(string entities)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        var titles = MapTexts.Parse(Titles);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with
        {
            Nodes = [], Texts = new(titles, new() { ["T_Hint"] = "%+use% PICK UP  %+jump% JUMP", ["T_Title"] = "x" }, Credits),
        });
    }

    static List<MapLogic.Output> Run(MapLogic l, double seconds, params float[][] players)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.1) all.Add(l.Step(new(0.1, players.Length > 0 ? players : [[1, 0, 0, 0]], [])));
        return all;
    }

    [Fact]
    public void FadesAreWhatTheClientMakesOfThem()
    {
        var l = Logic("""
            { "classname" "env_fade" "targetname" "in" "spawnflags" "1" "duration" "4" "holdtime" "1" "rendercolor" "255 0 0" "renderamt" "255" "OnBeginFade" "count,Add,1,0,-1" }
            { "classname" "env_fade" "targetname" "out" "duration" "2" "holdtime" "1" "renderamt" "255" }
            { "classname" "env_fade" "targetname" "stay" "spawnflags" "8" "duration" "3" "renderamt" "255" }
            { "classname" "env_fade" "targetname" "none" "duration" "0" }
            { "classname" "math_counter" "targetname" "count" }

            """);
        float[][] Of(string name) { l.World.Input(name, "Fade"); return Assert.Single(Run(l, 0.3).SelectMany(o => o.Veils)).Steps; }
        Assert.Equal([[1f, 1, 1], [4, 1, 0]], Of("in"));
        Assert.Equal([[2f, 0, 1], [1, 1, 1]], Of("out"));
        Assert.Equal([[3f, 0, 1], [15, 1, 1], [1.5f, 1, 0]], Of("stay")); // never left in the dark
        Assert.Empty(Of("none"));
        Assert.Equal("1", l.World.Find("count")!.Logic!.State["value"]);
    }

    [Fact]
    public void TextsComeFromTheGamesFiles()
    {
        var l = Logic("""
            { "classname" "env_message" "targetname" "title" "message" "chapter" "spawnflags" "1" }
            { "classname" "env_message" "targetname" "lost" "message" "NOT_THERE" }
            { "classname" "env_hudhint" "targetname" "hint" "message" "T_Hint" }
            { "classname" "game_text" "targetname" "text" "message" "hello you" "x" "0.2" "y" "-1" "color" "255 255 255" "channel" "3" }

            """);
        MapLogic.Caption[] Of(string name, string input) { l.World.Input(name, input); return [.. Run(l, 0.3, [1, 0, 0, 0], [2, 50, 0, 0]).SelectMany(o => o.Captions)]; }
        var title = Of("title", "ShowMessage");
        Assert.Equal([1, 2], title.Select(c => c.Player)); // everyone is "the player"
        Assert.Equal((-1f, 0.58f, 2, 0.01f, 3.5f), title[0].Title is { } t ? (t.X, t.Y, t.Effect, t.FadeIn, t.Hold) : default);
        Assert.Null(l.World.Find("title")); // flag 1: once
        Assert.Empty(Of("lost", "ShowMessage"));
        Assert.Equal("[CLICK]  PICK UP\n[SPACE]  JUMP", Of("hint", "ShowHudHint")[0].Title!.Text);
        Assert.Null(Of("hint", "HideHudHint")[0].Title);
        Assert.Equal(("text 3", "hello you"), Of("text", "Display")[0] is var c ? (c.Channel, c.Title!.Text) : default);
    }

    /// <summary>Owner, 2027-01-02: KAYF-LIFE's opening is a text in the map, and should be English.</summary>
    [Fact]
    public void TextsStandInTheMap()
    {
        var l = Logic("""
            { "classname" "vgui_text_display" "targetname" "a" "message" "#T_Title" "textsize" "50" "resolution" "100" "font" "Trebuchet24" "alignment" "6" "rendercolor" "255 0 0" }
            { "classname" "vgui_text_display" "targetname" "b" "message" "two\nlines" "spawnflags" "1" }

            """);
        var first = Assert.Single(Run(l, 0.5).SelectMany(o => o.Signs));
        Assert.Equal(("x", 50f, 12f, 6), (first.Text, first.Across, first.Tall, first.Alignment));
        Assert.Equal([1f, 0, 0, 1], first.Color);
        l.World.Input("b", "Enable");
        Assert.Equal("two\nlines", Assert.Single(Run(l, 0.3).SelectMany(o => o.Signs)).Text);
        l.World.Input("a", "SetMessage", "new");
        Assert.Equal("new", Assert.Single(Run(l, 0.3).SelectMany(o => o.Signs)).Text);
        l.World.Input("a", "Kill");
        Assert.Null(Assert.Single(Run(l, 0.3).SelectMany(o => o.Signs)).Text);
    }

    [Fact]
    public void CaptionsAreReadLikeTheGames()
    {
        var a = Assert.Single(MapSubtitles.Lines("<clr:255,0,0><I>You! Come with me.", out var pause));
        Assert.Equal(("You! Come with me.", 0f, (float?)null, 1f, 0f, 0f), (a.Text, a.After, a.Length, a.Color[0], a.Color[1], pause));
        var two = MapSubtitles.Lines("<norepeat:5><len:2>One<delay:1.5>two<cr>three", out pause);
        Assert.Equal([("One", 0f), ("two\nthree", 1.5f)], two.Select(l => (l.Text, l.After)));
        Assert.Equal(5, pause);
        Assert.Empty(MapSubtitles.Lines("<sfx>[Door slams]", out _));
        Assert.Equal("one two\nthree", MapSubtitles.Wrap("one two three", 8));
        Assert.Empty(MapSubtitles.Parse([1, 2, 3], _ => true));
    }

    /// <summary>Owner, 2027-01-02: KAYF-LIFE "was playing russian audio". It has no other; in English the game puts subtitles under it.</summary>
    [Theory]
    [InlineData("KAYF-LIFE Complete Edition/klall", "", "trainyard.ba_youcomewith", "You! Come with me.")]
    [InlineData("KAYF-LIFE Complete Edition/klall", "russian", "trainyard.ba_youcomewith", "Ты! Пошли со мной.")]
    [InlineData("KAYF-LIFE Complete Edition/klall", "german", "trainyard.ba_youcomewith", "You! Come with me.")]
    [InlineData("Half-Life 2/hl2", "", "trainyard.ba_rememberme", null)]
    public void SubtitlesAreFoundInTheGames(string game, string language, string sound, string? text)
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), game, "maps/d1_trainstation_01.bsp");
        if (!File.Exists(file)) return;
        var options = new DropOptions { Language = language };
        using var content = DropContent.Open(file, options);
        var line = MapSubtitles.Lines(MapSubtitles.Read(content.Files, [sound, "nobody.says"], options.Tongue)[sound], out _)[0].Text;
        output.WriteLine(line);
        if (text is not null) Assert.Equal(text, line);
    }

    [Fact]
    public void SubtitlesStandOverEachOtherForThoseWhoHearThem()
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + """
            { "classname" "ambient_generic" "targetname" "a" "message" "a.say" "spawnflags" "48" "health" "10" }
            { "classname" "ambient_generic" "targetname" "b" "message" "b.say" "spawnflags" "48" "health" "10" }

            """);
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with
        {
            Nodes = [], Sounds = new() { Files = [new("x.wav", 2, false, "x")], Entries = new() { ["a.say"] = new([0], [1, 1], [100, 100], [80, 80], true), ["b.say"] = new([0], [1, 1], [100, 100], [80, 80], true) } },
            Texts = MapTexts.None with { Subtitles = new() { ["a.say"] = "Hello", ["b.say"] = "And you" } },
        });
        Run(l, 0.3);
        l.World.Input("a", "PlaySound");
        l.World.Input("b", "PlaySound");
        var all = Run(l, 0.3, [1, 0, 0, 0], [2, 9000, 0, 0]).SelectMany(o => o.Captions).ToList();
        Assert.All(all, c => Assert.Equal(1, c.Player)); // the other one is too far off
        Assert.Equal(["Hello", "And you"], all.Select(c => c.Title!.Text));
        Assert.Equal(2, all.Select(c => c.Channel).Distinct().Count());
        Assert.True(all[1].Title!.Y + 0.04f < all[0].Title!.Y);
        Assert.InRange(all[0].Title!.Hold, 2.7f, 3);
        l.World.Input("a", "PlaySound");
        Assert.Empty(Run(l, 0.3, [1, 0, 0, 0]).SelectMany(o => o.Captions)); // still there
        Run(l, 4, [1, 0, 0, 0]);
        l.World.Input("a", "PlaySound");
        Assert.Single(Run(l, 0.3, [1, 0, 0, 0]).SelectMany(o => o.Captions));
    }

    [Theory]
    [InlineData("", "Mid-21st century")]
    [InlineData("russian", "Середина 21-го века")]
    public void TheOpeningOfKayfLifeIsInTheChosenLanguage(string language, string start)
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "KAYF-LIFE Complete Edition/klall/maps/d1_trainstation_01.bsp");
        if (!File.Exists(file)) return;
        var cache = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64, Language = language, Sounds = false }).Items);
            var l = new MapLogic(System.Text.Json.JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!);
            var signs = Run(l, 1, [1, -14576, -14208, -1300]).SelectMany(o => o.Signs).ToList();
            Assert.Equal(6, signs.Count);
            Assert.StartsWith(start, signs[0].Text);
            Assert.Equal(100 * 96 / 2048f, signs[0].Tall, 3);
            var nodes = SharpGLTF.Schema2.ModelRoot.Load(item.File).LogicalNodes;
            Assert.All(signs, s => Assert.Contains("sw_intro_mover", nodes.Single(n => n.Name?.EndsWith($"#{s.E}") == true).VisualParent!.Name));
            Assert.Contains(Run(l, 160, [1, -14576, -14208, -1300]).SelectMany(o => o.Jumps), j => MathF.Abs(j.To[0] + 9419) < 50); // the opening ends on the train
        }
        finally { Directory.Delete(cache, true); }
    }

    [Fact]
    public void CreditsComeInThreesAndEnd()
    {
        Assert.Equal("BLΛCK", Credits.Logo);
        var l = Logic("""{ "classname" "env_credits" "targetname" "c" "OnCreditsDone" "done,Add,1,0,-1" }""" + "\n" + """{ "classname" "math_counter" "targetname" "done" }""" + "\n");
        l.World.Input("c", "ShowLogo");
        Assert.Equal("BLΛCK", Assert.Single(Run(l, 3).SelectMany(o => o.Captions)).Title!.Text);
        l.World.Input("c", "RollCredits");
        Assert.Equal(["A", "B", "C"], Run(l, 1).SelectMany(o => o.Captions).Select(c => c.Title!.Text));
        Assert.Empty(Run(l, 6).SelectMany(o => o.Captions));
        Assert.Equal(["D"], Run(l, 2).SelectMany(o => o.Captions).Select(c => c.Title!.Text)); // once the first three are gone
        l.World.Input("c", "RollOutroCredits");
        Assert.Equal("X\nY", Assert.Single(Run(l, 19).SelectMany(o => o.Captions)).Title!.Text);
        Assert.Equal("0", l.World.Find("done")!.Logic!.State["value"]);
        Run(l, 2);
        Assert.Equal("1", l.World.Find("done")!.Logic!.State["value"]);
    }

    [Fact]
    public void ShakesGetWeakerWithTheDistance()
    {
        var l = Logic("""
            { "classname" "env_shake" "targetname" "near" "origin" "0 0 36" "radius" "500" "amplitude" "4" "frequency" "100" "duration" "2" }
            { "classname" "env_shake" "targetname" "all" "origin" "0 0 36" "radius" "500" "amplitude" "40" "frequency" "100" "duration" "2" "spawnflags" "1" }
            { "classname" "env_shake" "targetname" "things" "spawnflags" "40" }

            """);
        MapLogic.Shake[] Of(string name, string input) { l.World.Input(name, input); return [.. Run(l, 0.3, [1, 0, 0, 0], [2, 250, 0, 0], [3, 900, 0, 0]).SelectMany(o => o.Shakes)]; }
        Assert.Equal([(1, 4f), (2, 2f)], Of("near", "StartShake").Select(s => (s.Player, s.Amplitude)));
        Assert.Equal([16f, 16, 16], Of("all", "StartShake").Select(s => s.Amplitude)); // never more than 16
        Assert.Equal([1, 1, 1], Of("near", "StopShake").Select(s => s.Command));
        Assert.Empty(Of("things", "StartShake")); // flag 32: not the picture
    }

    [Fact]
    public void WordsAreReadWhateverTheirEncoding()
    {
        const string Text = "\"lang\"\r\n{\r\n\"T_A\"\t\t\"One\\nTwo\"\r\n\"T_B\" \"box\" [$X360]\r\n\"T_B\" \"pc\" [$WIN32]\r\n\"T_C\" \"é\"\r\n}";
        var wanted = new HashSet<string>(["t_a", "T_B", "T_C"], StringComparer.OrdinalIgnoreCase);
        foreach (var bytes in new[] { System.Text.Encoding.Unicode.GetBytes("\uFEFF" + Text), System.Text.Encoding.Unicode.GetBytes(Text), System.Text.Encoding.UTF8.GetBytes(Text), System.Text.Encoding.Latin1.GetBytes(Text) })
            Assert.Equal([("T_A", "One\nTwo"), ("T_B", "pc"), ("T_C", "é")], MapTexts.ReadWords(MapTexts.Decode(bytes), wanted));
    }

    /// <summary>env_introcredits: one name after the other, all of the map's time.</summary>
    [Fact]
    public void OpeningCreditsFillTheMapsTime()
    {
        var credits = MapTexts.ReadCredits("""
            "credits.txt"
            {
                "CreditsParams" { "fadeintime" "2.5" "fadeholdtime" "4" "fadeouttime" "1.5" "color" "255 176 0 160" }
                "IntroCredits" { "BM_x" { "totaltime" "30" "credits" { "#One" "#BLANK" "#Lost" "#BLANK" "Two" "#BLANK" "#Three" "#BLANK" } } "other" { "totaltime" "5" "credits" { "No" "" } } }
            }
            """)!;
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + """{ "classname" "env_introcredits" "targetname" "c" "startactive" "Off" }""" + "\n");
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2", "bms"], _ => null) with
        {
            Nodes = [], Map = "bm_X", Texts = new([], new() { ["One"] = "Ann", ["Three"] = "Cem" }, credits),
        });
        Assert.Empty(Run(l, 1).SelectMany(o => o.Captions));
        l.World.Input("c", "Activate");
        Assert.Equal(["Ann"], Run(l, 9.5).SelectMany(o => o.Captions).Select(c => c.Title!.Text));
        l.World.Input("c", "Activate"); // once is enough
        Assert.Equal(["Two", "Cem"], Run(l, 20).SelectMany(o => o.Captions).Select(c => c.Title!.Text));
    }

    [Fact]
    public void LensFlaresKnowWhatTheirNumbersMean()
    {
        Assert.Equal([0.6f, 0.2f, 0], MapLenses.Three("0.6 0.2 0"));
        Assert.Equal([15f, 15, 15], MapLenses.Three("15 15"));
        Assert.Equal([1f, 1, 1], MapLenses.Three(null));
        Assert.Equal((1.5f, 2f, 1f, false), MapLenses.Shape("DISK 1.5 2 1 1") is { } d ? (d.Toward, d.Wide, d.High, d.Flat) : default);
        Assert.Equal((-2.5f, 10f, true), MapLenses.Shape("DISKH -2.5 1 1 10") is { } h ? (h.Toward, h.Lift, h.Flat) : default);
        Assert.Equal((0f, 300f, 5f), MapLenses.Shape("RAY 300 5") is { } r ? (r.Toward, r.Wide, r.High) : default);
        Assert.True(MapLenses.Shape("BOW 3.5")!.Turns);
        Assert.Null(MapLenses.Shape("WHAT 1"));
    }

    [Fact]
    public void LensFlaresFadeWithTheDistanceAndComeAndGo()
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + """{ "classname" "env_lensflare" "targetname" "f" "origin" "0 0 64" "spawnflags" "1" "FlareAttenuation" "400" "FlareStyle" "0" }""" + "\n");
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var e = lump.Entities.Single(x => x.ClassName == "env_lensflare").Index;
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2", "bms"], _ => null) with
        {
            Nodes = [], Lenses = new(new() { [e] = [new("x.png", 0, false, 1, 1, 0, false, [1, 1, 1], [1, 1, 1], [1, 1, 1])] }),
        });
        Assert.True(l.Describe().Looks);
        List<MapLogic.Lens> At(float x) => [.. Run(l, 0.4, [1, x, 0, 0]).SelectMany(o => o.Lenses)];
        Assert.Equal(0.5f, Assert.Single(At(200)).Strength, 0.03f);
        Assert.Empty(At(200)); // nothing new
        Assert.Equal(0, Assert.Single(At(500)).Strength);
        Assert.True(Assert.Single(At(0)).Strength > 0.9f);
        l.World.Input("f", "HideLensFlare");
        Assert.Equal(0, Assert.Single(At(0)).Strength);
        l.World.Input("f", "ToggleLensFlare");
        Assert.True(Assert.Single(At(0)).Strength > 0.9f);
    }
}
