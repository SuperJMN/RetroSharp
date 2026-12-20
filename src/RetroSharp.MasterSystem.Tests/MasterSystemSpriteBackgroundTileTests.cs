namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core.Imaging;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

// NES programs draw sprite asset tiles as background from tile 6, counting each
// asset's frames cell by cell (ADR 0012). On the Master System those tiles are copied to the
// background patterns in the same numbering, and the cells showing them take the sprite palette.
public sealed class MasterSystemSpriteBackgroundTileTests
{
    private const ushort NameTable = 0x3800;
    private const int FirstSpriteTile = 6;
    private const int SpritePaletteBit = 0x08;

    /// <summary>
    /// Tilemap.Fill and Tilemap.Set with a tile number known only at run time draw sprite art: every
    /// cell shows the sprite tile it names, in the sprite palette.
    /// </summary>
    [Fact]
    public void Filled_and_runtime_set_cells_show_the_sprite_art()
    {
        var machine = new MasterSystemTestMachine(Compile(
            """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

            void Main()
            {
                Video.Init();
                Tilemap.Fill(0, 0, 1, 8, 6);
                for (u8 tile = 0; tile < 8; tile++)
                {
                    Tilemap.Set(2 + tile, 3, 6 + tile);
                }

                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, 40, 0);
                }
            }
            """,
            TestRepository.Path("samples/sprite-draw")).Rom);
        machine.RunFrames(20);

        AssertSpriteCells(machine, BackgroundTiles([("samples/sprite-draw/assets/sprites/hero.png", 16, 16)]), minimumCells: 16);
    }

    /// <summary>
    /// NES numbers every cell of a frame, an empty one too: the 8x8 block after a 16x16 frame whose
    /// only opaque cell is its first is tile 10, and tiles 7-9 are empty.
    /// </summary>
    [Fact]
    public void Empty_cells_keep_their_numbers()
    {
        var directory = MasterSystemSpriteAssetTests.WritePng("hole.png", 16, 16, (x, y) => x < 8 && y < 8 ? ((byte)255, (byte)0, (byte)0) : null);
        File.Copy(Path.Combine(MasterSystemSpriteAssetTests.WritePng("solid.png", 8, 8, (_, _) => ((byte)0, (byte)255, (byte)0)), "solid.png"), Path.Combine(directory, "solid.png"));
        var machine = new MasterSystemTestMachine(Compile(
            """
            import RetroSharp.Portable2D;

            SpriteAsset Hole = Sprite.Asset("hole.png", 16, 16, 1);
            SpriteAsset Solid = Sprite.Asset("solid.png", 8, 8, 1);

            void Main()
            {
                Video.Init();
                Tilemap.Set(2, 2, 10);
                Tilemap.Set(3, 2, 7);
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hole, 40, 40, 0);
                    Sprite.Draw(Solid, 80, 40, 0);
                }
            }
            """,
            directory).Rom);
        machine.RunFrames(20);

        Assert.Equal(Enumerable.Repeat(0xFF, 8), Mask(machine.Vram(10 * 32, 32)));
        Assert.All(new[] { 7, 8, 9 }, tile => Assert.Equal(Enumerable.Repeat(0, 8), Mask(machine.Vram(tile * 32, 32))));
        Assert.Equal(Enumerable.Repeat(0xFF, 8), Mask(machine.Vram(6 * 32, 32)));
        Assert.Equal([10, SpritePaletteBit], machine.Vram(NameTable + (((2 * 32) + 2) * 2), 2));
    }

    /// <summary>
    /// A program whose runtime writes only show built-in tiles leaves the sprite art out of the
    /// background patterns: it costs nothing.
    /// </summary>
    [Fact]
    public void Runtime_writes_of_built_in_tiles_leave_the_sprite_art_out()
    {
        var compiled = Compile(
            """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

            void Main()
            {
                Video.Init();
                u8 x = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Tilemap.Set(x, 3, 1);
                    x += 1;
                    Sprite.Draw(Hero, 40, 40, 0);
                }
            }
            """,
            TestRepository.Path("samples/sprite-draw"));
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(20);

        Assert.All(Enumerable.Range(6, 8), tile => Assert.Equal(Enumerable.Repeat(0, 8), Mask(machine.Vram(tile * 32, 32))));
        Assert.Equal([1, 0], machine.Vram(NameTable + (((3 * 32) + 2) * 2), 2));
    }

    /// <summary>
    /// A source-authored Scene.Map whose Scene.Column places tiles from 6 shows the sprite art in the
    /// background pattern table (ADR 0012), even when the sprite asset is not drawn as a hardware sprite.
    /// </summary>
    [Fact]
    public void Scene_map_columns_show_sprite_tiles_in_background_from_tile_six()
    {
        var machine = new MasterSystemTestMachine(Compile(
            """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);

            void Main()
            {
                Video.Init();
                Scene.Column(0, 6, 7, 8, 9);
                Scene.Map(1, 0, 4);
                while (true)
                {
                    Camera.SetPosition(0, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """,
            TestRepository.Path("samples/sprite-draw")).Rom);
        machine.RunFrames(20);

        AssertSpriteCells(machine, BackgroundTiles([("samples/sprite-draw/assets/sprites/hero.png", 16, 16)]), minimumCells: 4);
    }

