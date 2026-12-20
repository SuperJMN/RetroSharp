namespace RetroSharp.NES.Tests;

using System.Text.RegularExpressions;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The packed camera's columns over a raw pack (ADR 0015): walked over the whole world, the camera shows the tiles and
/// palettes the world draws in every visible cell on every frame, whatever the shape of the world, and the animated
/// cells of a Tiled animation that rewrites tiles on a frame of their own animation.
/// </summary>
public sealed class NesWholeColumnPrepareTests(ITestOutputHelper output)
{
    /// <summary>
    /// The worlds, all wider than twice the 64 columns of the four name tables, so the camera streams
    /// every column on its way back from the right end: 250 cells wide, so the last chunk column is five metatiles
    /// wide, with 40 metatiles, more than an id times eight fits a byte, so the expansion is read by its page,
    /// under a band of 30 rows and of 29, which leaves the last metatile's bottom out; 256 cells and
    /// 40 rows, three chunk rows and a band that crosses into the second name table's attribute rows;
    /// 32 metatiles, the most an index register reaches; 208 cells, 13 whole chunk columns; metatiles of
    /// one cell, read by an index register and by their page; metatiles of three cells, whose column
    /// is divided by three, read by an index register and, past 256 expansion bytes, by a 16-bit
    /// product, as two-byte visual ids are; and a world of 1032 cells and 12 rows of metatiles of one
    /// cell, whose 258 chunks and 258 attribute blocks a row pass a byte's index and whose visual planes
    /// cross 8 KiB banks. Each in a program in fixed PRG or in one whose code is banked in R6, and the first also in
    /// a program whose every step takes over a frame, so that it reaches each frame wait after its vertical blank
    /// began and the picture still follows it, a step every few frames (#1655).
    /// </summary>
    public static TheoryData<ColumnWorld> Worlds => new()
    {
        new ColumnWorld(250, 30, 40, 30, CodeBanked: false),
        new ColumnWorld(250, 30, 40, 29, CodeBanked: true),
        new ColumnWorld(256, 40, 20, 40, CodeBanked: false),
        new ColumnWorld(256, 40, 20, 40, CodeBanked: true),
        new ColumnWorld(256, 30, 32, 30, CodeBanked: true),
        new ColumnWorld(208, 30, 40, 30, CodeBanked: false),
        new ColumnWorld(258, 30, 60, 30, CodeBanked: false, MetatileWidth: 1, MetatileHeight: 1),
        new ColumnWorld(258, 30, 200, 30, CodeBanked: true, MetatileWidth: 1, MetatileHeight: 1),
        new ColumnWorld(252, 30, 14, 30, CodeBanked: false, MetatileWidth: 3, MetatileHeight: 3),
        new ColumnWorld(252, 30, 40, 30, CodeBanked: true, MetatileWidth: 3, MetatileHeight: 3),
        new ColumnWorld(250, 30, 300, 30, CodeBanked: false, VisualIdBytes: 2),
        new ColumnWorld(250, 30, 300, 30, CodeBanked: true, VisualIdBytes: 2),
        new ColumnWorld(1032, 12, 68, 12, CodeBanked: false, MetatileWidth: 1, MetatileHeight: 1),
        new ColumnWorld(250, 30, 40, 30, CodeBanked: false, Late: true),
    };

    /// <summary>A world of <see cref="Worlds"/>: its cells, its metatiles and their shape, the camera's band, where the program's code is, and whether it is late.</summary>
    public sealed record ColumnWorld(
        int Width,
        int Height,
        int Metatiles,
        int Band,
        bool CodeBanked,
        int MetatileWidth = 2,
        int MetatileHeight = 2,
        int VisualIdBytes = 1,
        bool Late = false);

