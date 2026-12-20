namespace RetroSharp.GameBoy.Tests;

using System.Security.Cryptography;
using System.Text;
using System.Reflection;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using Xunit;

public sealed class GameBoyReadOnlyDataPlanTests
{
    [Fact]
    public void Representative_outputs_are_deterministic_across_independent_builds()
    {
        var first = BuildRepresentativePrograms();
        var second = BuildRepresentativePrograms();

        Assert.Equal(first.RomOnly.Rom, second.RomOnly.Rom);
        Assert.Equal(GameBoyRuntimeAbiProjection.Serialize(first.RomOnly), GameBoyRuntimeAbiProjection.Serialize(second.RomOnly));
        Assert.Equal(PhysicalLedger(first.RomOnly), PhysicalLedger(second.RomOnly));
        Assert.Equal(first.Mbc1.Rom, second.Mbc1.Rom);
        Assert.Equal(GameBoyRuntimeAbiProjection.Serialize(first.Mbc1), GameBoyRuntimeAbiProjection.Serialize(second.Mbc1));
        Assert.Equal(PhysicalLedger(first.Mbc1), PhysicalLedger(second.Mbc1));
    }

    [Fact]
    public void One_frozen_plan_drives_labels_lengths_emission_and_reporting()
    {
        var builds = BuildRepresentativePrograms();

        AssertPlan(builds.RomOnly, expectBankedReadOnlyData: false);
        AssertPlan(builds.Mbc1, expectBankedReadOnlyData: true);
    }

    [Fact]
    public void Frozen_plan_bytes_remain_authoritative_after_the_prepared_program_changes()
    {
        var fixture = TestRepository.Directory("validation/fixtures/requirement-lifetimes-gb-physical-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src", "scope-free.rcs"));
        var program = Prepare(source, fixture);
        var payloadBytes = program.BackgroundImage.PackedMap!.Bytes;
        var plan = GameBoyReadOnlyDataPlan.Create(program, omitColumns: true);
        var plannedTileMap = plan.Entry(GameBoyReadOnlyDataPlan.TileMapLabel);
        var expectedFirstByte = plannedTileMap.Bytes[0];
        program.BackgroundImage.TileMap[0] ^= 0xFF;

        var build = GameBoyRomBuilder.BuildWithReport(program, plan, payloadBytes);
        var emittedTileMap = build.Report.ReadOnlyDataPlan.Entry(GameBoyReadOnlyDataPlan.TileMapLabel);

