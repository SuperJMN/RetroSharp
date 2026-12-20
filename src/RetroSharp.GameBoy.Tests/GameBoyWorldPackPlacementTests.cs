namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using Xunit;

public sealed class GameBoyPayloadPlacementTests
{
    // On a cartridge with a mapper, a world gets a column plane to copy its edges from, unless an
    // edge would read past the world in it (#1065). A column holds the world's rows and no more, so on a
    // world of 8 rows the screen below it keeps the empty tile (#2047); a row holds 21 columns, more than a
    // world of 16 has. Each edge shows only the world's own tiles, and the blank tile right of a world narrower
    // than the screen (#3523), while the camera walks to the world's far end.
    [Theory]
    [InlineData(256, 8, 236 * 8, 0)]
    [InlineData(16, 40, 0, 22 * 8)]
    public void A_world_narrower_or_shorter_than_an_edge_shows_only_its_own_tiles(int width, int height, int targetX, int targetY)
    {
        var directory = WriteStripedWorld(width, height);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            $$"""
            void Main() {
                Video.Init();
                Scene.Load("world.tmj");
                Camera.Init({{width}}, 0, {{height}});
                i16 cameraX = 0;
                i16 cameraY = 0;
                while (true) {
                    Video.WaitVBlank();
                    Camera.SetPosition(cameraX, cameraY);
                    Camera.Apply();
                }
            }
            """,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: GameBoyBankCrossing.Mbc1);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var map = GameBoyTiledMapImporter.Load(Path.Combine(directory, "world.tmj"));
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        cpu.SetWram(variables["cameraX"].Address, (byte)targetX);
        cpu.SetWram((ushort)(variables["cameraX"].Address + 1), (byte)(targetX >> 8));
        cpu.SetWram(variables["cameraY"].Address, (byte)targetY);
        var rested = 0;
        for (var frame = 0; frame < 1000 && rested < 4; frame++)
        {
            cpu.RunPhysicalFrame();
            rested = cpu.IoRegister(0xFF43) == (byte)targetX && cpu.IoRegister(0xFF42) == (byte)targetY ? rested + 1 : 0;
        }

