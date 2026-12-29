namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D.NES;
using static RetroSharp.NES.Tests.NesTestAssets;
using Xunit;

public partial class NesRomCompilerTests
{
    [Fact]
    public void Static_tilemap_setup_materializes_set_and_fill_into_nametable_vram_safely()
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

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var cpu = new NesTestCpu(rom);

        cpu.RunFrames(4);

        Assert.Equal(1, cpu.ResetCount);
        Assert.Equal(5, cpu.PpuVram(0x2043));
        Assert.Equal(6, cpu.PpuVram(0x2044));
        Assert.Equal(6, cpu.PpuVram(0x2045));
        Assert.All(
            cpu.PpuWrites.Where(write => write.Register == 0x2007 && write.RenderingEnabled),
            write => Assert.Equal("vblank", cpu.PpuTiming(write.Cycle, write.RenderingEnabled).Phase));
    }

    // The frame boundary's write of the queued cell moves the PPU address, which shares its latch with the scroll:
    // without a camera the drain puts the scroll back at zero, in the same vertical blank, after each write (#1806).
    // The test CPU keeps the scroll apart from the address, so the test reads the order of the writes.
    [Fact]
    public void Runtime_tilemap_set_without_a_camera_leaves_the_scroll_at_zero_after_its_vblank_write()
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

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source);
        var cpu = new NesTestCpu(rom);

        cpu.RunFrames(6);

        Assert.Equal(5, cpu.PpuVram(0x2043));
        var writes = cpu.PpuWrites.Where(write => write.RenderingEnabled && write.Register is 0x2005 or 0x2007).ToArray();
        var cellWrites = Enumerable.Range(0, writes.Length).Where(index => writes[index].Register == 0x2007).ToArray();
        Assert.NotEmpty(cellWrites);
        Assert.All(cellWrites, index =>
        {
            var following = writes.Skip(index + 1).Take(2).ToArray();
            Assert.Equal([(0x2005, 0), (0x2005, 0)], following.Select(write => ((int)write.Register, (int)write.Value)));
            Assert.All(
                following.Prepend(writes[index]),
                write => Assert.Equal("vblank", cpu.PpuTiming(write.Cycle, write.RenderingEnabled).Phase));
        });
    }

    // A program without a world draws sprite art as background from tile 6 (ADR 0012): Tilemap.Fill
    // and a Tilemap.Set with a tile known only at run time show, from the background pattern table,
    // the patterns the sprite draws from its own.
    [Fact]
    public void Filled_and_runtime_set_cells_show_the_sprite_art()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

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
        var directory = TestRepository.Directory("samples/sprite-draw");
        var (program, _) = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory, null, null, null);
        var placedTiles = Portable2DNesSpritePatterns.Of(program.ObjectPatterns).TilePlan.Assets[0].Tiles;
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        cpu.RunFrames(20);

        var backgroundTable = (cpu.PpuControl & 0x10) != 0 ? 0x1000 : 0;
        var spriteTable = (cpu.PpuControl & 0x08) != 0 ? 0x1000 : 0;
        var cells = Enumerable.Range(0, 8).Select(row => (X: 0, Y: row, Tile: 6))
            .Concat(Enumerable.Range(0, 8).Select(index => (X: 2 + index, Y: 3, Tile: 6 + index)));
        Assert.All(cells, cell =>
        {
            var tile = cpu.PpuVram((ushort)(0x2000 + (cell.Y * 32) + cell.X));
            Assert.Equal(cell.Tile, tile);
            var placed = placedTiles[tile - 6];
            var expectedPattern = NesSpriteAssetCompiler.FlipTile(
                TilePattern(cpu, spriteTable + (placed.TileIndex * 16)),
                placed.Flip);
            Assert.Equal(expectedPattern, TilePattern(cpu, backgroundTable + (tile * 16)));
        });
        Assert.Contains(Enumerable.Range(6, 8), tile => TilePattern(cpu, backgroundTable + (tile * 16)).Any(value => value != 0));
    }

    // Each frame keeps a tile for every cell, cut from its first row, where the program numbers them: the second frame,
    // the first one a pixel lower, shares none, and neither does the third, the first one again (#348).
    [Theory]
    [InlineData("\"hero.png\", 8, 16")]
    [InlineData("\"hero.png\", 8, 16, 1, 8, 16, 0, 0")]
    public void Sprite_art_shown_as_background_keeps_a_tile_for_each_cell_of_each_frame(string asset)
    {
        string[] still = [.. Enumerable.Range(1, 15).Select(row => $"1{row:B7}"), "00000000"];
        string[] moved = ["00000000", .. still[..15]];
        var directory = Directory.CreateTempSubdirectory("RetroSharp.NES.Tests-").FullName;
        TestPng.WriteFrames(Path.Combine(directory, "hero.png"), 8, 16, [(0, 0, 0, 0), (255, 255, 255, 255)], still, moved, still);
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Hero = Sprite.Asset({{asset}});
                       void Main() {
                           Video.Init();
                           Tilemap.Set(2, 3, 11);
                           while (true) {
                               Video.WaitVBlank();
                               Sprite.Draw(Hero, 40, 40, 1);
                           }
                       }
                       """;
        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        cpu.RunFrames(20);

        var shown = Enumerable.Range(6, 6).SelectMany(tile =>
        {
            var pattern = TilePattern(cpu, ((cpu.PpuControl & 0x10) != 0 ? 0x1000 : 0) + (tile * 16));
            return Enumerable.Range(0, 8).Select(row => $"{pattern[row] | pattern[row + 8]:B8}");
        });
        Assert.Equal([.. still, .. moved, .. still], shown);
    }

    private static byte[] TilePattern(NesTestCpu cpu, int address) =>
        Enumerable.Range(0, 16).Select(offset => cpu.PpuVram((ushort)(address + offset))).ToArray();
}
