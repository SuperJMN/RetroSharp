namespace RetroSharp.NES.Tests;

using System.Security.Cryptography;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The packed camera's nametable ring against attribute blocks (ADR 0015, #1541). The ring maps world column
/// <c>c</c> to ring column <c>c mod 64</c>, and a column's commit writes the whole attribute byte of its 4-column
/// block, so it repaints the palette of the three ring columns beside it, which can hold the world block 64 columns
/// away. A camera that turns and walks back must not take those columns for written and show them with the other
/// block's palette. Over the worlds drawn with 16x16 and with 8x8 tiles the camera keeps a lead of columns written
/// ahead of it (migration step 6), so it turns with columns written that it has not shown yet.
/// </summary>
public sealed class NesColumnWindowAttributeTests(ITestOutputHelper output)
{
    private const int WorldRows = 30;
    private const int ScreenColumns = NesNameTableRing.ScreenColumns;
    private const int RingColumns = NesNameTableRing.RingColumns;

    private static string Source(int worldColumns) => $$"""
        void Main() {
            u16 targetX = 0;
            Video.Init();
            Scene.Load("collectibles.tmj");
            Camera.Init({{worldColumns}}, 0, 30);
            while (true) {
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // The camera runs right far enough to commit columns past the first 64, turns, and walks back a
    // screen, four times, so that it turns with its front column at each place in a 4-column block.
    private static readonly int[] Legs = [320, 64, 328, 72, 336, 80, 344, 88];
    private const int PixelsPerFrame = 2;

    // Both worlds take the one-call prepare and the lead (ADR 0015, migration step 6), the one drawn with 8x8 tiles
    // over metatiles of one cell.
    public static TheoryData<int> TileSizes => new([8, 16]);

    [Theory]
    [MemberData(nameof(TileSizes))]
    public void Turning_back_a_screen_after_filling_the_window_shows_every_column_with_its_own_palette(int tileSize)
    {
        var worldColumns = tileSize == 16 ? 320 : 160;
        var directory = tileSize == 16 ? BlockWorld16() : BlockWorld8();
        var source = Source(worldColumns);
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram;
        var pack = program.LibraryMap()
                   ?? throw new InvalidOperationException("The scene no longer compiles to a WorldPack, so the camera cannot stream packed columns.");
        var world = pack.LoweredWorld;
        Assert.True(
            world.Width == worldColumns && world.Height == WorldRows && world.StreamY == 0 && world.WorldPaletteSlots.Length == worldColumns * WorldRows,
            $"The scene now lowers to {world.Width}x{world.Height} cells from row {world.StreamY}; the test reads its palettes as {worldColumns}x{WorldRows} from row 0.");
        Assert.True(
            Enumerable.Range(0, worldColumns - RingColumns).All(column =>
                Enumerable.Range(0, WorldRows).All(row => NesNameTableRing.WorldSlot(world, column, row) != NesNameTableRing.WorldSlot(world, column + RingColumns, row))),
            "The scene's palettes no longer differ between every column and the one 64 columns to its right, which shares its ring column.");

        // A world this small and without animation fits mapper 0 unpacked; the build takes its WorldPack, as a
        // larger or animated world's does, so that the packed camera streams it.
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: pack.SerializedBytes);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.PrepareWholeColumnLabel)
            && build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"),
            $"The scene drawn with {tileSize}x{tileSize} tiles no longer takes the one-call prepare and the lead; the test does not exercise them.");
        var targetX = build.Report.UserVariables.Single(variable => variable.Name.EndsWith("targetX", StringComparison.Ordinal)).Address;
        var cpu = new NesTestCpu(build.Rom);

        var wrongOnScreen = new List<string>();
        var leadsAtTurns = new List<int>();
        var frame = 0;
        var x = 0;

        // Every column the picture shows whole shows the world's tiles and palette.
        void CheckFrame()
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            frame++;
            if ((cpu.PpuMask & 0x08) == 0)
            {
                return;
            }

            x = NesNameTableRing.VisibleCameraX(cpu, x);
            var first = (x + 7) / 8;
            for (var column = first; column < x / 8 + ScreenColumns; column++)
            {
                if (NesNameTableRing.Difference(cpu, world, column) is { } wrong)
                {
                    wrongOnScreen.Add($"frame {frame} (camera x {x}): scene column {column} (screen column {column - x / 8}) {wrong}");
                }
            }
        }

        // The program sets its target before the camera loop starts; the legs change it from then on.
        for (var frames = 0; frames < 60 && (cpu.PpuMask & 0x08) == 0; frames++)
        {
            CheckFrame();
        }

        // The target moves at the packed camera's sustained speed, as a walking player's would.
        var target = 0;
        foreach (var (destination, leg) in Legs.Select((destination, leg) => (destination, leg)))
        {
            for (var frames = 0; frames < 1000 && x != destination; frames++)
            {
                target += Math.Clamp(destination - target, -PixelsPerFrame, PixelsPerFrame);
                cpu.SetRam(targetX, (byte)(target & 0xFF));
                cpu.SetRam((ushort)(targetX + 1), (byte)(target >> 8));
                CheckFrame();
            }

            Assert.True(x == destination, $"The picture no longer reaches x {destination} (it stopped at x {x}).");
            if (leg % 2 == 0)
            {
                // Where it turns back, the nametables hold the world's columns written ahead of the screen.
                leadsAtTurns.Add(Enumerable.Range(x / 8 + ScreenColumns, RingColumns - ScreenColumns)
                    .TakeWhile(column => NesNameTableRing.Difference(cpu, world, column) is null)
                    .Count());
            }
        }

        output.WriteLine($"{frame} frames; columns written ahead of the screen where the camera turned back: {string.Join(", ", leadsAtTurns)}; {wrongOnScreen.Count} wrong columns on screen.");
        Assert.True(
            leadsAtTurns.All(lead => lead >= Portable2DNesCamera.LeadColumns),
            $"Where the camera turned back the nametables held only {string.Join(", ", leadsAtTurns)} world columns ahead of the screen, short of a lead of {Portable2DNesCamera.LeadColumns}; the test no longer turns with a lead.");
        Assert.True(
            wrongOnScreen.Count == 0,
            $"Columns on screen show another scene column's tiles or palette:{Environment.NewLine}{string.Join(Environment.NewLine, wrongOnScreen.Take(12))}");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    // A world of 320x30 cells drawn with 16x16 tiles, each 2x2 group of cells one tile of the three, each drawn with
    // its own three colours, so with its own background palette: group (m, r) takes tile (m + 2 * (m / 32) + r) mod
    // 3, so the two groups of a 4-column block differ, and every column's palette differs from that of the column 64
    // to its right, which shares its ring column. Its 20 chunk columns take the fast lookup that the one-call column
    // prepare, and with it the camera's lead, reads with.
    private static string BlockWorld16()
    {
        byte[][] colours =
        [
            [0x00, 0x00, 0x00],
            [0x27, 0x1B, 0x8F], [0x00, 0x73, 0xEF], [0x3F, 0xBF, 0xFF],
            [0xA7, 0x00, 0x00], [0xD8, 0x28, 0x00], [0xFC, 0x74, 0x60],
            [0x00, 0x47, 0x00], [0x00, 0x97, 0x00], [0x83, 0xD3, 0x13],
        ];
        const int size = 16;
        const int tiles = 3;
        var rgba = new byte[tiles * size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < tiles * size; x++)
            {
                // Tile k takes colours 3k + 1 to 3k + 3 and black in diagonal stripes shifted by k.
                var tile = x / size;
                var index = ((x % size) + y + tile) % 4;
                var colour = index == 0 ? colours[0] : colours[(tile * 3) + index];
                colour.CopyTo(rgba, ((y * tiles * size) + x) * 4);
                rgba[(((y * tiles * size) + x) * 4) + 3] = 255;
            }
        }

        var art = Art(TestPng.EncodeRgba(tiles * size, size, rgba));

        const int groups = 160;
        var data = Enumerable.Range(0, groups * (WorldRows / 2))
            .Select(cell =>
            {
                var group = cell % groups;
                return 1 + ((group + (2 * (group / 32)) + (cell / groups)) % tiles);
            })
            .ToArray();
        return CollectiblePrograms.Worlds(art, size, groups, WorldRows / 2, (CollectiblePrograms.MapFileName, data, []));
    }

    // A world of 160x30 cells whose 2x2 groups take one of four tiles, each drawn with its own three colours, so with
    // its own background palette: group (m, r) takes tile (m + m / 32 + r) mod 4, so the two groups of a 4-column block
    // differ, and every column's palette differs from that of the column 64 to its right, which shares its ring column.
    private static string BlockWorld8()
    {
        const int worldColumns = 160;
        byte[][] colours =
        [
            [0x00, 0x00, 0x00],
            [0x27, 0x1B, 0x8F], [0x00, 0x73, 0xEF], [0x3F, 0xBF, 0xFF],
            [0xA7, 0x00, 0x00], [0xD8, 0x28, 0x00], [0xFC, 0x74, 0x60],
            [0x00, 0x47, 0x00], [0x00, 0x97, 0x00], [0x83, 0xD3, 0x13],
            [0x8F, 0x00, 0x77], [0xBF, 0x00, 0xBF], [0xF7, 0x7B, 0xFF],
        ];
        const int tiles = 7;
        var rgba = new byte[tiles * 8 * 8 * 4];
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < tiles * 8; x++)
            {
                // Tile k < 4 takes colours 3k + 1 to 3k + 3 and black in diagonal stripes shifted by k; the
                // three tiles the map never uses repeat tile 0.
                var tile = x / 8 < 4 ? x / 8 : 0;
                var index = ((x % 8) + y + tile) % 4;
                var colour = index == 0 ? colours[0] : colours[(tile * 3) + index];
                colour.CopyTo(rgba, ((y * tiles * 8) + x) * 4);
                rgba[(((y * tiles * 8) + x) * 4) + 3] = 255;
            }
        }

        var data = Enumerable.Range(0, worldColumns * WorldRows)
            .Select(cell =>
            {
                var group = (cell % worldColumns) / 2;
                return 1 + ((group + (group / 32) + ((cell / worldColumns) / 2)) % 4);
            })
            .ToArray();
        return CollectiblePrograms.Worlds(Art(TestPng.EncodeRgba(tiles * 8, 8, rgba)), 8, worldColumns, WorldRows, (CollectiblePrograms.MapFileName, data, []));
    }

    // The art of a world, written once under its content's hash.
    private static string Art(byte[] png)
    {
        var art = Path.Combine(TestTemp.Directory("attribute-blocks"), $"{Convert.ToHexString(SHA256.HashData(png))[..16]}.png");
        if (!File.Exists(art))
        {
            var written = $"{art}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(written, png);
            File.Move(written, art, overwrite: true);
        }

        return art;
    }
}
