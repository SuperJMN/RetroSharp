namespace RetroSharp.NES.Tests;

using System.Security.Cryptography;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The camera at the right end of a world whose width is not a multiple of the 4 columns of an
/// attribute block (#1563). A column's commit writes the whole attribute byte of its ring block, and
/// the column past the last one wraps to the world's first, so in such a world it shares a ring block
/// with the last visible columns: written from the first world block, it would repaint them with that
/// block's palette. The camera of a world kept whole in ROM (mapper 0) streams that column
/// (<c>Unpacked</c>); a packed camera, which keeps a lead (<c>WholeColumns</c>), walks only inside its
/// window, which ends at the world's last column, so that case checks that it stops cleanly at the right end
/// (ADR 0015, migration step 7). The camera of a world kept whole in ROM also walks a world wider than the 256
/// columns a byte counts, whose columns it reads through a word cursor (#1579), and, scrolling
/// vertically through four-screen nametables, a band taller than a nametable (#1585).
/// </summary>
public sealed class NesRightEndAttributeTests(ITestOutputHelper output)
{
    // 61 Tiled tiles of 16 pixels, so the last attribute block holds only the two columns 120 and 121,
    // in 8 chunk columns, a count the one-call prepare reads.
    private const int OddWidth = 122;

    // 129 Tiled tiles of 16 pixels: a world kept whole in ROM wider than 255 columns, whose last
    // attribute block holds only the two columns 256 and 257.
    private const int WideWidth = 258;

    // 515 Tiled tiles of 16 pixels in 4 rows: a world kept whole in ROM wider than 1023 columns, whose
    // attribute block index takes a high byte too.
    private const int LongWidth = 1030;
    private const int LongRows = 8;

    private const int WorldRows = 30;

    // A band two rows taller than a nametable.
    private const int TallRows = 32;
    private const int ScreenColumns = NesNameTableRing.ScreenColumns;

