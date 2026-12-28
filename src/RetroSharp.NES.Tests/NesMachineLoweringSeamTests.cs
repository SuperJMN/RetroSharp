extern alias targetNes;

namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

public sealed class NesMachineLoweringSeamTests
{
    [Fact]
    public void A_physical_wait_without_extensions_publishes_the_hardware_queues_and_charges_dma()
    {
        const string source = """
            [intrinsic("sprite_entry_set")] extern void Set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);
            [intrinsic("vblank_scroll_set")] extern void Scroll(u8 x, u8 y);
            [intrinsic("vblank_cell_write")] extern void Write(u8 x, u8 y, u8 tile);
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            [intrinsic("vblank_wait")] extern void Wait();

            void Main()
            {
                Set(0, 40, 22, 2, 0);
                Scroll(9, 0);
                Write(3, 2, 7);
                Color(1, 21);
                Wait();
                Scroll(17, 0);
                Wait();
                while (true) { }
            }
            """;
        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance, source, machineExtensions: MachineExtensionSet<NesMachineExtension>.Empty);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.Equal(40, cpu.Oam(3));
        Assert.Equal(17, cpu.ScrollX);
        Assert.Equal(7, cpu.PpuVram(0x2000 + 2 * 32 + 3));
        Assert.Equal(21, cpu.PpuVram(0x3F01));
        Assert.DoesNotContain(cpu.PpuWrites, write => cpu.IsUnsafe(write));
        Assert.DoesNotContain(cpu.OamWrites, write => cpu.IsUnsafe(write));
        Assert.Equal(1, cpu.ResetCount);

        var report = build.Report.CpuWork;
        var transfer = Assert.Single(report.Contributors, work => work.Id == SdkCpuWorkContributorIds.SpritePublishTransfer);
        Assert.Equal(514, transfer.UnitUpper);
        var safe = Assert.Single(report.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.Contains(safe.Contributors, work => work.Id == SdkCpuWorkContributorIds.SpritePublish);
        Assert.DoesNotContain(report.Unknowns, unknown => Portable2DCpuWork.Unknowns.Contains(unknown));
    }

    [Fact]
    public void A_shadow_entry_without_a_wait_does_not_charge_dma()
    {
        const string source = """
            [intrinsic("sprite_entry_set")] extern void Set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);
            void Main()
            {
                Set(0, 40, 22, 2, 0);
                while (true) { }
            }
            """;
        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance, source, machineExtensions: MachineExtensionSet<NesMachineExtension>.Empty);

        var report = build.Report.CpuWork;
        Assert.DoesNotContain(report.Contributors, work => work.Id == SdkCpuWorkContributorIds.SpritePublishTransfer);
        var safe = Assert.Single(report.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        Assert.DoesNotContain(safe.Contributors, work => work.Id == SdkCpuWorkContributorIds.SpritePublish);
        Assert.DoesNotContain(report.Unknowns, unknown => Portable2DCpuWork.Unknowns.Contains(unknown));
    }

    private const string WaitLoop = """
        [intrinsic("vblank_wait")] extern void Wait();
        void Main() { while (true) { Wait(); } }
        """;

    [Fact]
    public void A_library_with_multiple_maps_can_show_the_boot_image_without_a_release_protocol()
    {
        var extensions = MachineExtensionSet<NesMachineExtension>.Empty.With(new MultiMap());
        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance, WaitLoop, machineExtensions: extensions);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(12);

