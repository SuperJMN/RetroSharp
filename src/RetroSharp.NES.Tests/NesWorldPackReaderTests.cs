namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using Xunit;

/// <summary>
/// What a program over a WorldPack shows of the pack's reader: the build warns when a map is too large for the fast
/// coordinate lookup, refuses a pack whose planes are not raw, and collision queries read the pack's ids at 16-bit
/// coordinates.
/// </summary>
public sealed class NesWorldPackReaderTests
{
    /// <summary>
    /// A map whose final chunk is partial keeps the fast coordinate lookup at any count of chunk columns, three as
    /// two; one wider than 320 cells falls back to the generic lookup, and the build report warns of it.
    /// </summary>
    [Fact]
    public void A_map_too_large_for_the_fast_lookup_warns_of_the_generic_lookup()
    {
        string[] Warnings(int chunkColumns) => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                "void Main() { }",
                packedWorldOverride: CreateGridFixture(chunkColumns, chunkRows: 1, lastWidth: 7, solids: []).SerializedBytes)
            .Report.PerformanceWarnings.Select(warning => warning.Message)
            .Where(warning => warning.Contains("generic coordinate lookup", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(Warnings(2));
        Assert.True(NesWorldPackRuntimePlan.Create(CreateGridFixture(3, chunkRows: 1, lastWidth: 7, solids: []).SerializedBytes).UsesFastLookup);
        Assert.Empty(Warnings(3));
        Assert.Contains("hardware width 334 exceeds 320 cells", Assert.Single(Warnings(21)), StringComparison.Ordinal);
    }

    /// <summary>
    /// A packed world of three chunk columns, neither 20 nor a power of two, and two chunk rows, whose last column is
    /// six metatiles wide: the fast lookup finds a chunk by its row times three plus its column, and a cell of the last
    /// column by its row times six plus its column. Each box covers one metatile: those over the two the fixture makes
    /// solid, in a middle chunk and in the last column of the second chunk row, hit; the one above the first, in the
    /// chunk row before it, does not.
    /// </summary>
    [Fact]
    public void A_box_over_a_packed_world_of_three_chunk_columns_hits_the_cells_of_its_second_chunk_row()
    {
        var pack = CreateGridFixture(chunkColumns: 3, chunkRows: 2, lastWidth: 6, solids: [(Chunk: 4, Cell: (5 * 8) + 3), (Chunk: 5, Cell: (2 * 6) + 1)]);

        Assert.Equal("1 1 0", BoxHits(pack, (176, 208), (272, 160), (176, 80)));
    }

    /// <summary>
    /// A packed world of one chunk column, six metatiles wide, and two chunk rows: its chunk's index is its row alone,
    /// whatever the carry the coordinate's shifts leave, so the boxes over the two solid metatiles of the second chunk
    /// row hit, on cell rows 24 and 30, whose bit 3 is set, and the one above them, in the first chunk row, does not.
    /// </summary>
    [Fact]
    public void A_box_over_a_packed_world_of_one_chunk_column_hits_the_cells_of_its_second_chunk_row()
    {
        var pack = CreateGridFixture(chunkColumns: 1, chunkRows: 2, lastWidth: 6, solids: [(Chunk: 1, Cell: (4 * 6) + 1), (Chunk: 1, Cell: (7 * 6) + 3)]);

        Assert.Equal("1 1 0", BoxHits(pack, (16, 192), (48, 240), (16, 64)));
    }

    /// <summary>
    /// Boxes over a packed world of three chunk columns, the last six metatiles wide, and two chunk rows, whose solid
    /// profile is solid in a metatile's bottom right cell alone (#3753): the bottom right metatile of the first chunk, the
    /// top left one of the chunk below the second, the last column's top right one, the first one of the fourth row of
    /// the chunk below that and the first one of the second row of the chunk below the first. Boxes of 1 to 33 cells
    /// around each, from either column and row of a metatile, across the chunks' columns and rows, into the narrower last
    /// column and across the pack's edges, hit exactly when a solid cell lies under them, and Scene.AabbHitTop answers
    /// the top of the first row with one, whether the program reads the pack's cells in place or each through the cell
    /// lookup. A box past the pack's right edge, on the rows of that last solid in the next chunk row, misses: the read
    /// stops at the edge instead of running on into the next chunk row.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Boxes_over_a_packs_chunk_edges_hit_only_the_solid_cells_under_them(bool inPlace)
    {
        (int Chunk, int Cell)[] solids = [(0, (7 * 8) + 7), (4, 0), (2, 5), (5, (3 * 6) + 0), (3, (1 * 8) + 0)];
        var pack = CreateGridFixture(chunkColumns: 3, chunkRows: 2, lastWidth: 6, solids, solidSubcells: [false, false, false, true]);
        (int X, int Y)[] solidCells = [(15, 15), (17, 17), (43, 1), (33, 23), (1, 19)];
        var boxes = solidCells
            .SelectMany(cell => new[] { (-17, -17, 24, 24), (-8, -8, 9, 9), (0, 0, 8, 8), (1, 1, 7, 7), (-7, 0, 7, 8), (0, -7, 8, 7), (-12, -3, 17, 16), (-100, -60, 140, 130), (-3, -20, 4, 27), (-130, -8, 140, 9) }
                .Select(box => (X: (cell.X * 8) + box.Item1, Y: (cell.Y * 8) + box.Item2, Width: box.Item3, Height: box.Item4)))
            .Append((X: 320, Y: 24, Width: 60, Height: 16))
            .ToArray();
        int? Top((int X, int Y, int Width, int Height) box) =>
            solidCells
                .Where(cell => cell.X >= box.X >> 3 && cell.X <= (box.X + box.Width - 1) >> 3 && cell.Y >= box.Y >> 3 && cell.Y <= (box.Y + box.Height - 1) >> 3)
                .Select(cell => (int?)(cell.Y * 8))
                .Min();
        var width = pack.Pack.Descriptor.HardwareWidth;
        var rows = pack.Pack.Descriptor.HardwareHeight;
        var queries = string.Join("\n", boxes.Select((box, index) =>
            $"    bool hit{index} = Scene.AabbTiles({box.X}, {box.Y}, {box.Width}, {box.Height}, 1);\n" +
            $"    i16 top{index} = Scene.AabbHitTop({box.X}, {box.Y}, {box.Width}, {box.Height}, 1);"));
        var source = $$"""
            void Main() {
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(0, rows))}});
                Scene.Flags(0, 1, {{string.Join(", ", Enumerable.Repeat(0, rows - 1))}});
                Scene.Map({{width}}, 0, {{rows}});
                Camera.Init({{width}}, 0, 30);
            {{queries}}
                u8 done = 1;
                while (true) { Video.WaitVBlank(); Camera.Apply(); }
            }
            """;
        var build = inPlace
            ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(source, sdkLibraryImports: [Portable2DTestLibrary.Import], packedWorldOverride: pack.SerializedBytes)
            : ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, sdkLibraryImports: [Portable2DTestLibrary.Import], packedWorldOverride: pack.SerializedBytes);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey(inPlace ? NesWorldPackRuntimeEmitter.WorldPackCollisionBoxLabel : "nes_cell_box"),
            $"The program no longer reads the pack's rows {(inPlace ? "in place" : "through the cell lookup")}.");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name[(variable.Name.LastIndexOf('.') + 1)..], variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        // The largest boxes read some 300 cells each, through the cell lookup over several frames.
        for (var frames = 0; frames < 120 && cpu.Ram(variables["done"]) != 1; frames++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.True(cpu.Ram(variables["done"]) == 1, "The program never finished its queries.");
        short Word(string name) => (short)(cpu.Ram(variables[name]) | (cpu.Ram((ushort)(variables[name] + 1)) << 8));
        var expected = boxes.Select(box => $"{box}: {(Top(box) is null ? 0 : 1)} {Top(box) ?? -1}");
        var actual = boxes.Select((box, index) => $"{box}: {cpu.Ram(variables[$"hit{index}"])} {Word($"top{index}")}");
        Assert.Equal(expected, actual);
    }