    private const string Loop = """
            while (true) {
                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    private static string LoadedSource(int columns, int rows) => $$"""
        void Main() {
            u16 targetX = 0;
            Video.Init();
            Scene.Load("collectibles.tmj");
            Camera.Init({{columns}}, 0, {{rows}});
        """ + Loop;

    /// <summary>How the program prepares the world's columns.</summary>
    public enum Prepare
    {
        /// <summary>In one call, over the world's raw pack placed in MMC3 banks.</summary>
        WholeColumns,

        /// <summary>No pack: the camera of a world kept whole in ROM copies each column from the map.</summary>
        Unpacked,
    }

    /// <summary>
    /// The camera walks to the right end at the packed camera's sustained speed and at its walk cap,
    /// stays there, and walks back to the left end.
    /// Every frame, every fully visible column must show its own tiles and palette. A walk moves a camera
    /// that keeps a lead (<c>WholeColumns</c>) up to 16 pixels, its walk cap, and the camera of a world kept
    /// whole in ROM up to 8, and a target that runs at 16 pixels a frame takes each to its cap (ADR 0015, migration
    /// step 8).
    /// </summary>
    [Theory]
    [InlineData(Prepare.WholeColumns, 2, OddWidth, WorldRows)]
    [InlineData(Prepare.WholeColumns, 8, OddWidth, WorldRows)]
    [InlineData(Prepare.WholeColumns, 16, OddWidth, WorldRows)]
    [InlineData(Prepare.Unpacked, 2, OddWidth, WorldRows)]
    [InlineData(Prepare.Unpacked, 2, WideWidth, WorldRows)]
    [InlineData(Prepare.Unpacked, 8, LongWidth, LongRows)]
    [InlineData(Prepare.Unpacked, 16, OddWidth, WorldRows)]
    public void The_last_columns_keep_their_palette_at_the_right_end_of_an_odd_width_world(Prepare prepare, int pixelsPerFrame, int columns, int rows)
    {
        var rightEnd = (columns - ScreenColumns) * 8;
        var directory = OddWidthWorld(columns, rows);
        var source = LoadedSource(columns, rows);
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
            world.Width == columns && world.Height == rows && world.StreamY == 0 && world.WorldPaletteSlots.Length == columns * rows,
            $"The scene now lowers to {world.Width}x{world.Height} cells from row {world.StreamY}; the test reads its palettes as {columns}x{rows} from row 0.");
        Assert.True(
            columns % NesPackedCameraRuntime.AttributeBlockColumns != 0
            && Enumerable.Range(0, rows).All(row =>
                NesNameTableRing.WorldSlot(world, columns - 1, row) != NesNameTableRing.WorldSlot(world, 0, row)),
            "The scene's last attribute block is no longer partial, or its palettes no longer differ from the first block's, " +
            "so a wrapped column would not change what the last columns show.");
        Assert.True(
            new NesCameraConfig(columns, rows, 0, rows, UseFourScreenNametables: false).Plan.WideColumnCursor == columns > 255,
            "The camera no longer reads a scene wider than 255 columns through a word column cursor, or reads a narrower one through it.");

        // A loaded world this small and without animation fits mapper 0 unpacked, as the last case keeps
        // it; the other cases take its WorldPack, as a larger world's is, so that the packed camera streams
        // it, placed in MMC3 banks.
        var build = prepare switch
        {
            Prepare.WholeColumns => ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                packedWorldOverride: pack.SerializedBytes),
            _ => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]),
        };
        var packed = prepare != Prepare.Unpacked;
        Assert.True(
            build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel) == packed,
            packed
                ? "The program no longer streams its columns through the packed camera."
                : "The scene is no longer kept whole in ROM: the program streams it through the packed camera.");
        Assert.True(
            build.Report.CodeSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.PrepareWholeColumnLabel) == packed,
            "The program no longer prepares whole columns; the case no longer exercises that path.");
        var cpu = new NesTestCpu(build.Rom);
        var walk = new CameraWalk(cpu, world, build.Report, NesPackedCameraRuntime.NameTableRows);
        walk.Start();

        // The target runs to the right end and comes back.
        foreach (var destination in new[] { rightEnd, 0 })
        {
            walk.To(destination, 0, pixelsPerFrame);
        }

        output.WriteLine($"{walk.Frame} frames, {walk.FramesAtRightEnd} of them at the right end; {walk.Wrong.Count} wrong columns on screen; the picture moved up to {walk.LargestStep} pixels a frame.");
        var deepest = walk.DeepestVBlankWrite();
        output.WriteLine($"The last PPU write of a vertical blank came at most {deepest} CPU cycles after it started.");
        Assert.True(walk.FramesAtRightEnd >= 30, $"The camera showed the right end on only {walk.FramesAtRightEnd} frames, so the test no longer checks it.");
        walk.AssertShowsTheWorldSafely();
        var cap = packed ? 16 : 8;
        Assert.True(
            walk.LargestStep <= cap && (pixelsPerFrame < cap || walk.LargestStep == cap),
            $"The picture moved up to {walk.LargestStep} pixels a frame behind a target at {pixelsPerFrame} pixels a frame, with a walk cap of {cap}.");
        if (!packed)
        {
            AssertThePriceBoundsTheFrame(program, new NesCameraConfig(columns, rows, 0, rows, UseFourScreenNametables: false), deepest);
        }
    }

    /// <summary>
    /// A packed repeating world whose width is not a multiple of 4 columns (122 and 258 > 255) merges split attribute
    /// block halves across both wrap seams (#1563, #4035): walking right past the seam into pass 1 and back left past
    /// column 0 into negative X keeps every visible column's tiles and palette exact on every frame.
    /// </summary>
    [Theory]
    [InlineData(OddWidth, WorldRows)]
    [InlineData(WideWidth, WorldRows)]
    public void A_packed_repeating_odd_width_world_keeps_every_palette_across_both_wrap_seams(int columns, int rows)
    {
        var directory = OddWidthWorld(columns, rows);
        var source = $$"""
            void Main() {
                i16 targetX = 0;
                Video.Init();
                Scene.Load("collectibles.tmj");
                Scene.RepeatHorizontally();
                Camera.Init({{columns}}, 0, {{rows}});
                while (true) {
                    Camera.SetPosition(targetX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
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
            columns % NesPackedCameraRuntime.AttributeBlockColumns != 0
            && Enumerable.Range(0, rows).All(row =>
                NesNameTableRing.WorldSlot(world, columns - 1, row) != NesNameTableRing.WorldSlot(world, 0, row)),
            "The scene's last attribute block is no longer partial or no longer differs from the first block's palette.");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: pack.SerializedBytes);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.PrepareWholeColumnLabel),
            "The program no longer prepares whole columns.");
        var cpu = new NesTestCpu(build.Rom);
        var walk = new CameraWalk(cpu, world, build.Report, NesPackedCameraRuntime.NameTableRows);
        walk.Start();

