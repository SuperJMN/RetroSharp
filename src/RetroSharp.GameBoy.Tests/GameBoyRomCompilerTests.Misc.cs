namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Parser;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Static_tilemap_setup_materializes_set_and_fill_into_background_vram_safely()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main() {
                                  Video.Init();
                                  Tilemap.Set(3, 2, 5);
                                  Tilemap.Fill(4, 2, 2, 1, 6);
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);
        var cpu = new GameBoyTestCpu(rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunFrames(3);

        Assert.Equal(0, cpu.ResetCount);
        Assert.Equal(5, cpu.Vram(0x9843));
        Assert.Equal(6, cpu.Vram(0x9844));
        Assert.Equal(6, cpu.Vram(0x9845));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Fact]
    public void Runtime_tilemap_set_updates_the_requested_background_cell_during_vblank()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main() {
                                  Video.Init();
                                  u8 x = 3;
                                  u8 y = 2;
                                  u8 tile = 5;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Tilemap.Set(x, y, tile);
                                  }
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source);
        var cpu = new GameBoyTestCpu(rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunFrames(3);

        Assert.Equal(5, cpu.Vram(0x9843));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A program without a world draws sprite art as background by the numbers NES and the Master
    // System give it (ADR 0012): Tilemap.Fill and a Tilemap.Set with a tile known only at run time
    // show, from tile 6, the patterns the sprite draws.
    [Fact]
    public void Filled_and_runtime_set_cells_show_the_sprite_art()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.aseprite");

                              void Main() {
                                  Video.Init();
                                  Tilemap.Fill(0, 0, 1, 8, 6);
                                  for (u8 tile = 0; tile < 8; tile++) {
                                      Tilemap.Set(2 + tile, 3, 6 + tile);
                                  }

                                  while (true) {
                                      Video.WaitVBlank();
                                      Sprite.Draw(Hero, 40, 40, 0);
                                  }
                              }
                              """;
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source, TestRepository.Path("samples/sprite-draw")))
        {
            CycleAccurateLy = true,
        };
        cpu.RunFrames(20);

        var lcdc = cpu.IoRegister(0xFF40);
        var map = (lcdc & 0x08) != 0 ? 0x9C00 : 0x9800;
        var cells = Enumerable.Range(0, 8).Select(row => (X: 0, Y: row, Tile: 6))
            .Concat(Enumerable.Range(0, 8).Select(index => (X: 2 + index, Y: 3, Tile: 6 + index)));
        Assert.All(cells, cell =>
        {
            var tile = cpu.Vram((ushort)(map + (cell.Y * 32) + cell.X));
            Assert.Equal(cell.Tile, tile);
            Assert.Equal(TilePattern(cpu, 0x8000 + (tile * 16)), TilePattern(cpu, (lcdc & 0x10) != 0 ? 0x8000 + (tile * 16) : 0x9000 + ((sbyte)tile * 16)));
        });
        Assert.Contains(Enumerable.Range(6, 8), tile => TilePattern(cpu, 0x8000 + (tile * 16)).Any(value => value != 0));
    }

    // Each frame keeps a tile for every cell, cut from its first row, where the program numbers them: the second frame,
    // the first one a pixel lower, shares none, and neither does the last, the first one again (#348); the third keeps its
    // blank ones, and a box says nothing of them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sprite_art_shown_as_background_keeps_a_tile_for_each_cell_of_each_frame(bool boxed)
    {
        string[] still = [.. Enumerable.Range(1, 15).Select(row => $"1{row:B7}"), "00000000"];
        string[] moved = ["00000000", .. still[..15]];
        string[] blank = [.. Enumerable.Repeat("00000000", 16)];
        var directory = WriteSprite("hero.aseprite", [still, moved, blank, still], boxed ? (0, 8, 8, 8) : null);
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                       void Main() {
                           Video.Init();
                           Tilemap.Set(2, 3, 11);
                           while (true) {
                               Video.WaitVBlank();
                               Sprite.Draw(Hero, 40, 40, 1);
                           }
                       }
                       """;
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source, directory));
        cpu.RunFrames(20);

        var shown = Enumerable.Range(6, 8).SelectMany(tile =>
        {
            var pattern = TilePattern(cpu, 0x8000 + (tile * 16));
            return Enumerable.Range(0, 8).Select(row => $"{pattern[row * 2] | pattern[(row * 2) + 1]:B8}");
        });
        Assert.Equal([.. still, .. moved, .. blank, .. still], shown);
    }

    private static byte[] TilePattern(GameBoyTestCpu cpu, int address) =>
        Enumerable.Range(0, 16).Select(offset => cpu.Vram((ushort)(address + offset))).ToArray();
}
