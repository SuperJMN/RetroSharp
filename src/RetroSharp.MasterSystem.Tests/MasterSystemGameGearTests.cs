namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core.Imaging;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;

// The Game Gear profile of the Master System backend (ADR 0013): the LCD shows the 160x144 window
// of the VDP's image from (48, 24), CRAM holds 12-bit colors, and Start is port $00 bit 7.
public sealed class MasterSystemGameGearTests
{
    private const int BootFrames = 12;
    private const int WindowX = 48;
    private const int WindowY = 24;
    private const ushort SatY = 0x3F00;
    private const ushort SatXN = 0x3F80;

    [Fact]
    public void Header_states_an_international_Game_Gear_rom()
    {
        var rom = CompileSample("samples/sprite-draw/sprite.rcs");

        Assert.Equal("TMR SEGA"u8.ToArray(), rom[0x7FF0..0x7FF8]);
        Assert.Equal(0x7, rom[0x7FFF] >> 4);
        Assert.Equal(0x4, CompileSample("samples/sprite-draw/sprite.rcs", MasterSystemProfile.MasterSystem)[0x7FFF] >> 4);
    }

    [Fact]
    public void Sprites_show_in_the_lcd_window_with_their_art()
    {
        var machine = new MasterSystemTestMachine(CompileSample("samples/sprite-draw/sprite.rcs"), gameGear: true);
        machine.RunFrames(BootFrames);

        // The walking face at (40, 80) of the screen the program sees, in the VDP's image.
        Assert.Equal(80 + WindowY - 1, machine.Vram(SatY, 1)[0]);
        Assert.Equal(40 + WindowX, machine.Vram(SatXN, 1)[0]);

        Assert.Equal(160, machine.Vdp.Width);
        Assert.Equal(144, machine.Vdp.Height);
        var pixels = machine.ScreenPixels();
        var backdrop = pixels[0];

        // The still face at (120, 40) shows frame 0 of the art in 12-bit color; the one at x 160 is
        // past the window, so nothing else shows on its lines.
        var art = PngImage.Read(TestRepository.Path("samples/sprite-draw/assets/sprites/hero.png"));
        for (var y = 0; y < 16; y++)
        {
            for (var x = 0; x < 16; x++)
            {
                var offset = art.PixelOffset(x, y);
                var expected = art.RgbaPixels[offset + 3] == 0
                    ? backdrop
                    : Rgb444(art.RgbaPixels[offset], art.RgbaPixels[offset + 1], art.RgbaPixels[offset + 2]);
                Assert.Equal(expected, pixels[((40 + y) * 160) + 120 + x]);
            }
        }

        for (var y = 40; y < 56; y++)
        {
            for (var x = 136; x < 160; x++)
            {
                Assert.Equal(backdrop, pixels[(y * 160) + x]);
            }
        }

        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData("samples/sprite-draw/sprite.rcs", "right")]
    [InlineData("samples/input-response/input.rcs", "right a")]
    [InlineData("samples/music-switch/music-switch.rcs", "start")]
    [InlineData("samples/static-drawing/drawing.rcs", "")]
    public void Video_writes_land_in_vblank_or_with_the_display_off(string sample, string held)
    {
        var machine = new MasterSystemTestMachine(CompileSample(sample), gameGear: true);
        for (var frame = 0; frame < BootFrames + 120; frame++)
        {
            // The buttons go down and up every 20 frames.
            machine.Held.Clear();
            if (frame / 20 % 2 == 1)
            {
                machine.Held.UnionWith(held.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            }

            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            foreach (var write in machine.LastFrameVramWrites)
            {
                Assert.True(
                    !displayOnAtStart || !MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                    $"VRAM ${write.Address:X4} written on line {write.Scanline} of frame {frame}");
            }
        }

        Assert.True(machine.DisplayEnabled);
        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData(-4, 60)]
    [InlineData(150, 60)]
    [InlineData(60, -6)]
    [InlineData(90, 138)]
    [InlineData(-15, -15)]
    [InlineData(159, 143)]
    [InlineData(-48, 60)]
    [InlineData(60, 185)]
    public void A_sprite_across_the_window_edge_shows_only_its_part_inside(int x, int y)
    {
        var machine = new MasterSystemTestMachine(Compile($$"""
                                                            import RetroSharp.Portable2D;

                                                            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

                                                            void Main()
                                                            {
                                                                Video.Init();
                                                                i16 x = {{x}};
                                                                i16 y = {{y}};
                                                                while (true)
                                                                {
                                                                    Video.WaitVBlank();
                                                                    Sprite.Draw(Hero, x, y, 0);
                                                                }
                                                            }
                                                            """, TestRepository.Path("samples/sprite-draw")), gameGear: true);
        machine.RunFrames(BootFrames);

        var pixels = machine.ScreenPixels();
        var backdrop = pixels.GroupBy(pixel => pixel).MaxBy(pixels => pixels.Count())!.Key;
        var art = PngImage.Read(TestRepository.Path("samples/sprite-draw/assets/sprites/hero.png"));
        for (var screenY = 0; screenY < 144; screenY++)
        {
            for (var screenX = 0; screenX < 160; screenX++)
            {
                var (artX, artY) = (screenX - x, screenY - y);
                var expected = backdrop;
                if (artX is >= 0 and < 16 && artY is >= 0 and < 16 && art.RgbaPixels[art.PixelOffset(artX, artY) + 3] != 0)
                {
                    var offset = art.PixelOffset(artX, artY);
                    expected = Rgb444(art.RgbaPixels[offset], art.RgbaPixels[offset + 1], art.RgbaPixels[offset + 2]);
                }

                Assert.True(expected == pixels[(screenY * 160) + screenX], $"pixel ({screenX}, {screenY})");
            }
        }

        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Static_drawing_sample_draws_its_game_gear_layout_in_the_window()
    {
        var source = File.ReadAllText(TestRepository.Path("samples/static-drawing/drawing.rcs"));
        var machine = new MasterSystemTestMachine(CompileSample("samples/static-drawing/drawing.rcs"), gameGear: true);
        machine.RunFrames(BootFrames);

        // The cells the [target("gg")] functions set, by name, and the tile each shows.
        var tiles = new Dictionary<string, int> { ["Empty"] = 0, ["Face"] = 1, ["Eye"] = 2, ["Mouth"] = 3, ["Platform"] = 4, ["PlatformEdge"] = 5 };
        var authored = System.Text.RegularExpressions.Regex
            .Matches(source, @"\[target\(""gg""\)\]\s*void (DrawFace|DrawPlatform)\(\)\s*\{(?<body>[^}]*)\}")
            .SelectMany(function => System.Text.RegularExpressions.Regex.Matches(function.Groups["body"].Value, @"Tilemap\.Set\((\d+), (\d+), Tile\.(\w+)\)"))
            .ToDictionary(set => (int.Parse(set.Groups[1].Value), int.Parse(set.Groups[2].Value)), set => tiles[set.Groups[3].Value]);
        Assert.Equal(46, authored.Count);

        var pixels = machine.ScreenPixels();
        for (var y = 0; y < 18; y++)
        {
            for (var x = 0; x < 20; x++)
            {
                Assert.Equal(authored.GetValueOrDefault((x, y)), machine.Vram(0x3800 + (((y * 32) + x) * 2), 1)[0]);
            }
        }

        // The face's skin shows orange, the Master System's color 11 spread to 12 bits.
        Assert.Equal(0xFFAA00u, pixels[(4 * 8 * 160) + (7 * 8)]);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Static_drawing_shows_the_corner_the_master_system_shows()
    {
        // A face from cell (1, 1), and one past the window's 20 columns and 18 rows; Palette.Set
        // names Master System colors, which spread to 12 bits.
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main() {
                                  Video.Init();
                                  Palette.Set(0, 0);
                                  Palette.Set(1, 11);
                                  Palette.Set(2, 3);
                                  Palette.Set(3, 63);
                                  Tilemap.Fill(0, 0, 32, 24, 0);
                                  Tilemap.Fill(1, 1, 4, 3, 1);
                                  Tilemap.Set(2, 2, 2);
                                  Tilemap.Set(3, 3, 3);
                                  Tilemap.Fill(19, 17, 6, 4, 1);
                                  Video.Present();
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        var gameGear = new MasterSystemTestMachine(Compile(source, null), gameGear: true);
        var masterSystem = new MasterSystemTestMachine(Compile(source, null, MasterSystemProfile.MasterSystem));
        gameGear.RunFrames(BootFrames);
        masterSystem.RunFrames(BootFrames);

        var shown = gameGear.ScreenPixels();
        var reference = masterSystem.ScreenPixels();
        var drawn = 0;
        for (var y = 0; y < 144; y++)
        {
            for (var x = 0; x < 160; x++)
            {
                Assert.Equal(reference[(y * 256) + x], shown[(y * 160) + x]);
                drawn += shown[(y * 160) + x] != shown[0] ? 1 : 0;
            }
        }

        // The face and the corner of the far block, a tile each way.
        Assert.True(drawn >= (4 * 3 * 64) + 64);
        Assert.Equal(0, gameGear.ResetCount);
    }

    [Fact]
    public void Music_plays_through_the_psg_with_both_speakers_on()
    {
        var directory = TestRepository.Path("samples/music-switch");
        var rom = MasterSystemRomCompiler.CompileSource(
            File.ReadAllText(Path.Combine(directory, "music-switch.rcs")),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: MasterSystemProfile.GameGear);
        var machine = new MasterSystemTestMachine(rom, gameGear: true);

        // Boot writes $FF to the stereo port before the program runs.
        var stereo = machine.Debugger.Disassemble(0, 0x100)
            .Zip(machine.Debugger.Disassemble(0, 0x100).Skip(1))
            .Any(pair => pair.First.Bytes.SequenceEqual(new byte[] { 0x3E, 0xFF }) && pair.Second.Bytes.SequenceEqual(new byte[] { 0xD3, 0x06 }));
        Assert.True(stereo);

        var psgWrites = 0;
        for (var frame = 0; frame < 120; frame++)
        {
            machine.RunFrame();
            psgWrites += machine.LastFramePsgWrites.Count;
        }

        Assert.True(psgWrites > 0);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Master_system_tileset_preserves_colliding_ramp_tones_in_cram()
    {
        // collectibles/tiles.png has #3C8C3C and #91BE84, both nearest to #55AA55 in RGB222; with 16
        // palette entries available, ramp preservation separates them into distinct CRAM colors.
        var imported = MasterSystemTiledWorldImporter.Import(
            MasterSystemProfile.MasterSystem,
            TestRepository.File("samples/collectibles/assets/maps/level.tmj"));

        var colors = imported.BackgroundColors.OfType<ushort>().Distinct().ToArray();
        Assert.Equal(4, colors.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Emberwick_uses_its_master_system_alttp_tilesets_on_master_system_and_game_gear(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var world = MasterSystemTiledWorldImporter.Import(profile, TestRepository.File("samples/shared/emberwick/assets/maps/world.tmj"));
        var hall = MasterSystemTiledWorldImporter.Import(profile, TestRepository.File("samples/shared/emberwick/assets/maps/hall.tmj"));

        // Entry 0 of world.tmj is ALttP's green grass (never the unsuffixed world.png's cream #FFF4BE).
        Assert.NotNull(world.BackgroundColors[0]);
        var grassRgb = profile.CramRgb(world.BackgroundColors[0]!.Value);
        Assert.True(grassRgb.G > grassRgb.R && grassRgb.G > grassRgb.B, $"Expected green ALttP grass, got {grassRgb}.");
        if (gameGear)
        {
            var expectedGgGrass = profile.CramFromIdentity(profile.ColorPalette.Identity(new RetroSharp.Sdk.Portable2D.PaletteRgb(0x48, 0x98, 0x48)));
            Assert.Equal(expectedGgGrass, world.BackgroundColors[0]);
        }

        // On both targets, hall.tmj uses Desert Palace's ALttP stone palette (preserving the Sanctuary stone
        // block highlight #B0E8B8 -> #AAFFAA on SMS, #BBEEBB on GG, which the unsuffixed cave.png does not have).
        var blockHighlight = profile.CramFromIdentity(profile.ColorPalette.Identity(new RetroSharp.Sdk.Portable2D.PaletteRgb(0xB0, 0xE8, 0xB8)));
        Assert.Contains(blockHighlight, hall.BackgroundColors.OfType<ushort>());
    }

    // The emulator spreads each four-bit channel over eight bits (n * 17).
    private static uint Rgb444(byte red, byte green, byte blue) =>
        (uint)((((red + 8) / 17 * 17) << 16) | (((green + 8) / 17 * 17) << 8) | ((blue + 8) / 17 * 17));

    private static byte[] CompileSample(string relativePath, MasterSystemProfile? profile = null)
    {
        var path = TestRepository.Path(relativePath);
        return Compile(File.ReadAllText(path), Path.GetDirectoryName(path), profile ?? MasterSystemProfile.GameGear);
    }

    private static byte[] Compile(string source, string? baseDirectory, MasterSystemProfile? profile = null) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            baseDirectory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile ?? MasterSystemProfile.GameGear);
}
