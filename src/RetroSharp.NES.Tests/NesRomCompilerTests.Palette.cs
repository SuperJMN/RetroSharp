namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Parser;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.NES.Tests.NesTestAssets;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Logical_palette_declarations_map_tones_to_nes_grayscale_palette_slots()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  Palette.Background(2, 0, 1, 2, 3);
                                  Palette.Sprite(3, 0, 0, 1, 3);
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        Assert.True(ContainsSequence(rom, [0x30, 0x10, 0x00, 0x0F]), "Palette.Background should map logical light-to-dark tones to NES grayscale colors.");
        Assert.True(ContainsSequence(rom, [0x30, 0x30, 0x10, 0x0F]), "Palette.Sprite should map the runner's logical sprite tones to NES grayscale colors.");
    }

    [Fact]
    public void Rejects_logical_palette_sprite_slots_outside_nes_capabilities()
    {
        const string source = """
                              void Main() {
                                  Video.Init();
                                  Palette.Sprite(4, 15, 17, 34, 51);
                              }
                              """;

        var exception = DiagnosticAssert.ThrowsAt(() => ExplicitPortable2DTestHost.Nes.CompileSource(source), DiagnosticCodes.SdkArgumentOutOfRange, "Palette.Sprite(4, 15, 17, 34, 51)");

        Assert.Equal("Target 'nes' supports sprite palette slots 0..3, but palette slot 4 was requested. Choose a supported slot or remove the palette override.", exception.Message);
    }

    [Fact]
    public void Explicit_sprite_palette_takes_precedence_over_colored_png_derived_palette()
    {
        var baseDirectory = WriteSpritePng(
            "hero.nes.png",
            8,
            8,
            [
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
                (R: (byte)0xFC, G: (byte)0xBC, B: (byte)0xB0, A: (byte)0xFF),
                (R: (byte)0xD8, G: (byte)0x28, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
            ],
            Rows(
                8,
                8,
                "11112222",
                "11112222",
                "11112222",
                "11112222",
                "33333333",
                "33333333",
                "33333333",
                "33333333"));

        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.png", 8, 8, 1);
                              void Main() {
                                  Video.Init();
                                  Palette.Background(0, 0, 1, 2, 3);
                                  Palette.Sprite(0, 0, 0, 1, 3);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, 0, 0, 0);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);

        Assert.True(
            ContainsSequence(rom, [0x30, 0x30, 0x10, 0x0F]),
            "explicit sprite palette should override derived PNG colors while keeping the universal background color.");
    }

    [Fact]
    public void Colored_png_sprite_sheets_with_distinct_palettes_can_share_a_logical_slot_when_nes_has_free_physical_slots()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "RetroSharp.NES.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDirectory);

        WriteSpritePngFile(
            baseDirectory,
            "hero.nes.png",
            8,
            8,
            [
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
                (R: (byte)0xFC, G: (byte)0xBC, B: (byte)0xB0, A: (byte)0xFF),
                (R: (byte)0xD8, G: (byte)0x28, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
                (R: (byte)0xFF, G: (byte)0xFF, B: (byte)0xFF, A: (byte)0xFF),
            ],
            Rows(
                8,
                8,
                "11111111",
                "11111111",
                "22222222",
                "22222222",
                "33333333",
                "33333333",
                "11114411",
                "11114411"));
        WriteSpritePngFile(
            baseDirectory,
            "enemy.nes.png",
            8,
            8,
            [
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0x00),
                (R: (byte)0x00, G: (byte)0xEB, B: (byte)0xDB, A: (byte)0xFF),
                (R: (byte)0x4F, G: (byte)0xDF, B: (byte)0x4B, A: (byte)0xFF),
                (R: (byte)0x00, G: (byte)0x00, B: (byte)0x00, A: (byte)0xFF),
            ],
            Rows(
                8,
                8,
                "11112222",
                "11112222",
                "11112222",
                "11112222",
                "33333333",
                "33333333",
                "33333333",
                "33333333"));

        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.png", 8, 8);
                              SpriteAsset Enemy = Sprite.Asset("enemy.png", 8, 8);
                              void Main() {
                                  Video.Init();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 24, 32, 0, false, 0);
                                      Sprite.Draw(Enemy, 40, 32, 0, false, 0);
                                  }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, baseDirectory);
        var prg = rom.Skip(16).Take(32 * 1024).ToArray();

        Assert.True(ContainsSequence(prg, [0xA9, 0x00, 0x8D, 0x02, 0x02]), "hero base pieces should keep the requested logical slot 0.");
        Assert.True(ContainsSequence(prg, [0xA9, 0x01, 0x8D, 0x06, 0x02]), "hero overlay pieces should use the next physical sprite palette slot.");
        Assert.True(ContainsSequence(prg, [0xA9, 0x02, 0x8D, 0x0A, 0x02]), "enemy pieces should be remapped to a free NES physical sprite palette slot.");
    }

    [Fact]
    public void Derived_sprite_palettes_are_independent_of_draw_order()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.NES.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteSpritePngFile(directory, "red.nes.png", 8, 8,
            [(0, 0, 0, 0), (0xD8, 0x28, 0, 0xFF)], Rows(8, 8, "11111111"));
        WriteSpritePngFile(directory, "blue.nes.png", 8, 8,
            [(0, 0, 0, 0), (0, 0x73, 0xEF, 0xFF)], Rows(8, 8, "11111111"));

        static string Source(string draws) => $$"""
            SpriteAsset Red = Sprite.Asset("red.png", 8, 8);
            SpriteAsset Blue = Sprite.Asset("blue.png", 8, 8);
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    {{draws}}
                }
            }
            """;
        var red = "Sprite.Draw(Red, 24, 32, 0);";
        var blue = "Sprite.Draw(Blue, 48, 32, 0);";
        byte[] Palette(string source)
        {
            var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
            cpu.RunFrames(12);
            Assert.Equal(1, cpu.ResetCount);
            return Enumerable.Range(0x10, 0x10).Select(index => cpu.PpuVram((ushort)(0x3F00 + index))).ToArray();
        }

        Assert.Equal(Palette(Source(red + blue)), Palette(Source(blue + red)));
    }

    [Fact]
    public void Sprites_using_different_tones_can_share_one_derived_physical_palette()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.NES.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteSpritePngFile(directory, "light.nes.png", 8, 8,
            [(0, 0, 0, 0), (0xFC, 0xBC, 0xB0, 0xFF)], Rows(8, 8, "11111111"));
        WriteSpritePngFile(directory, "dark.nes.png", 8, 8,
            [(0, 0, 0, 0), (0, 0, 0, 0xFF)], Rows(8, 8, "11111111"));
        const string source = """
            SpriteAsset Light = Sprite.Asset("light.png", 8, 8);
            SpriteAsset Dark = Sprite.Asset("dark.png", 8, 8);
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Light, 24, 32, 0);
                    Sprite.Draw(Dark, 48, 32, 0);
                }
            }
            """;
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        cpu.RunFrames(12);

        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;
        Assert.Equal(0, oam[2] & 3);
        Assert.Equal(0, oam[6] & 3);
        Assert.Equal((byte)NesPalette.HardwarePalette.Identity(new(0xFC, 0xBC, 0xB0)), cpu.PpuVram(0x3F11));
        Assert.Equal((byte)NesPalette.HardwarePalette.Identity(new(0, 0, 0)), cpu.PpuVram(0x3F13));
    }

    [Fact]
    public void A_sheet_whose_colors_are_a_subset_of_another_sheets_palette_shares_it()
    {
        // The bolt uses the hero's darkest and lightest colors, the shot the turret's two lighter ones.
        (byte R, byte G, byte B) heroDark = (32, 24, 48), heroLight = (248, 208, 160);
        var directory = WriteFourFullSheets(("bolt.png", [heroDark, heroLight]), ("shot.png", [(200, 56, 48), (248, 216, 120)]));
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(FourFullSheetsAnd("BoltArt", "ShotArt"), directory));
        cpu.RunFrames(12);

        Assert.Equal(Colors(heroDark, heroLight), ShownColors(cpu, 16, 88));
        Assert.Equal(Colors(heroDark, (56, 104, 216), heroLight), ShownColors(cpu, 16, 8));
        Assert.Equal(Colors((200, 56, 48), (248, 216, 120)), ShownColors(cpu, 56, 88));
    }

    [Fact]
    public void A_sheet_drawn_in_two_palettes_shows_its_own_colors_in_both()
    {
        // The bolt's pixels move to the hero's entries for the draw in palette 0, and the draw in palette 1 shows the
        // same pixels, so palette 1 holds its colors at those entries too.
        (byte R, byte G, byte B) heroDark = (32, 24, 48), heroLight = (248, 208, 160);
        var directory = WriteFourFullSheets(("bolt.png", [heroDark, heroLight]));
        const string source = """
            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
            SpriteAsset BoltArt = Sprite.Asset("bolt.png", 8, 8);
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 16, 8, 0);
                    Sprite.Draw(BoltArt, 16, 48, 0, false, 0);
                    Sprite.Draw(BoltArt, 56, 48, 0, false, 1);
                }
            }
            """;
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        cpu.RunFrames(12);

        Assert.Equal(Colors(heroDark, heroLight), ShownColors(cpu, 16, 48));
        Assert.Equal(Colors(heroDark, heroLight), ShownColors(cpu, 56, 48));
    }

    [Fact]
    public void A_sheet_drawn_in_a_declared_palette_keeps_its_own_entries_there()
    {
        // The declared palette 3 shows the bolt's pixels at the bolt's own entries 1 and 2, so the draw in palette 0
        // cannot move them to the hero's entries and takes a palette of its own.
        (byte R, byte G, byte B) heroDark = (32, 24, 48), heroLight = (248, 208, 160);
        var directory = WriteFourFullSheets(("bolt.png", [heroDark, heroLight]));
        const string source = """
            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
            SpriteAsset BoltArt = Sprite.Asset("bolt.png", 8, 8);
            void Main() {
                Video.Init();
                Palette.Sprite(3, 0, 1, 2, 3);
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 16, 8, 0);
                    Sprite.Draw(BoltArt, 16, 48, 0, false, 0);
                    Sprite.Draw(BoltArt, 56, 48, 0, false, 3);
                }
            }
            """;
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        cpu.RunFrames(12);

        Assert.Equal(Colors(heroDark, heroLight), ShownColors(cpu, 16, 48));
        // Palette.Sprite's tones 1 and 2 are the grays $10 and $00.
        Assert.Equal([0x10, 0x00], ShownColors(cpu, 56, 48));
    }

    private static HashSet<byte> Colors(params (byte R, byte G, byte B)[] colors) =>
        colors.Select(color => (byte)NesPalette.HardwarePalette.Identity(new(color.R, color.G, color.B))).ToHashSet();

    // The colors the opaque pixels of the hardware sprites in the 16x16 square from (x, y) show.
    private static HashSet<byte> ShownColors(NesTestCpu cpu, int x, int y)
    {
        var oam = cpu.OamDmaTransfers.Last().SourceSnapshot;
        var spriteTable = (cpu.PpuControl & 0x08) != 0 ? 0x1000 : 0;
        var shown = new HashSet<byte>();
        for (var entry = 0; entry < 256; entry += 4)
        {
            if (oam[entry + 3] < x || oam[entry + 3] >= x + 16 || oam[entry] + 1 < y || oam[entry] + 1 >= y + 16)
            {
                continue;
            }

            var tile = Enumerable.Range(0, 16).Select(offset => cpu.PpuVram((ushort)(spriteTable + (oam[entry + 1] * 16) + offset))).ToArray();
            for (var pixel = 0; pixel < 64; pixel++)
            {
                var index = TileColor(tile, pixel % 8, pixel / 8);
                if (index != 0)
                {
                    shown.Add(cpu.PpuVram((ushort)(0x3F10 + (oam[entry + 2] & 3) * 4 + index)));
                }
            }
        }

        return shown;
    }

    [Fact]
    public void A_sheet_that_no_palette_can_take_reports_the_limit_in_its_own_file()
    {
        // The hero's blue and the slime's green are in no single palette of the four full sheets.
        var directory = WriteFourFullSheets(("bolt.png", [(56, 104, 216), (80, 176, 72)]));

        var error = DiagnosticAssert.ThrowsInFile(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(FourFullSheetsAnd("BoltArt"), directory),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, "bolt.png"));
        var message = error.Diagnostics[0].Message;
        Assert.Contains("'BoltArt'", message);
        Assert.Contains("'Hero'", message);
        Assert.Contains("4 physical object palette slots", message);
    }

    // Four 16x16 sheets of three colors each, which fill the four sprite palettes, and 8x8 sheets beside them.
    private static string WriteFourFullSheets(params (string Name, (byte R, byte G, byte B)[] Colors)[] smallSheets)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.NES.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        WriteSheet("hero.png", 16, [(32, 24, 48), (56, 104, 216), (248, 208, 160)]);
        WriteSheet("slime.png", 16, [(16, 16, 24), (80, 176, 72), (224, 248, 208)]);
        WriteSheet("bat.png", 16, [(16, 16, 24), (136, 72, 168), (232, 200, 240)]);
        WriteSheet("turret.png", 16, [(16, 16, 24), (200, 56, 48), (248, 216, 120)]);
        foreach (var (name, colors) in smallSheets)
        {
            WriteSheet(name, 8, colors);
        }

        return directory;

        void WriteSheet(string name, int size, (byte R, byte G, byte B)[] colors)
        {
            // One row of each color, so every color is in the sheet.
            var rows = Enumerable.Range(0, size)
                .Select(row => new string((char)('1' + row % colors.Length), size))
                .ToArray();
            WriteSpritePngFile(directory, name, size, size,
                [(0, 0, 0, 0), .. colors.Select(color => (color.R, color.G, color.B, (byte)0xFF))], rows);
        }
    }

    // Draws the four full sheets in a 2x2 grid from (16, 8), 40 pixels apart, and each 8x8 sheet (bolt.png as BoltArt)
    // in the row below them, from (16, 88).
    private static string FourFullSheetsAnd(params string[] smallSheets)
    {
        var declarations = string.Concat(smallSheets.Select(name =>
            $"SpriteAsset {name} = Sprite.Asset(\"{name[..^3].ToLowerInvariant()}.png\", 8, 8);\n"));
        var draws = string.Concat(smallSheets.Select((name, index) => $"Sprite.Draw({name}, {16 + index * 40}, 88, 0);\n"));
        return $$"""
            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
            SpriteAsset SlimeArt = Sprite.Asset("slime.png", 16, 16);
            SpriteAsset BatArt = Sprite.Asset("bat.png", 16, 16);
            SpriteAsset TurretArt = Sprite.Asset("turret.png", 16, 16);
            {{declarations}}
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 16, 8, 0);
                    Sprite.Draw(SlimeArt, 56, 8, 0);
                    Sprite.Draw(BatArt, 16, 48, 0);
                    Sprite.Draw(TurretArt, 56, 48, 0);
                    {{draws}}
                }
            }
            """;
    }

    [Fact]
    public void Seven_color_sprite_reports_the_two_palette_limit_in_manual_mode()
    {
        var directory = WriteSpritePng("many.nes.png", 8, 8,
            [
                (0, 0, 0, 0), (0xFC, 0xBC, 0xB0, 0xFF), (0xD8, 0x28, 0, 0xFF),
                (0, 0, 0, 0xFF), (0, 0x73, 0xEF, 0xFF), (0, 0xAB, 0, 0xFF),
                (0xBF, 0, 0xBF, 0xFF), (0xF3, 0xBF, 0x3F, 0xFF),
            ],
            Rows(8, 8, "12345671"));
        const string source = """
            SpriteAsset Many = Sprite.Asset("many.png", 8, 8);
            void Main() {
                Video.Init();
                while (true) { Video.WaitVBlank(); Sprite.Draw(Many, 24, 32, 0); }
            }
            """;
        var error = DiagnosticAssert.ThrowsInFile(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
            DiagnosticCodes.ResourceLimitExceeded,
            Path.Combine(directory, "many.nes.png"));

        Assert.Contains("many.nes.png", error.Diagnostics[0].Message);
        Assert.Contains("six colors across two physical object palette slots", error.Diagnostics[0].Message);
    }





}