    /// <summary>
    /// The background pattern table holds 250 sprite tiles from tile 6: a program whose sprite assets
    /// have that many shows them all, the last as tile 255, with no warning.
    /// </summary>
    [Fact]
    public void Sprite_tiles_that_fill_the_background_patterns_all_show()
    {
        var compiled = CompileSheet(tiles: 250);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(20);

        Assert.DoesNotContain(compiled.Warnings, warning => warning.Message.Contains("does not show sprite asset tiles as background"));
        Assert.Equal(Enumerable.Repeat(0xFF, 8), Mask(machine.Vram(255 * 32, 32)));
    }

    /// <summary>
    /// Sprite assets with one tile more than the background pattern table holds leave the sprite art out
    /// of the background patterns, and the compiler says so.
    /// </summary>
    [Fact]
    public void Sprite_tiles_past_the_background_patterns_leave_the_art_out_and_warn()
    {
        var compiled = CompileSheet(tiles: 251);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(20);

        Assert.Contains(compiled.Warnings, warning => warning.Message.Contains("does not show sprite asset tiles as background: its sprite assets have 251 tiles"));
        Assert.Equal(Enumerable.Repeat(0, 8), Mask(machine.Vram(FirstSpriteTile * 32, 32)));
    }

    // A row of solid 8x8 frames, drawn as a sprite, with run-time writes of tiles from 6.
    private static MasterSystemCompileResult CompileSheet(int tiles) =>
        Compile(
            """
            import RetroSharp.Portable2D;

            SpriteAsset Sheet = Sprite.Asset("sheet.png", 8, 8);

            void Main()
            {
                Video.Init();
                for (u8 tile = 0; tile < 2; tile++)
                {
                    Tilemap.Set(2 + tile, 3, 6 + tile);
                }

                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Sheet, 40, 40, 0);
                }
            }
            """,
            MasterSystemSpriteAssetTests.WritePng("sheet.png", tiles * 8, 8, (_, _) => ((byte)255, (byte)0, (byte)0)));

    private static MasterSystemCompileResult Compile(string source, string directory) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: RetroSharp.TestSupport.Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

    // Every cell showing a tile from 6 takes the sprite palette and shows the opaque pixels of
    // the sprite tile it names.
    private static void AssertSpriteCells(MasterSystemTestMachine machine, IReadOnlyList<int[]> expected, int minimumCells)
    {
        var cells = 0;
        for (var cell = 0; cell < 32 * 24; cell++)
        {
            var entry = machine.Vram(NameTable + (cell * 2), 2);
            if (entry[0] < FirstSpriteTile)
            {
                continue;
            }

            cells++;
            var index = entry[0] - FirstSpriteTile;
            Assert.True(index < expected.Count, $"cell {cell % 32},{cell / 32} shows tile {entry[0]}, past the sprite tiles");
            Assert.True((entry[1] & SpritePaletteBit) != 0, $"cell {cell % 32},{cell / 32} shows a sprite tile without the sprite palette");
            Assert.Equal(expected[index], Mask(machine.Vram(entry[0] * 32, 32)));
        }

        Assert.True(cells >= minimumCells, $"only {cells} cells show sprite tiles");
    }

    // The opaque pixels of a 4bpp tile, a byte per row.
    private static int[] Mask(byte[] pattern) =>
        Enumerable.Range(0, 8).Select(row => pattern[row * 4] | pattern[(row * 4) + 1] | pattern[(row * 4) + 2] | pattern[(row * 4) + 3]).ToArray();

    // The sprite assets' tiles in NES's background numbering: asset by asset, frame by frame, every
    // 8x8 cell of the frame row by row, as opaque pixel masks.
    private static List<int[]> BackgroundTiles(IReadOnlyList<(string Path, int Width, int Height)> assets)
    {
        var tiles = new List<int[]>();
        foreach (var (path, width, height) in assets)
        {
            var image = PngImage.Read(TestRepository.Path(path));
            var frames = new List<(int Left, int Top)>();
            for (var top = 0; top < image.Height; top += height)
            {
                for (var left = 0; left < image.Width; left += width)
                {
                    frames.Add((left, top));
                }
            }

            int[] Cell((int Left, int Top) frame, int x, int y) =>
                Enumerable.Range(0, 8).Select(row => Enumerable.Range(0, 8).Sum(column =>
                    x + column < width && y + row < height && image.RgbaPixels[image.PixelOffset(frame.Left + x + column, frame.Top + y + row) + 3] >= 128
                        ? 0x80 >> column
                        : 0)).ToArray();

            var cells = new List<(int X, int Y)>();
            for (var y = 0; y < height; y += 8)
            {
                for (var x = 0; x < width; x += 8)
                {
                    cells.Add((x, y));
                }
            }

            tiles.AddRange(frames.SelectMany(frame => cells.Select(cell => Cell(frame, cell.X, cell.Y))));
        }

        return tiles;
    }
}