    /// <summary>
    /// The camera walks each world of <see cref="Worlds"/> to its right end and back, and down to its band's bottom
    /// and back when the band is taller than the screen, and every visible cell of the band shows the tile and palette
    /// the world draws there on every frame, while the program writes the PPU only in vertical blank and never resets.
    /// A late program makes fewer than two steps in three frames, and the others more.
    /// The program maps a world of blank columns whose pack the test replaces, so the name tables hold the pack's
    /// cells only in the columns the camera streams: those past the ring's first 64, and every column once the camera
    /// has reached the right end.
    /// </summary>
    [Theory]
    [MemberData(nameof(Worlds))]
    public void The_camera_shows_the_world_in_every_visible_cell_of_every_frame(ColumnWorld world)
    {
        var serialized = Pack(world.Width, world.Height, world.Metatiles, world.MetatileWidth, world.MetatileHeight, world.VisualIdBytes);
        var runtime = NesWorldPackRuntimePlan.Create(serialized);
        if (world.Width > 1024)
        {
            Assert.True(
                runtime.Pack.Chunks.Count > 256
                && runtime.Attributes.Columns > 256
                && NesWorldPackRuntimeEmitter.ColumnPlaneCopies(runtime).Length > 0,
                "The widest scene no longer passes 256 chunks and attribute blocks with a visual plane across a bank boundary.");
        }

        var source = $$"""
            void Main() {
                u16 targetX = 0;
                u16 targetY = 0;
                u16 spin = 0;
                u16 steps = 0;
                Video.Init();
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(0, world.Height))}});
                Scene.Map({{world.Width}}, 0, {{world.Height}});
                Camera.Init({{world.Width}}, 0, {{world.Band}});
                while (true) {
                    Camera.SetPosition((i16)targetX, (i16)targetY);
                    spin = 0;
                    while (spin < {{(world.Late ? 1500 : 0)}}) { spin += 1; }
                    Video.WaitVBlank();
                    Camera.Apply();
                    steps += 1;
                }
            }
            """;
        var build = world.CodeBanked
            ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromCodeBankTestsWithReport(source, sdkLibraryImports: [Portable2DTestLibrary.Import], packedWorldOverride: serialized)
            : ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(source, sdkLibraryImports: [Portable2DTestLibrary.Import], packedWorldOverride: serialized);
        Assert.True(
            world.CodeBanked == build.Report.Segments.Any(segment => segment.Owner.StartsWith("program:r6:", StringComparison.Ordinal)),
            "The program's code is no longer where this case puts it.");

        var (cpu, frames) = WalkTheBand(build, runtime.Pack, world.Band, animations: null, streamedOnly: true);
        var stepsAddress = build.Report.UserVariables.First(variable => variable.Name.EndsWith("steps", StringComparison.Ordinal)).Address;
        var steps = cpu.Ram(stepsAddress) | (cpu.Ram((ushort)(stepsAddress + 1)) << 8);
        Assert.True(
            world.Late == (steps * 3 < frames * 2),
            $"The program made {steps} steps in {frames} frames, so it is no longer {(world.Late ? "late at every frame wait" : "on time")}.");
    }