    // Whether an 8x8 box at each world pixel overlaps a solid cell of the pack, 1 or 0 each, as Scene.AabbTiles answers
    // in a program that runs them once over the pack, from the first frame on.
    private static string BoxHits(SerializedWorldPack pack, params (int X, int Y)[] boxes)
    {
        Assert.True(NesWorldPackRuntimePlan.Create(pack.SerializedBytes).UsesFastLookup);
        var width = pack.Pack.Descriptor.HardwareWidth;
        var rows = pack.Pack.Descriptor.HardwareHeight;
        var queries = string.Join("\n", boxes.Select((box, index) => $"    bool hit{index} = Scene.AabbTiles({box.X}, {box.Y}, 8, 8, 1);"));
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            $$"""
            void Main() {
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(0, rows))}});
                Scene.Flags(0, 1, {{string.Join(", ", Enumerable.Repeat(0, rows - 1))}});
                Scene.Map({{width}}, 0, {{rows}});
                Camera.Init({{width}}, 0, 30);
            {{queries}}
                u8 done = 1;
                while (true) { Video.WaitVBlank(); Camera.Apply(); }
            }
            """,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: pack.SerializedBytes);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name[(variable.Name.LastIndexOf('.') + 1)..], variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        for (var frames = 0; frames < 30 && cpu.Ram(variables["done"]) != 1; frames++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.True(cpu.Ram(variables["done"]) == 1, "The program never finished its queries.");
        return string.Join(" ", boxes.Select((_, index) => cpu.Ram(variables[$"hit{index}"])));
    }

