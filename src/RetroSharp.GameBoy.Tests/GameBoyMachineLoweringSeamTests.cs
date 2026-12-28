extern alias targetGameBoy;

namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using RetroSharp.Z80Family.Lowering;
using Xunit;

public sealed class GameBoyMachineLoweringSeamTests
{
    [Fact]
    public void Two_video_providers_are_rejected_before_one_can_mask_the_other()
    {
        var extensions = new MachineExtensionSet<GameBoyMachineExtension>([new Video("first"), new Video("second")]);
        var error = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() =>
            targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
                Portable2DFrontend.Instance, "void Main() { }", machineExtensions: extensions));

        Assert.Contains("Game Boy video work", error.Message);
        Assert.Contains("'first' and 'second'", error.Message);
    }

    private sealed class Video(string id) : GameBoyMachineExtension
    {
        public override string Id => id;
        public override GameBoyVideoWork PrepareVideo(GameBoyVideoSetup setup) => GameBoyVideoWork.Empty;
    }

    [Theory]
    [InlineData("u8 low = (u8)first;")]
    [InlineData("u8 low[1] = [(u8)first];")]
    [InlineData("Pair values[1] = [{low:(u8)first}];")]
    public void A_word_primitive_sees_setup_until_the_first_dynamic_branch(string declaration)
    {
        var probe = new ProbeExtension { ReportSetup = true };
        var build = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            $$"""
            struct Pair { u8 low; }
            inline i16 Read() => probe_read_word();
            void Main()
            {
                i16 first = 0;
                i16 second = 0;
                if (true) { first = Read(); }
                if (first > 0)
                {
                    {{declaration}}
                    second = Read();
                }
                u8 done = 1;
                while (true) { }
            }
            """,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("gb")]),
            machineExtensions: Portable2DGameBoyLowering.CreateExtensions().With(probe));
        GameBoyCodegenRun.Run(build).AssertValues("first=4661 second=4660");
        Assert.True(probe.SawWordInBranch);
        Assert.Contains(probe.Narrowings, check => check.Type == "u8" &&
            check.Span.Document?.Text.Substring(check.Span.Start, check.Span.Length) == "(u8)first");
    }

    [Fact]
    public void Reading_an_argument_twice_runs_its_effect_once()
    {
        var probe = new ProbeExtension { RepeatArgument = true };
        var extensions = Portable2DGameBoyLowering.CreateExtensions().With(probe);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("gb")]);

        var build = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            MachineLoweringSeamProbePlugin.RepeatedArgument,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(vars["done"], 1);

        Assert.Equal(9, cpu.Wram(probe.CallSlot.Start));
    }

    [Fact]
    public void Library_neutral_extension_runs_startup_call_word_rom_table_hram_and_vblank_hooks()
    {
        var probe = new ProbeExtension();
        var extensions = Portable2DGameBoyLowering.CreateExtensions().With(probe);
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("gb")]);

        var build = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            MachineLoweringSeamProbePlugin.ProgramSource,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            machineExtensions: extensions);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(vars["done"], 1);

        Assert.NotEmpty(cpu.OamDmaTransfers);
        Assert.Equal(0x5B, cpu.Wram(probe.StartupSlot.Start));
        Assert.Equal(0xA5, cpu.Wram(probe.FastSlot.Start));
        Assert.Equal(0xC3, cpu.Wram(probe.CallSlot.Start));
        Assert.Equal(0x37, cpu.Wram(vars["copy"]));
        Assert.Equal(0x34, cpu.Wram(vars["wordLo"]));
        Assert.Equal(0x12, cpu.Wram(vars["wordHi"]));
        Assert.Equal(2, cpu.Wram(vars["loopSum"]));
        Assert.True(cpu.Wram(probe.VBlankCounterSlot.Start) >= 1);

        Assert.InRange(probe.FastSlot.Start, (ushort)0xFF80, (ushort)0xFFFE);
        Assert.Equal(32768, build.Rom.Length);
        Assert.False(probe.TableWasBanked);
        Assert.False(probe.SawBankedProgram);
        Assert.True(probe.SawForBody);
        Assert.True(probe.SawExpandedCall);
        Assert.NotEmpty(probe.Narrowings);
        Assert.True(probe.SawPokeConstant);
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.StartupSlot)));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.FastSlot)));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.CallSlot)));
        Assert.True(build.Report.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.VBlankCounterSlot)));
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

        var build = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            machineExtensions: MachineExtensionSet<GameBoyMachineExtension>.Empty);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(vars["done"], 1);

        Assert.Equal(targetGameBoy::RetroSharp.GameBoy.GameBoyTarget.Capabilities.TilemapQueueCapacity, cpu.Wram(vars["roomBefore"]));
        Assert.Equal(targetGameBoy::RetroSharp.GameBoy.GameBoyTarget.Capabilities.TilemapQueueCapacity - 1, cpu.Wram(vars["roomAfter"]));
        Assert.Equal(15, cpu.Wram(vars["sinkSum"]));
        Assert.Equal(7, cpu.Vram((ushort)(0x9800 + (2 * 32) + 3)));
    }

    [Fact]
    public void Standalone_room_read_keeps_the_queue_but_not_a_folded_away_write()
    {
        const string source = """
            [intrinsic("vblank_cell_write")] extern void Put(u8 x, u8 y, u8 tile);
            [intrinsic("vblank_cell_room")] extern u8 Room();
            [intrinsic("vblank_wait")] extern void Wait();
            void Maybe(bool draw) { if (draw) { Put(3, 2, 7); } }
            void Main()
            {
                u8 available = 0;
                while (true) { Maybe(false); available = Room(); Wait(); }
            }
            """;

        var build = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(Portable2DFrontend.Instance, source);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunFrames(12);
        var available = build.Report.UserVariables.Single(variable => variable.Name == "available").Address;

        Assert.Equal(targetGameBoy::RetroSharp.GameBoy.GameBoyTarget.Capabilities.TilemapQueueCapacity, cpu.Wram(available));
        var onlyRoom = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source.Replace("Maybe(false); ", "", StringComparison.Ordinal));
        Assert.Equal(GameBoyCapacityReportProjection.Create(onlyRoom).Program.ProgramBytes,
            GameBoyCapacityReportProjection.Create(build).Program.ProgramBytes);
    }

    private static bool Overlaps(ushort address, int size, Z80FamilyRamAllocation allocation) =>
        address < allocation.EndExclusive && allocation.Start < address + size;

    private sealed class ProbeExtension(string id = "test.gb.probe") : GameBoyMachineExtension
    {
        private const string TableLabel = "test_gb_probe_table";
        private const string HelperLabel = "test_gb_probe_helper";

        public override string Id { get; } = id;

        public override bool UsesSpriteTable => true;

        public Z80FamilyRamAllocation StartupSlot { get; private set; }

        public Z80FamilyRamAllocation FastSlot { get; private set; }

        public Z80FamilyRamAllocation CallSlot { get; private set; }

        public Z80FamilyRamAllocation VBlankCounterSlot { get; private set; }

        public bool TableWasBanked { get; private set; } = true;

        public bool SawBankedProgram { get; private set; } = true;

        public bool ReportSetup { get; init; }
        public bool SawWordInBranch { get; private set; }

        public bool RepeatArgument { get; init; }

        public bool SawForBody { get; private set; }

        public bool SawExpandedCall { get; private set; }

        public List<(string Type, RetroSharp.Core.SourceSpan Span)> Narrowings { get; } = [];

        public bool SawPokeConstant { get; private set; }

        public override void CollectRomData(GameBoyRomDataContext context) =>
            context.RomData.Add(new Z80FamilyRomDataBlob(TableLabel, [0x37, 0x99]));

        public override void AllocateRam(IZ80FamilyRamAllocator ram)
        {
            FastSlot = ram.Allocate("probe_fast", 1, memoryClass: Z80FamilyRamClass.HighRam);
            StartupSlot = ram.Allocate("probe_startup", 1);
            CallSlot = ram.Allocate("probe_call", 1);
            VBlankCounterSlot = ram.Allocate("probe_vblank", 1);
        }

        public override void EmitStartupDisplayOff(GameBoyLoweringContext context)
        {
            SawBankedProgram = context.Hardware.UsesBankedProgram;
            context.Builder.LoadAImmediate(0x5A);
            context.Builder.StoreA(StartupSlot.Start);
            context.Builder.LoadAImmediate(0xA4);
            context.Hardware.StoreHighRamA((byte)(FastSlot.Start - 0xFF00));
        }

        public override void EmitStartupBeforeMain(GameBoyLoweringContext context)
        {
            context.Builder.LoadA(StartupSlot.Start);
            context.Builder.Emit(0x3C); // INC A
            context.Builder.StoreA(StartupSlot.Start);
            context.Hardware.LoadHighRamA((byte)(FastSlot.Start - 0xFF00));
            context.Builder.Emit(0x3C); // INC A
            context.Hardware.StoreHighRamA((byte)(FastSlot.Start - 0xFF00));
        }

        public override bool HasFixedRoutines(GameBoyLoweringContext context) => true;

        public override void EmitFixedRoutinesAndData(GameBoyLoweringContext context)
        {
            TableWasBanked = context.RomData.TryGetPlacement(TableLabel, out var bank, out _) && bank != 0;
            context.Builder.Label(HelperLabel);
            context.Builder.LoadHlLabel(TableLabel);
            context.Builder.LoadAFromHl();
            context.Builder.Return();
        }

        public override void EmitVBlankWork(GameBoyLoweringContext context)
        {
            context.Builder.LoadA(VBlankCounterSlot.Start);
            context.Builder.Emit(0x3C); // INC A
            context.Builder.StoreA(VBlankCounterSlot.Start);
        }

        public override bool TryEmitCall(FunctionCall call, GameBoyLoweringContext context)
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

            if (RepeatArgument)
            {
                context.Expressions.EmitSourceExpressionToA(arg);
            }
            context.Expressions.EmitSourceExpressionToA(arg);
            context.Builder.StoreA(CallSlot.Start);
            return true;
        }

        public override bool TryEmitValueCall(FunctionCall call, GameBoyLoweringContext context)
        {
            if (call.Name != "probe_read")
            {
                return false;
            }

            if (RepeatArgument)
            {
                context.Builder.LoadA(CallSlot.Start);
                context.Builder.Emit(0x3C); // INC A
                context.Builder.StoreA(CallSlot.Start);
                return true;
            }
            context.Builder.Call(HelperLabel);
            return true;
        }

        public override bool TryEmitWordValueCall(FunctionCall call, GameBoyLoweringContext context)
        {
            if (call.Name != "probe_read_word")
            {
                return false;
            }

            if (ReportSetup && !context.Expressions.IsSetupPosition)
                SawWordInBranch = context.Expressions.IsWordStorage(new SdkStorageLocation.Local("first"));
            context.Builder.LoadHl(ReportSetup && context.Expressions.IsSetupPosition ? (ushort)0x1235 : (ushort)0x1234);
            return true;
        }

        public override void ValidateNarrowing(ExpressionSyntax expression, string destinationType, GameBoyLoweringContext context) =>
            Narrowings.Add((destinationType, expression.Span));

        public override void EnterForBody(ForSyntax loop) => SawForBody = true;

        public override void EnterExpandedCall(FunctionCall call, FunctionSyntax function)
        {
            if (call.Name == "Touch")
            {
                SawExpandedCall = true;
            }
        }
    }
}
