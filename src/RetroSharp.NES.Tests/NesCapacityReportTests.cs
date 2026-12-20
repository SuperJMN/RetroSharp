namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The capacity report is diagnostic, so these tests assert relationships rather than sizes: that
/// each headroom figure is reported against the region that owns it, that a banked build names its
/// phases and per-bank occupancy, and that the near-cliff warning tracks how full a region really
/// is. What every target's report shows is in <see cref="ProgramCapacityReportTests"/>. Nothing here
/// pins a byte count, a cycle count, a hash, or a golden document.
/// </summary>
public sealed class NesCapacityReportTests : ProgramCapacityReportTests
{
    /// <summary>A small sample that fits the fixed mapper-0 PRG.</summary>
    private const string Mapper0Sample = "samples/sprite-draw/sprite.rcs";

    /// <summary>The banked canary that owns a frame loop, so it has a hot phase to place.</summary>
    private const string BankedSample = "samples/phase-banked-frame/phase-banked-frame.retrosharp.json";

    /// <summary>A versioned fixture with retained sprites and a frame boundary.</summary>
    private const string BankedFrameLoadFixture =
        "validation/fixtures/nes-banked-frame-load-v1/nes-banked-frame-load-v1.retrosharp.json";

    /// <summary>A versioned fixture whose banked program has a hot frame phase.</summary>
    private const string PrgBoardEscalationFixture =
        "validation/fixtures/nes-prg-board-escalation-v1/nes-prg-board-escalation-v1.retrosharp.json";

    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override int? MaxUserStorageBytes => NesRuntimeMemoryLayout.PrgRam.Length;

    private protected override int CodeBytesPerClearedByte => ActorSlotsEmptyingCases.NesCodeBytesPerClearedByte;