        Assert.Same(plannedTileMap.Content, emittedTileMap.Content);
        Assert.Equal(expectedFirstByte, build.Rom[emittedTileMap.PhysicalRange!.PhysicalStart]);
        Assert.NotEqual(program.BackgroundImage.TileMap[0], build.Rom[emittedTileMap.PhysicalRange.PhysicalStart]);
    }

    [Fact]
    public void Banked_legacy_row_subranges_share_their_owner_blob_without_losing_their_logical_identity()
    {
        var fixture = TestRepository.Directory("validation/fixtures/requirement-lifetimes-gb-physical-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src", "scope-free.rcs"));
        var program = Prepare(source, fixture);
        var logical = GameBoyReadOnlyDataPlan.Create(program, omitColumns: false);
        var map = logical.Entry(GameBoyReadOnlyDataPlan.MapDataLabel);
        var row = logical.Entry(GameBoyReadOnlyDataPlan.MapRowLabel(0));

        Assert.True(row.IsAlias);
        Assert.Same(map.Content, row.Content);
        Assert.Equal(map.Content.Identity, row.Content.Identity);
        Assert.Equal(0, row.Slice.Offset);
        Assert.Equal(program.BackgroundImage.Columns.Map.Keys.Max() + 1, row.Slice.Length);

        var layout = GameBoyRomLayout.CreateBankedLayout(
            program,
            logical,
            payloadBytes: null,
            columnTiles: null,
            bankReadOnlyData: true);
        var placedMap = layout.ReadOnlyDataPlan.Entry(GameBoyReadOnlyDataPlan.MapDataLabel);
        var placedRow = layout.ReadOnlyDataPlan.Entry(GameBoyReadOnlyDataPlan.MapRowLabel(0));

        Assert.Equal(placedMap.PhysicalRange!.PhysicalStart, placedRow.PhysicalRange!.PhysicalStart);
        Assert.Equal(placedMap.Slice.Length, placedMap.PhysicalBytes);
        Assert.Equal(0, placedRow.PhysicalBytes);
        Assert.True(placedRow.PhysicalRange.IsPhysicalAlias);
        Assert.Equal(placedMap.PhysicalRange.BlobStart, placedRow.PhysicalRange.BlobStart);
        Assert.Equal(placedMap.PhysicalRange.BlobOwner, placedRow.PhysicalRange.BlobOwner);

        var rom = new byte[placedMap.PhysicalRange.PhysicalStart + placedMap.LogicalBytes];
        placedMap.Bytes.CopyTo(rom.AsSpan(placedMap.PhysicalRange.PhysicalStart, placedMap.LogicalBytes));
        rom[0x100] = 0xC3; // JP $0150
        rom[0x101] = 0x50;
        rom[0x102] = 0x01;
        var code = new byte[]
        {
            0x3E, placedRow.PhysicalRange.Bank, // LD A,bank
            0xEA, 0x00, 0x20, // LD ($2000),A
            0x21, (byte)placedRow.PhysicalRange.Address, (byte)(placedRow.PhysicalRange.Address >> 8), // LD HL,label
            0x7E, // LD A,(HL)
            0xEA, 0x00, 0xC0, // LD ($C000),A
            0x18, 0xFE, // JR $
        };
        code.CopyTo(rom, 0x150);
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunUntilWramEquals(0xC000, placedRow.Bytes[0], 100_000);
        Assert.Contains(cpu.RomBankWrites, write => write.SelectedBank == placedRow.PhysicalRange.Bank);
        Assert.Equal(placedRow.Bytes[0], cpu.Wram(0xC000));
    }

    [Fact]
    public void Alias_resolver_accepts_only_exact_or_strict_subranges_and_names_each_fallback()
    {
        var semantics = new GameBoyReadOnlyDataAliasSemantics("gb", "none", 0, 0, 0, 0);
        var source = AliasRange("source", [1, 2, 3, 4], semantics);

        Assert.Equal(
            GameBoyReadOnlyDataAliasKind.Exact,
            GameBoyReadOnlyDataAliasResolver.Resolve(source, AliasRange("exact", [1, 2, 3, 4], semantics)).Kind);
        var subrange = GameBoyReadOnlyDataAliasResolver.Resolve(source, AliasRange("subrange", [2, 3], semantics));
        Assert.Equal(GameBoyReadOnlyDataAliasKind.StrictSubrange, subrange.Kind);
        Assert.Equal(1, subrange.SourceOffset);

        AssertFallback(AliasRange("zero", [], semantics), GameBoyReadOnlyDataAliasFallback.ZeroLength);
        AssertFallback(
            AliasRange("invalid", [1], semantics, slice: new GameBoyReadOnlyDataSlice(1, 1)),
            GameBoyReadOnlyDataAliasFallback.InvalidSlice);
        AssertFallback(
            AliasRange("unresolved", [1, 2, 3, 4], semantics, hasResolvedPlacement: false),
            GameBoyReadOnlyDataAliasFallback.UnresolvedPlacement);
        AssertFallback(
            AliasRange("unaligned", [2, 3], semantics, alignment: 2),
            GameBoyReadOnlyDataAliasFallback.UnsupportedAlignment);
        Assert.Equal(
            GameBoyReadOnlyDataAliasFallback.RangeCrossesBank,
            GameBoyReadOnlyDataAliasResolver.Resolve(
                AliasRange("crosses", [1, 2], semantics, address: 0x7FFF),
                AliasRange("candidate", [1, 2], semantics)).Fallback);
        Assert.Equal(
            GameBoyReadOnlyDataAliasFallback.RangeCrossesBank,
            GameBoyReadOnlyDataAliasResolver.Resolve(
                source,
                AliasRange("candidate-crosses", [1, 2, 3, 4], semantics, address: 0x7FFF)).Fallback);
        Assert.Equal(
            GameBoyReadOnlyDataAliasFallback.IncompatibleSemantics,
            GameBoyReadOnlyDataAliasResolver.Resolve(
                source,
                AliasRange("different-semantics", [1, 2, 3, 4], semantics with { PerFrameCost = 1 })).Fallback);
        Assert.Equal(
            GameBoyReadOnlyDataAliasFallback.HashCollision,
            GameBoyReadOnlyDataAliasResolver.Resolve(
                source,
                AliasRange("collision", [5, 6, 7, 8], semantics, hashIndex: source.HashIndex)).Fallback);
        Assert.Equal(
            GameBoyReadOnlyDataAliasFallback.NoExactContentOrStrictSubrange,
            GameBoyReadOnlyDataAliasResolver.Resolve(source, AliasRange("overlap", [3, 4, 5], semantics)).Fallback);

        void AssertFallback(GameBoyReadOnlyDataAliasRange candidate, GameBoyReadOnlyDataAliasFallback fallback)
        {
            var decision = GameBoyReadOnlyDataAliasResolver.Resolve(source, candidate);
            Assert.Equal(GameBoyReadOnlyDataAliasKind.Distinct, decision.Kind);
            Assert.Equal(fallback, decision.Fallback);
        }
    }

    [Fact]
    public void Banked_build_charges_exact_aliases_once_without_overlapping_report_segments()
    {
        var fixture = TestRepository.Directory("validation/fixtures/requirement-lifetimes-gb-physical-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src", "scope-free.rcs"))
            .Replace("phase = 1;", "phase = alias_exact_b(phase + 2);", StringComparison.Ordinal);
        var paddingFunctions = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 130).Select(index => $"u8 alias_padding_{index}(u8 value) {{ return value; }}")
                .Append("u8 alias_exact_a(u8 value) { return value; }")
                .Append("u8 alias_exact_b(u8 value) { return value; }"));
        var tables = Enumerable.Range(0, 128).ToDictionary(
            index => $"alias_padding_{index}",
            index => new CompilerGeneratedRomTable(
                $"alias_padding_{index}",
                Enumerable.Repeat((byte)index, byte.MaxValue).ToArray()),
            StringComparer.Ordinal);
        tables.Add("alias_exact_a", new CompilerGeneratedRomTable("alias_exact_a", [0x10, 0x20, 0x30, 0x40]));
        tables.Add("alias_exact_b", new CompilerGeneratedRomTable("alias_exact_b", [0x10, 0x20, 0x30, 0x40]));
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source + Environment.NewLine + paddingFunctions,
            fixture,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null,
            generatedRomTablesOverride: tables);
        var logicalPlan = GameBoyReadOnlyDataPlan.Create(program, omitColumns: true);
        var build = GameBoyRomBuilder.BuildWithReport(program, logicalPlan, program.BackgroundImage.PackedMap!.Bytes);
        var plan = build.Report.ReadOnlyDataPlan;
        var exactA = plan.Entry(program.GeneratedRomTables["alias_exact_a"].Label);
        var exactB = plan.Entry(program.GeneratedRomTables["alias_exact_b"].Label);

        Assert.Equal(GameBoyReadOnlyDataPlacementKind.Banked, exactA.PhysicalRange!.Kind);
        Assert.True(exactB.PhysicalRange!.IsPhysicalAlias);
        Assert.Equal(exactA.PhysicalRange!.PhysicalStart, exactB.PhysicalRange.PhysicalStart);
        Assert.Equal(0, exactB.PhysicalBytes);
        Assert.Equal(exactB.Bytes.ToArray(), build.Rom.AsSpan(exactB.PhysicalRange.PhysicalStart, exactB.LogicalBytes).ToArray());
        Assert.All(
            plan.Entries.Where(entry => entry.PhysicalRange!.Kind == GameBoyReadOnlyDataPlacementKind.Banked),
            entry => Assert.InRange(entry.PhysicalRange!.Address + entry.LogicalBytes, 0x4000, 0x8000));

        var segments = build.Report.Segments.OrderBy(segment => segment.PhysicalStart).ToArray();
        Assert.All(
            segments.Zip(segments.Skip(1)),
            pair => Assert.True(pair.First.PhysicalStart + pair.First.Length <= pair.Second.PhysicalStart));
        Assert.Equal(
            plan.Entries.Sum(entry => entry.PhysicalBytes),
            build.Report.Segments
                .Where(segment => segment.Owner.StartsWith("read-only:", StringComparison.Ordinal))
                .Sum(segment => segment.Length));

        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            EnforceProgramBankCoherence = true,
        };
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        cpu.RunUntilWramEquals(phase, 0x30, 100_000_000);
        Assert.Equal(0, cpu.ResetCount);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
    }

    [Fact]
    public void Eligible_split_payloads_preserve_the_historical_vram_image_without_storing_its_gap()
    {
        var (source, fixture) = SplitTracer();
        var program = Prepare(source, fixture);
        var plan = GameBoyReadOnlyDataPlan.Create(program, omitColumns: true);

        var sprites = plan.Entry(GameBoyReadOnlyDataPlan.SpriteTileDataLabel);
        var backgrounds = plan.Entry(GameBoyReadOnlyDataPlan.BackgroundTileDataLabel);
        var historical = GameBoyRomBuilder.BuildTileData(program);
        var grossPaddingRemoved = 0x1000 - sprites.LogicalBytes;

        Assert.True(program.UsesSplitVideoTileRegions, "The tracer's sprites and tiles no longer pass 256 together.");
        Assert.True(sprites.LogicalBytes > 0);
        Assert.True(backgrounds.LogicalBytes > 0);
        Assert.True(sprites.LogicalBytes < 0x1000);
        Assert.Equal(historical.Length, 0x1000 + backgrounds.LogicalBytes);
        Assert.Equal(historical[..sprites.LogicalBytes].ToArray(), sprites.Bytes.ToArray());
        Assert.Equal(historical[0x1000..].ToArray(), backgrounds.Bytes.ToArray());
        Assert.All(historical[sprites.LogicalBytes..0x1000].ToArray(), value => Assert.Equal(0, value));
        Assert.Equal(grossPaddingRemoved, historical.Length - sprites.LogicalBytes - backgrounds.LogicalBytes);
        Assert.Equal(
            [
                GameBoyReadOnlyDataPlan.SpriteTileDataLabel,
                GameBoyReadOnlyDataPlan.BackgroundTileDataLabel,
                GameBoyReadOnlyDataPlan.TileMapLabel,
            ],
            plan.StartupTransfers.Select(transfer => transfer.SourceLabel));
        Assert.Equal([0x8000, 0x9000, 0x9800], plan.StartupTransfers.Select(transfer => (int)transfer.Destination));

        var builds = BuildRepresentativePrograms();
        AssertSegmentLedger(builds.RomOnly);
        AssertSegmentLedger(builds.Mbc1);
    }

    [Fact]
    public void Split_startup_and_world_reactivation_write_the_complete_expected_vram_ranges_safely()
    {
        var builds = BuildRepresentativePrograms();

        var romOnly = ExecuteActivationSequence(builds.RomOnly, expectMbc1: false);
        var mbc1 = ExecuteActivationSequence(builds.Mbc1, expectMbc1: true);

        // The boot loads the sprites' 158 tiles, tile 0 with room for the largest scene's 117, and a tilemap; a change
        // of scene loads the scene's own tiles (StageA's 117, Home's 10) and its tilemap, 1,024 bytes. The trace up to
        // Home also holds the one animated tile StageA wrote while it was the active scene.
        const int startup = (158 * 16) + (118 * 16) + 1_024;
        const int stageA = (117 * 16) + 1_024;
        const int home = (10 * 16) + 1_024 + 16;
        foreach (var execution in new[] { romOnly, mbc1 })
        {
            Assert.Equal((startup, stageA, home), (execution.Startup.Bytes, execution.StageA.Bytes, execution.Home.Bytes));
            Assert.All(new[] { execution.Startup, execution.StageA, execution.Home }, trace => Assert.True(trace.Cycles > 0));
        }
    }

    // The frozen tracer of three scenes with a second sprite sheet of 140 tiles: with the 117 tiles of its largest
    // scene and its marker's 18 they pass the 256 tiles sprites and background share, so the regions split.
    private static (string Source, string Directory) SplitTracer()
    {
        var fixture = TestRepository.Directory("validation/fixtures/requirement-lifetimes-gb-physical-v1");
        var directory = Directory.CreateTempSubdirectory("RetroSharp.GameBoy.Tests-").FullName;
        var assets = Directory.CreateDirectory(Path.Combine(directory, "assets")).FullName;
        foreach (var path in Directory.GetFiles(Path.Combine(fixture, "assets")))
        {
            File.Copy(path, Path.Combine(assets, Path.GetFileName(path)));
        }

        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(assets, "bulk", tileCount: 140);
        var source = File.ReadAllText(Path.Combine(fixture, "src", "scope-free.rcs"))
            .Replace(
                "void DrawMarker()\n{\n    Sprite.Draw(Marker, 8, 16, 0);\n}",
                "SpriteAsset Bulk = Sprite.Asset(\"assets/bulk.png\", 8, 16);\n\nvoid DrawMarker()\n{\n    Sprite.Draw(Marker, 8, 16, 0);\n    Sprite.Draw(Bulk, 40, 16, 0);\n}",
                StringComparison.Ordinal);
        return (source, directory);
    }

    private static (GameBoyRomBuildResult RomOnly, GameBoyRomBuildResult Mbc1) BuildRepresentativePrograms()
    {
        var (source, fixture) = SplitTracer();
        var romOnlyProgram = Prepare(source, fixture);
        var paddingFunctions = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 130).Select(index => $"u8 requirement_padding_{index}(u8 value) {{ return 0; }}"));
        var tables = Enumerable.Range(0, 130).ToDictionary(
            index => $"requirement_padding_{index}",
            index => new CompilerGeneratedRomTable(
                $"requirement_padding_{index}",
                Enumerable.Repeat((byte)index, byte.MaxValue).ToArray()),
            StringComparer.Ordinal);
        var mbc1Program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source + Environment.NewLine + paddingFunctions,
            fixture,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null,
            generatedRomTablesOverride: tables);

        return (
            GameBoyRomBuilder.BuildWithReport(romOnlyProgram),
            GameBoyRomBuilder.BuildWithReport(mbc1Program));
    }

    private static GameBoyVideoProgram Prepare(string source, string baseDirectory) =>
        ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            baseDirectory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);

    private static ActivationExecution ExecuteActivationSequence(
        GameBoyRomBuildResult build,
        bool expectMbc1)
    {
        var plan = build.Report.ReadOnlyDataPlan;
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            EnforceProgramBankCoherence = true,
        };

        var phase = variables["phase"].Address;
        cpu.RunUntilWramEquals(phase, 1, 100_000_000);
        var startupCycles = cpu.Cycles;
        var startup = cpu.VramWrites.Take(plan.StartupTransfers.Sum(transfer => transfer.Length)).ToArray();

        var activeWorldAddress = build.RamAddress("world activation.ActiveWorld");
        var stageA = Advance(cpu, phase, 2, activeWorldAddress);
        var home = Advance(cpu, phase, 3, activeWorldAddress);

        AssertTransfer(new TransferTrace(startup, startupCycles), plan, plan.StartupTransfers, allowUnrelatedWrites: false);
        AssertTransfer(
            stageA,
            plan,
            plan.ActivationTransfers.Where(transfer => transfer.MapId == stageA.ActiveWorldId),
            allowUnrelatedWrites: true);
        AssertTransfer(
            home,
            plan,
            plan.ActivationTransfers.Where(transfer => transfer.MapId == home.ActiveWorldId),
            allowUnrelatedWrites: true);

        Assert.Equal(0, cpu.ResetCount);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        if (expectMbc1)
        {
            Assert.NotEmpty(cpu.RomBankWrites);
            Assert.Equal(cpu.CurrentRomBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        }

        return new ActivationExecution(
            new TransferTrace(startup, startupCycles, cpu.Wram(activeWorldAddress)),
            stageA,
            home);
    }

    private static TransferTrace Advance(GameBoyTestCpu cpu, ushort phaseAddress, byte phase, ushort activeWorldAddress)
    {
        var writeCount = cpu.VramWrites.Count;
        cpu.SetWram(phaseAddress, 0);
        cpu.RunUntilWramEquals(phaseAddress, phase, 100_000_000);
        var writes = cpu.VramWrites.Skip(writeCount).ToArray();
        Assert.NotEmpty(writes);
        return new TransferTrace(
            writes,
            writes[^1].Cycles - writes[0].Cycles,
            cpu.Wram(activeWorldAddress));
    }

    private static void AssertStartupRange(
        IReadOnlyList<VramWrite> writes,
        int offset,
        ushort start,
        ReadOnlySpan<byte> expected)
    {
        for (var index = 0; index < expected.Length; index++)
        {
            var write = writes[offset + index];
            Assert.Equal(checked((ushort)(start + index)), write.Address);
            Assert.Equal(expected[index], write.Value);
            Assert.True(write.Applied);
        }
    }

    private static void AssertTransfer(
        TransferTrace trace,
        GameBoyReadOnlyDataPlan plan,
        IEnumerable<GameBoyReadOnlyDataTransfer> transfers,
        bool allowUnrelatedWrites)
    {
        var expectedTransfers = transfers.ToArray();
        var expected = expectedTransfers
            .SelectMany(transfer =>
            {
                var source = plan.Entry(transfer.SourceLabel);
                Assert.Equal(transfer.Length, source.Bytes.Length);
                return Enumerable.Range(0, transfer.Length)
                    .Select(index => (
                        Address: checked((ushort)(transfer.Destination + index)),
                        Value: source.Bytes[index]));
            })
            .ToArray();
        if (allowUnrelatedWrites)
        {
            Assert.True(trace.Bytes >= expected.Length);
        }
        else
        {
            Assert.Equal(expected.Length, trace.Bytes);
        }

        Assert.True(trace.Cycles > 0);
        var matchingStarts = Enumerable.Range(0, trace.Bytes - expected.Length + 1)
            .Where(start => expected.Select((item, offset) => (item, write: trace.Writes[start + offset]))
                .All(pair =>
                    pair.item.Address == pair.write.Address &&
                    pair.item.Value == pair.write.Value &&
                    pair.write.Applied))
            .ToArray();
        Assert.Single(matchingStarts);
        if (!allowUnrelatedWrites)
        {
            Assert.Equal(0, matchingStarts[0]);
        }
    }

    private static void AssertSegmentLedger(GameBoyRomBuildResult build)
    {
        Assert.Equal(build.Rom.Length, build.Report.RomSize);
        var segments = build.Report.Segments.OrderBy(segment => segment.PhysicalStart).ToArray();
        Assert.NotEmpty(segments);
        Assert.All(segments, segment =>
        {
            Assert.True(segment.Length > 0);
            Assert.InRange(segment.PhysicalStart, 0, build.Rom.Length - segment.Length);
        });
        Assert.All(
            segments.Zip(segments.Skip(1)),
            pair => Assert.True(pair.First.PhysicalStart + pair.First.Length <= pair.Second.PhysicalStart));
    }

    private sealed record ActivationExecution(TransferTrace Startup, TransferTrace StageA, TransferTrace Home);

    private sealed record TransferTrace(IReadOnlyList<VramWrite> Writes, long Cycles, byte ActiveWorldId = 0)
    {
        public int Bytes => Writes.Count;
    }

    private static string PhysicalLedger(GameBoyRomBuildResult build)
    {
        var lines = new List<string>
        {
            $"profile|{build.Report.SelectedProfile}",
            $"rom-size|{build.Report.RomSize}",
        };
        lines.AddRange(build.Report.Segments.Select(segment =>
            $"segment|{segment.Owner}|{segment.PhysicalStart}|{segment.Length}|{segment.Bank}|{segment.CpuAddress}"));
        return string.Join('\n', lines) + '\n';
    }

    private static void AssertPlan(GameBoyRomBuildResult build, bool expectBankedReadOnlyData)
    {
        var plan = build.Report.ReadOnlyDataPlan;

        Assert.NotEmpty(plan.Entries);
        AssertReadOnly(plan.Entries);
        AssertReadOnly(plan.StartupTransfers);
        AssertReadOnly(plan.ActivationTransfers);
        AssertReadOnly(plan.Transfers);
        Assert.Equal(plan.Entries.Count, plan.Entries.Select(entry => entry.Label).Distinct(StringComparer.Ordinal).Count());
        var usesSplitTilePayloads = plan.TryEntry(GameBoyReadOnlyDataPlan.SpriteTileDataLabel, out var spriteTiles);
        Assert.Equal(
            usesSplitTilePayloads
                ? [
                    GameBoyReadOnlyDataPlan.SpriteTileDataLabel,
                    GameBoyReadOnlyDataPlan.BackgroundTileDataLabel,
                    GameBoyReadOnlyDataPlan.TileMapLabel,
                ]
                : [GameBoyReadOnlyDataPlan.TileDataLabel, GameBoyReadOnlyDataPlan.TileMapLabel],
            plan.StartupTransfers.Select(transfer => transfer.SourceLabel));
        if (usesSplitTilePayloads)
        {
            var backgroundTiles = plan.Entry(GameBoyReadOnlyDataPlan.BackgroundTileDataLabel);
            Assert.Equal(0x8000, plan.StartupTransfers[0].Destination);
            Assert.Equal(0x9000, plan.StartupTransfers[1].Destination);
            Assert.Equal(spriteTiles.LogicalBytes, plan.StartupTransfers[0].Length);
            Assert.Equal(backgroundTiles.LogicalBytes, plan.StartupTransfers[1].Length);
            Assert.True(spriteTiles.LogicalBytes < 0x1000);
            Assert.Equal(
                spriteTiles.PhysicalRange!.PhysicalStart + spriteTiles.PhysicalRange.Length,
                backgroundTiles.PhysicalRange!.PhysicalStart);
            Assert.DoesNotContain(
                plan.Entries,
                entry => entry.PhysicalRange!.Length == 0x1000 + backgroundTiles.LogicalBytes);
        }
        Assert.Contains(
            plan.ActivationTransfers,
            transfer => transfer.Destination == 0x9800);
        Assert.Contains(
            plan.ActivationTransfers,
            transfer => transfer.Destination is >= 0x8000 and < 0x9800);
        Assert.Equal(
            expectBankedReadOnlyData,
            plan.Entries.Any(entry => entry.PhysicalRange!.Kind == GameBoyReadOnlyDataPlacementKind.Banked));
        Assert.All(plan.Transfers, transfer =>
        {
            var source = plan.Entry(transfer.SourceLabel);
            Assert.True(source.TransferLength > 0);
            Assert.Equal(source.TransferLength, transfer.Length);
            Assert.Equal(source.Slice.Length, transfer.Length);
            if (expectBankedReadOnlyData)
            {
                Assert.Equal(GameBoyReadOnlyDataPlacementKind.Banked, source.PhysicalRange!.Kind);
                Assert.InRange(source.PhysicalRange.Bank, 1, 31);
                Assert.InRange(source.PhysicalRange.Address, 0x4000, 0x7FFF);
            }
        });
        Assert.All(plan.Entries, entry =>
        {
            var range = Assert.IsType<GameBoyReadOnlyDataPhysicalRange>(entry.PhysicalRange);
            Assert.False(string.IsNullOrWhiteSpace(entry.LogicalOwner));
            Assert.Equal(
                entry.Content.Identity,
                Convert.ToHexStringLower(SHA256.HashData(entry.Content.Bytes)));
            Assert.InRange(entry.Slice.Offset, 0, entry.Content.Bytes.Length);
            Assert.InRange(entry.Slice.Length, 0, entry.Content.Bytes.Length - entry.Slice.Offset);
            Assert.Equal(entry.Slice.Length, entry.LogicalBytes);
            Assert.Equal(entry.Slice.Length, range.Length);
            Assert.Equal(
                plan.Transfers.Any(transfer => transfer.SourceLabel == entry.Label) ? entry.Slice.Length : 0,
                entry.TransferLength);
            Assert.Equal(range.BankSlack, entry.BankSlack);
            Assert.InRange(entry.BankSlack, 0, 16 * 1024 - 1);
            Assert.Equal(
                entry.Bytes.ToArray(),
                build.Rom.AsSpan(range.PhysicalStart, range.Length).ToArray());

            var reportedBytes = build.Report.Segments
                .Where(segment => segment.Owner == range.ReportOwner)
                .Sum(segment => Overlap(
                    range.PhysicalStart,
                    range.PhysicalStart + range.Length,
                    segment.PhysicalStart,
                    segment.PhysicalStart + segment.Length));
            Assert.Equal(range.Length, reportedBytes);
        });
    }

    private static int Overlap(int leftStart, int leftEnd, int rightStart, int rightEnd) =>
        Math.Max(0, Math.Min(leftEnd, rightEnd) - Math.Max(leftStart, rightStart));

    private static GameBoyReadOnlyDataAliasRange AliasRange(
        string label,
        byte[] bytes,
        GameBoyReadOnlyDataAliasSemantics semantics,
        ushort address = 0x4000,
        int alignment = 1,
        GameBoyReadOnlyDataSlice? slice = null,
        string? hashIndex = null,
        bool hasResolvedPlacement = true) =>
        new(
            label,
            1,
            address,
            alignment,
            bytes,
            slice ?? new GameBoyReadOnlyDataSlice(0, bytes.Length),
            hashIndex ?? Fingerprint(bytes),
            semantics,
            hasResolvedPlacement);

    private static void AssertReadOnly<T>(IReadOnlyList<T> values)
    {
        Assert.NotEmpty(values);
        Assert.False(values is T[]);
        var collection = Assert.IsAssignableFrom<ICollection<T>>(values);
        Assert.True(collection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => collection.Add(values[0]));
    }

    private static string Fingerprint(string value) => Fingerprint(Encoding.UTF8.GetBytes(value));

    private static string Fingerprint(byte[] value) =>
        Convert.ToHexStringLower(SHA256.HashData(value));
}