    /// <summary>
    /// A packed world 40 rows tall whose only platform cell lies at row 38, y 304, under collision id 256, so that its
    /// row needs the coordinate's high byte and its profile the id's: a box over it hits its top at 304, and a query
    /// for a flag no tile under the box carries misses with -1. The box stands at the narrow scene's column 0, which the
    /// camera shows centred (#3611). The source world only says which flags exist, at row 0,
    /// so that both queries probe. The program's code runs from the switchable bank the reads select the pack through.
    /// </summary>
    [Fact]
    public void A_packed_platform_at_y_304_under_a_two_byte_collision_id_is_hit_and_a_missing_flag_is_not()
    {
        var pack = CreateTallTwoByteCollisionFixture();
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(
            $$"""
            void Main() {
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(0, 40))}});
                Scene.Flags(0, 6, {{string.Join(", ", Enumerable.Repeat(0, 39))}});
                Scene.Map(3, 0, 40);
                Camera.Init(3, 0, 30);
                i16 boxX = -Camera.X();
                i16 boxY = 300;
                i16 hitTop = Camera.AabbHitTop(boxX, boxY, 8, 12, 4);
                i16 noHit = Camera.AabbHitTop(boxX, boxY, 8, 12, 2);
                u8 done = 1;
                while (true) { Video.WaitVBlank(); Camera.Apply(); }
            }
            """,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: pack.SerializedBytes);
        Assert.True(
            build.Report.FixedSymbols.ContainsKey(NesWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel),
            "The program no longer reads its collision from the pack.");
        Assert.True(
            build.Report.Segments.Any(segment => segment.Owner.StartsWith("program:r6:", StringComparison.Ordinal)),
            "The program's code no longer runs from the bank the pack's reads switch.");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name[(variable.Name.LastIndexOf('.') + 1)..], variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        for (var frames = 0; frames < 30 && cpu.Ram(variables["done"]) != 1; frames++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        short Word(string name) => (short)(cpu.Ram(variables[name]) | (cpu.Ram((ushort)(variables[name] + 1)) << 8));
        Assert.True(cpu.Ram(variables["done"]) == 1, "The program never finished its queries.");
        Assert.Equal(304, Word("hitTop"));
        Assert.Equal(-1, Word("noHit"));
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    /// <summary>
    /// The NES reads raw planes only: a pack whose collision plane is run-length coded fails the build, which names
    /// the plane and says how to pack the world instead.
    /// </summary>
    [Fact]
    public void A_pack_with_a_run_length_coded_plane_fails_the_build_naming_the_plane()
    {
        var pack = CreateRunLengthCollisionFixture();

        var exception = Assert.Throws<InternalCompilerError>(
            () => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport("void Main() { }", packedWorldOverride: pack));

        Assert.Equal(
            "NES WorldPack reads raw planes only, but the collision plane of chunk 0 uses ElementRle. "
            + "Pack the scene with raw planes, as the Tiled scene importer does.",
            exception.Message);
    }

    // Chunks of 8x8 metatiles of 2x2 cells, row by row, the last column lastWidth metatiles wide: every collision id is
    // the empty profile 0 but the solid profile 1 at each (chunk, cell) of solids, a cell counted row by row in its chunk.
    // Profile 1 is solid in the subcells solidSubcells says, row by row, else in all four.
    internal static SerializedWorldPack CreateGridFixture(int chunkColumns, int chunkRows, int lastWidth, (int Chunk, int Cell)[] solids, bool[]? solidSubcells = null)
    {
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + 8;
        const uint directoryOffset = targetExpansionsOffset + 16;
        var chunkCount = chunkColumns * chunkRows;
        var chunkDataOffset = directoryOffset + checked((uint)chunkCount * WorldPackDescriptor.V1DirectoryEntryBytes);
        var offset = chunkDataOffset;
        var chunks = new List<WorldPackChunk>();
        for (var chunk = 0; chunk < chunkCount; chunk++)
        {
            var width = chunk % chunkColumns == chunkColumns - 1 ? lastWidth : 8;
            var visual = new ushort[width * 8];
            var collision = Enumerable.Range(0, width * 8)
                .Select(cell => (ushort)(solids.Contains((chunk, cell)) ? 1 : 0))
                .ToArray();
            var length = checked((ushort)visual.Length);
            var directory = new WorldPackChunkDirectoryEntry(
                offset, length, length,
                offset + length, length, length,
                checked((byte)width), 8,
                WorldPackCodec.Raw, WorldPackCodec.Raw);
            chunks.Add(new WorldPackChunk(directory, visual, collision));
            offset += 2u * length;
        }

        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = ((8 * (chunkColumns - 1)) + lastWidth) * 2,
            HardwareHeight = chunkRows * 16,
            MetatileWidth = 2,
            MetatileHeight = 2,
            ChunkColumns = chunkColumns,
            ChunkRows = chunkRows,
            VisualMetatileCount = 2,
            CollisionProfileCount = 2,
            VisualIdBytes = 1,
            CollisionIdBytes = 1,
            TargetCellStride = 2,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = offset,
        };
        var pack = new WorldPack(
            descriptor,
            [
                new WorldPackCollisionProfile(Enumerable.Repeat(WorldTileFlags.Empty, 4).ToArray()),
                new WorldPackCollisionProfile((solidSubcells ?? [true, true, true, true]).Select(solid => solid ? WorldTileFlags.Solid : WorldTileFlags.Empty).ToArray()),
            ],
            new byte[] { 7, 0, 8, 0, 9, 0, 10, 0, 20, 0x04, 21, 0x04, 22, 0x04, 23, 0x04 },
            chunks);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }

    // One chunk of 8x8 metatiles of one cell, its visual plane raw and its collision plane one run-length coded run
    // of profile 0, which takes two bytes.
    private static byte[] CreateRunLengthCollisionFixture()
    {
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + 1;
        const uint directoryOffset = targetExpansionsOffset + 2;
        const uint chunkDataOffset = directoryOffset + WorldPackDescriptor.V1DirectoryEntryBytes;
        var directory = new WorldPackChunkDirectoryEntry(
            chunkDataOffset, 64, 64, chunkDataOffset + 64, 2, 64, 8, 8, WorldPackCodec.Raw, WorldPackCodec.ElementRle);
        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = 8,
            HardwareHeight = 8,
            MetatileWidth = 1,
            MetatileHeight = 1,
            ChunkColumns = 1,
            ChunkRows = 1,
            VisualMetatileCount = 1,
            CollisionProfileCount = 1,
            VisualIdBytes = 1,
            CollisionIdBytes = 1,
            TargetCellStride = 2,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = chunkDataOffset + 66,
        };
        return WorldPackSerializer.Serialize(new WorldPack(
            descriptor,
            [new WorldPackCollisionProfile([WorldTileFlags.Empty])],
            new byte[] { 7, 0 },
            [new WorldPackChunk(directory, new ushort[64], new ushort[64])]));
    }