        Assert.True(cpu.RenderingEnabled);
    }

    private sealed class MultiMap : NesMachineExtension
    {
        public override string Id => "test.maps";
        public override NesBackgroundImage CreateBackgroundImage(NesBackgroundSetup setup) =>
            NesBackgroundImage.Blank() with { WindowKeys = ["first", "second"] };
    }

    [Fact]
    public void An_extension_drain_must_fit_beside_the_physical_wait()
    {
        // The 2,040 cycles fit in a blank on their own, but not beside the NMI and wait overhead.
        var extensions = MachineExtensionSet<NesMachineExtension>.Empty.With(new PpuDrain(340));
        var error = DiagnosticAssert.ThrowsProgram(
            () => targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance, WaitLoop, machineExtensions: extensions),
            DiagnosticCodes.TargetCapacityExceeded);

        Assert.Contains("2040", error.Message, StringComparison.Ordinal);
        Assert.Contains("NTSC video-safe window", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_window_charges_a_drain_without_a_library_contributor_name()
    {
        var extensions = MachineExtensionSet<NesMachineExtension>.Empty.With(new PpuDrain(100));
        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance, WaitLoop, machineExtensions: extensions);

        var safe = Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        var wait = Assert.Single(safe.Contributors, work => work.Id == SdkCpuWorkContributorIds.FrameBoundaryActive);
        Assert.Equal(wait.UnitUpper + 600, safe.KnownUpper);
    }

    private sealed class PpuDrain(int bytes) : NesMachineExtension
    {
        public override string Id => "test.nes.drain";

        public override NesVBlankWork PlanVBlank(NesVBlankSetup setup) => new() { DrainCycles = 6 * bytes };

        public override void EmitVBlankWork(NesLoweringContext context)
        {
            for (var i = 0; i < bytes; i++)
            {
                context.Builder.LoadAImmediate(0);
                context.Builder.StoreAAbsolute(0x2007);
            }
        }
    }

    [Fact]
    public void Library_neutral_extension_runs_startup_call_word_rom_data_ram_and_nmi_hooks()
    {
        var probe = new ProbeExtension();
        var extensions = Portable2DNesLowering.CreateExtensions().With(probe);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("nes")]);

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            MachineLoweringSeamProbePlugin.ProgramSource,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.Equal(1, cpu.Ram(vars["done"]));
        Assert.Equal(0x5A, cpu.Ram(probe.StartupSlot.Start));
        Assert.Equal(0xC3, cpu.Ram(probe.CallSlot.Start));
        Assert.Equal(0x29, cpu.Ram(vars["copy"]));
        Assert.Equal(0x34, cpu.Ram(vars["wordLo"]));
        Assert.Equal(0x12, cpu.Ram(vars["wordHi"]));
        Assert.Equal(2, cpu.Ram(vars["loopSum"]));
        Assert.True(cpu.Ram(probe.VBlankCounterSlot.Start) >= 1);
        Assert.True(probe.SawPokeConstant);
        Assert.False(probe.SawMmc3);
        Assert.Equal(0x47, cpu.Oam(0));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.StartupSlot)));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.CallSlot)));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.VBlankCounterSlot)));
    }

    [Fact]
    public void A_wait_eliminated_at_the_call_site_does_not_leave_a_cell_queued_forever()
    {
        const string source = """
            [intrinsic("vblank_cell_write")]
            extern void Write(u8 x, u8 y, u8 tile);
            [intrinsic("vblank_wait")]
            extern void Wait();

            void Maybe(bool delay) { if (delay) { Wait(); } }

            void Main()
            {
                Write(3, 2, 7);
                while (true) { Maybe(false); }
            }
            """;

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            machineExtensions: MachineExtensionSet<NesMachineExtension>.Empty);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.Equal(7, cpu.PpuVram(0x2000 + 2 * 32 + 3));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Standalone_vblank_cell_write_and_text_sink_work_without_machine_extensions()
    {
        const string source = """
            [intrinsic("vblank_cell_write")]
            extern void cell_write(u8 x, u8 y, u8 tile);
            [intrinsic("vblank_cell_room")]
            extern u8 cell_room();
            [intrinsic("vblank_wait")]
            extern void vblank_wait();

            [text_sink] struct Counter
            {
                u8 total;
                void Begin(u8 seed) { total = seed; }
                void Text(string text) { total += 1; }
                void Unsigned(u16 value, i8 alignment, u8 digits, u8 radix, u8 width) { total += (u8)value; }
            }

            static class SinkOut
            {
                static u8 sum;
                static void Emit(u8 seed, [text_sink_args("seed")] Counter text) { sum = text.total; }
            }

            void Main()
            {
                u8 roomBefore = 0;
                u8 roomAfter = 0;
                u8 sinkSum = 0;
                u8 done = 0;
                roomBefore = cell_room();
                cell_write(3, 2, 7);
                cell_write(33, 40, 9);
                roomAfter = cell_room();
                u8 add = 4;
                SinkOut.Emit(10, $"AB{add}");
                sinkSum = SinkOut.sum;
                vblank_wait();
                done = 1;
                while (true)
                {
                    vblank_wait();
                }
            }
            """;

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            machineExtensions: MachineExtensionSet<NesMachineExtension>.Empty);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.Equal(1, cpu.Ram(vars["done"]));
        Assert.Equal(NesCellWriteQueue.Capacity, cpu.Ram(vars["roomBefore"]));
        Assert.Equal(NesCellWriteQueue.Capacity - 1, cpu.Ram(vars["roomAfter"]));
        Assert.Equal(15, cpu.Ram(vars["sinkSum"]));
        Assert.Equal(7, cpu.PpuVram((ushort)(0x2000 + (2 * 32) + 3)));
    }

    [Fact]
    public void Extension_nmi_hook_arms_ppuctrl_and_runs_even_without_wait_vblank()
    {
        var probe = new ProbeExtension();
        var extensions = Portable2DNesLowering.CreateExtensions().With(probe);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("nes")]);

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            MachineLoweringSeamProbePlugin.NoWaitProgramSource,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.Equal(1, cpu.Ram(vars["done"]));
        Assert.Equal(0xC3, cpu.Ram(probe.CallSlot.Start));
        Assert.True((cpu.PpuControl & 0x80) != 0, "Extension NMI hook must arm PPUCTRL bit 7.");
        Assert.True(cpu.Ram(probe.VBlankCounterSlot.Start) >= 1, "Extension NMI hook must run even without Video.WaitVBlank().");
    }

    [Fact]
    public void Volatile_prg_ram_and_mmc3_pinned_r7_extension_allocations_do_not_overlap_user_variables_or_each_other()
    {
        const string source = """
            import RetroSharp.Portable2D;
            import Test.MachineProbe;

            void Main()
            {
                Video.Init();
                u8 arr[16];
                arr[0] = 0x11;
                arr[15] = 0x22;
                u8 pinned = probe_read();
                probe_poke(0xC3);
                u8 done = 0;
                Video.WaitVBlank();
                done = 1;
            }
            """;

        var probe = new ProbeExtension(allocatePrgRam: true, pinTableInR7: true);
        var extensions = Portable2DNesLowering.CreateExtensions().With(probe);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("nes")]);

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.True(probe.SawMmc3);
        Assert.True(probe.PrgSlot.Start >= 0x6000, $"Expected PRG-RAM slot >= $6000, got ${probe.PrgSlot.Start:X4}.");
        Assert.InRange(probe.CallSlot.Start, (ushort)0x0300, (ushort)0x07FF);
        Assert.False(Overlaps(probe.CallSlot.Start, probe.CallSlot.Length, probe.PrgSlot));
        Assert.False(Overlaps(probe.VBlankCounterSlot.Start, probe.VBlankCounterSlot.Length, probe.PrgSlot));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.PrgSlot)));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.CallSlot)));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.VBlankCounterSlot)));

        Assert.Equal(1, cpu.Ram(vars["done"]));
        Assert.Equal(0x29, cpu.Ram(vars["pinned"]));
        Assert.Equal(0xC3, cpu.Ram(probe.CallSlot.Start));
        Assert.Equal(0x7E, cpu.Ram(probe.PrgSlot.Start));
        Assert.Equal(0x11, cpu.Ram(vars["arr[0]"]));
        Assert.Equal(0x22, cpu.Ram(vars["arr[15]"]));
        Assert.True(cpu.Ram(probe.VBlankCounterSlot.Start) >= 1);
    }

    [Fact]
    public void Extension_declining_nmi_vblank_work_does_not_arm_ppuctrl_or_emit_nmi_body()
    {
        var probe = new DeclinedNmiProbeExtension();
        var extensions = Portable2DNesLowering.CreateExtensions().With(probe);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("nes")]);

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            MachineLoweringSeamProbePlugin.NoWaitProgramSource,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(10);

        Assert.Equal(1, cpu.Ram(vars["done"]));
        Assert.Equal(0, cpu.PpuControl & 0x80);
        Assert.Equal(0, cpu.Ram(probe.VBlankCounterSlot.Start));
    }

    [Fact]
    public void Hardware_primitives_and_lifecycle_hooks_place_r6_segments_upload_ppu_select_chr_clear_oam_and_report_symbols()
    {
        const string source = """
            import RetroSharp.Portable2D;
            import Test.MachineProbe;

            void Main()
            {
                Video.Init();
                probe_poke(1);
                u8 r6a = probe_read();
                i16 r6pair = probe_read_word();
                u8 r6b = (u8)r6pair;
                u8 r6ptrHi = (u8)(r6pair >> 8);
                u8 done = 1;
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;

        var probe = new HardwarePrimitiveProbeExtension();
        var extensions = Portable2DNesLowering.CreateExtensions().With(probe);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("nes")]);

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);

        Assert.True(probe.SawValidation);
        Assert.Equal(1, probe.ValidationCount);
        Assert.True(probe.PlacedR6Bank >= 0);
        Assert.Equal(probe.BuiltCpuBase, probe.PlacedR6Address);
        Assert.Equal(probe.PlacedR6Bank, probe.PlacedSelfPointerBank);
        Assert.Equal(checked((ushort)(probe.PlacedR6Address + 2)), probe.PlacedSelfPointerAddress);
        Assert.Contains(build.Report.Segments, segment => segment.Owner == HardwarePrimitiveProbeExtension.R6SegmentOwner && segment.PhysicalBank == probe.PlacedR6Bank);
        Assert.True(build.Report.FixedSymbols.ContainsKey(HardwarePrimitiveProbeExtension.R6ReaderLabel));

        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.Equal(1, cpu.ResetCount);
        Assert.Equal(1, cpu.Ram(vars["done"]));
        Assert.Equal(2, cpu.Ram(probe.BootOrderSlot.Start));
        Assert.Equal(0x5C, cpu.Ram(vars["r6a"]));
        Assert.Equal(0xA3, cpu.Ram(vars["r6b"]));
        Assert.Equal((byte)(probe.PlacedR6Address >> 8), cpu.Ram(vars["r6ptrHi"]));
        Assert.True(cpu.RenderingEnabled);
        Assert.Equal(0xFF, cpu.Oam(0));
        Assert.Contains(probe.PlacedR6Bank, cpu.R6BankWrites);
        Assert.Contains(cpu.ChrBankWrites, write => write is (2, 8));
        Assert.Contains(cpu.ChrBankWrites, write => write is (5, 13));
        Assert.Contains(cpu.ChrBankWrites, write => write is (1, 6));

        var chunkBase = (ushort)(0x2000 + HardwarePrimitiveProbeExtension.TargetChunkIndex * 32);
        var actualChunk = Enumerable.Range(0, 32).Select(offset => cpu.PpuVram((ushort)(chunkBase + offset))).ToArray();
        Assert.Equal(HardwarePrimitiveProbeExtension.ChunkPayload, actualChunk);

        Assert.Equal(0x16, cpu.PpuVram(0x3F01));
        Assert.Equal(0x27, cpu.PpuVram(0x3F02));
        Assert.Equal(0x38, cpu.PpuVram(0x3F03));
        Assert.Equal(0x12, cpu.PpuVram(0x3F11));
        Assert.Equal(0x23, cpu.PpuVram(0x3F12));
        Assert.Equal(0x34, cpu.PpuVram(0x3F13));
    }

    [Fact]
    public void ValidateProgram_hook_runs_during_program_preparation_and_surfaces_diagnostics()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
            }
            """;

        var extensions = Portable2DNesLowering.CreateExtensions().With(new RejectingValidationExtension());
        var error = Assert.Throws<CompilerDiagnosticException>(() =>
            targetNes::RetroSharp.NES.NesRomCompiler.PrepareVideoProgram(
                Portable2DFrontend.Instance,
                source,
                baseDirectory: null,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]),
                machineExtensions: extensions));

        Assert.Contains("probe validation rejected", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Multiple_extensions_placing_r6_segments_pack_without_overlap_and_reject_collisions()
    {
        const string source = """
            import RetroSharp.Portable2D;
            import Test.MachineProbe;

            void Main()
            {
                Video.Init();
                u8 first = probe_read();
                i16 secondWord = probe_read_word();
                u8 second = (u8)secondWord;
                u8 done = 1;
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;

        var firstExt = new SharedBankR6Extension("test.nes.r6.first", "probe-r6:first", "test_r6_first_data", 0x6B, handlesWord: false);
        var secondExt = new SharedBankR6Extension("test.nes.r6.second", "probe-r6:second", "test_r6_second_data", 0x94, handlesWord: true);
        var extensions = Portable2DNesLowering.CreateExtensions().With(firstExt).With(secondExt);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("nes")]);

        var build = targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(10);

        Assert.Equal(1, cpu.Ram(vars["done"]));
        Assert.Equal(0x6B, cpu.Ram(vars["first"]));
        Assert.Equal(0x94, cpu.Ram(vars["second"]));
        Assert.Equal(firstExt.PlacedBank, secondExt.PlacedBank);
        Assert.True(secondExt.PlacedBankOffset >= firstExt.PlacedLength);

        var duplicateLabelExt = new SharedBankR6Extension("test.nes.r6.duplabel", "probe-r6:duplabel", "test_r6_first_data", 0x55, handlesWord: true);
        var duplicateLabelExtensions = Portable2DNesLowering.CreateExtensions().With(firstExt).With(duplicateLabelExt);
        Assert.Throws<InternalCompilerError>(() =>
            targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance,
                source,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
                sdkPluginRegistry: plugins,
                machineExtensions: duplicateLabelExtensions));
    }

    [Fact]
    public void R6_placement_rejects_mapper0_oversized_blobs_pool_exhaustion_and_fixed_duplicate_labels()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;

        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);

        // 1. Submitting an R6 blob on a mapper-0 build (without MMC3 promotion) must fail loudly, not drop silently.
        var mapper0Error = Assert.Throws<InternalCompilerError>(() =>
            targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance,
                source,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: plugins,
                machineExtensions: Portable2DNesLowering.CreateExtensions().With(
                    new RawBlobExtension("test.nes.r6.mapper0", promoteToMmc3: false, [new NesRomDataBlob("test_r6_m0", [1, 2], NesRomDataPlacementKind.R6, "probe-r6:mapper0")]))));
        Assert.Contains("requires MMC3", mapper0Error.Message, StringComparison.Ordinal);

        // 2. Submitting an R6 blob larger than one 8 KiB bank fails with the single-bank capacity error.
        var oversizedError = Assert.Throws<NesLinkCapacityException>(() =>
            targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance,
                source,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: plugins,
                machineExtensions: Portable2DNesLowering.CreateExtensions().With(
                    new RawBlobExtension("test.nes.r6.oversized", promoteToMmc3: true, [new NesRomDataBlob("test_r6_huge", new byte[8193], NesRomDataPlacementKind.R6, "probe-r6:huge")]))));
        Assert.Contains("requires 8193 bytes; one R6 resource bank holds 8192 bytes", oversizedError.Message, StringComparison.Ordinal);

        // 3. Submitting more R6 blobs than the largest 64-bank MMC3 R6 pool can fit without crossing an 8 KiB bank fails with pool exhaustion.
        var tooManyBlobs = Enumerable.Range(0, 63)
            .Select(index => new NesRomDataBlob($"test_r6_pool_{index}", new byte[4097], NesRomDataPlacementKind.R6, $"probe-r6:pool-{index}"))
            .ToArray();
        var poolError = Assert.Throws<NesLinkCapacityException>(() =>
            targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance,
                source,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: plugins,
                machineExtensions: Portable2DNesLowering.CreateExtensions().With(
                    new RawBlobExtension("test.nes.r6.pool", promoteToMmc3: true, tooManyBlobs))));
        Assert.Contains("without crossing an R6 bank", poolError.Message, StringComparison.Ordinal);

        // 4. Duplicate label on Fixed blobs is rejected by NesRomDataAllocator.Add (independent of R6 RecordPlacement).
        var duplicateFixedError = Assert.Throws<InternalCompilerError>(() =>
            targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance,
                source,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: plugins,
                machineExtensions: Portable2DNesLowering.CreateExtensions().With(
                    new RawBlobExtension(
                        "test.nes.fixed.dup",
                        promoteToMmc3: false,
                        [
                            new NesRomDataBlob("test_fixed_dup_label", [0x11], NesRomDataPlacementKind.Fixed),
                            new NesRomDataBlob("test_fixed_dup_label", [0x22], NesRomDataPlacementKind.Fixed),
                        ]))));
        Assert.Contains("already registered", duplicateFixedError.Message, StringComparison.Ordinal);

        // 5. Two extensions answering the single-owner CreateScrollEmitter hook are rejected instead of silently picking the first.
        var extensions = Portable2DNesLowering.CreateExtensions();
        var secondCameraError = Assert.Throws<InternalCompilerError>(() =>
            targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance,
                source,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: plugins,
                machineExtensions: extensions.With(new SecondCameraLoweringExtension(extensions.Extensions.OfType<Portable2DNesExtension>().Single()))));
        Assert.Contains("NES scroll emitter", secondCameraError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_extensions_cannot_choose_different_name_table_transfers()
    {
        var error = Assert.Throws<InternalCompilerError>(() => CompileIdle(new SecondTransfers()));

        Assert.Contains(Portable2DNesExtension.ExtensionId, error.Message, StringComparison.Ordinal);
        Assert.Contains("test.nes.transfers", error.Message, StringComparison.Ordinal);
    }

    private sealed class SecondTransfers : NesMachineExtension
    {
        public override string Id => "test.nes.transfers";

        public override CellWriteUsage? SelectProgram(SdkProgramIndex program, SharedBodyPlan sharedBodies, bool switchesMaps) =>
            new CellWriteUsage(true, true);
    }

    private const string IdleSource = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            while (true)
            {
                Video.WaitVBlank();
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dpcm_sample_blobs_take_64_byte_aligned_fixed_addresses_that_blobs_submitted_before_them_read(bool promoteToMmc3)
    {
        var probe = new DpcmProbeExtension(promoteToMmc3);

        var build = CompileIdle(probe);

        Assert.True(probe.RomData!.TryGetPlacement("test_dpcm_a", out var firstBank, out var first));
        Assert.True(probe.RomData.TryGetPlacement("test_dpcm_b", out var secondBank, out var second));
        Assert.Equal(new[] { -1, -1 }, new[] { firstBank, secondBank });
        Assert.True(first >= 0xC000);
        Assert.Equal(0, first % 64);
        Assert.Equal(first + 128, second);
        Assert.Equal(Enumerable.Repeat((byte)0xA5, 100), FixedPrg(build.Rom, first, 100));
        Assert.Equal(Enumerable.Repeat((byte)0x5B, 30), FixedPrg(build.Rom, second, 30));
        Assert.Equal(new[] { (byte)first, (byte)(first >> 8), (byte)second, (byte)(second >> 8) }, probe.ReaderBytes);
    }

    [Fact]
    public void Bankable_r7_data_that_overflows_pinned_r7_moves_to_r7_banks_taken_in_name_order()
    {
        var probe = new R7BankProbeExtension(bankNames: ["x", "y"]);

        var build = CompileIdle(probe);

        Assert.Equal(new[] { false, true }, probe.BanksR7DataSeen.Distinct());
        Assert.True(probe.RomData!.TryGetPlacement("test_r7_x_0", out var xBank, out var xFirst));
        Assert.True(probe.RomData.TryGetPlacement("test_r7_x_1", out var xSecondBank, out var xSecond));
        Assert.True(probe.RomData.TryGetPlacement("test_r7_y_0", out var yBank, out var yFirst));
        Assert.Equal(xBank, xSecondBank);
        Assert.True(yBank > xBank);
        Assert.Equal(new[] { 0xA000, 0xA000 + 10, 0xA000 }, new int[] { xFirst, xSecond, yFirst });
        Assert.Equal(new byte[] { (byte)yBank, 0x00, 0xA0, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 }, build.Rom.AsSpan(16 + xBank * 8 * 1_024, 10).ToArray());
        Assert.Equal(Enumerable.Repeat((byte)0x77, 20), build.Rom.AsSpan(16 + xBank * 8 * 1_024 + 10, 20).ToArray());
        Assert.Contains(build.Report.Segments, segment => segment.Owner == "probe-r7:y" && segment.PhysicalBank == yBank);
        Assert.Equal(35, build.Report.R7Banks!.UsedBytes);
    }

    [Fact]
    public void R7_bank_segments_beyond_the_largest_board_fail_with_the_r7_bank_capacity_and_need_mmc3()
    {
        var tooManyBanks = Enumerable.Range(0, 70).Select(index => $"bank{index}").ToArray();

        var capacity = Assert.Throws<NesLinkCapacityException>(() => CompileIdle(new R7BankProbeExtension(tooManyBanks)));
        var mapper0 = Assert.Throws<InternalCompilerError>(() => CompileIdle(new RawBlobExtension(
            "test.nes.r7.mapper0",
            promoteToMmc3: false,
            [new NesRomDataBlob("test_r7_m0", [1], NesRomDataPlacementKind.R7Bank, "probe-r7:mapper0") { R7Bank = "x" }])));

        Assert.Equal(NesLinkConstraint.Mmc3R7BankCapacity, capacity.Constraint);
        Assert.Contains("requires MMC3", mapper0.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void R7_bank_segments_that_overlap_in_one_bank_are_an_internal_error()
    {
        var error = Assert.Throws<InternalCompilerError>(() => CompileIdle(new R7BankProbeExtension(["x", "y"], secondSegmentOffset: 9)));

        Assert.Contains("'probe-r7:x' at offset 9 overlaps 'probe-r7:x' (10 bytes at offset 0) in R7 bank 'x'", error.Message, StringComparison.Ordinal);
    }

    private static NesRomBuildResult CompileIdle(NesMachineExtension extension) =>
        targetNes::RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            IdleSource,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]),
            machineExtensions: Portable2DNesLowering.CreateExtensions().With(extension));

    // A byte of the fixed PRG ($C000-$FFFF) of an iNES image, which is the last 16 KiB of its PRG ROM.
    private static byte[] FixedPrg(byte[] rom, ushort address, int length) =>
        rom.AsSpan(16 + rom[4] * 16 * 1_024 - (0x10000 - address), length).ToArray();

    // Submits a bankable R7 reader of two DPCM samples before them, so it builds only once both are placed.
    private sealed class DpcmProbeExtension(bool promoteToMmc3) : NesMachineExtension
    {
        public override string Id => "test.nes.dpcm";

        public INesRomDataAllocator? RomData { get; private set; }

        public byte[]? ReaderBytes { get; private set; }

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup)
        {
            if (promoteToMmc3)
            {
                ram.Allocate(Id + "_prg", 1, space: NesRamSpace.PrgRam);
            }
        }

        public override void CollectRomData(NesRomDataContext context)
        {
            if (promoteToMmc3 && !context.IsMmc3)
            {
                return;
            }

            var romData = context.RomData;
            RomData = romData;
            context.RomData.Add(new NesRomDataBlob(
                "test_dpcm_reader",
                4,
                new Dictionary<string, int>(StringComparer.Ordinal) { ["test_dpcm_reader"] = 0 },
                _ =>
                {
                    romData.TryGetPlacement("test_dpcm_a", out int _, out var first);
                    romData.TryGetPlacement("test_dpcm_b", out int _, out var second);
                    ReaderBytes = [(byte)first, (byte)(first >> 8), (byte)second, (byte)(second >> 8)];
                    return ReaderBytes;
                },
                NesRomDataPlacementKind.BankableR7,
                "probe-dpcm:reader"));
            context.RomData.Add(new NesRomDataBlob("test_dpcm_a", Enumerable.Repeat((byte)0xA5, 100).ToArray(), NesRomDataPlacementKind.DpcmSample, "probe-dpcm:a"));
            context.RomData.Add(new NesRomDataBlob("test_dpcm_b", Enumerable.Repeat((byte)0x5B, 30).ToArray(), NesRomDataPlacementKind.DpcmSample, "probe-dpcm:b"));
        }
    }

    // Overflows pinned R7 with bankable data; banked, it puts two segments in its first named bank and one in each
    // other, and the first segment reads where the second named bank went.
    private sealed class R7BankProbeExtension(IReadOnlyList<string> bankNames, int secondSegmentOffset = 10) : NesMachineExtension
    {
        public override string Id => "test.nes.r7";

        public INesRomDataAllocator? RomData { get; private set; }

        public List<bool> BanksR7DataSeen { get; } = [];

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup) =>
            ram.Allocate(Id + "_prg", 1, space: NesRamSpace.PrgRam);

        public override void CollectRomData(NesRomDataContext context)
        {
            if (!context.IsMmc3)
            {
                return;
            }

            var romData = context.RomData;
            RomData = romData;
            BanksR7DataSeen.Add(context.BanksR7Data);
            if (!context.BanksR7Data)
            {
                romData.Add(new NesRomDataBlob("test_r7_bankable", new byte[8 * 1_024 + 1], NesRomDataPlacementKind.BankableR7, "probe-r7:bankable"));
                return;
            }

            romData.Add(new NesRomDataBlob(
                $"test_r7_{bankNames[0]}_0",
                10,
                new Dictionary<string, int>(StringComparer.Ordinal) { [$"test_r7_{bankNames[0]}_0"] = 0 },
                _ =>
                {
                    romData.TryGetPlacement($"test_r7_{bankNames[1]}_0", out var bank, out var address);
                    return [(byte)bank, (byte)address, (byte)(address >> 8), 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07];
                },
                NesRomDataPlacementKind.R7Bank,
                $"probe-r7:{bankNames[0]}") { R7Bank = bankNames[0] });
            romData.Add(new NesRomDataBlob($"test_r7_{bankNames[0]}_1", Enumerable.Repeat((byte)0x77, 20).ToArray(), NesRomDataPlacementKind.R7Bank, $"probe-r7:{bankNames[0]}")
            {
                R7Bank = bankNames[0],
                R7BankOffset = secondSegmentOffset,
            });
            foreach (var name in bankNames.Skip(1))
            {
                romData.Add(new NesRomDataBlob($"test_r7_{name}_0", new byte[5], NesRomDataPlacementKind.R7Bank, $"probe-r7:{name}") { R7Bank = name });
            }
        }
    }

    private sealed class RawBlobExtension(string id, bool promoteToMmc3, IReadOnlyList<NesRomDataBlob> blobs) : NesMachineExtension
    {
        public override string Id { get; } = id;

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup)
        {
            if (promoteToMmc3)
            {
                ram.Allocate(Id + "_prg", 1, space: NesRamSpace.PrgRam);
            }
        }

        public override void CollectRomData(NesRomDataContext context)
        {
            if (promoteToMmc3 && !context.IsMmc3)
            {
                return;
            }

            foreach (var blob in blobs)
            {
                context.RomData.Add(blob);
            }
        }
    }

    // A second answer of the build's own Portable2D lowering, whose camera reads the scenes its static setup kept.
    private sealed class SecondCameraLoweringExtension(Portable2DNesExtension camera) : NesMachineExtension
    {
        public override string Id => "test.nes.second_camera";

        public override INesScrollEmitter? CreateScrollEmitter(NesVideoSetup setup) =>
            camera.CreateScrollEmitter(setup);
    }

    private static bool Overlaps(ushort address, int size, NesRamAllocation allocation) =>
        address < allocation.EndExclusive && allocation.Start < address + size;

    private sealed class ProbeExtension(
        string id = "test.nes.probe",
        bool allocatePrgRam = false,
        bool pinTableInR7 = false) : NesMachineExtension
    {
        private const string TableLabel = "test_nes_probe_table";
        private const string FixedWordLabel = "test_nes_probe_fixed_word";
        private const string HelperLabel = "test_nes_probe_helper";
        private const string WordHelperLabel = "test_nes_probe_word_helper";

        public override string Id { get; } = id;

        public NesRamAllocation StartupSlot { get; private set; }

        public NesRamAllocation CallSlot { get; private set; }

        public NesRamAllocation VBlankCounterSlot { get; private set; }

        public NesRamAllocation PrgSlot { get; private set; }

        public bool SawPokeConstant { get; private set; }

        public bool SawMmc3 { get; private set; }

        public override void CollectRomData(NesRomDataContext context) =>
            context.RomData.Add(new NesRomDataBlob(
                TableLabel,
                [0x29, 0x77],
                placement: pinTableInR7 ? NesRomDataPlacementKind.PinnedR7 : NesRomDataPlacementKind.Fixed));

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup)
        {
            StartupSlot = ram.Allocate("probe_startup", 1, space: NesRamSpace.ZeroPage);
            CallSlot = ram.Allocate("probe_call", 1, space: NesRamSpace.WorkRam);
            VBlankCounterSlot = ram.Allocate("probe_vblank", 1, space: NesRamSpace.WorkRam);
            if (allocatePrgRam)
            {
                PrgSlot = ram.Allocate("probe_prg", 4, space: NesRamSpace.PrgRam);
            }
        }

        public override void EmitStartupBeforeRender(NesLoweringContext context)
        {
            SawMmc3 = context.Hardware.IsMmc3;
            context.Builder.LoadAImmediate(0x5A);
            context.Builder.StoreAZeroPage((byte)StartupSlot.Start);
            if (allocatePrgRam)
            {
                context.Builder.LoadAImmediate(0x7E);
                context.Builder.StoreAAbsolute(PrgSlot.Start);
            }

            if (!context.Hardware.IsMmc3)
            {
                context.Builder.LoadAImmediate(0x47);
                context.Builder.StoreAAbsolute(context.Hardware.OamShadowAddress);
                context.Hardware.EmitOamDma();
            }
        }

        public override bool HasNmiVBlankWork => true;

        public override void EmitNmiVBlankWork(NesLoweringContext context)
        {
            context.Builder.Emit(0xEE, (byte)(VBlankCounterSlot.Start & 0xFF), (byte)(VBlankCounterSlot.Start >> 8)); // INC abs
        }

        public override void EmitFixedRoutines(NesLoweringContext context)
        {
            context.Builder.Label(HelperLabel);
            context.Builder.Emit(0xAD); // LDA abs
            context.Builder.EmitLabelAddress(TableLabel);
            context.Builder.Return();

            context.Builder.Label(WordHelperLabel);
            context.Builder.Emit(0xAD); // LDA abs
            context.Builder.EmitLabelAddress(FixedWordLabel);
            context.Builder.Emit(0xAE); // LDX abs
            context.Builder.EmitLabelAddress(FixedWordLabel, addend: 1);
            context.Builder.Return();
        }

        public override void EmitFixedData(NesLoweringContext context)
        {
            context.Builder.Label(FixedWordLabel);
            context.Builder.EmitWord(0x1234);
        }

        public override bool TryEmitCall(FunctionCall call, NesLoweringContext context)
        {
            if (call.Name != "probe_poke")
            {
                return false;
            }

            var arg = call.Parameters.Single();
            if (context.Expressions.TrySourceConstant(arg, out var constant) && constant == 0xC3)
            {
                SawPokeConstant = true;
            }

            context.Expressions.EmitExpressionToA(arg);
            context.Builder.StoreAAbsolute(CallSlot.Start);
            return true;
        }

        public override bool TryEmitValueCall(FunctionCall call, NesLoweringContext context)
        {
            if (call.Name != "probe_read")
            {
                return false;
            }

            context.Builder.CallSubroutine(HelperLabel);
            return true;
        }

        public override bool TryEmitWordValueCall(FunctionCall call, NesLoweringContext context)
        {
            if (call.Name != "probe_read_word")
            {
                return false;
            }

            context.Builder.CallSubroutine(WordHelperLabel);
            return true;
        }
    }

    private sealed class DeclinedNmiProbeExtension : NesMachineExtension
    {
        public override string Id => "test.nes.declined_nmi";

        public NesRamAllocation VBlankCounterSlot { get; private set; }

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup) =>
            VBlankCounterSlot = ram.Allocate("declined_nmi_counter", 1, space: NesRamSpace.WorkRam);

        // Deliberately does not override HasNmiVBlankWork: default-false opt-in must suppress NMI emission
        // even when EmitNmiVBlankWork is overridden, without reflection.
        public override void EmitNmiVBlankWork(NesLoweringContext context) =>
            context.Builder.IncrementAbsolute(VBlankCounterSlot.Start);

        public override bool TryEmitCall(FunctionCall call, NesLoweringContext context) =>
            call.Name == "probe_poke";

        public override bool TryEmitValueCall(FunctionCall call, NesLoweringContext context)
        {
            if (call.Name != "probe_read")
            {
                return false;
            }

            context.Builder.LoadAImmediate(0);
            return true;
        }
    }

    private sealed class RejectingValidationExtension : NesMachineExtension
    {
        public override string Id => "test.nes.rejecting_validation";

        public override void ValidateProgram(NesProgramValidationContext context) =>
            throw Diagnostics.Error(SourceSpan.Program, DiagnosticCodes.TargetCapacityExceeded, "probe validation rejected");
    }

    private sealed class HardwarePrimitiveProbeExtension : NesMachineExtension
    {
        internal const string R6SegmentOwner = "probe-r6:data";
        internal const string R6ReaderLabel = "test_nes_hw_r6_reader";
        internal const byte TargetChunkIndex = 5;
        private const string R6PayloadLabel = "test_nes_hw_r6_payload";
        private const string R6SelfPointerLabel = "test_nes_hw_r6_self_ptr";
        private const string R6AddressReaderLabel = "test_nes_hw_r6_addr_reader";
        private const string ChrBaseTableLabel = "test_nes_hw_chr_base";
        private const string ChrPage3TableLabel = "test_nes_hw_chr_p3";
        private const string SpriteChrTableLabel = "test_nes_hw_sprite_chr";
        private const string ChunkRomLabel = "test_nes_hw_chunk_rom";
        private const string PaletteRomLabel = "test_nes_hw_palette_rom";

        internal static readonly byte[] ChunkPayload = [.. Enumerable.Range(0, 32).Select(index => (byte)(0x40 + index))];
        internal static readonly byte[] PalettePayload =
        [
            0x0F, 0x16, 0x27, 0x38, 0x0F, 0x01, 0x11, 0x21, 0x0F, 0x02, 0x12, 0x22, 0x0F, 0x03, 0x13, 0x23,
            0x0F, 0x12, 0x23, 0x34, 0x0F, 0x04, 0x14, 0x24, 0x0F, 0x05, 0x15, 0x25, 0x0F, 0x06, 0x16, 0x26,
        ];

        public override string Id => "test.nes.hw.probe";

        public override IEnumerable<string> ReportedFixedSymbolLabels => [R6ReaderLabel];

        public bool SawValidation => ValidationCount > 0;

        public int ValidationCount { get; private set; }

        public int PlacedR6Bank { get; private set; } = -1;

        public ushort PlacedR6Address { get; private set; }

        public ushort BuiltCpuBase { get; private set; }

        public int PlacedSelfPointerBank { get; private set; } = -1;

        public ushort PlacedSelfPointerAddress { get; private set; }

        public NesRamAllocation BootOrderSlot { get; private set; }

        public NesRamAllocation ChunkIndexSlot { get; private set; }

        public NesRamAllocation BankSlot { get; private set; }

        public NesRamAllocation ChunkBufferSlot { get; private set; }

        public NesRamAllocation PaletteBufferSlot { get; private set; }

        public override void ValidateProgram(NesProgramValidationContext context) =>
            ValidationCount++;

        public override void CollectRomData(NesRomDataContext context)
        {
            PlacedR6Bank = -1;
            PlacedR6Address = 0;
            BuiltCpuBase = 0;
            PlacedSelfPointerBank = -1;
            PlacedSelfPointerAddress = 0;
            if (!context.IsMmc3)
            {
                return;
            }

            context.RomData.Add(new NesRomDataBlob(
                R6PayloadLabel,
                length: 4,
                labels: new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    [R6PayloadLabel] = 0,
                    [R6SelfPointerLabel] = 2,
                },
                build: cpuBase =>
                {
                    BuiltCpuBase = cpuBase;
                    return
                    [
                        0x5C,
                        0xA3,
                        (byte)(cpuBase & 0xFF),
                        (byte)(cpuBase >> 8),
                    ];
                },
                placement: NesRomDataPlacementKind.R6,
                owner: R6SegmentOwner));
        }

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup)
        {
            // Allocating from PRG-RAM promotes the build to MMC3 so R6/CHR banking primitives run on MMC3.
            BootOrderSlot = ram.Allocate("hw_boot_order", 1, space: NesRamSpace.PrgRam);
            ChunkIndexSlot = ram.Allocate("hw_chunk_index", 1, space: NesRamSpace.PrgRam);
            BankSlot = ram.Allocate("hw_bank_slot", 1, space: NesRamSpace.PrgRam);
            ChunkBufferSlot = ram.Allocate("hw_chunk_buf", 32, space: NesRamSpace.PrgRam);
            PaletteBufferSlot = ram.Allocate("hw_palette_buf", 32, space: NesRamSpace.PrgRam);
        }

        public override void EmitBootStateInitialization(NesLoweringContext context)
        {
            context.Builder.LoadAImmediate(1);
            context.Builder.StoreAAbsolute(BootOrderSlot.Start);
        }

        public override void EmitStartupBeforeRender(NesLoweringContext context)
        {
            context.Builder.IncrementAbsolute(BootOrderSlot.Start);
        }

        public override void EmitResidentRoutines(NesLoweringContext context)
        {
            var builder = context.Builder;
            var hw = context.Hardware;
            Assert.True(context.RomData.TryGetPlacement(R6PayloadLabel, out var placedBank, out var placedAddress));
            Assert.True(context.RomData.TryGetPlacement(R6SelfPointerLabel, out var selfBank, out var selfAddress));
            PlacedR6Bank = placedBank;
            PlacedR6Address = placedAddress;
            PlacedSelfPointerBank = selfBank;
            PlacedSelfPointerAddress = selfAddress;

            builder.Label(R6ReaderLabel);
            builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
            builder.PushA();
            builder.LoadAImmediate(checked((byte)PlacedR6Bank));
            hw.EmitMmc3SelectR6FromA();
            builder.LoadXImmediate(0);
            builder.LdaAbsoluteX(R6PayloadLabel);
            builder.PushA();
            builder.PullA();
            builder.TransferAToX();
            hw.EmitMmc3RestoreR6FromStack();
            builder.TransferXToA();
            builder.Return();

            builder.Label(R6AddressReaderLabel);
            builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
            builder.PushA();
            builder.LoadAImmediate(checked((byte)PlacedR6Bank));
            builder.StoreAAbsolute(BankSlot.Start);
            hw.EmitMmc3SelectR6FromAddress(BankSlot.Start);
            builder.LoadXImmediate(1);
            builder.LdaAbsoluteX(R6PayloadLabel);
            builder.TransferAToY();
            builder.LdaAbsoluteX(R6SelfPointerLabel);
            builder.TransferAToX();
            hw.EmitMmc3RestoreR6FromStack();
            builder.TransferYToA();
            builder.Return();
        }

        public override void EmitFixedData(NesLoweringContext context)
        {
            var builder = context.Builder;
            // Use non-boot CHR pages (boot sets R2..R5 = 4..7 and R1 = 2) so CHR assertions prove these writes ran.
            builder.Label(ChrBaseTableLabel);
            builder.Emit(8);
            builder.Label(ChrPage3TableLabel);
            builder.Emit(13);
            builder.Label(SpriteChrTableLabel);
            builder.Emit(6);
            builder.Label(ChunkRomLabel);
            builder.Emit(ChunkPayload);
            builder.Label(PaletteRomLabel);
            builder.Emit(PalettePayload);
        }

        public override bool TryEmitCall(FunctionCall call, NesLoweringContext context)
        {
            if (call.Name != "probe_poke")
            {
                return false;
            }

            var builder = context.Builder;
            var hw = context.Hardware;

            var copyLoop = builder.CreateLabel("hw_probe_copy");
            builder.LoadXImmediate(0);
            builder.Label(copyLoop);
            builder.LdaAbsoluteX(ChunkRomLabel);
            builder.StoreAAbsoluteX(ChunkBufferSlot.Start);
            builder.LdaAbsoluteX(PaletteRomLabel);
            builder.StoreAAbsoluteX(PaletteBufferSlot.Start);
            builder.IncrementX();
            builder.CompareXImmediate(32);
            builder.BranchRelative(0xD0, copyLoop); // BNE

            builder.LoadAImmediate(TargetChunkIndex);
            builder.StoreAAbsolute(ChunkIndexSlot.Start);

            // Dirty OAM shadow byte 0 so asserting $FF proves EmitClearOamShadow cleared it before EmitOamDma.
            builder.LoadAImmediate(0x42);
            builder.StoreAAbsolute(hw.OamShadowAddress);

            hw.EmitAwaitFrameSignal();
            hw.EmitPpuBlankRendering();
            hw.EmitPpuSetNameTableChunkAddressFromAddress(ChunkIndexSlot.Start);
            hw.EmitPpuUploadChunk32(ChunkBufferSlot.Start);
            hw.EmitPpuUploadPalette32(PaletteBufferSlot.Start);
            hw.EmitClearOamShadow();
            hw.EmitOamDma();

            builder.LoadXImmediate(0);
            hw.EmitMmc3SelectBackgroundChrFromTables(ChrBaseTableLabel, ChrPage3TableLabel);
            hw.EmitMmc3SelectSpriteChrFromTable(SpriteChrTableLabel);

            hw.EmitConsumeFrameSignal();
            hw.EmitRenderingOnMaskToA();
            builder.StoreAAbsolute(hw.PpuMaskAddress);
            return true;
        }

        public override bool TryEmitValueCall(FunctionCall call, NesLoweringContext context)
        {
            if (call.Name != "probe_read")
            {
                return false;
            }

            context.Builder.CallSubroutine(R6ReaderLabel);
            return true;
        }

        public override bool TryEmitWordValueCall(FunctionCall call, NesLoweringContext context)
        {
            if (call.Name != "probe_read_word")
            {
                return false;
            }

            context.Builder.CallSubroutine(R6AddressReaderLabel);
            return true;
        }
    }

    private sealed class SharedBankR6Extension(
        string id,
        string owner,
        string dataLabel,
        byte payloadByte,
        bool handlesWord) : NesMachineExtension
    {
        public override string Id { get; } = id;

        public int PlacedBank { get; private set; } = -1;

        public int PlacedBankOffset { get; private set; } = -1;

        public int PlacedLength { get; private set; }

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup) =>
            ram.Allocate(Id + "_prg", 1, space: NesRamSpace.PrgRam);

        public override void CollectRomData(NesRomDataContext context)
        {
            PlacedBank = -1;
            PlacedBankOffset = -1;
            PlacedLength = 0;
            if (!context.IsMmc3)
            {
                return;
            }

            PlacedLength = 1;
            context.RomData.Add(new NesRomDataBlob(
                dataLabel,
                [payloadByte],
                placement: NesRomDataPlacementKind.R6,
                owner: owner));
        }

        public override void EmitResidentRoutines(NesLoweringContext context)
        {
            var builder = context.Builder;
            var hw = context.Hardware;
            Assert.True(context.RomData.TryGetPlacement(dataLabel, out var placedBank, out var placedAddress));
            PlacedBank = placedBank;
            PlacedBankOffset = placedAddress - 0x8000;
            builder.Label(dataLabel + "_read");
            builder.LoadAAbsolute(hw.Mmc3R6ShadowAddress);
            builder.PushA();
            builder.LoadAImmediate(checked((byte)PlacedBank));
            hw.EmitMmc3SelectR6FromA();
            builder.LoadXImmediate(0);
            builder.LdaAbsoluteX(dataLabel);
            builder.TransferAToX();
            hw.EmitMmc3RestoreR6FromStack();
            builder.TransferXToA();
            if (handlesWord)
            {
                builder.LoadXImmediate(0);
            }

            builder.Return();
        }

        public override bool TryEmitValueCall(FunctionCall call, NesLoweringContext context)
        {
            if (handlesWord || call.Name != "probe_read")
            {
                return false;
            }

            context.Builder.CallSubroutine(dataLabel + "_read");
            return true;
        }

        public override bool TryEmitWordValueCall(FunctionCall call, NesLoweringContext context)
        {
            if (!handlesWord || call.Name != "probe_read_word")
            {
                return false;
            }

            context.Builder.CallSubroutine(dataLabel + "_read");
            return true;
        }
    }
}