    /// <summary>
    /// A world whose animation rewrites tiles in a few columns, with still columns before, between and past them:
    /// of metatiles of 2x2 cells and of 3x3, whose frames lie nine tiles apart. Walked over, every visible cell shows
    /// the world's tile where no cell animates, and the animated cells all show one frame of their animation, a frame
    /// that changes as the walk goes on.
    /// </summary>
    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    public void A_world_whose_animation_rewrites_tiles_in_a_few_columns_shows_each_on_its_frame(int metatilePixels)
    {
        var directory = WriteGappedAnimationLevel(metatilePixels);
        try
        {
            WalkTheAnimatedWorld($$"""
                                   SceneAsset Level = Scene.Load("level.tmj");
                                   void Main()
                                   {
                                       u16 targetX = 0;
                                       u16 targetY = 0;
                                       Video.Init();
                                       Camera.Init({{GappedAnimationLevelColumns(metatilePixels)}}, 0, 30);
                                       while (true)
                                       {
                                           Camera.SetPosition((i16)targetX, (i16)targetY);
                                           Video.WaitVBlank();
                                           Camera.Apply();
                                       }
                                   }
                                   """, directory, animationCount: 1);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Each animated cell takes the frame of its own animation: runner's level, whose question blocks animate over
    /// six frames, with three of them given an animation of their own of four frames, so that the two animations are
    /// on different frames as the camera walks its 40-row band.
    /// </summary>
    [Fact]
    public void Each_animated_cell_shows_the_frame_of_its_own_animation()
    {
        var directory = WriteTwoAnimationRunnerMap();
        try
        {
            WalkTheAnimatedWorld("""
                                 SceneAsset Stage1 = Scene.Load("stage1.tmx");
                                 void Main()
                                 {
                                     u16 targetX = 0;
                                     u16 targetY = 0;
                                     Video.Init();
                                     Camera.Init(312, 0, 40);
                                     while (true)
                                     {
                                         Camera.SetPosition((i16)targetX, (i16)targetY);
                                         Video.WaitVBlank();
                                         Camera.Apply();
                                     }
                                 }
                                 """, directory, animationCount: 2);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Builds a program over a Tiled world whose animation rewrites tiles, of animationCount animations of different
    // frame counts, and walks its band.
    private void WalkTheAnimatedWorld(string source, string directory, int animationCount)
    {
        var packed = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null).VideoProgram.RuntimeBackground.PackedMap
            ?? throw new InvalidOperationException("The level no longer packs its scene.");
        var animations = packed.Animations;
        Assert.True(
            animations is { IsEmpty: false, UsesChrBanks: false }
            && animations.Definitions.Select(definition => definition.Frames.Count).Distinct().Count() == animationCount,
            $"The level no longer has {animationCount} tile-rewriting animations of different frame counts.");
        var pack = NesWorldPackRuntimePlan.Create(packed.SerializedBytes, animations).Pack;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

        WalkTheBand(build, pack, pack.Descriptor.HardwareHeight, animations, streamedOnly: false);
    }

    // Walks the program's camera target to the band's corners and back from power-on and checks what every frame shows:
    // only the columns the camera streamed when streamedOnly. The cells of an animation show one of its frames, the same
    // in all of them on each frame, and the walk sees each animation change frames. Returns the machine and the frames
    // the walk took.
    private (NesTestCpu Cpu, int Frames) WalkTheBand(NesRomBuildResult build, WorldPack pack, int band, NesTiledAnimationPlan? animations, bool streamedOnly)
    {
        Assert.True(
            build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackCommitEdgeLabel) && (build.Rom[6] & 0x08) != 0,
            "The program no longer takes the packed camera on four-screen nametables.");
        var cpu = new NesTestCpu(build.Rom);
        var animationOf = (animations?.Definitions ?? [])
            .SelectMany(definition => definition.VisualIds.Select(visualId => (visualId, definition)))
            .ToDictionary(item => item.visualId, item => item.definition);
        var walk = new NesShownWorldWalk(
            cpu,
            build.Report,
            pack.Descriptor.HardwareWidth,
            pack.Descriptor.HardwareHeight,
            firstRow: 0,
            (x, y) => animationOf.ContainsKey(pack.VisualIdAt(x, y)) ? null : pack.TargetCellAt(x, y)[0],
            (x, y) => PaletteCell(pack.TargetCellAt(x, y)[1]))
        {
            CheckedRows = band,
            OverscanInset = NesShownWorldWalk.OverscanInsetOf(0, band),
            FirstColumn = streamedOnly ? NesNameTableRing.RingColumns : 0,
        };
        // The frames of each animation its visible cells all show, as last seen, and how often that changed.
        var shownFrames = new Dictionary<int, HashSet<int>>();
        var frameChanges = animationOf.Values.Distinct().ToDictionary(definition => definition.Id, _ => 0);
        walk.OnFrame = cells =>
        {
            foreach (var shown in cells.GroupBy(cell => animationOf[pack.VisualIdAt(cell.Column, cell.Row)]))
            {
                var definition = shown.Key;
                var frames = Enumerable.Range(0, definition.Frames.Count)
                    .Where(frame => shown.All(cell => definition.Frames[frame].TileIds[pack.Locate(cell.Column, cell.Row).SubcellIndex] == cell.Tile))
                    .ToHashSet();
                if (frames.Count == 0)
                {
                    walk.Wrong.Add($"frame {walk.Frame}: the {shown.Count()} visible cells of animation {definition.Id} do not all show one of its frames.");
                }

                frameChanges[definition.Id] += shownFrames.TryGetValue(definition.Id, out var last) && !last.Overlaps(frames) ? 1 : 0;
                shownFrames[definition.Id] = frames;
            }
        };
        walk.Start();
        var right = (pack.Descriptor.HardwareWidth - NesNameTableRing.ScreenColumns) * 8;
        var bottom = Math.Max(0, band - NesPackedCameraRuntime.NameTableRows) * 8;
        (int X, int Y)[] stops = bottom > 0 ? [(right, bottom), (right, 0), (0, bottom), (0, 0)] : [(right, 0), (0, 0)];
        foreach (var (x, y) in stops)
        {
            walk.To(x, y, pixelsPerFrame: 8);
            walk.FirstColumn = 0;
        }

        output.WriteLine($"{walk.Frame} frames, {walk.CellsChecked} cells checked, {walk.Wrong.Count} wrong, animation frame changes: {string.Join(", ", frameChanges.Values)}.");
        Assert.True(
            walk.StopsReached == stops.Length && walk.ColumnsStreamed && frameChanges.Values.All(changes => changes > 0),
            $"The camera reached {walk.StopsReached} of the walk's {stops.Length} stops, {(walk.ColumnsStreamed ? "showed" : "did not show")} columns past the ring's first 64 " +
            $"and saw its animations change frames {string.Join(", ", frameChanges.Values)} times, so the test no longer walks the whole scene.");
        Assert.True(
            walk.Wrong.Count == 0,
            $"The screen showed {walk.Wrong.Count} cells that are not the scene's:{Environment.NewLine}{string.Join(Environment.NewLine, walk.Wrong.Take(12))}");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
        return (cpu, walk.Frame);
    }

    // runner's level, whose question blocks animate root tile 110 over six frames, with the first
    // three of its top row on tile 111, which animates over four frames of its own.
    private static string WriteTwoAnimationRunnerMap()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-two-animations-").FullName;
        var maps = TestRepository.Path("benchmarks/runner/assets/maps");
        File.Copy(Path.Combine(maps, "stage1.png"), Path.Combine(directory, "stage1.png"));
        var tileset = File.ReadAllText(Path.Combine(maps, "stage1.tsx"));
        const string questionBlock = " <tile id=\"110\">";
        Assert.Contains(questionBlock, tileset, StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(directory, "stage1.tsx"),
            tileset.Replace(
                questionBlock,
                " <tile id=\"111\">\n  <animation>\n   <frame tileid=\"111\" duration=\"200\"/>\n   <frame tileid=\"113\" duration=\"200\"/>\n   <frame tileid=\"112\" duration=\"200\"/>\n   <frame tileid=\"114\" duration=\"200\"/>\n  </animation>\n </tile>\n" + questionBlock,
                StringComparison.Ordinal));
        var map = File.ReadAllText(Path.Combine(maps, "stage1.tmx"));
        var data = Regex.Match(map, "<layer[^>]*name=\"scene\"[^>]*>\\s*<data encoding=\"csv\">(.*?)</data>", RegexOptions.Singleline).Groups[1];
        var cells = data.Value.Split(',');
        const int width = 156;
        for (var x = 31; x <= 33; x++)
        {
            var index = 12 * width + x;
            Assert.Equal("111", cells[index].Trim());
            cells[index] = cells[index].Replace("111", "112", StringComparison.Ordinal);
        }

        File.WriteAllText(Path.Combine(directory, "stage1.tmx"), map.Remove(data.Index, data.Length).Insert(data.Index, string.Join(',', cells)));
        return directory;
    }

    /// <summary>The tile columns of the level <see cref="WriteGappedAnimationLevel"/> writes.</summary>
    internal static int GappedAnimationLevelColumns(int metatilePixels) => metatilePixels == 16 ? 128 : 132;

    /// <summary>
    /// Writes level.tmj, a Tiled world of 16- or 24-pixel metatiles and 30 rows of cells, wider than the name tables'
    /// 64-column ring, whose few animated metatiles rewrite their tiles over two frames: still columns lie before the
    /// first animated column, between animated columns and past the last one. The still metatiles cycle through
    /// seven, by column and row, so that columns 64 apart differ; every 8x8 tile of the tileset differs from the
    /// others. Returns the directory that holds it.
    /// </summary>
    internal static string WriteGappedAnimationLevel(int metatilePixels)
    {
        const int stillMetatiles = 7;
        var cells = metatilePixels / 8;
        var width = GappedAnimationLevelColumns(metatilePixels) / cells;
        var height = 30 / cells;
        (int X, int Y)[] animated = metatilePixels == 16
            ? [(5, 3), (5, 9), (9, 4), (40, 6), (50, 12)]
            : [(4, 2), (8, 5), (30, 7), (36, 3)];

        // Tile t's 8x8 tile at subcell s spells t * cells * cells + s in binary along its top row.
        string[] Metatile(int tile) => Enumerable.Range(0, metatilePixels)
            .Select(y => new string(Enumerable.Range(0, metatilePixels)
                .Select(x => y % 8 != 0
                    ? '3'
                    : ((((tile * cells * cells) + ((y / 8) * cells) + (x / 8)) >> (x % 8)) & 1) != 0 ? '2' : '1')
                .ToArray()))
            .ToArray();
        var tileCount = stillMetatiles + 2;
        var directory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            metatilePixels,
            metatilePixels,
            Enumerable.Range(0, tileCount).Select(Metatile).ToArray());
        File.WriteAllText(
            Path.Combine(directory, "tiles.tsj"),
            $$"""
            {
              "type": "tileset",
              "name": "gapped-animation",
              "tilewidth": {{metatilePixels}},
              "tileheight": {{metatilePixels}},
              "tilecount": {{tileCount}},
              "columns": {{tileCount}},
              "image": "tiles.png",
              "imagewidth": {{tileCount * metatilePixels}},
              "imageheight": {{metatilePixels}},
              "tiles": [
                {
                  "id": {{stillMetatiles}},
                  "animation": [
                    { "tileid": {{stillMetatiles}}, "duration": 100 },
                    { "tileid": {{stillMetatiles + 1}}, "duration": 100 }
                  ]
                }
              ]
            }
            """);
        var data = Enumerable.Range(0, width * height)
            .Select(index => (X: index % width, Y: index / width))
            .Select(cell => animated.Contains(cell) ? stillMetatiles + 1 : 1 + ((cell.X + (3 * cell.Y)) % stillMetatiles));
        File.WriteAllText(
            Path.Combine(directory, "level.tmj"),
            $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": {{width}},
              "height": {{height}},
              "tilewidth": {{metatilePixels}},
              "tileheight": {{metatilePixels}},
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 0 }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "tiles.tsj" }
              ],
              "layers": [
                {
                  "type": "tilelayer",
                  "name": "scene",
                  "width": {{width}},
                  "height": {{height}},
                  "data": [{{string.Join(',', data)}}]
                }
              ]
            }
            """);
        return directory;
    }

    // The palette and world-layer bit of a cell's expansion metadata.
    private static NesPaletteCell PaletteCell(byte metadata) => new(metadata & 0x03, (metadata & 0x04) != 0);

    // A raw pack, of 2x2 metatiles unless told otherwise, its ids and tiles scattered so that
    // neighbouring cells, chunks and column halves all differ, and its palettes varied so that
    // attribute blocks differ and their ties go to the world-layer cells.
    private static byte[] Pack(
        int width,
        int height,
        int metatiles,
        int metatileWidth = 2,
        int metatileHeight = 2,
        int visualIdBytes = 1)
    {
        var metatileCells = metatileWidth * metatileHeight;
        const int chunk = WorldPackDescriptor.V1ChunkWidth;
        var sourceWidth = width / metatileWidth;
        var sourceHeight = height / metatileHeight;
        var chunkColumns = (sourceWidth + chunk - 1) / chunk;
        var chunkRows = (sourceHeight + chunk - 1) / chunk;
        var expansions = new byte[metatiles * metatileCells * 2];
        for (var id = 0; id < metatiles; id++)
        {
            for (var subcell = 0; subcell < metatileCells; subcell++)
            {
                var offset = (id * metatileCells + subcell) * 2;
                expansions[offset] = (byte)(1 + (id * 13 + subcell * 61) % 239);
                expansions[offset + 1] = (byte)(((id / 3 + subcell) & 0x03) | ((id + subcell) % 3 == 0 ? 0x04 : 0));
            }
        }

        var collisionProfilesOffset = (uint)WorldPackDescriptor.V1HeaderBytes;
        var targetExpansionsOffset = collisionProfilesOffset + (uint)metatileCells;
        var directoryOffset = targetExpansionsOffset + (uint)expansions.Length;
        var chunkDataOffset = directoryOffset + (uint)(chunkColumns * chunkRows * WorldPackDescriptor.V1DirectoryEntryBytes);
        var nextOffset = chunkDataOffset;
        var chunks = new List<WorldPackChunk>();
        for (var chunkY = 0; chunkY < chunkRows; chunkY++)
        {
            for (var chunkX = 0; chunkX < chunkColumns; chunkX++)
            {
                var chunkWidth = Math.Min(chunk, sourceWidth - chunkX * chunk);
                var chunkHeight = Math.Min(chunk, sourceHeight - chunkY * chunk);
                var cells = chunkWidth * chunkHeight;
                var visualIds = Enumerable.Range(0, cells)
                    .Select(cell =>
                    {
                        var metatileX = chunkX * chunk + cell % chunkWidth;
                        var metatileY = chunkY * chunk + cell / chunkWidth;
                        return (ushort)((metatileX * 7 + metatileY * 11 + metatileX * metatileY) % metatiles);
                    })
                    .ToArray();
                var visualBytes = cells * visualIdBytes;
                var directory = new WorldPackChunkDirectoryEntry(
                    nextOffset,
                    (ushort)visualBytes,
                    (ushort)visualBytes,
                    nextOffset + (uint)visualBytes,
                    (ushort)cells,
                    (ushort)cells,
                    (byte)chunkWidth,
                    (byte)chunkHeight,
                    WorldPackCodec.Raw,
                    WorldPackCodec.Raw);
                chunks.Add(new WorldPackChunk(directory, visualIds, new ushort[cells]));
                nextOffset += (uint)(visualBytes + cells);
            }
        }

        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = width,
            HardwareHeight = height,
            MetatileWidth = metatileWidth,
            MetatileHeight = metatileHeight,
            ChunkColumns = chunkColumns,
            ChunkRows = chunkRows,
            VisualMetatileCount = metatiles,
            CollisionProfileCount = 1,
            VisualIdBytes = visualIdBytes,
            CollisionIdBytes = 1,
            TargetCellStride = 2,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = nextOffset,
        };
        return WorldPackSerializer.Serialize(new WorldPack(
            descriptor,
            [new WorldPackCollisionProfile(Enumerable.Repeat(WorldTileFlags.Empty, metatileCells).ToArray())],
            expansions,
            chunks));
    }
}