    /// <summary>
    /// A banked program spreads its code over the fixed and banked regions, so only a program that
    /// fits the fixed region has one figure that measures all of its code.
    /// </summary>
    internal override ProgramCapacityReading Program(string source, string? directory = null)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var report = NesCapacityReportProjection.Create(build);
        return new(
            new(report.Locals, report.UserStorage, report.Resources, report.BindingConstraint, report.Warnings),
            report.BankedProgram is null ? report.FixedRegion.UsedBytes : null,
            NesUnderTest.Of(build));
    }

    internal override CapacityReading CapacityWithUserRam(string source, int? userLocalsBytes = null, int? userStorageBytes = null, string? directory = null)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            programCapacity: new NesProgramCapacity
            {
                UserLocalsOverride = userLocalsBytes is { } bytes
                    ? NesRuntimeMemoryLayout.UserLocals with { Length = bytes }
                    : null,
                UserStorageBytes = userStorageBytes,
            });
        var report = NesCapacityReportProjection.Create(build);
        return new(report.Locals, report.UserStorage, report.Resources, report.BindingConstraint, report.Warnings);
    }

    // The handlers the hardware vectors name are entries the builder records where it emits them, so each
    // owns its bytes whatever precedes it.
    [Fact]
    public void Each_handler_a_hardware_vector_names_owns_its_bytes()
    {
        var build = NesSampleProjectBuilds.Build(BankedSample);

        var owners = build.Report.CodeOwners.Select(range => range.Owner).ToHashSet();

        Assert.Contains(NesFixedRuntimeEmitter.Mmc3ResetLabel, owners);
        Assert.Contains(NesFixedRuntimeEmitter.Mmc3IrqHandlerLabel, owners);
        Assert.Contains(NesPhysicalFrameScheduler.FrameSignalNmiHandlerLabel, owners);
    }

    [Fact]
    public void Mapper0_sample_reports_its_profile_size_and_fixed_headroom()
    {
        var build = NesSampleProjectBuilds.Build(Mapper0Sample);

        var report = NesCapacityReportProjection.Create(build);

        Assert.Equal(NesCapacityReportProjection.Schema, report.Schema);
        Assert.Equal("nes", report.Target);
        Assert.Equal(build.Report.SelectedProfile, report.SelectedProfile);
        Assert.Contains("mapper-0", report.SelectedProfile, StringComparison.Ordinal);
        Assert.Equal(build.Report.PrgRomSize, report.PrgRomSizeBytes);
        Assert.Equal(build.Report.ChrRomSize, report.ChrRomSizeBytes);
        AssertRegion(report.FixedRegion, NesCapacityReportProjection.FixedRegionName);
        Assert.Equal(build.Report.FixedPayloadBytes, report.FixedRegion.UsedBytes);
        Assert.Equal(build.Report.FixedHeadroomBytes, report.FixedRegion.HeadroomBytes);

        // Nothing is banked here, so the report says so instead of printing an empty phase map.
        Assert.Null(report.BankedProgram);
        Assert.Contains(report.Notes, note => note.Contains("fixed-resident", StringComparison.Ordinal));
        Assert.DoesNotContain(
            report.Warnings,
            warning => warning.Resource == NesCapacityReportProjection.BankedRegionName);
    }

    [Fact]
    public void Banked_sample_maps_every_phase_to_its_banks_and_reports_both_headroom_figures()
    {
        var build = NesSampleProjectBuilds.Build(BankedSample);
        var placement = Assert.IsType<NesProgramBankPlacementReport>(build.Report.BankPlacement);

        var report = NesCapacityReportProjection.Create(build);

        AssertRegion(report.FixedRegion, NesCapacityReportProjection.FixedRegionName);
        Assert.Equal(build.Report.FixedHeadroomBytes, report.FixedRegion.HeadroomBytes);

        var banked = Assert.IsType<NesCapacityBankedProgram>(report.BankedProgram);
        AssertRegion(banked.Region, NesCapacityReportProjection.BankedRegionName);
        Assert.Equal(placement.ProgramR6HeadroomBytes, banked.Region.HeadroomBytes);

        Assert.Equal(
            placement.Phases.Select(phase => phase.UnitName),
            banked.Phases.Select(phase => phase.Unit));
        Assert.All(banked.Phases, phase => Assert.NotEmpty(phase.Phase));
        var hot = Assert.Single(banked.Phases.Where(phase => phase.IsHotFramePhase));
        Assert.Equal(banked.HotPhaseUnit, hot.Unit);
        Assert.Equal(placement.HotPhasePhysicalBank, banked.HotPhasePhysicalBank);
        Assert.Contains(banked.HotPhasePhysicalBank!.Value, hot.PhysicalBanks);

        Assert.NotEmpty(banked.Banks);
        Assert.All(banked.Banks, bank => Assert.InRange(bank.UsedBytes, 0, bank.CapacityBytes));
        Assert.Equal(build.Report.ProgramR6Bytes, banked.Region.UsedBytes);
        foreach (var phase in banked.Phases.Where(phase => phase.Bytes > 0))
        {
            Assert.All(
                phase.PhysicalBanks,
                bank => Assert.Contains(banked.Banks, occupancy => occupancy.PhysicalBank == bank));
        }
    }

    [Fact]
    public void Fixed_headroom_shrinks_as_logic_is_added_and_only_a_nearly_full_region_warns()
    {
        var small = Report(Filler(50));
        var larger = Report(Filler(150));

        Assert.Equal(small.SelectedProfile, larger.SelectedProfile);
        Assert.Equal(small.FixedRegion.CapacityBytes, larger.FixedRegion.CapacityBytes);
        Assert.True(
            larger.FixedRegion.HeadroomBytes < small.FixedRegion.HeadroomBytes,
            "adding logic must consume fixed headroom");
        Assert.Empty(small.Warnings);
        Assert.Empty(larger.Warnings);

        // Calibrate from the two builds above instead of pinning a size, then aim just past the
        // near-cliff share so the region is nearly full but the program still fits.
        var bytesPerStatement = (larger.FixedRegion.UsedBytes - small.FixedRegion.UsedBytes) / 100.0;
        Assert.True(bytesPerStatement > 0, "the filler must emit code");
        var targetHeadroom =
            larger.FixedRegion.CapacityBytes * (NesCapacityReportProjection.NearCliffHeadroomPercent - 2) / 100.0;
        var statements = 150 + (int)((larger.FixedRegion.HeadroomBytes - targetHeadroom) / bytesPerStatement);

        var nearCliff = Report(Filler(statements));

        Assert.Equal(larger.SelectedProfile, nearCliff.SelectedProfile);
        Assert.True(nearCliff.FixedRegion.HeadroomBytes > 0, "the near-cliff program must still fit");
        Assert.True(nearCliff.FixedRegion.HeadroomBytes < larger.FixedRegion.HeadroomBytes);
        var warning = Assert.Single(nearCliff.Warnings);
        Assert.Equal(NesCapacityReportProjection.NearCliffCategory, warning.Category);
        Assert.Equal(NesCapacityReportProjection.FixedRegionName, warning.Resource);
        Assert.Equal(nearCliff.FixedRegion.HeadroomBytes, warning.Headroom);
        Assert.True(warning.HeadroomPercent < warning.ThresholdPercent);
        Assert.Contains("warning, not an error", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Fixture_video_safe_report_matches_the_enforced_frame_plan_cost()
    {
        var build = NesSampleProjectBuilds.Build(BankedFrameLoadFixture);
        var expectedPlan = NesFramePlan.Create(
            build.Report.SelectedProfile,
            hasFrameBoundary: true,
            retainedOamByteCount: 4,
            usesPackedColumns: false,
            useSequentialOamPublication: false,
            useFourScreenNametables: false);
        var imposed = expectedPlan.VideoSafeCycleCost(null);

        var report = NesCapacityReportProjection.Create(build);

        var videoSafe = Assert.Single(
            report.CpuWork.Windows,
            window => window.Window == SdkCpuWorkWindowIds.VideoSafe);
        Assert.Equal(imposed, videoSafe.KnownLowerCycles);
        Assert.Equal(imposed, videoSafe.KnownUpperCycles);
        Assert.InRange(imposed, 700, 800);

        var videoSafeResource = AssertResource(report, SdkCpuWorkWindowIds.VideoSafe);
        Assert.Equal(imposed, videoSafeResource.Used);
        Assert.Equal(videoSafe.CapacityCycles, videoSafeResource.Capacity);
    }

    [Fact]
    public void Resources_share_one_vocabulary_and_the_binding_constraint_has_the_lowest_relative_headroom()
    {
        var report = NesCapacityReportProjection.Create(NesSampleProjectBuilds.Build(PrgBoardEscalationFixture));

        Assert.False(string.IsNullOrWhiteSpace(report.BindingConstraint.Name));
        AssertResource(report, NesCapacityReportProjection.FixedRegionName);
        AssertResource(report, NesCapacityReportProjection.BankedRegionName);
        var hotPhase = AssertResource(
            report,
            NesCapacityReportProjection.HotPhaseBankPrefix + report.BankedProgram!.HotPhaseUnit);
        Assert.Contains("preserve single-bank placement", hotPhase.Remedy, StringComparison.Ordinal);
        Assert.Contains("automatically span R6 banks", hotPhase.Remedy, StringComparison.Ordinal);
        Assert.DoesNotContain("ABI roadmap", hotPhase.Remedy, StringComparison.Ordinal);
        AssertResource(report, SdkCpuWorkWindowIds.Frame);
        AssertResource(report, SdkCpuWorkWindowIds.VideoSafe);
        Assert.All(report.Resources, resource =>
        {
            Assert.False(string.IsNullOrWhiteSpace(resource.Name));
            Assert.False(string.IsNullOrWhiteSpace(resource.Unit));
            Assert.InRange(resource.Used, 0, resource.Capacity);
            Assert.Equal(resource.Capacity - resource.Used, resource.Headroom);
            Assert.False(string.IsNullOrWhiteSpace(resource.NextUnit));
            Assert.True(resource.NextUnitCost > 0);
            Assert.False(string.IsNullOrWhiteSpace(resource.Remedy));
        });

        var binding = Assert.Single(report.Resources, resource => resource.IsBindingConstraint);
        var lowestRelativeHeadroom = report.Resources
            .Where(resource => resource.Capacity > 0)
            .Min(resource => resource.Headroom / (double)resource.Capacity);
        Assert.Equal(report.BindingConstraint.Name, binding.Name);
        Assert.Equal(lowestRelativeHeadroom, binding.Headroom / (double)binding.Capacity);
    }

    [Fact]
    public void Near_cliff_warnings_cover_hot_phase_and_cpu_window_resources()
    {
        var report = NesCapacityReportProjection.Create(SyntheticNearCliffBuild());
        var hotResource = NesCapacityReportProjection.HotPhaseBankPrefix + "program:main:frame";

        Assert.Contains(report.Warnings, warning => warning.Resource == hotResource);
        Assert.Contains(report.Warnings, warning => warning.Resource == SdkCpuWorkWindowIds.VideoSafe);
        Assert.DoesNotContain(
            report.Warnings,
            warning => warning.Resource == NesCapacityReportProjection.BankedRegionName);
        Assert.Contains(
            report.BindingConstraint.Name,
            report.BindingConstraint.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Serialized_report_is_deterministic_json_that_names_both_headroom_figures()
    {
        var build = NesSampleProjectBuilds.Build(BankedSample);

        var json = NesCapacityReportProjection.Serialize(build);

        Assert.Equal(json, NesCapacityReportProjection.Serialize(build));
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(NesCapacityReportProjection.Schema, root.GetProperty("schema").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("bindingConstraint").GetProperty("name").GetString()));
        Assert.Equal(
            build.Report.FixedHeadroomBytes,
            root.GetProperty("fixedRegion").GetProperty("headroomBytes").GetInt32());
        Assert.Equal(
            build.Report.BankPlacement!.ProgramR6HeadroomBytes,
            root.GetProperty("bankedProgram").GetProperty("region").GetProperty("headroomBytes").GetInt32());
        Assert.NotEmpty(root.GetProperty("bankedProgram").GetProperty("phases").EnumerateArray());
        Assert.NotEmpty(root.GetProperty("resources").EnumerateArray());
        Assert.Contains(
            "ROM table",
            root.GetProperty("duplication").GetProperty("coverage").GetString()!,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Runtime_arithmetic_reserves_user_locals_that_the_constant_form_does_not()
    {
        var compact = Report(ArithmeticProgram("a * 4"));
        var general = Report(ArithmeticProgram("a * b"));

        // The NES multiply loop takes its scratch from the user-local reserve, unnamed.
        Assert.True(general.Locals.UsedBytes > compact.Locals.UsedBytes);
        Assert.Equal(compact.Locals.NamedVariableBytes, general.Locals.NamedVariableBytes);
        Assert.True(general.Locals.UnnamedBytes > compact.Locals.UnnamedBytes);
    }

    [Fact]
    public void Fixed_prg_overflow_names_the_report_resource_what_fills_it_and_its_remedy()
    {
        var overflow = NesCapacityReportProjection.FixedPrgExceeded(
            NesLinkConstraint.FixedPrg,
            usedBytes: 16_300,
            capacityBytes: 16_256,
            [
                new NesFixedBankRoutines("text routines", 900),
                new NesFixedBankRoutines("world activation", 1_500),
                new NesFixedBankRoutines("audio routines", 900),
                new NesFixedBankRoutines("world activation", 1_048),
                new NesFixedBankRoutines("empty group", 0),
                new NesFixedBankRoutines("world-pack runtime", 3_000),
            ]);

        Assert.IsAssignableFrom<InvalidOperationException>(overflow);
        Assert.Equal(NesLinkConstraint.FixedPrg, overflow.Constraint);
        Assert.Contains(
            "NES fixed-prg is exhausted: the program needs at least 16,300 bytes, but its capacity is 16,256 bytes.",
            overflow.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "Fixed PRG holds startup and runtime code (8,952 bytes), world-pack runtime (3,000 bytes), world activation (2,548 bytes), audio routines (900 bytes), text routines (900 bytes).",
            overflow.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("empty group", overflow.Message, StringComparison.Ordinal);
        Assert.Contains(NesCapacityReportProjection.FixedPrgRemedy, overflow.Message, StringComparison.Ordinal);

        // When recorded groups claim every byte, no empty startup bucket is appended.
        var allClaimed = NesCapacityReportProjection.FixedPrgExceeded(
            NesLinkConstraint.FixedPrg,
            usedBytes: 16_300,
            capacityBytes: 16_256,
            [new NesFixedBankRoutines("world-pack runtime", 16_300)]);
        Assert.DoesNotContain("startup and runtime code", allClaimed.Message, StringComparison.Ordinal);
        Assert.Contains("Fixed PRG holds world-pack runtime (16,300 bytes).", allClaimed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Full_nes_fixed_bank_reports_recorded_routine_groups_largest_first_before_and_at_link()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-fixed-overflow-").FullName;
        try
        {
            TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, _) => x < 4 ? ((byte)0, (byte)0, (byte)0) : ((byte)0xFF, (byte)0xFF, (byte)0xFF));
            var tableDeclarations = string.Concat(Enumerable.Range(0, 65).Select(index => $"u8 FixedFiller{index}(u8 i) => i;\n"));
            var source = $$"""
                FontAsset Ui = Font.Asset("font.png", "A");
                {{tableDeclarations}}
                void Main()
                {
                    Video.Init();
                    u8 frame = 0;
                    while (true)
                    {
                        if (frame == 1)
                        {
                            Text.Print(Ui, 2, 2, "A");
                        }

                        frame += 1;
                        Video.WaitVBlank();
                    }
                }
                """;

            // Calibrate from a fitting code-banked build so both the pre-link check and the linker's veneer
            // overflow are exercised without pinning today's routine sizes.
            var control = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                baseDirectory: directory,
                programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg);
            Assert.True(
                control.Report.FixedVeneerBytes >= 12 && control.Report.FixedHeadroomBytes > 0,
                "The control build no longer leaves fixed headroom beside a fixed veneer; the test cannot separate pre-link and at-link overflows.");

            var beforeLinkTableBytes = control.Report.FixedHeadroomBytes + control.Report.FixedVeneerBytes + 64;
            var atLinkTableBytes = control.Report.FixedHeadroomBytes + (control.Report.FixedVeneerBytes / 2);

            NesLinkCapacityException CompileWithFixedTable(int tableBytes)
            {
                var tables = new Dictionary<string, RetroSharp.Sdk.CompilerGeneratedRomTable>(StringComparer.Ordinal);
                var remaining = tableBytes;
                for (var index = 0; remaining > 0; index++)
                {
                    var chunk = Math.Min(remaining, RetroSharp.Sdk.CompilerGeneratedRomTable.MaxBytes);
                    var name = $"FixedFiller{index}";
                    tables[name] = new(name, new byte[chunk]);
                    remaining -= chunk;
                }

                return Assert.Throws<NesLinkCapacityException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                    source,
                    baseDirectory: directory,
                    generatedRomTablesOverride: tables,
                    programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg));
            }

            var beforeLink = CompileWithFixedTable(beforeLinkTableBytes);
            var atLink = CompileWithFixedTable(atLinkTableBytes);

            AssertFixedOverflow(beforeLink, beforeLinkTableBytes);
            AssertFixedOverflow(atLink, atLinkTableBytes);
            Assert.NotEqual(beforeLink.Message, atLink.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        static void AssertFixedOverflow(NesLinkCapacityException overflow, int tableBytes)
        {
            DiagnosticAssert.Program(overflow, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
            Assert.Equal(NesLinkConstraint.FixedPrg, overflow.Constraint);
            Assert.Contains("NES fixed-prg is exhausted:", overflow.Message, StringComparison.Ordinal);
            Assert.Contains("but its capacity is 16,256 bytes.", overflow.Message, StringComparison.Ordinal);
            var expectedTable = $"generated ROM tables ({CapacityResources.Quantity(tableBytes, CapacityResources.ByteUnit)})";
            var holdsIndex = overflow.Message.IndexOf("Fixed PRG holds ", StringComparison.Ordinal);
            var tableIndex = overflow.Message.IndexOf(expectedTable, StringComparison.Ordinal);
            var startupIndex = overflow.Message.IndexOf("startup and runtime code (", StringComparison.Ordinal);
            Assert.True(holdsIndex >= 0, overflow.Message);
            Assert.True(tableIndex > holdsIndex, overflow.Message);
            Assert.True(startupIndex > tableIndex, overflow.Message);
            Assert.Contains(NesCapacityReportProjection.FixedPrgRemedy, overflow.Message, StringComparison.Ordinal);
        }
    }

    private static void AssertRegion(NesCapacityRegion region, string expectedName)
    {
        Assert.Equal(expectedName, region.Region);
        Assert.Equal(region.UsedBytes + region.HeadroomBytes, region.CapacityBytes);
        Assert.True(region.UsedBytes > 0, $"{expectedName} must hold something");
        Assert.True(region.HeadroomBytes >= 0);
        Assert.InRange(region.UsedPercent, 0, 100);
    }

    private static CapacityResource AssertResource(NesCapacityReport report, string expectedName) =>
        Assert.Single(report.Resources, resource => resource.Name == expectedName);

    private static NesCapacityReport Report(string source) =>
        NesCapacityReportProjection.Create(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source));

    private static NesRomBuildResult SyntheticNearCliffBuild()
    {
        var hotCapacity = NesProgramBankPlanner.ProgramBankSize - NesProgramBankPlanner.BankEdgeJumpSize;
        var hotBytes = hotCapacity - 16;
        var placement = new NesProgramBankPlacementReport(
            [
                new NesProgramPhaseBankPlacement(
                    "program:main:frame",
                    NesPrgPlacementPhase.Hot,
                    [4],
                    hotBytes),
            ],
            HotPhasePhysicalBank: 4,
            HotPhaseUnitName: "program:main:frame",
            HotPhaseBytes: hotBytes,
            ProgramR6HeadroomBytes: 12_000,
            DuplicatedSharedBytes: 0,
            [
                new NesProgramBankOccupancy(4, hotBytes, NesProgramBankPlanner.ProgramBankSize),
                new NesProgramBankOccupancy(5, 0, NesProgramBankPlanner.ProgramBankSize),
            ]);
        var videoSafeContributor = SdkCpuWorkContributor.Create(
            Portable2DCpuWork.WorldCommit,
            SdkCpuWorkContributorCategories.TargetRuntime,
            "synthetic near-cliff video-safe budget",
            count: 1,
            unitLower: 2_200,
            unitUpper: 2_200,
            calibration: "test");
        var cpuWork = SdkCpuWorkReport.Create(
            "nes",
            "synthetic",
            "cpu-cycles",
            29_780,
            [],
            [],
            [
                SdkCpuWorkWindowReport.Create(SdkCpuWorkWindowIds.Frame, 29_780, [], []),
                SdkCpuWorkWindowReport.Create(SdkCpuWorkWindowIds.VideoSafe, 2_273, [videoSafeContributor], []),
            ]);
        var buildReport = new NesRomBuildReport
        {
            SelectedProfile = "synthetic",
            PrgRomSize = 65_536,
            ChrRomSize = 8_192,
            FixedPayloadBytes = 1_000,
            ProgramR6Bytes = hotBytes,
            FixedVeneerBytes = 0,
            PinnedR7Bytes = 0,
            BootR7Bytes = 0,
            ResidentChrBytes = 0,
            Segments = [],
            FixedSymbols = new Dictionary<string, ushort>(StringComparer.Ordinal),
            BankedSymbols = new Dictionary<string, NesPrgSymbol>(StringComparer.Ordinal),
            PlacementUnits = [],
            UserVariables = [],
            RuntimeRegions = [],
            SharedSdkSubroutines = [],
            CpuWork = cpuWork,
            FixedHeadroomBytes = 8_000,
            BankPlacement = placement,
            R7Banks = null,
            UserFunctionCalls = NesUserFunctionCallAccountingReport.Empty,
            SharedUserBodies = [],
        };
        return new NesRomBuildResult([], buildReport);
    }
}
