namespace RetroSharp.GameBoy.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using Xunit;

public sealed class GameBoyWorldPackReaderTests
{
    [Fact]
    public void Packed_collision_reference_links_the_worldpack_without_legacy_rows()
    {
        var directory = FullStage1ValidationFixture.Directory;
        const string source = """
            void Main() {
                Scene.Load("assets/stage1.tmx");
                Camera.Init(176, 0, 30);
                i16 footY = 160;
                i16 hitTop = Camera.AabbHitTop(72, footY - 4, 16, 12, 1);
            }
            """;

        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        Assert.Contains(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        Assert.DoesNotContain(result.Report.Segments, segment => segment.Owner == "map-data:default");
        Assert.InRange(result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel], 0x0150, 0x3FFF);
        Assert.InRange(result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualDecodeLabel], 0x0150, 0x3FFF);
        Assert.InRange(result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualLookupLabel], 0x0150, 0x3FFF);
        Assert.InRange(result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionDecodeLabel], 0x0150, 0x3FFF);
        Assert.InRange(result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel], 0x0150, 0x3FFF);
    }

    [Fact]
    public void Collision_lookup_returns_packed_flags_and_never_writes_visual_slots()
    {
        var directory = FullStage1ValidationFixture.Directory;
        var mapPath = FullStage1ValidationFixture.MapPath;
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            mapPath,
            GameBoyBackgroundImage.FirstTile);
        var cell = Enumerable.Range(
                0,
                canonical.Pack.Descriptor.HardwareWidth * canonical.Pack.Descriptor.HardwareHeight)
            .First(index => canonical.Pack.CollisionAt(
                index % canonical.Pack.Descriptor.HardwareWidth,
                index / canonical.Pack.Descriptor.HardwareWidth) != WorldTileFlags.Empty);
        var hardwareX = cell % canonical.Pack.Descriptor.HardwareWidth;
        var hardwareY = cell / canonical.Pack.Descriptor.HardwareWidth;
        var source = """
            void Main() {
                Scene.Load("assets/stage1.tmx");
                while (true) {
                    Video.WaitVBlank();
                }
            }
            """;
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: GameBoyBankCrossing.MainInBank1);
        GameBoyBankCrossing.AssertProgramBanks(result, switchableBanks: 1);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(result, "worldpack:default");
        var runtimeLayout = GameBoyWorldPackRuntimeLayout.Create(
            canonical.Pack.Descriptor.VisualIdBytes,
            canonical.Pack.Descriptor.CollisionIdBytes,
            stagingBase: result.RamBlock("world_pack_staging").Address);
        var cpu = new GameBoyTestCpu(result.Rom);
        cpu.SetCurrentRomBank(3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, 3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank, 9);
        foreach (var slot in runtimeLayout.VisualSlots)
        {
            for (var address = slot.Start; address < slot.EndExclusive; address++)
            {
                cpu.SetWram(address, 0xA5);
            }
        }

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            checked((ushort)hardwareX),
            checked((ushort)hardwareY));
        var firstLookupBankWrites = cpu.RomBankWrites.Count;
        var cachedLookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            checked((ushort)hardwareX),
            checked((ushort)hardwareY));
        var cachedLookupBankWrites = cpu.RomBankWrites.Count - firstLookupBankWrites;

        Assert.Equal(WorldPackRuntimeResult.Success, lookup.Status);
        Assert.Equal((byte)canonical.Pack.CollisionAt(hardwareX, hardwareY), lookup.Value);
        Assert.Equal(lookup, cachedLookup);
        Assert.True(cachedLookupBankWrites < firstLookupBankWrites);
        Assert.Equal(3, cpu.CurrentRomBank);
        Assert.Equal(3, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(9, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.All(runtimeLayout.VisualSlots, slot =>
            Assert.All(Enumerable.Range(slot.Start, slot.Length), address => Assert.Equal(0xA5, cpu.Wram((ushort)address))));
    }

    [Theory]
    [InlineData(false, WorldPackCodec.Raw)]
    [InlineData(true, WorldPackCodec.ElementRle)]
    public void Forced_raw_and_rle_collision_chunks_decode_exactly(bool repeated, WorldPackCodec expectedCodec)
    {
        var fixture = CreateSingleChunkFixture(repeated);
        Assert.Equal(expectedCodec, fixture.Pack.Chunks[0].Directory.CollisionCodec);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var cpu = new GameBoyTestCpu(result.Rom);
        var runtimeLayout = GameBoyWorldPackRuntimeLayout.Create(1, 1, stagingBase: result.RamBlock("world_pack_staging").Address);
        foreach (var slot in runtimeLayout.CollisionSlots)
        {
            for (var address = slot.Start; address < slot.EndExclusive; address++)
            {
                cpu.SetWram(address, 0xA5);
            }
        }

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            hardwareX: 3,
            hardwareY: 4);

        Assert.True(
            lookup.Status == WorldPackRuntimeResult.Success,
            $"Collision lookup failed with {lookup.Status}; cell={cpu.Wram(0xC1F5)}, id={cpu.Wram(0xC1F2):X2}{cpu.Wram(0xC1F1):X2}, stored={cpu.Wram(0xC1F6)}, codec={cpu.Wram(0xC1F0)}.");
        Assert.Equal((byte)fixture.Pack.CollisionAt(3, 4), lookup.Value);
        if (expectedCodec == WorldPackCodec.Raw)
        {
            Assert.All(runtimeLayout.CollisionSlots, slot =>
                Assert.All(Enumerable.Range(slot.Start, slot.Length), address => Assert.Equal(0xA5, cpu.Wram((ushort)address))));
            Assert.Equal(0, cpu.Wram(result.RamAddress("collision.DecodeCountLow")));
        }
        else
        {
            Assert.Equal(
                fixture.Pack.Chunks[0].CollisionProfileIds.Select(id => (byte)id),
                Enumerable.Range(0, 64).Select(offset => cpu.Wram((ushort)(runtimeLayout.CollisionSlots[0].Start + offset))));
            Assert.Equal(1, cpu.Wram(result.RamAddress("collision.DecodeCountLow")));
        }
    }

    [Theory]
    [InlineData(false, WorldPackCodec.Raw)]
    [InlineData(true, WorldPackCodec.ElementRle)]
    public void Two_byte_collision_lookup_crosses_an_mbc1_window_for_raw_and_rle(
        bool repeated,
        WorldPackCodec expectedCodec)
    {
        var fixture = CreateTwoByteCrossBankCollisionFixture(repeated);
        Assert.Equal(expectedCodec, fixture.Pack.Chunks[0].Directory.CollisionCodec);
        var targetCellIndex = repeated ? 2 : 49;
        Assert.Equal((ushort)256, fixture.Pack.Chunks[0].CollisionProfileIds[targetCellIndex]);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegments = result.Report.Segments.Where(segment => segment.Owner == "worldpack:default").ToArray();
        Assert.NotEmpty(packSegments);
        var encodedIdOffset = fixture.Pack.Chunks[0].Directory.CollisionOffset
            + (expectedCodec == WorldPackCodec.ElementRle ? 5u : 49u * 2u);
        var firstIdPhysicalAddress = packSegments[0].PhysicalStart + checked((int)encodedIdOffset);
        Assert.Equal(0x7FFF, firstIdPhysicalAddress);
        var cpu = new GameBoyTestCpu(result.Rom);
        var validationStatus = cpu.RunWorldPackDecode(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualDecodeLabel],
            chunkIndex: 0,
            slot: 0);
        Assert.Equal(WorldPackRuntimeResult.Success, validationStatus);
        var bankWritesBeforeLookup = cpu.RomBankWrites.Count;
        var hardwareX = repeated ? (ushort)6 : (ushort)3;
        var hardwareY = repeated ? (ushort)0 : (ushort)6;

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            hardwareX,
            hardwareY);

        Assert.Equal(WorldPackRuntimeResult.Success, lookup.Status);
        Assert.Equal((byte)fixture.Pack.CollisionAt(hardwareX, hardwareY), lookup.Value);
        Assert.Equal(
            expectedCodec == WorldPackCodec.ElementRle ? 1 : 0,
            cpu.Wram(result.RamAddress("collision.DecodeCountLow")));
        Assert.Contains(
            cpu.RomBankWrites.Skip(bankWritesBeforeLookup),
            write => write.SelectedBank == 2);
    }

    [Fact]
    public void Repeated_rle_collision_queries_in_one_chunk_decode_once()
    {
        var fixture = CreateSingleChunkFixture(repeated: true);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var cpu = new GameBoyTestCpu(result.Rom);
        var entry = result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel];

        var first = cpu.RunWorldPackCollisionLookup(entry, hardwareX: 0, hardwareY: 0);
        var second = cpu.RunWorldPackCollisionLookup(entry, hardwareX: 7, hardwareY: 7);

        Assert.Equal(WorldPackRuntimeResult.Success, first.Status);
        Assert.Equal(WorldPackRuntimeResult.Success, second.Status);
        Assert.Equal(
            1,
            cpu.Wram(result.RamAddress("collision.DecodeCountLow"))
            | cpu.Wram(result.RamAddress("collision.DecodeCountHigh")) << 8);
    }

    [Fact]
    public void Rle_collision_cache_retains_two_chunks_and_replaces_them_round_robin()
    {
        var fixture = CreateThreeChunkRleFixture();
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var cpu = new GameBoyTestCpu(result.Rom);
        var entry = result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel];

        AssertLookup(0, 0, WorldTileFlags.Solid, expectedDecodes: 1);
        AssertLookup(8, 0, WorldTileFlags.Hazard, expectedDecodes: 2);
        AssertLookup(1, 1, WorldTileFlags.Solid, expectedDecodes: 2);
        AssertLookup(16, 0, WorldTileFlags.Platform, expectedDecodes: 3);
        AssertLookup(0, 0, WorldTileFlags.Solid, expectedDecodes: 4);
        AssertLookup(9, 1, WorldTileFlags.Hazard, expectedDecodes: 5);

        void AssertLookup(ushort x, ushort y, WorldTileFlags expected, int expectedDecodes)
        {
            var lookup = cpu.RunWorldPackCollisionLookup(entry, x, y);
            Assert.Equal(WorldPackRuntimeResult.Success, lookup.Status);
            Assert.Equal((byte)expected, lookup.Value);
            Assert.Equal(
                expectedDecodes,
                cpu.Wram(result.RamAddress("collision.DecodeCountLow"))
                | cpu.Wram(result.RamAddress("collision.DecodeCountHigh")) << 8);
        }
    }

    [Fact]
    public void Malformed_rle_replacement_never_exposes_the_replaced_slot_under_its_old_tag()
    {
        var fixture = CreateThreeChunkRleFixture();
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();
        var cpu = new GameBoyTestCpu(rom);
        var entry = result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel];

        Assert.Equal(WorldPackRuntimeResult.Success, cpu.RunWorldPackCollisionLookup(entry, 0, 0).Status);
        Assert.Equal(WorldPackRuntimeResult.Success, cpu.RunWorldPackCollisionLookup(entry, 8, 0).Status);
        rom[packSegment.PhysicalStart + checked((int)fixture.Pack.Chunks[2].Directory.CollisionOffset)] = 0xFF;
        Assert.Equal(WorldPackRuntimeResult.Malformed, cpu.RunWorldPackCollisionLookup(entry, 16, 0).Status);

        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache0Valid")));
        Assert.Equal(1, cpu.Wram(result.RamAddress("collision.Cache1Valid")));
        var replacedChunk = cpu.RunWorldPackCollisionLookup(entry, 0, 0);
        Assert.Equal(WorldPackRuntimeResult.Success, replacedChunk.Status);
        Assert.Equal((byte)WorldTileFlags.Solid, replacedChunk.Value);
        Assert.Equal(4, cpu.Wram(result.RamAddress("collision.DecodeCountLow")));
    }

    [Fact]
    public void Explicit_collision_decode_invalidates_lookup_slot_tags()
    {
        var fixture = CreateThreeChunkRleFixture();
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var cpu = new GameBoyTestCpu(result.Rom);
        var lookupEntry = result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel];
        var decodeEntry = result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionDecodeLabel];

        Assert.Equal(WorldPackRuntimeResult.Success, cpu.RunWorldPackCollisionLookup(lookupEntry, 0, 0).Status);
        Assert.Equal(1, cpu.Wram(result.RamAddress("collision.Cache0Valid")));

        Assert.Equal(WorldPackRuntimeResult.Success, cpu.RunWorldPackDecode(decodeEntry, chunkIndex: 2, slot: 0));

        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache0Valid")));
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache1Valid")));
        Assert.Equal(WorldPackRuntimeResult.Success, cpu.RunWorldPackCollisionLookup(lookupEntry, 1, 0).Status);
        Assert.Equal(2, cpu.Wram(result.RamAddress("collision.DecodeCountLow")));
    }

    [Fact]
    public void Complete_stage1_compiled_collision_lookup_is_bounded_and_restores_the_live_bank()
    {
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            Path.Combine(DiagonalScrollCadenceFixture.Directory, "assets", "maps", "stage1.tmx"),
            GameBoyBackgroundImage.FirstTile);
        var result = DiagonalScrollCadenceFixture.CompileGameBoy();
        var cpu = new GameBoyTestCpu(result.Rom)
        {
            CycleAccurateLy = true,
        };
        var entry = result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel];
        var validation = cpu.RunFarReadSubroutine(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackValidateLabel],
            cpu.CurrentRomBank,
            address: 0,
            maxInstructions: 5_000_000);

        Assert.Equal((byte)WorldPackRuntimeResult.Success, validation.Status);

        var start = cpu.Cycles;
        var entryBank = cpu.CurrentRomBank;
        var entryShadow = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        var first = cpu.RunWorldPackCollisionLookup(entry, hardwareX: 9, hardwareY: 38);
        var firstCycles = cpu.Cycles - start;
        start = cpu.Cycles;
        var adjacent = cpu.RunWorldPackCollisionLookup(entry, hardwareX: 10, hardwareY: 38);
        var adjacentCycles = cpu.Cycles - start;
        start = cpu.Cycles;
        var repeatedCell = cpu.RunWorldPackCollisionLookup(entry, hardwareX: 10, hardwareY: 38);
        var repeatedCellCycles = cpu.Cycles - start;
        start = cpu.Cycles;
        var revisited = cpu.RunWorldPackCollisionLookup(entry, hardwareX: 9, hardwareY: 38);
        var revisitedCycles = cpu.Cycles - start;

        Assert.Equal(WorldPackRuntimeResult.Success, first.Status);
        Assert.Equal(WorldPackRuntimeResult.Success, adjacent.Status);
        Assert.Equal(WorldPackRuntimeResult.Success, revisited.Status);
        Assert.Equal((byte)canonical.Pack.CollisionAt(9, 38), first.Value);
        Assert.Equal((byte)canonical.Pack.CollisionAt(10, 38), adjacent.Value);
        for (var hardwareY = 35; hardwareY < 40; hardwareY++)
        {
            for (var hardwareX = 0; hardwareX < 24; hardwareX++)
            {
                var lookup = cpu.RunWorldPackCollisionLookup(
                    entry,
                    checked((ushort)hardwareX),
                    checked((ushort)hardwareY));
                Assert.True(
                    lookup.Status == WorldPackRuntimeResult.Success
                    && lookup.Value == (byte)canonical.Pack.CollisionAt(hardwareX, hardwareY),
                    $"Packed collision mismatch at ({hardwareX},{hardwareY}): status={lookup.Status}, actual={lookup.Value}, expected={(byte)canonical.Pack.CollisionAt(hardwareX, hardwareY)}.");
            }
        }
        Assert.Equal(entryBank, cpu.CurrentRomBank);
        Assert.Equal(entryShadow, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.All(
            new[] { firstCycles, adjacentCycles, repeatedCellCycles, revisitedCycles },
            cycles => Assert.InRange(cycles, 1, 600));

        var outOfBounds = cpu.RunWorldPackCollisionLookup(entry, hardwareX: 312, hardwareY: 0);
        Assert.Equal(WorldPackRuntimeResult.BoundsError, outOfBounds.Status);
        Assert.Equal(0, outOfBounds.Value);
    }

    // A scene with more than 256 collision patterns reads them by two-byte ids, whose caches take more staging beside the
    // six visual caches of a streaming camera than one-byte ids do: it streams and answers as the same scene does.
    [Fact]
    public void A_streaming_scene_with_more_than_256_collision_patterns_streams_and_answers_like_the_scene_with_fewer()
    {
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            FullStage1ValidationFixture.MapPath,
            GameBoyBackgroundImage.FirstTile);
        var wide = WithMoreCollisionProfiles(canonical.Pack, 257);
        Assert.Equal((1, 2), (wide.Pack.Descriptor.VisualIdBytes, wide.Pack.Descriptor.CollisionIdBytes));
        const string source = """
            void Main() {
                Video.Init();
                Scene.Load("assets/stage1.tmx");
                Camera.Init(312, 0, 32);
                i16 x = 0;
                while (true) {
                    Video.WaitVBlank();
                    Camera.Apply();
                    x += 2;
                    Camera.SetPosition(x, 0);
                }
            }
            """;

        var (narrowBuild, narrowCpu) = Run(canonical.SerializedBytes);
        var (wideBuild, wideCpu) = Run(wide.SerializedBytes);

        var staging = wideBuild.RamBlock("world_pack_staging");
        Assert.Equal(
            staging.EndExclusive,
            GameBoyWorldPackRuntimeLayout.Create(1, 2, staging.Address, Portable2DGameBoyRam.PackedCameraBlock.VisualCacheSlotCount).EdgeSlots[^1].EndExclusive);
        var camera = narrowCpu.Wram(narrowBuild.RamAddress("camera.ScreenLeftColumn"));
        Assert.True(camera > 32, $"The camera reached column {camera}, so the test no longer streams past its first picture.");
        Assert.Equal(camera, wideCpu.Wram(wideBuild.RamAddress("camera.ScreenLeftColumn")));
        Assert.Equal(
            Enumerable.Range(0x9800, 0x400).Select(address => narrowCpu.Vram((ushort)address)),
            Enumerable.Range(0x9800, 0x400).Select(address => wideCpu.Vram((ushort)address)));
        Assert.Empty(wideCpu.VramWrites.Where(write => write.Unsafe));
        foreach (var (x, y) in Enumerable.Range(0, 60).SelectMany(x => Enumerable.Range(30, 10).Select(y => (x, y))))
        {
            var lookup = wideCpu.RunWorldPackCollisionLookup(
                wideBuild.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
                (ushort)x,
                (ushort)y);
            Assert.Equal(((byte)canonical.Pack.CollisionAt(x, y), WorldPackRuntimeResult.Success, x, y), (lookup.Value, lookup.Status, x, y));
        }

        (GameBoyRomBuildResult Build, GameBoyTestCpu Cpu) Run(byte[] world)
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                source,
                FullStage1ValidationFixture.Directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                payloadOverride: world);
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            // The two boots may end a frame apart, so the frames count from the camera's first step.
            var cameraX = build.RamAddress("camera.XLow");
            for (var frame = 0; frame < 10 && cpu.Wram(cameraX) == 0; frame++)
            {
                cpu.RunPhysicalFrame();
            }

            for (var frame = 0; frame < 235; frame++)
            {
                cpu.RunPhysicalFrame();
            }

            return (build, cpu);
        }
    }

    // The same cells beside profiles no cell uses, so the ids take two bytes; a pack holds its profiles sorted.
    private static SerializedWorldPack WithMoreCollisionProfiles(WorldPack pack, int more)
    {
        var descriptor = pack.Descriptor;
        var cells = Enumerable.Range(0, pack.SourceHeight)
            .SelectMany(y => Enumerable.Range(0, pack.SourceWidth).Select(x => (X: x * descriptor.MetatileWidth, Y: y * descriptor.MetatileHeight)))
            .ToArray();
        var metatileCells = descriptor.MetatileWidth * descriptor.MetatileHeight;
        var extra = Enumerable.Range(0, more).Select(index => (IReadOnlyList<WorldTileFlags>)
            [.. Enumerable.Range(0, metatileCells).Select(digit => (WorldTileFlags)((index >> (digit * 3)) & 7))]);
        string Key(IReadOnlyList<WorldTileFlags> flags) => string.Concat(flags.Select(flag => $"{(int)flag:X2}"));
        var profiles = pack.CollisionProfiles.Select(profile => profile.Flags).Concat(extra)
            .DistinctBy(Key)
            .OrderBy(Key, StringComparer.Ordinal)
            .ToArray();
        var places = profiles.Select((flags, id) => (Key: Key(flags), Id: id)).ToDictionary(place => place.Key, place => place.Id);
        return WorldPackSerializer.Build(
            pack.SourceWidth,
            pack.SourceHeight,
            descriptor.MetatileWidth,
            descriptor.MetatileHeight,
            descriptor.VisualMetatileCount,
            [.. cells.Select(cell => pack.VisualIdAt(cell.X, cell.Y))],
            [.. profiles.Select(flags => new WorldPackCollisionProfile(flags))],
            [.. cells.Select(cell => (ushort)places[Key(pack.CollisionProfiles[pack.CollisionProfileIdAt(cell.X, cell.Y)].Flags)])],
            pack.TargetExpansions,
            descriptor.TargetCellStride,
            WorldPackRawPlanes.None);
    }

    [Fact]
    public void Compiled_collision_lookup_falls_back_to_fail_closed_generic_validation()
    {
        var result = DiagonalScrollCadenceFixture.CompileGameBoy();
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();
        rom[packSegment.PhysicalStart] ^= 0xFF;
        var cpu = new GameBoyTestCpu(rom);

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel],
            hardwareX: 9,
            hardwareY: 38);

        Assert.Equal(WorldPackRuntimeResult.Malformed, lookup.Status);
        Assert.Equal(0, lookup.Value);
        Assert.Equal(2, cpu.Wram(result.RamAddress("WorldPack.ValidationState")));
    }

    [Fact]
    public void Malformed_header_fails_before_a_collision_slot_becomes_visible()
    {
        var fixture = CreateSingleChunkFixture(repeated: true);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { u8 marker = 90; }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegment = result.Report.Segments
            .Where(segment => segment.Owner == "worldpack:default")
            .OrderBy(segment => segment.PhysicalStart)
            .First();
        var rom = result.Rom.ToArray();
        rom[packSegment.PhysicalStart] = (byte)'X';
        var cpu = new GameBoyTestCpu(rom);
        var collisionSlot = GameBoyWorldPackRuntimeLayout.Create(1, 1, stagingBase: result.RamBlock("world_pack_staging").Address).CollisionSlots[0];
        for (var address = collisionSlot.Start; address < collisionSlot.EndExclusive; address++)
        {
            cpu.SetWram(address, 0xA5);
        }

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            hardwareX: 0,
            hardwareY: 0);

        Assert.Equal(WorldPackRuntimeResult.Malformed, lookup.Status);
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache0Valid")));
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache1Valid")));
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.CellValid")));
        Assert.All(
            Enumerable.Range(collisionSlot.Start, collisionSlot.Length),
            address => Assert.Equal(0xA5, cpu.Wram((ushort)address)));
        var startupCpu = new GameBoyTestCpu(rom);
        startupCpu.RunFrames(20);
        Assert.Equal(0, startupCpu.Wram(0xC000));
        Assert.Equal(2, startupCpu.Wram(result.RamAddress("WorldPack.ValidationState")));
    }

    [Theory]
    [InlineData(19, 2)]
    [InlineData(12, 0xFF)]
    public void Malformed_directory_fails_before_a_collision_slot_becomes_visible(int entryOffset, byte value)
    {
        var fixture = CreateSingleChunkFixture(repeated: true);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();
        rom[packSegment.PhysicalStart + checked((int)fixture.Pack.Descriptor.DirectoryOffset) + entryOffset] = value;
        var cpu = new GameBoyTestCpu(rom);
        var collisionSlot = GameBoyWorldPackRuntimeLayout.Create(1, 1, stagingBase: result.RamBlock("world_pack_staging").Address).CollisionSlots[0];
        for (var address = collisionSlot.Start; address < collisionSlot.EndExclusive; address++)
        {
            cpu.SetWram(address, 0xA5);
        }

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            hardwareX: 0,
            hardwareY: 0);

        Assert.Equal(WorldPackRuntimeResult.Malformed, lookup.Status);
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache0Valid")));
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache1Valid")));
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.CellValid")));
        Assert.All(
            Enumerable.Range(collisionSlot.Start, collisionSlot.Length),
            address => Assert.Equal(0xA5, cpu.Wram((ushort)address)));
    }

    [Fact]
    public void Malformed_rle_overrun_fails_before_a_collision_slot_becomes_visible()
    {
        var fixture = CreateSingleChunkFixture(repeated: true);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();
        rom[packSegment.PhysicalStart + checked((int)fixture.Pack.Chunks[0].Directory.CollisionOffset)] = 0xFF;
        var cpu = new GameBoyTestCpu(rom);
        var collisionSlot = GameBoyWorldPackRuntimeLayout.Create(1, 1, stagingBase: result.RamBlock("world_pack_staging").Address).CollisionSlots[0];
        for (var address = collisionSlot.Start; address < collisionSlot.EndExclusive; address++)
        {
            cpu.SetWram(address, 0xA5);
        }

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            hardwareX: 0,
            hardwareY: 0);

        Assert.Equal(WorldPackRuntimeResult.Malformed, lookup.Status);
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache0Valid")));
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.Cache1Valid")));
        Assert.Equal(0, cpu.Wram(result.RamAddress("collision.CellValid")));
        Assert.All(
            Enumerable.Range(collisionSlot.Start, collisionSlot.Length),
            address => Assert.Equal(0xA5, cpu.Wram((ushort)address)));
    }

    [Fact]
    public void Whole_pack_validation_rejects_compensating_mutations_that_preserve_the_legacy_word_sum()
    {
        var fixture = CreateSingleChunkFixture(repeated: true);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();
        var packStart = packSegment.PhysicalStart;
        var malformedOffset = checked((int)fixture.Pack.Chunks[0].Directory.CollisionOffset);
        var malformedWordOffset = malformedOffset & ~1;
        var originalMalformedWord = ReadWord(rom, packStart + malformedWordOffset);
        rom[packStart + malformedOffset] = 0xFF;
        var malformedWord = ReadWord(rom, packStart + malformedWordOffset);
        var delta = unchecked((ushort)(malformedWord - originalMalformedWord));

        const int compensationWordOffset = 4;
        var originalCompensationWord = ReadWord(rom, packStart + compensationWordOffset);
        WriteWord(
            rom,
            packStart + compensationWordOffset,
            unchecked((ushort)(originalCompensationWord - delta)));

        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        cpu.RunFrames(20);

        Assert.Equal(2, cpu.Wram(result.RamAddress("WorldPack.ValidationState")));

        static ushort ReadWord(byte[] bytes, int offset) =>
            (ushort)(bytes[offset] | (bytes[offset + 1] << 8));

        static void WriteWord(byte[] bytes, int offset, ushort value)
        {
            bytes[offset] = (byte)value;
            bytes[offset + 1] = (byte)(value >> 8);
        }
    }

    [Fact]
    public void Whole_pack_validation_rejects_same_lane_compensation_across_header_fields()
    {
        var fixture = CreateSingleChunkFixture(repeated: true);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();

        rom[packSegment.PhysicalStart + 5] ^= 0x80; // Invalid minor version.
        rom[packSegment.PhysicalStart + 9] ^= 0x80; // Invalid 0x8028 hardware width.

        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        cpu.RunFrames(20);

        Assert.Equal(2, cpu.Wram(result.RamAddress("WorldPack.ValidationState")));
    }

    [Fact]
    public void Staged_raw_decode_rejects_compensated_invalid_ids_before_cache_publication()
    {
        var directory = TestRepository.Path("samples/tiled-vertical-scroll");
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            Path.Combine(directory, "assets", "maps", "vertical-scroll.tmj"),
            GameBoyBackgroundImage.FirstTile);
        Assert.Equal(1, canonical.Pack.Descriptor.VisualIdBytes);
        var rawChunkIndex = Enumerable.Range(0, canonical.Pack.Chunks.Count)
            .First(index => canonical.Pack.Chunks[index].Directory.VisualCodec == WorldPackCodec.Raw);
        var rawChunk = canonical.Pack.Chunks[rawChunkIndex];
        var originalFingerprint = Fingerprint(canonical.SerializedBytes);
        (int First, int Second)? compensation = null;
        for (var firstCell = 1; firstCell < rawChunk.VisualIds.Count && compensation is null; firstCell++)
        {
            for (var secondCell = firstCell + 1; secondCell < rawChunk.VisualIds.Count; secondCell++)
            {
                var first = checked((int)rawChunk.Directory.VisualOffset + firstCell);
                var second = checked((int)rawChunk.Directory.VisualOffset + secondCell);
                if ((canonical.SerializedBytes[first] ^ 0x80) < canonical.Pack.Descriptor.VisualMetatileCount
                    || (canonical.SerializedBytes[second] ^ 0x80) < canonical.Pack.Descriptor.VisualMetatileCount)
                {
                    continue;
                }

                var mutated = canonical.SerializedBytes.ToArray();
                mutated[first] ^= 0x80;
                mutated[second] ^= 0x80;
                if (Fingerprint(mutated).SequenceEqual(originalFingerprint))
                {
                    compensation = (first, second);
                    break;
                }
            }
        }

        Assert.True(compensation.HasValue, "Expected a same-lane payload compensation in a raw visual chunk.");
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, "vertical-scroll.rcs")),
            directory);
        // This pack straddles the 16 KB boundary, so it has a segment per bank; the first holds its start.
        var packSegment = result.Report.Segments.First(segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();
        rom[packSegment.PhysicalStart + compensation.Value.First] ^= 0x80;
        rom[packSegment.PhysicalStart + compensation.Value.Second] ^= 0x80;

        var chunkX = rawChunkIndex % canonical.Pack.Descriptor.ChunkColumns;
        var chunkY = rawChunkIndex / canonical.Pack.Descriptor.ChunkColumns;
        var hardwareX = checked((ushort)(chunkX * WorldPackDescriptor.V1ChunkWidth * canonical.Pack.Descriptor.MetatileWidth));
        var hardwareY = checked((ushort)(chunkY * WorldPackDescriptor.V1ChunkHeight * canonical.Pack.Descriptor.MetatileHeight));

        var cpu = new GameBoyTestCpu(rom);
        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualLookupLabel],
            hardwareX,
            hardwareY);

        Assert.Equal(1, cpu.Wram(result.RamAddress("WorldPack.ValidationState")));
        Assert.Equal(WorldPackRuntimeResult.Malformed, lookup.Status);
        Assert.Equal(0, cpu.Wram(result.RamAddress("packed camera.VisualCacheValid")));

        static byte[] Fingerprint(ReadOnlySpan<byte> bytes)
        {
            byte[] lanes = [0x3D, 0xA7, 0x5B, 0xC1];
            for (var index = 0; index < bytes.Length; index++)
            {
                var lane = index & 3;
                var sum = unchecked((byte)(lanes[lane] + bytes[index]));
                lanes[lane] = (index >> 2 & 3) == lane
                    ? (byte)((sum << 1) | (sum >> 7))
                    : sum;
            }

            return lanes;
        }
    }

    [Fact]
    public void Validation_rejects_a_malformed_unrequested_plane_before_any_slot_becomes_visible()
    {
        var fixture = CreateSingleChunkFixture(repeated: true);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var rom = result.Rom.ToArray();
        rom[packSegment.PhysicalStart + checked((int)fixture.Pack.Chunks[0].Directory.VisualOffset)] = 0xFF;
        var cpu = new GameBoyTestCpu(rom);
        var layout = GameBoyWorldPackRuntimeLayout.Create(1, 1, stagingBase: result.RamBlock("world_pack_staging").Address);
        foreach (var slot in layout.VisualSlots.Concat(layout.CollisionSlots))
        {
            for (var address = slot.Start; address < slot.EndExclusive; address++)
            {
                cpu.SetWram(address, 0xA5);
            }
        }

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            hardwareX: 0,
            hardwareY: 0);

        Assert.Equal(WorldPackRuntimeResult.Malformed, lookup.Status);
        Assert.All(
            layout.VisualSlots.Concat(layout.CollisionSlots),
            slot => Assert.All(
                Enumerable.Range(slot.Start, slot.Length),
                address => Assert.Equal(0xA5, cpu.Wram((ushort)address))));
    }

    [Fact]
    public void Collision_decode_distinguishes_success_miss_bounds_and_malformed()
    {
        var fixture = CreateSingleChunkFixture(repeated: false);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes,
            programCapacity: GameBoyBankCrossing.MainInBank1);
        GameBoyBankCrossing.AssertProgramBanks(result, switchableBanks: 1);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(result, "worldpack:default");
        var entry = result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionDecodeLabel];

        RunAndAssertRestored(result.Rom, 0, 0, WorldPackRuntimeResult.Success);
        RunAndAssertRestored(result.Rom, 1, 0, WorldPackRuntimeResult.Miss);
        RunAndAssertRestored(result.Rom, 0, 2, WorldPackRuntimeResult.BoundsError);

        var packSegment = Assert.Single(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        var malformedRom = result.Rom.ToArray();
        malformedRom[
            packSegment.PhysicalStart
            + checked((int)fixture.Pack.Chunks[0].Directory.CollisionOffset)] = 2;
        RunAndAssertRestored(malformedRom, 0, 0, WorldPackRuntimeResult.Malformed);

        void RunAndAssertRestored(byte[] rom, ushort chunkIndex, byte slot, WorldPackRuntimeResult expected)
        {
            var cpu = new GameBoyTestCpu(rom);
            cpu.SetCurrentRomBank(3);
            cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, 3);
            cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank, 9);

            Assert.Equal(expected, cpu.RunWorldPackDecode(entry, chunkIndex, slot));
            Assert.Equal(3, cpu.CurrentRomBank);
            Assert.Equal(3, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
            Assert.Equal(9, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
            Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
        }
    }

    [Fact]
    public void Visual_decode_crosses_an_mbc1_window_and_restores_the_entry_bank_lifo()
    {
        var fixture = CreateCrossBankFixture();
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes,
            programCapacity: GameBoyBankCrossing.MainInBank1);
        GameBoyBankCrossing.AssertProgramBanks(result, switchableBanks: 1);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(result, "worldpack:default");
        var layout = GameBoyWorldPackRuntimeLayout.Create(2, 1, stagingBase: result.RamBlock("world_pack_staging").Address);
        var cpu = new GameBoyTestCpu(result.Rom);
        cpu.SetCurrentRomBank(3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, 3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank, 9);

        var status = cpu.RunWorldPackDecode(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualDecodeLabel],
            chunkIndex: 0,
            slot: 0);

        Assert.Equal(WorldPackRuntimeResult.Success, status);
        Assert.Equal(3, cpu.CurrentRomBank);
        Assert.Equal(3, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(9, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.Equal(
            fixture.Pack.Chunks[0].VisualIds.SelectMany(id => new[] { (byte)id, (byte)(id >> 8) }),
            Enumerable.Range(layout.VisualSlots[0].Start, layout.VisualSlots[0].Length)
                .Select(address => cpu.Wram((ushort)address)));
        Assert.Contains(
            cpu.RomBankWrites.Zip(cpu.RomBankWrites.Skip(1)),
            pair => pair.Second.SelectedBank == pair.First.SelectedBank + 1);
        Assert.Equal(3, cpu.RomBankWrites[^1].SelectedBank);
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
    }

    [Fact]
    public void Nested_fixed_bank_read_restores_the_outer_worldpack_bank_then_the_entry_bank()
    {
        var fixture = CreateCrossBankFixture();
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes,
            programCapacity: GameBoyBankCrossing.MainInBank1);
        GameBoyBankCrossing.AssertProgramBanks(result, switchableBanks: 1);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(result, "worldpack:default");
        var packSegment = result.Report.Segments
            .Where(segment => segment.Owner == "worldpack:default")
            .OrderBy(segment => segment.PhysicalStart)
            .First();
        var outerBank = checked((byte)packSegment.Bank);
        var nestedBank = checked((byte)(outerBank == 1 ? 2 : 1));
        var cpu = new GameBoyTestCpu(result.Rom);
        cpu.SetCurrentRomBank(3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank, 3);
        cpu.SetWram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank, 9);
        cpu.InjectFarReadAfterSelecting(
            outerBank,
            result.Report.FixedSymbols[GameBoyRomBuilder.Mbc1FarReadByteLabel],
            nestedBank,
            0x4000);

        var status = cpu.RunWorldPackDecode(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualDecodeLabel],
            chunkIndex: 0,
            slot: 0);

        Assert.Equal(WorldPackRuntimeResult.Success, status);
        Assert.Equal(result.Rom[nestedBank * 0x4000], Assert.Single(cpu.InjectedFarReadResults).Data);
        Assert.Equal(3, cpu.CurrentRomBank);
        Assert.Equal(3, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(9, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.Contains(
            cpu.RomBankWrites.Zip(cpu.RomBankWrites.Skip(1)),
            pair => pair.First.SelectedBank == nestedBank && pair.Second.SelectedBank == outerBank);
        Assert.All(cpu.RomBankWrites, write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
    }

    [Theory]
    [InlineData(3, 3, 5, 5)]
    [InlineData(17, 16, 33, 31)]
    public void Lookup_preserves_complete_v1_metatile_coordinates(
        int metatileWidth,
        int metatileHeight,
        ushort hardwareX,
        ushort hardwareY)
    {
        var fixture = CreateMetatileFixture(metatileWidth, metatileHeight);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var cpu = new GameBoyTestCpu(result.Rom);

        var visual = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualLookupLabel],
            hardwareX,
            hardwareY);
        var collision = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            hardwareX,
            hardwareY);

        Assert.Equal(new WorldPackLookupResult(77, WorldPackRuntimeResult.Success), visual);
        Assert.Equal(new WorldPackLookupResult((byte)WorldTileFlags.Hazard, WorldPackRuntimeResult.Success), collision);
    }

    [Fact]
    public void Visual_lookup_keeps_the_high_pack_offset_for_a_two_byte_id()
    {
        var fixture = CreateHighVisualIdFixture();
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            "void Main() { }",
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var cpu = new GameBoyTestCpu(result.Rom);

        var visual = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackVisualLookupLabel],
            hardwareX: 1,
            hardwareY: 0);

        Assert.Equal(new WorldPackLookupResult(77, WorldPackRuntimeResult.Success), visual);
        Assert.True(result.Report.Segments.Count(segment => segment.Owner == "worldpack:default") >= 4);
    }

    [Fact]
    public void Packed_collision_hit_top_returns_y_304_and_ffff_for_no_hit()
    {
        var fixture = CreateTallCollisionFixture();
        var visual = string.Join(", ", Enumerable.Repeat("0", 40));
        var flags = string.Join(", ", Enumerable.Range(0, 40).Select(row => row == 38 ? "1" : "0"));
        var source = $$"""
            void Main() {
                Scene.Column(0, {{visual}});
                Scene.Flags(0, {{flags}});
                Scene.Map(1, 0, 40);
                Camera.Init(1, 0, 32);
                // The scene, 1 column wide, shows centred from screen X 72 (#3626).
                i16 hitTop = Camera.AabbHitTop(72, 300, 8, 12, 1);
                i16 noHit = Camera.AabbHitTop(72, 300, 8, 12, 4);
                while (true) {
                    Video.WaitVBlank();
                }
            }
            """;
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            payloadOverride: fixture.SerializedBytes);
        var cpu = new GameBoyTestCpu(result.Rom);

        var packedLookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            0,
            38);
        Assert.Equal(WorldPackRuntimeResult.Success, packedLookup.Status);
        Assert.Equal((byte)WorldTileFlags.Solid, packedLookup.Value);
        cpu.RunFrames(20);

        Assert.Contains(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        Assert.DoesNotContain(result.Report.Segments, segment => segment.Owner == "map-data:default");
        Assert.Equal(
            new byte[] { 0x30, 0x01, 0xFF, 0xFF },
            Enumerable.Range(0xC000, 4).Select(address => cpu.Wram((ushort)address)).ToArray());
    }

    [Fact]
    public void Packed_read_restores_the_live_audio_bank_and_audio_cadence_continues()
    {
        var directory = FullStage1ValidationFixture.Directory;
        var mapPath = FullStage1ValidationFixture.MapPath;
        var canonical = GameBoyTiledMapImporter.CompileWorldPack(
            mapPath,
            GameBoyBackgroundImage.FirstTile);
        var collisionCell = Enumerable.Range(
                0,
                canonical.Pack.Descriptor.HardwareWidth * canonical.Pack.Descriptor.HardwareHeight)
            .First(index => canonical.Pack.CollisionAt(
                index % canonical.Pack.Descriptor.HardwareWidth,
                index / canonical.Pack.Descriptor.HardwareWidth) != WorldTileFlags.Empty);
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
            programCapacity: GameBoyBankCrossing.MainInBank1);
        GameBoyBankCrossing.AssertProgramBanks(result, switchableBanks: 1);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(result, "worldpack:default");
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(result, "bgm:Theme");
        var musicBanks = result.Report.Segments
            .Where(segment => segment.Owner == "bgm:Theme")
            .Select(segment => segment.Bank)
            .ToHashSet();
        Assert.DoesNotContain(result.Report.Segments, segment => segment.Owner == "worldpack:default" && musicBanks.Contains(segment.Bank));
        Assert.InRange(
            result.Report.Segments.Where(segment => segment.Owner == "sfx:Jump").Sum(segment => segment.Length),
            1,
            1_024);
        var cpu = new GameBoyTestCpu(result.Rom) { AudioUpdateAddress = result.AudioUpdateAddress(), CycleAccurateLy = true };
        cpu.RunFrames(30);
        // The lookup runs as a call of the program between two statements: mid-frame, while the program waits for
        // the next vertical blank, never in the middle of an Audio.Update whose registers it would overwrite.
        cpu.RunUntilLy(72);
        var updatesBefore = cpu.AudioUpdateCalls;
        var apuWritesBefore = cpu.ApuWrites.Count;
        var entryBank = cpu.CurrentRomBank;
        var entryShadow = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        var programShadow = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        var bankWritesBeforeLookup = cpu.RomBankWrites.Count;

        var lookup = cpu.RunWorldPackCollisionLookup(
            result.Report.FixedSymbols[GameBoyWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel],
            checked((ushort)(collisionCell % canonical.Pack.Descriptor.HardwareWidth)),
            checked((ushort)(collisionCell / canonical.Pack.Descriptor.HardwareWidth)));

        Assert.Equal(WorldPackRuntimeResult.Success, lookup.Status);
        GameBoyBankCrossing.AssertSelectedDataBanks(cpu, result, bankWritesBeforeLookup);
        Assert.Equal(entryBank, cpu.CurrentRomBank);
        Assert.Equal(entryShadow, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(programShadow, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.All(
            cpu.RomBankWrites.Skip(bankWritesBeforeLookup),
            write => Assert.InRange(write.ProgramCounter, 0x0150, 0x3FFF));
        var bankWritesAfterLookup = cpu.RomBankWrites.Count;
        cpu.RunFrames(90);
        Assert.Contains(cpu.RomBankWrites.Skip(bankWritesAfterLookup), write => musicBanks.Contains(write.SelectedBank));
        Assert.InRange(updatesBefore, 10, 40);
        Assert.InRange(cpu.AudioUpdateCalls - updatesBefore, 50, 70);
        Assert.True(cpu.ApuWrites.Count > apuWritesBefore);
    }

    private static SerializedWorldPack CreateSingleChunkFixture(bool repeated)
    {
        var ids = repeated
            ? Enumerable.Repeat((ushort)1, 64).ToArray()
            : Enumerable.Range(0, 64).Select(index => (ushort)(index & 1)).ToArray();
        var codec = repeated ? WorldPackCodec.ElementRle : WorldPackCodec.Raw;
        var storedBytes = repeated ? 2 : 64;
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + 2;
        const uint directoryOffset = targetExpansionsOffset + 2;
        const uint chunkDataOffset = directoryOffset + WorldPackDescriptor.V1DirectoryEntryBytes;
        var collisionOffset = chunkDataOffset + (uint)storedBytes;
        var packLength = collisionOffset + (uint)storedBytes;
        var directory = new WorldPackChunkDirectoryEntry(
            chunkDataOffset,
            checked((ushort)storedBytes),
            64,
            collisionOffset,
            checked((ushort)storedBytes),
            64,
            8,
            8,
            codec,
            codec);
        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = 8,
            HardwareHeight = 8,
            MetatileWidth = 1,
            MetatileHeight = 1,
            ChunkColumns = 1,
            ChunkRows = 1,
            VisualMetatileCount = 2,
            CollisionProfileCount = 2,
            VisualIdBytes = 1,
            CollisionIdBytes = 1,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = packLength,
        };
        var pack = new WorldPack(
            descriptor,
            [
                new WorldPackCollisionProfile([WorldTileFlags.Empty]),
                new WorldPackCollisionProfile([WorldTileFlags.Solid]),
            ],
            new byte[] { 10, 20 },
            [new WorldPackChunk(directory, ids, ids)]);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }

    private static SerializedWorldPack CreateThreeChunkRleFixture()
    {
        const int chunkCount = 3;
        const ushort storedBytes = 2;
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + 4;
        const uint directoryOffset = targetExpansionsOffset + 4;
        const uint chunkDataOffset = directoryOffset + chunkCount * WorldPackDescriptor.V1DirectoryEntryBytes;
        var chunks = new List<WorldPackChunk>(chunkCount);
        for (var chunk = 0; chunk < chunkCount; chunk++)
        {
            var visualOffset = chunkDataOffset + checked((uint)(chunk * storedBytes * 2));
            var collisionOffset = visualOffset + storedBytes;
            var ids = Enumerable.Repeat(checked((ushort)(chunk + 1)), 64).ToArray();
            chunks.Add(new WorldPackChunk(
                new WorldPackChunkDirectoryEntry(
                    visualOffset,
                    storedBytes,
                    64,
                    collisionOffset,
                    storedBytes,
                    64,
                    8,
                    8,
                    WorldPackCodec.ElementRle,
                    WorldPackCodec.ElementRle),
                ids,
                ids));
        }

        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = 24,
            HardwareHeight = 8,
            MetatileWidth = 1,
            MetatileHeight = 1,
            ChunkColumns = chunkCount,
            ChunkRows = 1,
            VisualMetatileCount = 4,
            CollisionProfileCount = 4,
            VisualIdBytes = 1,
            CollisionIdBytes = 1,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = chunkDataOffset + checked((uint)(chunkCount * storedBytes * 2)),
        };
        var pack = new WorldPack(
            descriptor,
            [
                new WorldPackCollisionProfile([WorldTileFlags.Empty]),
                new WorldPackCollisionProfile([WorldTileFlags.Solid]),
                new WorldPackCollisionProfile([WorldTileFlags.Hazard]),
                new WorldPackCollisionProfile([WorldTileFlags.Platform]),
            ],
            new byte[] { 0, 1, 2, 3 },
            chunks);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }

    private static SerializedWorldPack CreateCrossBankFixture()
    {
        const int visualCount = 4_071;
        const int metatileCells = 4;
        var visualIds = Enumerable.Range(0, 64).Select(index => (ushort)index).ToArray();
        var collisionIds = Enumerable.Range(0, 64).Select(index => (ushort)(index & 1)).ToArray();
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + 2 * metatileCells;
        const uint directoryOffset = targetExpansionsOffset + visualCount * metatileCells;
        const uint chunkDataOffset = directoryOffset + WorldPackDescriptor.V1DirectoryEntryBytes;
        const ushort visualStoredBytes = 128;
        const ushort collisionStoredBytes = 64;
        var collisionOffset = chunkDataOffset + visualStoredBytes;
        var packLength = collisionOffset + collisionStoredBytes;
        var directory = new WorldPackChunkDirectoryEntry(
            chunkDataOffset,
            visualStoredBytes,
            visualStoredBytes,
            collisionOffset,
            collisionStoredBytes,
            collisionStoredBytes,
            8,
            8,
            WorldPackCodec.Raw,
            WorldPackCodec.Raw);
        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = 16,
            HardwareHeight = 16,
            MetatileWidth = 2,
            MetatileHeight = 2,
            ChunkColumns = 1,
            ChunkRows = 1,
            VisualMetatileCount = visualCount,
            CollisionProfileCount = 2,
            VisualIdBytes = 2,
            CollisionIdBytes = 1,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = packLength,
        };
        var pack = new WorldPack(
            descriptor,
            [
                new WorldPackCollisionProfile(Enumerable.Repeat(WorldTileFlags.Empty, metatileCells)),
                new WorldPackCollisionProfile(Enumerable.Repeat(WorldTileFlags.Solid, metatileCells)),
            ],
            new byte[visualCount * metatileCells],
            [new WorldPackChunk(directory, visualIds, collisionIds)]);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }

    private static SerializedWorldPack CreateTwoByteCrossBankCollisionFixture(bool repeated)
    {
        const int idCount = 257;
        const int metatileCells = 3;
        const int chunkCount = 64;
        var codec = repeated ? WorldPackCodec.ElementRle : WorldPackCodec.Raw;
        var collisionStoredBytes = repeated ? 10 : 128;
        const int visualStoredBytes = 128;
        var visualCount = repeated ? 4_717 : 4_686;
        var visualIds = Enumerable.Range(0, 64).Select(index => (ushort)(index & 1)).ToArray();
        var ids = repeated
            ? new ushort[] { 1, 2, 256 }.Concat(Enumerable.Repeat((ushort)3, 61)).ToArray()
            : Enumerable.Range(0, 64).Select(index => (ushort)(index % 2 == 1 ? 256 : 1)).ToArray();
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        var targetExpansionsOffset = collisionProfilesOffset + idCount * metatileCells;
        var directoryOffset = targetExpansionsOffset + checked((uint)(visualCount * metatileCells));
        var chunkDataOffset = directoryOffset + chunkCount * WorldPackDescriptor.V1DirectoryEntryBytes;
        var collisionOffset = chunkDataOffset + visualStoredBytes;
        var chunks = new List<WorldPackChunk>(chunkCount)
        {
            new(
                new WorldPackChunkDirectoryEntry(
                    chunkDataOffset,
                    visualStoredBytes,
                    128,
                    collisionOffset,
                    checked((ushort)collisionStoredBytes),
                    128,
                    8,
                    8,
                    WorldPackCodec.Raw,
                    codec),
                visualIds,
                ids),
        };
        var nextOffset = collisionOffset + checked((uint)collisionStoredBytes);
        var rawCollisionIds = Enumerable.Range(0, 64).Select(index => (ushort)(index & 1)).ToArray();
        for (var chunk = 1; chunk < chunkCount; chunk++)
        {
            var directory = new WorldPackChunkDirectoryEntry(
                nextOffset,
                visualStoredBytes,
                128,
                nextOffset + visualStoredBytes,
                128,
                128,
                8,
                8,
                WorldPackCodec.Raw,
                WorldPackCodec.Raw);
            chunks.Add(new WorldPackChunk(directory, visualIds, rawCollisionIds));
            nextOffset += 256;
        }

        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = chunkCount * 8 * metatileCells,
            HardwareHeight = 8,
            MetatileWidth = metatileCells,
            MetatileHeight = 1,
            ChunkColumns = chunkCount,
            ChunkRows = 1,
            VisualMetatileCount = visualCount,
            CollisionProfileCount = idCount,
            VisualIdBytes = 2,
            CollisionIdBytes = 2,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = nextOffset,
        };
        var profiles = Enumerable.Range(0, idCount)
            .Select(index => new WorldPackCollisionProfile(
                Enumerable.Range(0, metatileCells)
                    .Select(digit => (WorldTileFlags)((index / (int)Math.Pow(8, metatileCells - digit - 1)) % 8))))
            .ToArray();
        var pack = new WorldPack(
            descriptor,
            profiles,
            new byte[visualCount * metatileCells],
            chunks);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }

    private static SerializedWorldPack CreateTallCollisionFixture()
    {
        const int chunkCount = 5;
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + 3;
        const uint directoryOffset = targetExpansionsOffset + 2;
        const uint chunkDataOffset = directoryOffset + chunkCount * WorldPackDescriptor.V1DirectoryEntryBytes;
        var chunks = new List<WorldPackChunk>(chunkCount);
        var nextOffset = chunkDataOffset;
        for (var chunkIndex = 0; chunkIndex < chunkCount; chunkIndex++)
        {
            var visualIds = Enumerable.Range(0, 8).Select(index => (ushort)(index & 1)).ToArray();
            var collisionIds = Enumerable.Range(0, 8).Select(index => (ushort)((index & 1) == 0 ? 0 : 2)).ToArray();
            if (chunkIndex == 4)
            {
                collisionIds[6] = 1;
            }

            var directory = new WorldPackChunkDirectoryEntry(
                nextOffset,
                8,
                8,
                nextOffset + 8,
                8,
                8,
                1,
                8,
                WorldPackCodec.Raw,
                WorldPackCodec.Raw);
            chunks.Add(new WorldPackChunk(directory, visualIds, collisionIds));
            nextOffset += 16;
        }

        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = 1,
            HardwareHeight = 40,
            MetatileWidth = 1,
            MetatileHeight = 1,
            ChunkColumns = 1,
            ChunkRows = chunkCount,
            VisualMetatileCount = 2,
            CollisionProfileCount = 3,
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
                new WorldPackCollisionProfile([WorldTileFlags.Hazard]),
            ],
            new byte[] { 0, 0 },
            chunks);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }

    private static SerializedWorldPack CreateMetatileFixture(int metatileWidth, int metatileHeight)
    {
        var metatileCells = checked(metatileWidth * metatileHeight);
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        var targetExpansionsOffset = checked(collisionProfilesOffset + (uint)(2 * metatileCells));
        var directoryOffset = checked(targetExpansionsOffset + (uint)(2 * metatileCells));
        var chunkDataOffset = checked(directoryOffset + WorldPackDescriptor.V1DirectoryEntryBytes);
        var visualIds = new ushort[] { 0, 0, 0, 1 };
        var collisionIds = new ushort[] { 0, 0, 0, 1 };
        var directory = new WorldPackChunkDirectoryEntry(
            chunkDataOffset,
            4,
            4,
            chunkDataOffset + 4,
            4,
            4,
            2,
            2,
            WorldPackCodec.Raw,
            WorldPackCodec.Raw);
        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = metatileWidth * 2,
            HardwareHeight = metatileHeight * 2,
            MetatileWidth = metatileWidth,
            MetatileHeight = metatileHeight,
            ChunkColumns = 1,
            ChunkRows = 1,
            VisualMetatileCount = 2,
            CollisionProfileCount = 2,
            VisualIdBytes = 1,
            CollisionIdBytes = 1,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = chunkDataOffset + 8,
        };
        var solidProfile = Enumerable.Repeat(WorldTileFlags.Empty, metatileCells).ToArray();
        solidProfile[^1] = WorldTileFlags.Hazard;
        var targetExpansions = new byte[2 * metatileCells];
        targetExpansions[^1] = 77;
        var pack = new WorldPack(
            descriptor,
            [
                new WorldPackCollisionProfile(Enumerable.Repeat(WorldTileFlags.Empty, metatileCells)),
                new WorldPackCollisionProfile(solidProfile),
            ],
            targetExpansions,
            [new WorldPackChunk(directory, visualIds, collisionIds)]);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }

    private static SerializedWorldPack CreateHighVisualIdFixture()
    {
        const int visualCount = 32_769;
        const int metatileCells = 2;
        const uint collisionProfilesOffset = WorldPackDescriptor.V1HeaderBytes;
        const uint targetExpansionsOffset = collisionProfilesOffset + metatileCells;
        const uint directoryOffset = targetExpansionsOffset + visualCount * metatileCells;
        const uint chunkDataOffset = directoryOffset + WorldPackDescriptor.V1DirectoryEntryBytes;
        var directory = new WorldPackChunkDirectoryEntry(
            chunkDataOffset,
            2,
            2,
            chunkDataOffset + 2,
            1,
            1,
            1,
            1,
            WorldPackCodec.Raw,
            WorldPackCodec.Raw);
        var descriptor = new WorldPackDescriptor
        {
            HardwareWidth = 2,
            HardwareHeight = 1,
            MetatileWidth = 2,
            MetatileHeight = 1,
            ChunkColumns = 1,
            ChunkRows = 1,
            VisualMetatileCount = visualCount,
            CollisionProfileCount = 1,
            VisualIdBytes = 2,
            CollisionIdBytes = 1,
            TargetCellStride = 1,
            CollisionProfilesOffset = collisionProfilesOffset,
            TargetExpansionsOffset = targetExpansionsOffset,
            DirectoryOffset = directoryOffset,
            ChunkDataOffset = chunkDataOffset,
            PackLength = chunkDataOffset + 3,
        };
        var expansions = new byte[visualCount * metatileCells];
        expansions[^1] = 77;
        var pack = new WorldPack(
            descriptor,
            [new WorldPackCollisionProfile([WorldTileFlags.Empty, WorldTileFlags.Empty])],
            expansions,
            [new WorldPackChunk(directory, new ushort[] { visualCount - 1 }, new ushort[] { 0 })]);
        return new SerializedWorldPack(pack, WorldPackSerializer.Serialize(pack));
    }
}
