namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// The background tiles of a program that activates scenes (#3702): every scene numbers its own from the same first
/// tile, after the glyphs of the program's fonts, and its activation loads them, so the background holds the tiles of
/// the largest scene and not of all of them. The frozen scene-activation tracer
/// (validation/fixtures/requirement-lifetimes-gb-physical-v1) runs its scenes on it.
/// </summary>
public sealed class GameBoySceneTilesTests
{
    private const int FrameTCycles = 70_224;

    // Three scenes of 120 different tiles each are 360 tiles, which the background's 255 never held together. Each
    // change of scene shows the scene's own tiles, and takes under 3 frames from the request to the picture, the least
    // docs/SceneActivation.md gives the Game Boy's changes of scene.
    [Fact]
    public void Three_scenes_of_120_tiles_each_show_their_own_tiles_after_their_activation()
    {
        var directory = NewDirectory();
        foreach (var scene in new[] { 1, 2, 3 })
        {
            WriteScene(directory, $"scene{scene}", scene, tiles: 120);
        }

        var program = Prepare(ActivatingInTurn("Scene1", "Scene2", "Scene3", "Scene1"), directory);
        var plan = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes);
        Assert.Equal([120, 120, 120], plan.Maps.Select(TileCount));
        Assert.Equal(3, plan.Maps.Select(world => Convert.ToHexString(world.Patterns)).Distinct().Count());
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        // The first scene is activated from the boot's blank screen; the changes of scene follow it.
        cpu.RunUntilWramEquals(phase, 255, 1_000_000);
        cpu.SetWram(phase, 0);
        cpu.RunUntilWramEquals(phase, 1, 100_000_000);
        var activeWorld = build.RamAddress("world activation.ActiveWorld");
        Assert.Equal(plan.Maps[0].RuntimeId, cpu.Wram(activeWorld));
        AssertShowsItsTiles(cpu, program, plan.Maps[0]);
        var step = 1;
        foreach (var world in new[] { plan.Maps[1], plan.Maps[2], plan.Maps[0] })
        {
            var requested = cpu.Cycles;
            cpu.SetWram(phase, 0);
            cpu.RunUntilWramEquals(phase, (byte)++step, 100_000_000);

            Assert.Equal(world.RuntimeId, cpu.Wram(activeWorld));
            AssertShowsItsTiles(cpu, program, world);
            var shown = cpu.IoWrites.Last(write => write.Register == 0xFF40 && (write.Value & 0x80) != 0).Cycles;
            Assert.True(shown > requested, "The change of scene never turned the picture back on.");
            Assert.True(shown - requested < 3 * FrameTCycles, $"The change into {world.Name} took {shown - requested} T-cycles without a picture.");
        }

        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.Equal(0, cpu.ResetCount);
    }

    // The glyphs of a font keep the first background tiles in every scene, every scene's own follow them from the same
    // tile, and the sprite's tiles follow the largest scene's: the screen names each scene's tiles from tile 1 + G,
    // video memory holds them there, and the sprite's tiles are whole after the largest scene is loaded.
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public void Every_scene_numbers_its_tiles_from_the_same_first_tile_after_the_glyphs(bool prints, int glyphs)
    {
        var directory = NewDirectory();
        WriteScene(directory, "scene1", 1, tiles: 2);
        WriteScene(directory, "scene2", 2, tiles: 4);
        WriteScene(directory, "scene3", 3, tiles: 8);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "font.png", 8, 8, 1, 3);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 2);
        var print = prints ? "Text.Print(Ui, 0, 17, \"AB\");" : string.Empty;
        var source = $$"""
            import RetroSharp.Portable2D;
            {{(prints ? "FontAsset Ui = Font.Asset(\"font.png\", \"AB\");" : string.Empty)}}
            SceneAsset Scene1 = Scene.Load("scene1.tmj");
            SceneAsset Scene2 = Scene.Load("scene2.tmj");
            SceneAsset Scene3 = Scene.Load("scene3.tmj");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main()
            {
                Video.Init();
                u8 phase = 255;
                while (phase != 0) { }
                Scene.BeginActivate(Scene1);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{print}}
                Video.WaitVBlank();
                phase = 1;
                while (phase != 0) { }
                Scene.BeginActivate(Scene2);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Video.WaitVBlank();
                phase = 2;
                while (phase != 0) { }
                Scene.BeginActivate(Scene3);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Sprite.Draw(Hero, 8, 16, 0);
                Video.WaitVBlank();
                phase = 3;
                while (true) { }
            }
            """;
        var program = Prepare(source, directory);
        var plan = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes);
        var hero = Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName["Hero"];
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        cpu.RunUntilWramEquals(phase, 255, 1_000_000);
        byte step = 0;
        foreach (var world in plan.Maps)
        {
            cpu.SetWram(phase, 0);
            cpu.RunUntilWramEquals(phase, ++step, 100_000_000);
            Assert.Equal(1 + glyphs, cpu.Vram(0x9800));
            AssertShowsItsTiles(cpu, program, world);
        }

        Assert.Equal(hero.TileData, Enumerable.Range(0, hero.TileData.Length).Select(offset => cpu.Vram((ushort)(0x8000 + (hero.FirstTile * 16) + offset))).ToArray());
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // Past 256 tiles of sprites and background together, the background also takes the tiles at $8800 the sprites
    // leave (#4485): beside 10 glyphs, scenes of 200 and 180 tiles show every cell's own tile, read from video memory
    // as the hardware reads it, after each activation, with the sprite's tiles whole, beside 120 sprite tiles and
    // beside 150, the 22 of which past 128 the background's tiles leave to the sprites.
    [Theory]
    [InlineData(120)]
    [InlineData(150)]
    public void Scenes_past_127_tiles_less_their_glyphs_show_every_tile_beside_the_sprites_after_each_activation(int spriteTiles)
    {
        var directory = NewDirectory();
        WriteScene(directory, "scene1", 1, tiles: 200);
        WriteScene(directory, "scene2", 2, tiles: 180);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "font.png", 8, 8, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: spriteTiles);
        var source = """
            import RetroSharp.Portable2D;
            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJ");
            SceneAsset Scene1 = Scene.Load("scene1.tmj");
            SceneAsset Scene2 = Scene.Load("scene2.tmj");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main()
            {
                Video.Init();
                u8 phase = 255;
                while (phase != 0) { }
                Scene.BeginActivate(Scene1);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Text.Print(Ui, 0, 17, "ABCDEFGHIJ");
                Video.WaitVBlank();
                phase = 1;
                while (phase != 0) { }
                Scene.BeginActivate(Scene2);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Video.WaitVBlank();
                phase = 2;
                while (phase != 0) { }
                Scene.BeginActivate(Scene1);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Sprite.Draw(Hero, 8, 16, 0);
                Video.WaitVBlank();
                phase = 3;
                while (true) { }
            }
            """;
        var program = Prepare(source, directory);
        Assert.True(program.UsesSplitVideoTileRegions, "The sprites and the scenes' tiles no longer pass 256 together.");
        Assert.True(program.LibraryImage.Scenes!.FirstTile + 200 > 128, "The largest scene no longer passes tile 127.");
        var hero = Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName["Hero"];
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        // The boot's copy to $8000 stores no gap of video memory (docs/GameBoyTarget.md, "Read-Only Data Planning"):
        // the sprite tiles, then the background's from 128 on, which tile 0, the glyphs and the largest scene reach.
        Assert.Equal(
            (spriteTiles + (1 + 10 + 200 - 128)) * 16,
            build.Report.ReadOnlyDataPlan.Entry(GameBoyReadOnlyDataPlan.SpriteTileDataLabel).LogicalBytes);

        cpu.RunUntilWramEquals(phase, 255, 1_000_000);
        byte step = 0;
        foreach (var (scene, tiles) in new[] { (1, 200), (2, 180), (1, 200) })
        {
            cpu.SetWram(phase, 0);
            cpu.RunUntilWramEquals(phase, ++step, 100_000_000);
            AssertScreenShows(cpu, scene, tiles);
        }

        Assert.Equal(hero.TileData, Enumerable.Range(0, hero.TileData.Length).Select(offset => cpu.Vram((ushort)(0x8000 + (hero.FirstTile * 16) + offset))).ToArray());
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    // A scene the program loads in a statement, or declares and never activates, is the only one the background shows,
    // numbered as an activated scene's (#4485): beside 10 glyphs and 150 sprite tiles its 200 tiles pass tile 127, and
    // those past it take the numbers from 150 on that the sprites leave.
    [Theory]
    [InlineData("""
        void Main()
        {
            Video.Init();
            Scene.Load("scene1.tmj");
        """)]
    [InlineData("""
        SceneAsset Scene1 = Scene.Load("scene1.tmj");
        void Main()
        {
            Video.Init();
        """)]
    public void A_scene_the_program_never_activates_shows_every_tile_beside_sprite_tiles_past_128(string loading)
    {
        var directory = NewDirectory();
        WriteScene(directory, "scene1", 1, tiles: 200);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "font.png", 8, 8, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 150);
        var source = $$"""
            import RetroSharp.Portable2D;
            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJ");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            {{loading}}
                u8 phase = 0;
                Text.Print(Ui, 0, 17, "ABCDEFGHIJ");
                Sprite.Draw(Hero, 8, 16, 0);
                Video.WaitVBlank();
                phase = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var program = Prepare(source, directory);
        Assert.True(program.UsesSplitVideoTileRegions, "The sprites and the scene's tiles no longer pass 256 together.");
        var hero = Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName["Hero"];
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        cpu.RunUntilWramEquals(phase, 1, 100_000_000);

        AssertScreenShows(cpu, 1, 200);
        Assert.Equal(hero.TileData, Enumerable.Range(0, hero.TileData.Length).Select(offset => cpu.Vram((ushort)(0x8000 + (hero.FirstTile * 16) + offset))).ToArray());
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    // Past 256 tiles of sprites and background together the background keeps 255 less each sprite tile past 128: beside
    // 150 sprite tiles a scene of 230 still fits, whatever the other scenes draw, and one of 240 does not, which the
    // build says naming that scene alone.
    [Fact]
    public void A_scene_past_the_background_region_beside_many_sprite_tiles_fails_the_build_naming_itself()
    {
        var directory = NewDirectory();
        WriteScene(directory, "scene1", 1, tiles: 120);
        WriteScene(directory, "scene2", 2, tiles: 230);
        WriteScene(directory, "scene3", 3, tiles: 240);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 150);
        string Source(string last) => $$"""
            import RetroSharp.Portable2D;
            SceneAsset Scene1 = Scene.Load("scene1.tmj");
            SceneAsset Scene2 = Scene.Load("scene2.tmj");
            SceneAsset Scene3 = Scene.Load("{{last}}.tmj");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Scene1);
                while (!Scene.AdvanceActivation()) { }
                Scene.BeginActivate(Scene2);
                while (!Scene.AdvanceActivation()) { }
                Scene.BeginActivate(Scene3);
                while (!Scene.AdvanceActivation()) { }
                // Seven instances keep the sheet resident for the VRAM limit check.
                for (u8 actor in 0..7) { Sprite.Draw(Hero, actor * 16, 16, 0); }
            }
            """;

        var fits = Prepare(Source("scene2"), directory);
        Assert.True(fits.UsesSplitVideoTileRegions, "The sprites and the scenes' tiles no longer pass 256 together.");

        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Prepare(Source("scene3"), directory)).Diagnostics);
        Assert.Equal(
            (DiagnosticCodes.ResourceLimitExceeded,
                "Game Boy scene 'Scene3' draws with more than the 233 background tiles the Game Boy holds beside 150 sprite tiles: "
                + "sprites and background share 256 tiles, and past that the background keeps 255 less each sprite tile past 128. Draw the scene with fewer tiles, or the sprites with fewer.",
                Path.Combine(directory, "scene3.tmj")),
            (failure.Code, failure.Message, failure.Location.Document!.Path));
    }

    // An animated tile's stable tiles are consecutive in video memory, which a split background's tiles 127 and 128
    // are not: after 124 glyphs a scene's animated tile of 16 by 16 pixels, whose 4 tiles would take tiles 125 to 128,
    // takes 128 to 131 instead beside 128 sprite tiles, and keeps 125 to 128 beside 2, where the background does not
    // split, whether the program activates the scene or loads it in a statement. The screen shows each of its frames
    // whole where the scene, centred, puts it.
    [Theory]
    [InlineData(128, true, 128)]
    [InlineData(128, false, 128)]
    [InlineData(2, true, 125)]
    [InlineData(2, false, 125)]
    public void An_animated_tile_starts_at_tile_128_of_a_split_background_instead_of_spanning_tile_127(int spriteTiles, bool activates, int firstTile)
    {
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, tileSize: 16);
        var directory = Path.GetDirectoryName(mapPath)!;
        const string characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "font.png", 8, 8, [.. characters.Select((_, glyph) => (byte)(1 + glyph % 3))]);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: spriteTiles);
        var loading = activates
            ? "Scene.BeginActivate(Animated);\n    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }"
            : "Scene.Load(\"animated.tmj\");";
        var source = $$"""
            import RetroSharp.Portable2D;
            FontAsset Ui = Font.Asset("font.png", "{{characters}}");
            FontAsset Hud = Font.Asset("font.png", "{{characters}}");
            {{(activates ? "SceneAsset Animated = Scene.Load(\"animated.tmj\");" : string.Empty)}}
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main()
            {
                Video.Init();
                u8 phase = 0;
                {{loading}}
                Text.Print(Ui, 0, 2, "{{characters}}");
                Text.Print(Hud, 0, 14, "{{characters}}");
                Sprite.Draw(Hero, 80, 80, 0);
                Video.WaitVBlank();
                phase = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var program = Prepare(source, directory);
        Assert.Equal(spriteTiles > 2, program.UsesSplitVideoTileRegions);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        cpu.RunUntilWramEquals(phase, 1, 100_000_000);
        Assert.Equal(Enumerable.Range(firstTile, 4), new[] { 0x9909, 0x990A, 0x9929, 0x992A }.Select(cell => (int)cpu.Vram((ushort)cell)));
        var shown = new HashSet<uint>();
        for (var frame = 0; frame < 80; frame++)
        {
            uint[] quarters = [.. new[] { (76, 68), (84, 68), (76, 76), (84, 76) }.Select(pixel => cpu.BackgroundShade(pixel.Item1, pixel.Item2))];
            Assert.True(quarters.Distinct().Count() == 1, $"Frame {frame} shows the animated tile's quarters in shades {string.Join(", ", quarters)}.");
            shown.Add(quarters[0]);
            cpu.RunPhysicalFrame();
        }

        Assert.Equal([1u, 2u], shown.Order());
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // The glyphs keep their numbers, 1 to G, in every scene: beside 130 sprite tiles, whose 2 past 128 take the
    // background's numbers from 128 on, 186 glyphs from three fonts would pass tile 127, which the build says at the
    // first font.
    [Fact]
    public void Glyphs_past_tile_127_beside_sprite_tiles_past_128_fail_the_build_at_the_font()
    {
        var directory = NewDirectory();
        WriteScene(directory, "scene1", 1, tiles: 4);
        const string characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "font.png", 8, 8, [.. characters.Select((_, glyph) => (byte)(1 + glyph % 3))]);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 130);
        var fonts = new[] { "Ui", "Hud", "Big" };
        var source = $$"""
            import RetroSharp.Portable2D;
            {{string.Join("\n", fonts.Select(font => $"FontAsset {font} = Font.Asset(\"font.png\", \"{characters}\");"))}}
            SceneAsset Scene1 = Scene.Load("scene1.tmj");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Scene1);
                while (!Scene.AdvanceActivation()) { }
                {{string.Join("\n", fonts.Select((font, row) => $"Text.Print({font}, 0, {row * 4}, \"{characters}\");"))}}
                // Seven instances keep the sheet resident for the VRAM limit check.
                for (u8 actor in 0..7) { Sprite.Draw(Hero, actor * 16, 16, 0); }
            }
            """;

        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Prepare(source, directory)).Diagnostics);
        Assert.Equal(
            (DiagnosticCodes.ResourceLimitExceeded,
                "'Text.Print' loads 186 glyphs, which pass background tile 127 beside 130 sprite tiles, whose 2 past 128 take the background's tiles from 128 on; "
                + "print fewer different characters, or draw the sprites with fewer tiles."),
            (failure.Code, failure.Message));
    }

    [Fact]
    public void Frozen_fixture_executes_home_a_home_b_home_with_safe_physical_commits()
    {
        var fixture = FixtureDirectory();
        var source = File.ReadAllText(Path.Combine(fixture, "src", "scope-free.rcs"));
        var program = Prepare(source, fixture);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        Assert.Equal(0x00, build.Rom[0x147]); // ROM only
        var plan = program.LibraryImage.Scenes!;
        Assert.Equal([10, 117, 117], plan.Maps.Select(TileCount));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var phase = variables["phase"].Address;
        var cpu = SafeCpu(build);

        AssertCommit(cpu, build, program, phase, 1, plan.Maps[0], variables["homeFlags"].Address, 1);
        var resetsAfterStartup = cpu.ResetCount;
        cpu.SetWram(phase, 0);
        AssertCommit(cpu, build, program, phase, 2, plan.Maps[1], variables["stageAFlags"].Address, 2);
        cpu.SetWram(phase, 0);
        AssertCommit(cpu, build, program, phase, 3, plan.Maps[0], variables["homeAfterAFlags"].Address, 1);
        cpu.SetWram(phase, 0);
        AssertCommit(cpu, build, program, phase, 4, plan.Maps[2], variables["stageBFlags"].Address, 4);
        cpu.SetWram(phase, 0);
        AssertCommit(cpu, build, program, phase, 5, plan.Maps[0], variables["homeAfterBFlags"].Address, 1);

        Assert.Equal(resetsAfterStartup, cpu.ResetCount);
        // The collision plane's lookup selects bank 1, always visible in a ROM-only image (#1287); nothing maps another.
        Assert.All(cpu.RomBankWrites, write => Assert.Equal(1, write.SelectedBank));
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.True(cpu.VBlankWaitCompletions >= 5);
    }

    [Fact]
    public void Frozen_scope_free_fixture_executes_on_mbc1_with_restored_bank_state()
    {
        var fixture = FixtureDirectory();
        var fixtureSource = File.ReadAllText(Path.Combine(fixture, "src", "scope-free.rcs"));
        var paddingFunctions = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 130).Select(index => $"u8 requirement_padding_{index}(u8 value) {{ return 0; }}"));
        var source = fixtureSource + Environment.NewLine + paddingFunctions;
        var tables = Enumerable.Range(0, 130).ToDictionary(
            index => $"requirement_padding_{index}",
            index => new CompilerGeneratedRomTable(
                $"requirement_padding_{index}",
                Enumerable.Repeat((byte)index, byte.MaxValue).ToArray()),
            StringComparer.Ordinal);
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            fixture,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null,
            generatedRomTablesOverride: tables);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var plan = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var phase = variables["phase"].Address;
        var cpu = SafeCpu(build);

        Assert.Equal("gb-simple-mbc1-current", build.Report.SelectedProfile);
        Assert.Equal(0x01, build.Rom[0x0147]);
        AssertMbcCommit(cpu, build, program, phase, 1, plan.Maps[0], variables["homeFlags"].Address, 1);
        cpu.SetWram(phase, 0);
        AssertMbcCommit(cpu, build, program, phase, 2, plan.Maps[1], variables["stageAFlags"].Address, 2);
        cpu.SetWram(phase, 0);
        AssertMbcCommit(cpu, build, program, phase, 3, plan.Maps[0], variables["homeAfterAFlags"].Address, 1);
        cpu.SetWram(phase, 0);
        AssertMbcCommit(cpu, build, program, phase, 4, plan.Maps[2], variables["stageBFlags"].Address, 4);
        cpu.SetWram(phase, 0);
        AssertMbcCommit(cpu, build, program, phase, 5, plan.Maps[0], variables["homeAfterBFlags"].Address, 1);

        Assert.NotEmpty(cpu.RomBankWrites);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    [Theory]
    [MemberData(nameof(SceneHandlesUsedAsValues))]
    public void A_scene_handle_used_as_a_value_is_rejected_before_the_game_boy_places_scenes(
        string _,
        string helper,
        string call,
        string expectedMessage)
    {
        var fixture = FixtureDirectory();
        var source = File.ReadAllText(Path.Combine(fixture, "src", "scope-free.rcs"))
            .Replace("void Main()", $"{helper}\n\nvoid Main()", StringComparison.Ordinal)
            .Replace("    Video.Init();", $"    Video.Init();\n    {call}", StringComparison.Ordinal);
        var exception = Assert.ThrowsAny<InvalidOperationException>(() => PrepareFrontend(source, fixture));
        Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
    }

    // StageA and StageB number their tiles alike and animate them differently (StageB's frames last twice as long):
    // each animates only while it is the active scene, with its own frames, so no scene's timers write another's tiles.
    [Fact]
    public void Scenes_that_animate_the_same_tile_numbers_differently_each_show_only_their_own_frames()
    {
        var directory = CopyFixtureWithDivergentStageBAnimation();
        var source = """
            import RetroSharp.Portable2D;
            SceneAsset Home = Scene.Load("assets/home.tmj");
            SceneAsset StageA = Scene.Load("assets/stage-a.tmj");
            SceneAsset StageB = Scene.Load("assets/stage-b.tmj");
            void Main()
            {
                Video.Init();
                u8 phase = 0;
                u8 frames = 0;
                Scene.BeginActivate(Home);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Scene.BeginActivate(StageA);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (phase == 0) { Video.WaitVBlank(); }
                Scene.BeginActivate(StageB);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (phase == 1) { Video.WaitVBlank(); }
                Scene.BeginActivate(Home);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var program = Prepare(source, directory);
        var plan = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes);
        var (stageA, stageB) = (plan.Maps[1], plan.Maps[2]);
        Assert.False(stageA.Animations.Count == 0, "StageA no longer animates.");
        Assert.Equal(
            stageA.Animations.SelectMany(definition => definition.StableTileIds),
            stageB.Animations.SelectMany(definition => definition.StableTileIds));
        Assert.NotEqual(
            stageA.Animations.SelectMany(definition => definition.Frames).Select(frame => frame.DurationTicks),
            stageB.Animations.SelectMany(definition => definition.Frames).Select(frame => frame.DurationTicks));

        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        var activeWorld = build.RamAddress("world activation.ActiveWorld");
        foreach (var (world, next) in new[] { (stageA, (byte)1), (stageB, (byte)2) })
        {
            cpu.RunUntilWramEquals(activeWorld, world.RuntimeId, 100_000_000);
            var frames = ShownAnimationFrames(cpu, program, world, frameWaits: 80);
            Assert.True(frames.Count > 1, $"{world.Name} showed {frames.Count} frame of its animation in 80 frames.");
            cpu.SetWram(phase, next);
        }

        cpu.RunUntilWramEquals(activeWorld, plan.Maps[0].RuntimeId, 100_000_000);
        var writesAtHome = cpu.VramWrites.Count;
        cpu.RunAdditionalFrames(40);
        Assert.Equal(writesAtHome, cpu.VramWrites.Count); // Home animates nothing, and no other scene's timers run over it.
        AssertShowsItsTiles(cpu, program, plan.Maps[0]);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.Equal(0, cpu.ResetCount);
    }

    // A program's only scene is the active one from the boot: the boot loads its tiles and its animated tiles run
    // before any activation, as they do after one. Beside 20 glyphs and 120 sprite tiles its tiles pass tile 127, and
    // those past it, its animation's frames among them, are at $8800, which the sprites leave (#4485).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_program_s_only_scene_shows_and_animates_its_tiles_from_the_boot_and_after_its_activation(bool besideGlyphsAndSprites)
    {
        var directory = CopyFixture();
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "font.png", 8, 8, [.. Enumerable.Range(0, 20).Select(glyph => (byte)(1 + glyph % 3))]);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 120);
        var source = $$"""
            import RetroSharp.Portable2D;
            SceneAsset StageA = Scene.Load("assets/stage-a.tmj");
            {{(besideGlyphsAndSprites ? """
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRST");
                SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                """ : string.Empty)}}
            void Main()
            {
                Video.Init();
                u8 phase = 1;
                {{(besideGlyphsAndSprites ? "Sprite.Draw(Hero, 8, 16, 0);" : string.Empty)}}
                while (phase == 1) { Video.WaitVBlank(); }
                Scene.BeginActivate(StageA);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{(besideGlyphsAndSprites ? "Text.Print(Ui, 0, 17, \"ABCDEFGHIJKLMNOPQRST\");" : string.Empty)}}
                phase = 2;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var program = Prepare(source, directory);
        var plan = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes);
        var scene = Assert.Single(plan.Maps);
        Assert.Equal(scene.RuntimeId, plan.StartupId);
        Assert.False(scene.Animations.Count == 0, "StageA no longer animates.");
        if (besideGlyphsAndSprites)
        {
            Assert.True(program.UsesSplitVideoTileRegions, "StageA, the glyphs and the sprite no longer pass 256 tiles together.");
            Assert.True(
                scene.Animations.SelectMany(definition => definition.Frames).SelectMany(frame => frame.SourceTileIds).Any(tile => tile >= 128),
                "No frame of StageA's animation is past tile 127 any more.");
        }

        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        foreach (var step in new byte[] { 1, 2 })
        {
            cpu.RunUntilWramEquals(phase, step, 100_000_000);
            Assert.Equal(scene.RuntimeId, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
            AssertStableTilesAreTheScenes(cpu, program, scene);
            Assert.Equal(scene.TileMap.Take(20), Enumerable.Range(0, 20).Select(column => cpu.Vram((ushort)(0x9800 + column))));
            var frames = ShownAnimationFrames(cpu, program, scene, frameWaits: 80);
            Assert.True(frames.Count > 1, $"StageA showed {frames.Count} frame of its animation in 80 frames at step {step}.");
            cpu.SetWram(phase, 0);
        }

        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void A_scene_without_tiles_of_its_own_activates_between_scenes_that_have_them()
    {
        var directory = NewDirectory();
        WriteEmptyMap(directory, "scene1");
        WriteScene(directory, "scene2", 2, tiles: 3);
        var program = Prepare(ActivatingInTurn("Scene1", "Scene2", "Scene1"), directory);
        var plan = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes);
        Assert.Empty(plan.Maps[0].Patterns);
        var build = GameBoyRomBuilder.BuildWithReport(program);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = SafeCpu(build);

        cpu.RunUntilWramEquals(phase, 255, 1_000_000);
        var step = 0;
        foreach (var world in new[] { plan.Maps[0], plan.Maps[1], plan.Maps[0] })
        {
            cpu.SetWram(phase, 0);
            cpu.RunUntilWramEquals(phase, (byte)++step, 100_000_000);
            Assert.Equal(world.RuntimeId, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
            AssertShowsItsTiles(cpu, program, world);
        }

        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    public static TheoryData<string, string, string, string> SceneHandlesUsedAsValues { get; } = new()
    {
        {
            "opaque exact alias",
            "void Unknown(u8 world) { } void Touch(u8 world) { Unknown(world); }",
            "Touch(StageA);",
            "is a SceneAsset: pass it where a call takes a SceneAsset, store it in a SceneAsset field, local or parameter, or compare it with one."
        },
        {
            "compound alternatives",
            "void Unknown(u8 world) { } void Touch(u8 world) { Unknown(world); }",
            "Touch(true ? StageA : StageB);",
            "is a SceneAsset: pass it where a call takes a SceneAsset, store it in a SceneAsset field, local or parameter, or compare it with one."
        },
        {
            "incomplete alternatives",
            "void Unknown(u8 world) { } void Touch(u8 world) { Unknown(world); }",
            "Touch(true ? StageA : 0);",
            "Both branches of '?:' must be assets of one type: 'StageA' is a SceneAsset, but '0' is no asset."
        },
    };

    // A program that activates the scenes in turn: each is requested once `phase` is 0 again, and `phase` counts the
    // scenes shown, set after the frame wait that follows the change.
    private static string ActivatingInTurn(params string[] scenes) => $$"""
        import RetroSharp.Portable2D;
        {{string.Join("\n", scenes.Distinct().Select(scene => $"SceneAsset {scene} = Scene.Load(\"{scene.ToLowerInvariant()}.tmj\");"))}}
        void Main()
        {
            Video.Init();
            u8 phase = 255;
            {{string.Join("\n", scenes.Select((scene, index) => $$"""
                while (phase != 0) { }
                Scene.BeginActivate({{scene}});
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Video.WaitVBlank();
                phase = {{index + 1}};
            """))}}
            while (true) { }
        }
        """;

    private static GameBoyTestCpu SafeCpu(GameBoyRomBuildResult build) => new(build.Rom)
    {
        Marks = build.Report.CodeMarks,
        CycleAccurateLy = true,
        EnforceVblankVramWrites = true,
        EnforceProgramBankCoherence = true,
    };

    // The scene's own tiles are in video memory where its cells name them, and the screen's first row shows its map.
    private static void AssertShowsItsTiles(GameBoyTestCpu cpu, GameBoyVideoProgram program, Portable2DGameBoyMapImage world)
    {
        var first = program.LibraryImage.Scenes!.FirstTile;
        Assert.Equal(
            world.Patterns,
            Enumerable.Range(first, TileCount(world)).SelectMany(tile => VramPattern(cpu, program, tile)).ToArray());
        var row = Enumerable.Range(0, Math.Min(20, world.Width)).Select(column => cpu.Vram((ushort)(0x9800 + column))).ToArray();
        Assert.Equal(world.TileMap.Take(row.Length), row);
        Assert.All(row.Where(tile => tile != 0), tile => Assert.InRange(tile, first, first + TileCount(world) - 1));
    }

    // Every cell of the screen above the printed row shows the scene's tile for that cell as WriteScene paints it: its
    // number in the shades of its first two rows and its scene's in the third, read from video memory as the
    // hardware reads it.
    private static void AssertScreenShows(GameBoyTestCpu cpu, int scene, int tiles)
    {
        var wrong = new List<string>();
        for (var cell = 0; cell < 20 * 17; cell++)
        {
            var (left, top, tile) = (cell % 20 * 8, cell / 20 * 8, cell % tiles);
            for (var pixel = 0; pixel < 24; pixel++)
            {
                var expected = pixel < 16 ? ((tile >> pixel & 1) == 0 ? 1u : 3u) : (uint)scene;
                if (cpu.BackgroundShade(left + pixel % 8, top + pixel / 8) != expected)
                {
                    wrong.Add($"cell {cell} (tile {tile} of scene {scene})");
                    break;
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} cells show another tile: {string.Join(", ", wrong.Take(8))}.");
    }

    private static void AssertCommit(
        GameBoyTestCpu cpu,
        GameBoyRomBuildResult build,
        GameBoyVideoProgram program,
        ushort phaseAddress,
        byte phase,
        Portable2DGameBoyMapImage world,
        ushort flagsAddress,
        int expectedFlags)
    {
        cpu.RunUntilWramEquals(phaseAddress, phase, 100_000_000);
        Assert.Equal(world.RuntimeId, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
        Assert.Equal(world.TileMap[0], cpu.Vram(0x9800));
        Assert.Equal(expectedFlags, Word(cpu, flagsAddress));
        AssertStableTilesAreTheScenes(cpu, program, world);
        // The commit empties the OAM, so the marker shows once the frame wait after it publishes
        // the marker drawn on the new world; the program sets the first phase after that wait and
        // the others before it.
        var lcdOn = cpu.IoWrites.Last(write => write.Register == 0xFF40 && (write.Value & 0x80) != 0).Cycles;
        for (var step = 0; !cpu.OamDmaTransfers.Any(transfer => transfer.StartCycle > lcdOn && transfer.EndCycle <= cpu.Cycles); step++)
        {
            Assert.True(step < 1_000_000, $"Phase {phase} publishes no OAM after its commit.");
            cpu.StepInstruction();
        }

        // Each DrawMarker call keeps an OAM range of its own (#1293), so the marker's top-left
        // piece shows once, in the range of the call that ran; the other calls' ranges stay hidden.
        Assert.Single(
            Enumerable.Range(0, 40),
            entry => cpu.Oam((ushort)(0xFE00 + (entry * 4))) == 32 && cpu.Oam((ushort)(0xFE01 + (entry * 4))) == 16);
    }

    private static void AssertMbcCommit(
        GameBoyTestCpu cpu,
        GameBoyRomBuildResult build,
        GameBoyVideoProgram program,
        ushort phaseAddress,
        byte phase,
        Portable2DGameBoyMapImage world,
        ushort flagsAddress,
        int expectedFlags)
    {
        AssertCommit(cpu, build, program, phaseAddress, phase, world, flagsAddress, expectedFlags);
        Assert.Equal(cpu.CurrentRomBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(1, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(0, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
    }

    // Every tile of the scene that no animation rewrites holds the scene's own pattern, and every animated one a
    // pattern of one of its frames.
    private static void AssertStableTilesAreTheScenes(GameBoyTestCpu cpu, GameBoyVideoProgram program, Portable2DGameBoyMapImage world)
    {
        var first = program.LibraryImage.Scenes!.FirstTile;
        var animated = world.Animations.SelectMany(definition => definition.StableTileIds).ToHashSet();
        for (var tile = 0; tile < TileCount(world); tile++)
        {
            if (!animated.Contains((byte)(first + tile)))
            {
                Assert.Equal(Pattern(world, first, first + tile), VramPattern(cpu, program, first + tile));
            }
        }

        _ = ShownAnimationFrames(cpu, program, world, frameWaits: 0);
    }

    // The frames of the scene's animated tiles the screen shows over the next frame waits, each of which must be a
    // frame of that scene's animation, whole: the index of the frame every stable tile of a root holds.
    private static HashSet<string> ShownAnimationFrames(GameBoyTestCpu cpu, GameBoyVideoProgram program, Portable2DGameBoyMapImage world, int frameWaits)
    {
        var first = program.LibraryImage.Scenes!.FirstTile;
        var shown = new HashSet<string>(StringComparer.Ordinal);
        for (var wait = 0; wait <= frameWaits; wait++)
        {
            foreach (var (definition, root) in world.Animations.Select((definition, root) => (definition, root)))
            {
                for (var index = 0; index < definition.StableTileIds.Count; index++)
                {
                    var actual = VramPattern(cpu, program, definition.StableTileIds[index]);
                    var frame = Enumerable.Range(0, definition.Frames.Count)
                        .Where(candidate => Pattern(world, first, definition.Frames[candidate].SourceTileIds[index]).SequenceEqual(actual))
                        .Select(candidate => (int?)candidate)
                        .FirstOrDefault();
                    Assert.True(frame is not null, $"Tile {definition.StableTileIds[index]} of {world.Name} holds no frame of its animation.");
                    shown.Add($"{root}:{frame}");
                }
            }

            if (wait < frameWaits)
            {
                cpu.RunPhysicalFrame();
            }
        }

        return shown;
    }

    // The background tiles a scene's own patterns take.
    private static int TileCount(Portable2DGameBoyMapImage world) => world.Patterns.Length / 16;

    private static byte[] Pattern(Portable2DGameBoyMapImage world, int firstSceneTile, int tile) =>
        world.Patterns.AsSpan((tile - firstSceneTile) * 16, 16).ToArray();

    // A background tile's pattern where the hardware reads it: from $8000, or signed around $9000 in a program whose
    // sprites and background split, which shows its picture with LCDC bit 4 clear.
    private static byte[] VramPattern(GameBoyTestCpu cpu, GameBoyVideoProgram program, int tile)
    {
        var pattern = program.UsesSplitVideoTileRegions ? 0x9000 + (sbyte)tile * 16 : 0x8000 + tile * 16;
        return [.. Enumerable.Range(0, 16).Select(offset => cpu.Vram((ushort)(pattern + offset)))];
    }

    private static int Word(GameBoyTestCpu cpu, ushort address) =>
        cpu.Wram(address) | cpu.Wram((ushort)(address + 1)) << 8;

    private static GameBoyVideoProgram Prepare(string source, string baseDirectory) =>
        ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            baseDirectory,
            sdkLibraryRegistry: GameBoyTestSupport.Portable2DRegistry,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);

    private static PreparedTargetProgram PrepareFrontend(string source, string baseDirectory)
    {
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
        return TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = GameBoyTestSupport.Portable2DRegistry,
            LibraryImports = [Portable2DTestLibrary.Import],
            PluginRegistry = plugins,
        });
    }

    private static string Print(ProgramSyntax program)
    {
        var visitor = new PrintNodeVisitor();
        program.Accept(visitor);
        return visitor.ToString();
    }

    private static string FixtureDirectory() =>
        TestRepository.Directory("validation/fixtures/requirement-lifetimes-gb-physical-v1");

    private static string NewDirectory()
    {
        var directory = TestTemp.NewDirectory("RetroSharp.GameBoy.Tests").FullName;
        return directory;
    }

    private static string CopyFixture()
    {
        var directory = NewDirectory();
        var assets = Path.Combine(directory, "assets");
        Directory.CreateDirectory(assets);
        foreach (var path in Directory.GetFiles(Path.Combine(FixtureDirectory(), "assets")))
        {
            File.Copy(path, Path.Combine(assets, Path.GetFileName(path)));
        }

        return directory;
    }

    private static string CopyFixtureWithDivergentStageBAnimation()
    {
        var directory = CopyFixture();
        var assets = Path.Combine(directory, "assets");
        var stageBPath = Path.Combine(assets, "stage-b.tsj");
        File.WriteAllText(
            stageBPath,
            File.ReadAllText(stageBPath).Replace("\"duration\": 16", "\"duration\": 32", StringComparison.Ordinal));
        return directory;
    }

    // A screen of 20 by 18 cells that draws `tiles` different tiles of 8 pixels, none of them another scene's: each
    // carries its number in the shades of its first two rows and its scene's in the third.
    private static void WriteScene(string directory, string name, int scene, int tiles)
    {
        byte[] shades = [0xFF, 0xB8, 0x68, 0x00];
        var rgba = new byte[tiles * 8 * 8 * 4];
        Array.Fill(rgba, (byte)0xFF);
        for (var tile = 0; tile < tiles; tile++)
        {
            for (var bit = 0; bit < 16; bit++)
            {
                Paint(tile, bit % 8, bit / 8, (tile >> bit & 1) == 0 ? 1 : 3);
            }

            for (var x = 0; x < 8; x++)
            {
                Paint(tile, x, 2, scene);
            }
        }

        void Paint(int tile, int x, int y, int shade)
        {
            var offset = ((y * tiles * 8) + (tile * 8) + x) * 4;
            rgba[offset] = rgba[offset + 1] = rgba[offset + 2] = shades[shade];
        }

        File.WriteAllBytes(Path.Combine(directory, name + ".png"), TestPng.EncodeRgba(tiles * 8, 8, rgba));
        File.WriteAllText(
            Path.Combine(directory, name + ".tsj"),
            $$"""
            {
              "type": "tileset",
              "name": "{{name}}",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": {{tiles}},
              "columns": {{tiles}},
              "image": "{{name}}.png",
              "imagewidth": {{tiles * 8}},
              "imageheight": 8
            }
            """);
        File.WriteAllText(
            Path.Combine(directory, name + ".tmj"),
            $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": 20,
              "height": 18,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [ { "firstgid": 1, "source": "{{name}}.tsj" } ],
              "layers": [
                {
                  "type": "tilelayer",
                  "name": "scene",
                  "width": 20,
                  "height": 18,
                  "data": [{{string.Join(",", Enumerable.Range(0, 360).Select(cell => (cell % tiles) + 1))}}]
                }
              ]
            }
            """);
    }

    internal static void WriteEmptyMap(string directory, string name)
    {
        File.WriteAllText(
            Path.Combine(directory, name + ".tmj"),
            """
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": 1,
              "height": 1,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [],
              "layers": [
                {
                  "type": "tilelayer",
                  "name": "scene",
                  "width": 1,
                  "height": 1,
                  "data": [0]
                }
              ]
            }
            """);
    }
}