        // Walk right across the wrap seam into pass 1 (every attribute block shifted by 2 columns), then left across 0.
        walk.To((columns + 20) * 8, 0, pixelsPerFrame: 8);
        walk.To(-20 * 8, 0, pixelsPerFrame: 8);
        walk.AssertShowsTheWorldSafely();
    }

    /// <summary>
    /// A camera over a world kept whole in ROM that moves vertically takes four-screen nametables, 60 rows
    /// tall; a world of 31 or 32 rows keeps that camera, since a taller one takes the packed camera. Rows
    /// 30 and 31 belong to the nametables below the first two, whose attribute blocks start again at row 30
    /// (#1585): written where row 29's successor would be, they would land in the attribute bytes of the
    /// nametables above and repaint other columns. The camera walks the world to the right end and back,
    /// down to its bottom and up again; every frame, every row of every fully visible column must show its
    /// own tiles and palette.
    /// </summary>
    [Theory]
    [InlineData(OddWidth, TallRows)]
    [InlineData(WideWidth, TallRows)]
    public void A_band_taller_than_a_nametable_keeps_its_last_rows_in_the_nametables_below(int columns, int rows)
    {
        var rightEnd = (columns - ScreenColumns) * 8;
        var bottom = (rows - NesPackedCameraRuntime.NameTableRows) * 8;
        var directory = OddWidthWorld(columns, rows);
        var source = $$"""
            void Main() {
                u16 targetX = 0;
                u16 targetY = 0;
                Video.Init();
                Scene.Load("collectibles.tmj");
                Camera.Init({{columns}}, 0, {{rows}});
                while (true) {
                    Camera.SetPosition((i16)targetX, (i16)targetY);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).VideoProgram;
        var world = program.LibraryMap()?.LoweredWorld
            ?? throw new InvalidOperationException("The scene no longer compiles to a WorldPack, so the test cannot read its cells.");
        Assert.True(
            world.Width == columns && world.Height == rows && world.StreamY == 0,
            $"The scene now lowers to {world.Width}x{world.Height} cells from row {world.StreamY}; the test reads it as {columns}x{rows} from row 0.");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.False(
            build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel),
            "The scene is no longer kept whole in ROM: the program streams it through the packed camera.");
        Assert.True(
            (build.Rom[6] & 0x08) != 0,
            "The program no longer takes four-screen nametables, so rows 30 and 31 have no nametable to go to.");
        var config = new NesCameraConfig(columns, rows, 0, rows, UseFourScreenNametables: true);
        Assert.True(
            config.CanStreamColumns && !config.CanStreamRows && config.Plan.WideColumnCursor == columns > 255,
            "The camera no longer streams only columns over this scene, or reads them through another column cursor.");
        Assert.True(
            NesLibraryStaticSetup.RawColumnCommit(config, program) is { TileRuns: 2, AttributeRows: 9 },
            "The column commit no longer splits the band at row 30 into a second nametable run with its own attribute byte.");

        var cpu = new NesTestCpu(build.Rom);
        var walk = new CameraWalk(cpu, world, build.Report, NesPackedCameraRuntime.FourScreenRows);
        walk.Start();
        foreach (var (x, y) in new[] { (rightEnd / 2, bottom), (rightEnd, 0), (rightEnd, bottom), (0, bottom), (0, 0) })
        {
            walk.To(x, y, pixelsPerFrame: 2);
        }

        output.WriteLine($"{walk.Frame} frames, {walk.FramesAtBottom} of them at the bottom; {walk.Wrong.Count} wrong columns on screen.");
        var deepest = walk.DeepestVBlankWrite();
        output.WriteLine($"The last PPU write of a vertical blank came at most {deepest} CPU cycles after it started.");
        Assert.True(
            walk.FramesAtBottom >= 30 && walk.FramesAtRightEnd >= 30,
            $"The camera showed the bottom rows on {walk.FramesAtBottom} frames and the right end on {walk.FramesAtRightEnd}, so the test no longer shows rows 30 and 31 or the whole scene.");
        walk.AssertShowsTheWorldSafely();
        AssertThePriceBoundsTheFrame(program, config, deepest);
    }

    /// <summary>
    /// A program may move the camera before its Camera.Init runs, here one that never runs: the boot sets the camera
    /// up at its start, so the packed camera walks to the right end and back showing the world (#1859).
    /// </summary>
    [Fact]
    public void A_camera_that_moves_before_its_Camera_Init_runs_shows_the_world_safely()
    {
        var directory = OddWidthWorld(OddWidth, WorldRows);
        var source = $$"""
            void Main() {
                u16 targetX = 0;
                Video.Init();
                Scene.Load("collectibles.tmj");
                while (true) {
                    Camera.SetPosition((i16)targetX, 0);
                    if (targetX == 65535) { Camera.Init({{OddWidth}}, 0, {{WorldRows}}); }
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null).VideoProgram.LibraryMap()
            ?? throw new InvalidOperationException("The scene no longer compiles to a WorldPack, so the camera cannot stream packed columns.");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: pack.SerializedBytes);
        Assert.True(
            build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel),
            "The program no longer streams its columns through the packed camera, whose start the boot sets up.");
        var walk = new CameraWalk(new NesTestCpu(build.Rom), pack.LoweredWorld, build.Report, NesPackedCameraRuntime.NameTableRows);
        walk.Start();
        walk.To((OddWidth - ScreenColumns) * 8, 0, pixelsPerFrame: 8);
        walk.To(0, 0, pixelsPerFrame: 8);
        Assert.True(walk.FramesAtRightEnd >= 30, $"The camera showed the right end on only {walk.FramesAtRightEnd} frames, so the test no longer walks the scene.");
        walk.AssertShowsTheWorldSafely();
    }

    // The build prices the column commit of a world kept whole in ROM to refuse one that would not fit (#1579):
    // the price must bound what the frame spends.
    private void AssertThePriceBoundsTheFrame(NesVideoProgram program, NesCameraConfig config, long deepest)
    {
        var commit = NesLibraryStaticSetup.RawColumnCommit(config, program);
        Assert.True(commit.AttributeRows > 0, "The scene no longer streams column attributes, so the commit no longer writes them.");
        var plan = NesFramePlan.Create(
            "nes-mapper-0-current",
            hasFrameBoundary: true,
            retainedOamByteCount: 0,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: config.UseFourScreenNametables);
        output.WriteLine($"The build prices that frame at {plan.VideoSafeCycleCost(commit.Cycles)} CPU cycles, of {plan.VideoSafeCycleLimit}.");
        Assert.True(
            deepest <= plan.VideoSafeCycleCost(commit.Cycles),
            $"The frame reached {deepest} CPU cycles into the vertical blank, past the {plan.VideoSafeCycleCost(commit.Cycles)} the build prices it at.");
    }

    // Moves the program's camera target a few pixels a frame and checks every frame's picture: each fully visible
    // column must show its own tiles and palette in the band's rows the nametables hold.
    private sealed class CameraWalk(NesTestCpu cpu, NesTiledWorld world, NesRomBuildReport report, int nameTableRows)
    {
        private readonly ushort targetX = report.UserVariables.Single(variable => variable.Name.EndsWith("targetX", StringComparison.Ordinal)).Address;
        private readonly ushort? targetY = report.UserVariables.SingleOrDefault(variable => variable.Name.EndsWith("targetY", StringComparison.Ordinal))?.Address;
        private readonly int rightEnd = (world.Width - ScreenColumns) * 8;
        private readonly int bottom = (world.Height - NesPackedCameraRuntime.NameTableRows) * 8;
        private int x;
        private int y;
        private int shownX;
        private bool walking;

        public int Frame { get; private set; }

        public int FramesAtRightEnd { get; private set; }

        public int FramesAtBottom { get; private set; }

        public List<string> Wrong { get; } = [];

        // The most the picture moved in x from one frame to the next.
        public int LargestStep { get; private set; }

        // Runs until the picture shows and half a second more.
        public void Start()
        {
            for (var frames = 0; frames < 60 && (cpu.PpuMask & 0x08) == 0; frames++)
            {
                CheckFrame();
            }

            for (var frames = 0; frames < 30; frames++)
            {
                CheckFrame();
            }

            walking = true;
        }

        // Moves the target to (destinationX, destinationY), waits for the picture to settle there and stays half a second.
        public void To(int destinationX, int destinationY, int pixelsPerFrame)
        {
            var limit = (Math.Max(Math.Abs(destinationX - x), Math.Abs(destinationY - y)) / pixelsPerFrame) + 100;
            for (var frames = 0; frames < limit && !Settled(destinationX, destinationY); frames++)
            {
                x += Math.Clamp(destinationX - x, -pixelsPerFrame, pixelsPerFrame);
                y += Math.Clamp(destinationY - y, -pixelsPerFrame, pixelsPerFrame);
                Set(targetX, x);
                if (targetY is { } address)
                {
                    Set(address, y);
                }

                CheckFrame();
            }

            Assert.True(
                Settled(destinationX, destinationY),
                $"The picture no longer reaches ({destinationX}, {destinationY}) (it stopped at x {shownX}, scroll y {cpu.ScrollY}).");
            for (var frames = 0; frames < 30; frames++)
            {
                CheckFrame();
            }
        }

        public long DeepestVBlankWrite() =>
            cpu.PpuWrites.Where(write => write.RenderingEnabled).Max(write => NesVideoSafeObserver.VBlankCyclesElapsed(cpu, write.Cycle));

        public void AssertShowsTheWorldSafely()
        {
            Assert.True(
                Wrong.Count == 0,
                $"Fully visible columns show another column's tiles or palette:{Environment.NewLine}{string.Join(Environment.NewLine, Wrong.Take(12))}");
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
        }

        private void Set(ushort address, int value)
        {
            cpu.SetRam(address, (byte)(value & 0xFF));
            cpu.SetRam((ushort)(address + 1), (byte)(value >> 8));
        }

        private bool Settled(int destinationX, int destinationY) =>
            shownX == destinationX && (targetY is null || cpu.ScrollY == destinationY);

        private void CheckFrame()
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            Frame++;
            if ((cpu.PpuMask & 0x08) == 0)
            {
                return;
            }

            var previous = shownX;
            shownX = NesNameTableRing.VisibleCameraX(cpu, shownX);
            if (walking)
            {
                LargestStep = Math.Max(LargestStep, Math.Abs(shownX - previous));
            }

            if (shownX == rightEnd)
            {
                FramesAtRightEnd++;
            }

            if (targetY is not null && bottom > 0 && cpu.ScrollY == bottom)
            {
                FramesAtBottom++;
            }

            // A partly visible column may still be the entering one, ADR 0015's right-edge strip.
            var first = (shownX + 7) >> 3;
            for (var column = first; column < (shownX >> 3) + ScreenColumns; column++)
            {
                if (NesNameTableRing.Difference(cpu, world, column, nameTableRows) is { } difference)
                {
                    Wrong.Add($"frame {Frame} (camera x {shownX}, scroll y {cpu.ScrollY}): scene column {column} (screen column {column - (shownX >> 3)}) {difference}");
                }
            }
        }
    }

    // A world of (columns / 2)x(rows / 2) Tiled tiles of 16 pixels, each of three tiles drawn with its own three
    // colours, so with its own background palette: tile (m, r) takes tile (m + r) mod 3, and the last
    // column the tile after, so the palettes of the first attribute block differ from those of the last
    // one in every row. NesFourScreenPackedCameraTests walks it too.
    internal static string OddWidthWorld(int columns, int rows)
    {
        const int size = 16;
        const int tiles = 3;
        byte[][] colours =
        [
            [0x00, 0x00, 0x00],
            [0x27, 0x1B, 0x8F], [0x00, 0x73, 0xEF], [0x3F, 0xBF, 0xFF],
            [0xA7, 0x00, 0x00], [0xD8, 0x28, 0x00], [0xFC, 0x74, 0x60],
            [0x00, 0x47, 0x00], [0x00, 0x97, 0x00], [0x83, 0xD3, 0x13],
        ];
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

        var png = TestPng.EncodeRgba(tiles * size, size, rgba);
        var art = Path.Combine(TestTemp.Directory("attribute-blocks"), $"{Convert.ToHexString(SHA256.HashData(png))[..16]}.png");
        if (!File.Exists(art))
        {
            var written = $"{art}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(written, png);
            File.Move(written, art, overwrite: true);
        }

        var mapColumns = columns / 2;
        var mapRows = rows / 2;
        var data = Enumerable.Range(0, mapColumns * mapRows)
            .Select(tile =>
            {
                var column = tile % mapColumns;
                var row = tile / mapColumns;
                return 1 + ((column == mapColumns - 1 ? row + 1 : column + row) % tiles);
            })
            .ToArray();
        return CollectiblePrograms.Worlds(art, size, mapColumns, mapRows, (CollectiblePrograms.MapFileName, data, []));
    }
}