    // A raw world of one column of 40 metatiles of 3x1 cells, with two-byte collision ids: 257 profiles whose cells
    // spell their id in octal, flag by flag, so that only id 256 starts with a platform, at row 38; every other row
    // takes id 1, whose low byte differs from 256's and whose first cell is empty.
    private static SerializedWorldPack CreateTallTwoByteCollisionFixture()
    {
        const int profiles = 257;
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + (profiles * 3);
        const uint directoryOffset = targetExpansionsOffset + 6;
        var chunkDataOffset = directoryOffset + 5 * WorldPackDescriptor.V1DirectoryEntryBytes;
        var chunks = Enumerable.Range(0, 5).Select(chunk =>
        {
            var offset = chunkDataOffset + (uint)chunk * 24;
            var directory = new WorldPackChunkDirectoryEntry(
                offset, 8, 8, offset + 8, 16, 16, 1, 8, WorldPackCodec.Raw, WorldPackCodec.Raw);
            var collision = Enumerable.Range(chunk * 8, 8).Select(row => (ushort)(row == 38 ? 256 : 1)).ToArray();
            return new WorldPackChunk(directory, new ushort[8], collision);
        }).ToArray();
        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = 3,
            HardwareHeight = 40,
            MetatileWidth = 3,
            MetatileHeight = 1,
            ChunkColumns = 1,
            ChunkRows = 5,
            VisualMetatileCount = 1,
            CollisionProfileCount = profiles,
            VisualIdBytes = 1,
            CollisionIdBytes = 2,
            TargetCellStride = 2,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = chunkDataOffset + 5 * 24,
        };
        var pack = new WorldPack(
            descriptor,
            Enumerable.Range(0, profiles)
                .Select(id => new WorldPackCollisionProfile(Enumerable.Range(0, 3).Select(cell => (WorldTileFlags)((id >> ((2 - cell) * 3)) & 0x07)).ToArray()))
                .ToArray(),
            new byte[] { 7, 0, 7, 0, 7, 0 },
            chunks);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }
}