        Assert.True(rested == 4, $"The camera did not come to rest at ({targetX}, {targetY}).");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        for (var row = targetY / 8; row < targetY / 8 + 18; row++)
        {
            for (var column = targetX / 8; column < targetX / 8 + 20; column++)
            {
                var shown = cpu.Vram((ushort)(0x9800 + row % 32 * 32 + column % 32));
                var expected = row < height && column < width ? map.WorldTileIds[row * width + column] : 0;
                Assert.True(shown == expected, $"World tile ({column}, {row}) on the screen shows {shown}, not {expected}.");
            }
        }
    }

    [Fact]
    public void Compiled_collision_plane_supports_any_static_world_that_fits_one_bank()
    {
        var plan = GameBoyWorldPackRuntimePlan.Create(
            CreateSyntheticWorldPackWithDimensions(248, 40),
            singleWorldRepeatsHorizontally: false,
            enableCompiledCollisionPlane: true);

        var flags = Assert.IsType<byte[]>(plan.CollisionFlags);
        Assert.Equal(248 * 40, flags.Length);
        for (var x = 0; x < plan.Pack.Descriptor.HardwareWidth; x++)
        {
            for (var y = 0; y < plan.Pack.Descriptor.HardwareHeight; y++)
            {
                Assert.Equal(
                    (byte)plan.Pack.CollisionAt(x, y),
                    flags[x * plan.Pack.Descriptor.HardwareHeight + y]);
            }
        }
    }

    [Fact]
    public void Compiled_collision_plane_falls_back_to_generic_runtime_above_one_bank()
    {
        var plan = GameBoyWorldPackRuntimePlan.Create(
            CreateSyntheticWorldPackWithDimensions(256, 72),
            singleWorldRepeatsHorizontally: false,
            enableCompiledCollisionPlane: true);

        Assert.Null(plan.CollisionFlags);
    }

    [Fact]
    public void Full_stage_fixture_keeps_the_column_plane_in_a_distinct_bank_when_it_does_not_fit_after_the_world_pack()
    {
        var mapPath = FullStage1ValidationFixture.MapPath;
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            mapPath,
            GameBoyBackgroundImage.FirstTile);
        var originalSerializedBytes = canonical.SerializedBytes.ToArray();
        const string source = """
            SpriteAsset Player = Sprite.Asset("../../../samples/shared/platformer-assets/sprites/pilot-player.png", 18, 32);
            MusicAsset Theme = Music.Asset("../../../samples/shared/platformer-assets/music/runner.vgz");
            void Main() {
                Video.Init();
                Scene.Load("assets/stage1.tmx");
                Camera.Init(312, 10, 30);
                Audio.Init();
                Music.Play(Theme);
                i16 cameraX = 0;
                while (true) {
                    Video.WaitVBlank();
                    Camera.Apply();
                    Audio.Update();
                    Input.Poll();
                    if (Input.IsDown(Button.Right)) {
                        cameraX = 8;
                    }
                    Camera.SetPosition(cameraX, 80);
                }
            }
            """;

        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            FullStage1ValidationFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var columnPlaneSegment = Assert.Single(
            result.Report.Segments,
            segment => segment.Owner == "worldpack-column-plane:default");
        var expectedColumnTiles = CreateColumnMajorHardwareTiles(canonical.Pack);

        Assert.True(originalSerializedBytes.Length + expectedColumnTiles.Length > 16 * 1024);
        Assert.Equal("gb-simple-mbc1-current", result.Report.SelectedProfile);
        Assert.Equal(originalSerializedBytes.Length, packSegment.Length);
        Assert.Equal(expectedColumnTiles.Length, columnPlaneSegment.Length);
        Assert.NotEqual(packSegment.Bank, columnPlaneSegment.Bank);
        Assert.True(packSegment.PhysicalStart + packSegment.Length <= columnPlaneSegment.PhysicalStart);
        Assert.Equal(
            originalSerializedBytes,
            result.Rom.AsSpan(packSegment.PhysicalStart, packSegment.Length).ToArray());
        Assert.Equal(
            expectedColumnTiles,
            result.Rom.AsSpan(columnPlaneSegment.PhysicalStart, columnPlaneSegment.Length).ToArray());
        Assert.Equal(originalSerializedBytes, canonical.SerializedBytes);
        Assert.DoesNotContain(
            result.Report.Segments,
            segment => segment.Owner == "worldpack-collision-plane:default");
    }

    [Fact]
    public void Full_stage_collision_queries_emit_a_distinct_compiled_flags_plane()
    {
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            Path.Combine(DiagonalScrollCadenceFixture.Directory, "assets", "maps", "stage1.tmx"),
            GameBoyBackgroundImage.FirstTile);
        var result = DiagonalScrollCadenceFixture.CompileGameBoy();
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var columnPlaneSegment = Assert.Single(
            result.Report.Segments,
            segment => segment.Owner == "worldpack-column-plane:default");
        var collisionPlaneSegment = Assert.Single(
            result.Report.Segments,
            segment => segment.Owner == "worldpack-collision-plane:default");
        var expectedFlags = Enumerable.Range(0, canonical.Pack.Descriptor.HardwareWidth)
            .SelectMany(x => Enumerable.Range(0, canonical.Pack.Descriptor.HardwareHeight)
                .Select(y => (byte)canonical.Pack.CollisionAt(x, y)))
            .ToArray();

        Assert.Equal(12_480, expectedFlags.Length);
        Assert.Equal(expectedFlags.Length, collisionPlaneSegment.Length);
        Assert.NotEqual(packSegment.Bank, collisionPlaneSegment.Bank);
        Assert.NotEqual(columnPlaneSegment.Bank, collisionPlaneSegment.Bank);
        Assert.Equal(0x4000, collisionPlaneSegment.CpuAddress);
        Assert.Equal(
            expectedFlags,
            result.Rom.AsSpan(collisionPlaneSegment.PhysicalStart, collisionPlaneSegment.Length).ToArray());
        Assert.Contains(
            GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel,
            result.Report.FixedSymbols.Keys);
    }

    [Fact]
    public void Pack_relative_offsets_continue_across_a_16_kib_window()
    {
        var bytes = Enumerable.Range(0, 16 * 1024 + 37).Select(value => (byte)value).ToArray();

        var placement = GameBoyPayloadPlacement.Create(
            baseBank: 3,
            baseAddress: 0x7FF0,
            bytes,
            directoryBytes: new byte[16]);

        Assert.Equal(
            [
                new GameBoyPayloadSegment(0, 3, 0x7FF0, 16),
                new GameBoyPayloadSegment(16, 4, 0x4000, 16 * 1024),
                new GameBoyPayloadSegment(16 * 1024 + 16, 5, 0x4000, 21),
            ],
            placement.Segments);
        Assert.Equal(new GameBoyFarAddress(3, 0x7FF0), placement.TranslateOffset(0));
        Assert.Equal(new GameBoyFarAddress(4, 0x4000), placement.TranslateOffset(16));
        Assert.Equal(new GameBoyFarAddress(5, 0x4014), placement.TranslateOffset(bytes.Length - 1));
        Assert.Equal(new GameBoyFarAddress(5, 0x4015), new GameBoyFarAddress(placement.Directory.Bank, placement.Directory.Address));
    }

    [Fact]
    public void Synthetic_serialized_pack_crosses_final_mbc1_banks_without_overlap()
    {
        var serialized = CreateSyntheticWorldPack();
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: serialized,
            programCapacity: GameBoyBankCrossing.Mbc1);
        GameBoyBankCrossing.AssertMbc1(result);
        var packSegments = result.Report.Segments
            .Where(segment => segment.Owner == "worldpack:default")
            .OrderBy(segment => segment.PhysicalStart)
            .ToArray();

        Assert.Equal("gb-simple-mbc1-current", result.Report.SelectedProfile);
        Assert.Equal(1, result.Rom[0x147]);
        Assert.True(packSegments.Length >= 2);
        Assert.True(packSegments.Select(segment => segment.Bank).Distinct().Count() >= 2);
        Assert.Equal(
            serialized,
            packSegments.SelectMany(segment => result.Rom.AsSpan(segment.PhysicalStart, segment.Length).ToArray()).ToArray());

        var ordered = result.Report.Segments.OrderBy(segment => segment.PhysicalStart).ToArray();
        Assert.All(
            ordered.Zip(ordered.Skip(1)),
            pair => Assert.True(
                pair.First.PhysicalStart + pair.First.Length <= pair.Second.PhysicalStart,
                $"{pair.First.Owner} overlaps {pair.Second.Owner}"));
    }

    [Fact]
    public void Data_only_mbc1_build_initializes_the_banking_foundation()
    {
        var serialized = CreateSyntheticWorldPack(chunkColumns: 256);

        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: serialized);
        var cpu = new GameBoyTestCpu(result.Rom);

        cpu.RunFrames(2);

        Assert.Equal("gb-simple-mbc1-current", result.Report.SelectedProfile);
        Assert.Equal(1, result.Rom[0x147]);
        Assert.Equal(1, cpu.CurrentRomBank);
        Assert.Equal(1, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(0, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
    }

    [Fact]
    public void Packed_world_coexists_with_bgm_and_sfx_in_disjoint_reported_ranges()
    {
        var directory = FullStage1ValidationFixture.Directory;
        var mapPath = FullStage1ValidationFixture.MapPath;
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            mapPath,
            GameBoyBackgroundImage.FirstTile);
        var source = """
            MusicAsset Theme = Music.Asset("../../../samples/shared/platformer-assets/music/runner.vgz");
            SfxAsset Jump = Sfx.Asset("../../../samples/shared/platformer-assets/sfx/jump.gb.vgm");
            void Main() {
                Scene.Load("assets/stage1.tmx");
                Audio.Init();
                Music.Play(Theme);
                Sfx.Play(Jump);
                while (true) {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;

        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: canonical.SerializedBytes,
            programCapacity: GameBoyBankCrossing.Mbc1);
        GameBoyBankCrossing.AssertMbc1(result);
        var packSegments = result.Report.Segments.Where(item => item.Owner == "worldpack:default").ToArray();
        var bgmSegments = result.Report.Segments.Where(item => item.Owner == "bgm:Theme").ToArray();
        var sfxSegments = result.Report.Segments.Where(item => item.Owner == "sfx:Jump").ToArray();

        Assert.Equal("gb-simple-mbc1-current", result.Report.SelectedProfile);
        var themePath = TestRepository.File("samples/shared/platformer-assets/music/runner.gb.vgz");
        var theme = GameBoyMusicAssetCompiler.CompileLog("Theme", themePath, VgmImporter.Import(themePath, VgmChip.GameBoyDmg));
        Assert.Equal(
            theme.Data,
            bgmSegments.OrderBy(item => item.PhysicalStart)
                .SelectMany(item => result.Rom.AsSpan(item.PhysicalStart, item.Length).ToArray())
                .ToArray());
        Assert.InRange(sfxSegments.Sum(item => item.Length), 1, 1_024);
        Assert.Equal(
            canonical.SerializedBytes,
            packSegments.OrderBy(item => item.PhysicalStart)
                .SelectMany(item => result.Rom.AsSpan(item.PhysicalStart, item.Length).ToArray())
                .ToArray());
        var inlineProgramEnd = result.Report.Segments
            .Where(item => item.Owner is "program" or "fixed-bank/header")
            .Max(item => item.PhysicalStart + item.Length);
        Assert.True(packSegments.Min(item => item.PhysicalStart) >= inlineProgramEnd);
        Assert.True(bgmSegments.Min(item => item.PhysicalStart) >= packSegments.Max(item => item.PhysicalStart + item.Length));
        AssertReportedSegmentsDoNotOverlap(result.Report);

        var cpu = new GameBoyTestCpu(result.Rom);
        Assert.Equal(4, cpu.RunUntilRegisterWrites(0xFF14, count: 4, maxInstructions: 50_000_000).Count);
    }

    [Fact]
    public void Explicit_raw_world_keeps_the_rom_only_golden_and_has_no_pack_segment()
    {
        const string source = """
            void DefineWorld() {
                Scene.Column(0, 0, 4);
                Scene.Column(1, 0, 4);
                Scene.Column(2, 0, 4);
                Scene.Flags(0, 0, 1);
                Scene.Flags(1, 0, 1);
                Scene.Flags(2, 0, 1);
                Scene.Map(3, 11, 2);
                Camera.Init(3, 11, 2);
            }

            void Main() {
                DefineWorld();
                i16 footY = 16;
                i16 hit = Camera.AabbTiles(72, footY - 8, 16, 16, 1);
                i16 hitTop = Camera.AabbHitTop(72, footY - 8, 16, 16, 1);
            }
            """;

        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        Assert.DoesNotContain(result.Report.Segments, item => item.Owner == "worldpack:default");
        Assert.Contains(result.Report.Segments, item => item.Owner == "map-data:default");
    }

    [Fact]
    public void Small_world_load_embeds_the_canonical_pack_and_stays_rom_only()
    {
        var directory = TestRepository.Path("samples/actor-framework");
        const string source = """
            void Main() {
                Scene.Load("assets/maps/actors.tmj");
            }
            """;
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            Path.Combine(directory, "assets", "maps", "actors.tmj"),
            GameBoyBackgroundImage.FirstTile);

        var first = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var second = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var segment = Assert.Single(first.Report.Segments, item => item.Owner == "worldpack:default");

        Assert.Equal("gb-rom-only-current", first.Report.SelectedProfile);
        Assert.Equal(32 * 1024, first.Rom.Length);
        Assert.Equal(0, first.Rom[0x147]);
        Assert.Equal(canonical.SerializedBytes.Length, segment.Length);
        Assert.Equal(canonical.SerializedBytes, first.Rom.AsSpan(segment.PhysicalStart, segment.Length).ToArray());
        Assert.Equal(first.Rom, second.Rom);
        Assert.Equal(first.Report.SelectedProfile, second.Report.SelectedProfile);
        Assert.Equal(first.Report.RomSize, second.Report.RomSize);
        Assert.Equal(first.Report.Segments, second.Report.Segments);
        Assert.Equal(first.Report.OccupiedBanks, second.Report.OccupiedBanks);
    }

    // A one-layer world whose cell (x, y) shows runner tile (x + y) mod 6, so neighbouring columns
    // and rows differ on every tile.
    private static string WriteStripedWorld(int width, int height)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var tilesets = TestRepository.Path("samples/shared/platformer-assets/tilesets");
        File.Copy(Path.Combine(tilesets, "runner-tiles.tsj"), Path.Combine(directory, "runner-tiles.tsj"));
        File.Copy(Path.Combine(tilesets, "runner-tiles.png"), Path.Combine(directory, "runner-tiles.png"));
        var background = string.Join(',', Enumerable.Range(0, width * height).Select(index => 1 + ((index % width) + (index / width)) % 6));
        var world = string.Join(',', Enumerable.Repeat(0, width * height));
        File.WriteAllText(Path.Combine(directory, "world.tmj"), $$"""
            {
              "type": "map", "orientation": "orthogonal", "infinite": false,
              "width": {{width}}, "height": {{height}}, "tilewidth": 8, "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [ { "firstgid": 1, "source": "runner-tiles.tsj" } ],
              "layers": [
                { "type": "tilelayer", "name": "background", "width": {{width}}, "height": {{height}}, "data": [{{background}}] },
                { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{world}}] }
              ]
            }
            """);
        return directory;
    }

    private static void AssertReportedSegmentsDoNotOverlap(GameBoyRomBuildReport report)
    {
        var ordered = report.Segments.OrderBy(segment => segment.PhysicalStart).ToArray();
        Assert.All(
            ordered.Zip(ordered.Skip(1)),
            pair => Assert.True(
                pair.First.PhysicalStart + pair.First.Length <= pair.Second.PhysicalStart,
                $"{pair.First.Owner} overlaps {pair.Second.Owner}"));
    }

    private static byte[] CreateColumnMajorHardwareTiles(WorldPack pack)
    {
        var descriptor = pack.Descriptor;
        var result = new byte[checked(descriptor.HardwareWidth * descriptor.HardwareHeight)];
        for (var x = 0; x < descriptor.HardwareWidth; x++)
        {
            for (var y = 0; y < descriptor.HardwareHeight; y++)
            {
                result[x * descriptor.HardwareHeight + y] = pack.TargetCellAt(x, y)[0];
            }
        }

        return result;
    }

    private static byte[] CreateSyntheticWorldPackWithDimensions(int hardwareWidth, int hardwareHeight)
    {
        var chunkColumns = (hardwareWidth + 7) / 8;
        var chunkRows = (hardwareHeight + 7) / 8;
        var chunkCount = chunkColumns * chunkRows;
        var collisionProfilesOffset = (uint)WorldPackDescriptor.V1HeaderBytes;
        var targetExpansionsOffset = collisionProfilesOffset + 2;
        var directoryOffset = targetExpansionsOffset + 2;
        var chunkDataOffset = directoryOffset + (uint)(chunkCount * WorldPackDescriptor.V1DirectoryEntryBytes);
        var nextOffset = chunkDataOffset;
        var chunks = new List<WorldPackChunk>(chunkCount);
        for (var chunk = 0; chunk < chunkCount; chunk++)
        {
            var width = Math.Min(8, hardwareWidth - chunk % chunkColumns * 8);
            var height = Math.Min(8, hardwareHeight - chunk / chunkColumns * 8);
            var cellsPerChunk = checked((ushort)(width * height));
            var ids = Enumerable.Range(0, cellsPerChunk).Select(index => (ushort)(index & 1)).ToArray();
            var directory = new WorldPackChunkDirectoryEntry(
                nextOffset,
                cellsPerChunk,
                cellsPerChunk,
                nextOffset + cellsPerChunk,
                cellsPerChunk,
                cellsPerChunk,
                checked((byte)width),
                checked((byte)height),
                WorldPackCodec.Raw,
                WorldPackCodec.Raw);
            chunks.Add(new WorldPackChunk(directory, ids, ids));
            nextOffset += (uint)(cellsPerChunk * 2);
        }

        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = hardwareWidth,
            HardwareHeight = hardwareHeight,
            MetatileWidth = 1,
            MetatileHeight = 1,
            ChunkColumns = chunkColumns,
            ChunkRows = chunkRows,
            VisualMetatileCount = 2,
            CollisionProfileCount = 2,
            VisualIdBytes = 1,
            CollisionIdBytes = 1,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = nextOffset,
        };
        var pack = new WorldPack(
            descriptor,
            [
                new WorldPackCollisionProfile([WorldTileFlags.Empty]),
                new WorldPackCollisionProfile([WorldTileFlags.Solid]),
            ],
            new byte[] { 0, 1 },
            chunks);
        return WorldPackSerializer.Serialize(pack);
    }

    private static byte[] CreateSyntheticWorldPack(int chunkColumns = 128)
    {
        const int cellsPerChunk = 64;
        var collisionProfilesOffset = (uint)WorldPackDescriptor.V1HeaderBytes;
        var targetExpansionsOffset = collisionProfilesOffset + 2;
        var directoryOffset = targetExpansionsOffset + 2;
        var chunkDataOffset = directoryOffset + chunkColumns * WorldPackDescriptor.V1DirectoryEntryBytes;
        var nextOffset = (uint)chunkDataOffset;
        var ids = Enumerable.Range(0, cellsPerChunk).Select(index => (ushort)(index & 1)).ToArray();
        var chunks = new List<WorldPackChunk>(chunkColumns);
        for (var chunk = 0; chunk < chunkColumns; chunk++)
        {
            var directory = new WorldPackChunkDirectoryEntry(
                nextOffset,
                cellsPerChunk,
                cellsPerChunk,
                nextOffset + cellsPerChunk,
                cellsPerChunk,
                cellsPerChunk,
                8,
                8,
                WorldPackCodec.Raw,
                WorldPackCodec.Raw);
            chunks.Add(new WorldPackChunk(directory, ids, ids));
            nextOffset += cellsPerChunk * 2;
        }

        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = chunkColumns * 8,
            HardwareHeight = 8,
            MetatileWidth = 1,
            MetatileHeight = 1,
            ChunkColumns = chunkColumns,
            ChunkRows = 1,
            VisualMetatileCount = 2,
            CollisionProfileCount = 2,
            VisualIdBytes = 1,
            CollisionIdBytes = 1,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = (uint)chunkDataOffset,
            PackLength = nextOffset,
        };
        var pack = new WorldPack(
            descriptor,
            [
                new WorldPackCollisionProfile([WorldTileFlags.Empty]),
                new WorldPackCollisionProfile([WorldTileFlags.Solid]),
            ],
            new byte[] { 0, 1 },
            chunks);
        var serialized = WorldPackSerializer.Serialize(pack);
        Assert.True(serialized.Length > 16 * 1024);
        return serialized;
    }
}
