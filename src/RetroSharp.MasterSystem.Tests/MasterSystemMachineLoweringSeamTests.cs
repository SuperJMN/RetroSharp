namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Lowering;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using RetroSharp.Z80Family.Lowering;
using Xunit;

public sealed class MasterSystemMachineLoweringSeamTests
{
    [Fact]
    public void Two_background_providers_are_rejected_before_one_can_mask_the_other()
    {
        var extensions = new MachineExtensionSet<MasterSystemMachineExtension>([new Image("first"), new Image("second")]);
        var error = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() =>
            MasterSystemRomCompiler.CompileSourceWithReport("void Main() { }", machineExtensions: extensions));

        Assert.Contains("Master System background image", error.Message);
        Assert.Contains("'first' and 'second'", error.Message);
    }

    private sealed class Image(string id) : MasterSystemMachineExtension
    {
        public override string Id => id;
        public override MasterSystemBackgroundImage CreateBackgroundImage(MasterSystemBackgroundSetup setup) =>
            MasterSystemBackgroundImage.Blank(setup.Profile);
    }

    [Theory]
    [InlineData(-1, 32)]
    [InlineData(191, 33)]
    [InlineData(192, 32)]
    [InlineData(int.MaxValue, 32)]
    public void A_sprite_upload_must_stay_inside_the_sprite_pattern_table(int first, int length) =>
        Assert.Throws<RetroSharp.Core.InternalCompilerError>(() => new MasterSystemSpriteUpload("extra", first, new byte[length]));

    [Fact]
    public void A_sprite_upload_may_end_at_the_last_byte_before_the_name_table() =>
        Assert.Equal(191, new MasterSystemSpriteUpload("extra", 191, new byte[32]).FirstTile);

    [Fact]
    public void An_extension_that_fills_an_empty_imported_table_is_named_in_the_contract_error()
    {
        var writer = new EmptyTableWriter();
        var plugins = BankReadTests.PluginWith(analysis =>
            analysis.DeclareImportedRomTable("rows", analysis.View.Declarations.Single(symbol => symbol.Name == "Stage")));

        var error = Assert.Throws<RetroSharp.Core.InternalCompilerError>(() => MasterSystemRomCompiler.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;
            SceneAsset Stage = Scene.Load("assets/maps/animated.tmj");
            void Main() { Video.Init(); }
            """,
            TestRepository.Path("samples/tiled-animation"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: plugins.Register(Portable2DPlugin.Create()),
            machineExtensions: Portable2DMasterSystemLowering.CreateExtensions().With(writer)));

        Assert.Contains(writer.Id, error.Message, StringComparison.Ordinal);
        Assert.Contains("broke the plugin API's contract", error.Message, StringComparison.Ordinal);
        Assert.Contains("'rows'", error.Message, StringComparison.Ordinal);
    }

    private sealed class EmptyTableWriter : MasterSystemMachineExtension
    {
        public override string Id => "RetroSharp.Test.BankData";
        public override byte[]? FillImportedRomTable(RetroSharp.Sdk.ImportedRomTable table) => [];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reading_an_argument_twice_runs_its_effect_once(bool gameGear)
    {
        var probe = new ProbeExtension { RepeatArgument = true };
        var extensions = Portable2DMasterSystemLowering.CreateExtensions().With(probe);
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("sms", "gg")]);

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            MachineLoweringSeamProbePlugin.RepeatedArgument,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            profile: profile,
            machineExtensions: extensions);
        var vars = compiled.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: gameGear);
        machine.RunFrames(15);

        Assert.Equal(1, machine.Peek(vars["done"]));
        Assert.Equal(9, machine.Peek(probe.CallSlot.Start));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Library_neutral_extension_runs_startup_call_word_rom_table_ram_vdp_and_vblank_hooks(bool gameGear)
    {
        var probe = new ProbeExtension();
        var extensions = Portable2DMasterSystemLowering.CreateExtensions().With(probe);
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("sms", "gg")]);

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            MachineLoweringSeamProbePlugin.ProgramSource,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            profile: profile,
            machineExtensions: extensions);
        var vars = compiled.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: gameGear);
        machine.RunFrames(15);

        Assert.Equal(0, machine.ResetCount);
        Assert.Equal(1, machine.Peek(vars["done"]));
        Assert.Equal(0x5B, machine.Peek(probe.StartupSlot.Start));
        Assert.Equal(0xC3, machine.Peek(probe.CallSlot.Start));
        Assert.Equal(0x42, machine.Peek(vars["copy"]));
        Assert.Equal(0x34, machine.Peek(vars["wordLo"]));
        Assert.Equal(0x12, machine.Peek(vars["wordHi"]));
        Assert.Equal(2, machine.Peek(vars["loopSum"]));
        Assert.True(machine.Peek(probe.VBlankCounterSlot.Start) >= 1);
        Assert.Equal(0x05, machine.VdpRegister(7) & 0x0F);

        Assert.Equal(profile.IsGameGear, probe.SawGameGear);
        Assert.False(probe.SawBankedRom);
        Assert.Equal(0, probe.TableBank);
        Assert.True(probe.SawForBody);
        Assert.True(probe.SawExpandedCall);
        Assert.True(probe.SawNarrowing);
        Assert.True(probe.SawPokeConstant);
        Assert.True(compiled.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.StartupSlot)));
        Assert.True(compiled.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.CallSlot)));
        Assert.True(compiled.UserVariables.All(v => !Overlaps(v.Address, v.Size, probe.VBlankCounterSlot)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hardware_primitives_and_lifecycle_hooks_transfer_vram_cram_clear_sat_and_release_boot_hold(bool gameGear)
    {
        var probe = new HardwarePrimitiveProbeExtension();
        var extensions = Portable2DMasterSystemLowering.CreateExtensions().With(probe);
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("sms", "gg")]);

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;
            import Test.MachineProbe;

            void Main()
            {
                u8 done = 0;
                Video.Init();
                Video.WaitVBlank();
                Video.WaitVBlank();
                probe_poke(1);
                done = 1;
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            profile: profile,
            machineExtensions: extensions);

        var vars = compiled.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: gameGear);
        for (var frame = 0; frame < 10 && machine.Peek(probe.HoldReleasedSlot.Start) == 0; frame++)
        {
            machine.RunFrame();
        }

        Assert.Equal(1, machine.Peek(probe.HoldReleasedSlot.Start));
        Assert.False(machine.DisplayEnabled);

        machine.RunFrames(10);

        Assert.Equal(0, machine.ResetCount);
        Assert.Equal(1, machine.Peek(vars["done"]));
        Assert.True(machine.DisplayEnabled);
        Assert.Equal(2, machine.Peek(probe.BootOrderSlot.Start));
        Assert.Equal(2, machine.Peek(probe.HoldReleasedSlot.Start));

        var vram = machine.Vram(HardwarePrimitiveProbeExtension.VramTargetAddress, HardwarePrimitiveProbeExtension.VramPayload.Length);
        Assert.Equal(HardwarePrimitiveProbeExtension.VramPayload, vram);

        var cram = machine.Cram(0, HardwarePrimitiveProbeExtension.CramPayload.Length);
        Assert.Equal(HardwarePrimitiveProbeExtension.CramPayload, cram);

        Assert.Equal(0xD0, machine.Vram(0x3F00, 1)[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Camera_seam_hooks_run_relocatable_blob_modulo_register_write_and_nametable_clear(bool gameGear)
    {
        var probe = new CameraSeamProbeExtension();
        var extensions = Portable2DMasterSystemLowering.CreateExtensions().With(probe);
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create(), MachineLoweringSeamProbePlugin.Create("sms", "gg")]);

        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;
            import Test.MachineProbe;

            void Main()
            {
                Video.Init();
                Tilemap.Set(0, 0, 1);
                u8 done = 0;
                Video.WaitVBlank();
                probe_poke(1);
                done = 1;
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import, MachineLoweringSeamProbePlugin.Import],
            sdkPluginRegistry: plugins,
            profile: profile,
            machineExtensions: extensions);

        var vars = compiled.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: gameGear);
        machine.RunFrames(15);

        Assert.Equal(0, machine.ResetCount);
        Assert.Equal(1, machine.Peek(vars["done"]));
        // Tilemap.Set drew tile 1 at cell (0, 0), read from VRAM before EmitClearNameTable ran.
        Assert.Equal(1, machine.Peek(probe.NameTableCellSlot.Start));
        // Self-referencing relocatable blob: first word points to payload byte 0xA5 right after the 2-byte pointer.
        Assert.Equal(0xA5, machine.Peek(probe.RelocResultSlot.Start));
        // EmitHlModulo: unsigned 45 mod 16 = 13, signed (-3) mod 10 = 7 (unsigned 65533 mod 10 would be 3).
        Assert.Equal(13, machine.Peek(probe.UnsignedModSlot.Start));
        Assert.Equal(7, machine.Peek(probe.SignedModSlot.Start));
        // EmitRegisterWriteFromAWithInterruptsOff wrote backdrop color 0x07 into VDP register 7.
        Assert.Equal(0x07, machine.VdpRegister(7) & 0x0F);
        // EmitClearNameTable cleared cell (0,0) that Tilemap.Set had written.
        Assert.Equal(0, machine.Vram(0x3800, 1)[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Standalone_vblank_cell_write_and_text_sink_work_without_machine_extensions(bool gameGear)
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

        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            profile: profile,
            machineExtensions: MachineExtensionSet<MasterSystemMachineExtension>.Empty);
        var vars = compiled.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: gameGear);
        machine.RunFrames(10);

        Assert.Equal(0, machine.ResetCount);
        Assert.Equal(1, machine.Peek(vars["done"]));
        Assert.Equal(profile.Capabilities.TilemapQueueCapacity, machine.Peek(vars["roomBefore"]));
        Assert.Equal(profile.Capabilities.TilemapQueueCapacity - 1, machine.Peek(vars["roomAfter"]));
        Assert.Equal(15, machine.Peek(vars["sinkSum"]));
        Assert.Equal(7, machine.Vram((ushort)(0x3800 + (((2 * 32) + 3) * 2)), 1)[0]);
        // Without a library the background stays blank: the built-in tiles' default colors (white, orange, red and black),
        // and the border, sprite entry 0, showing entry 0's white.
        var defaults = profile.CramBytes([.. new[] { 0x3F, 0x0B, 0x03, 0x00 }.Select(profile.CramFromSmsColor)]);
        var entryBytes = defaults.Length / 4;
        Assert.Equal(defaults, machine.Cram(0, defaults.Length));
        Assert.Equal(defaults[..entryBytes], machine.Cram(16 * entryBytes, entryBytes));
    }

    private static bool Overlaps(ushort address, int size, Z80FamilyRamAllocation allocation) =>
        address < allocation.EndExclusive && allocation.Start < address + size;

    private sealed class ProbeExtension(string id = "test.sms.probe") : MasterSystemMachineExtension
    {
        private const string TableLabel = "test_sms_probe_table";
        private const string HelperLabel = "test_sms_probe_helper";

        public override string Id { get; } = id;

        public Z80FamilyRamAllocation StartupSlot { get; private set; }

        public Z80FamilyRamAllocation CallSlot { get; private set; }

        public Z80FamilyRamAllocation VBlankCounterSlot { get; private set; }

        public bool SawGameGear { get; private set; }

        public bool SawBankedRom { get; private set; } = true;

        public int TableBank { get; private set; } = -1;

        public bool RepeatArgument { get; init; }

        public bool SawForBody { get; private set; }

        public bool SawExpandedCall { get; private set; }

        public bool SawNarrowing { get; private set; }

        public bool SawPokeConstant { get; private set; }

        public override void CollectRomData(MasterSystemRomDataContext context) =>
            context.RomData.Add(new Z80FamilyRomDataBlob(TableLabel, [0x42, 0x88]));

        public override void AllocateRam(IZ80FamilyRamAllocator ram)
        {
            StartupSlot = ram.Allocate("probe_startup", 1);
            CallSlot = ram.Allocate("probe_call", 1);
            VBlankCounterSlot = ram.Allocate("probe_vblank", 1);
        }

        public override void EmitStartupDisplayOff(MasterSystemLoweringContext context)
        {
            SawGameGear = context.Hardware.Profile.IsGameGear;
            SawBankedRom = context.Hardware.UsesBankedRom;
            context.Hardware.EmitRegisterWriteWithInterruptsOff(7, 0x05);
            context.Builder.LoadAImmediate(0x5A);
            context.Builder.StoreA(StartupSlot.Start);
        }

        public override void EmitStartupBeforeMain(MasterSystemLoweringContext context)
        {
            context.Builder.LoadA(StartupSlot.Start);
            context.Builder.Emit(0x3C); // INC A
            context.Builder.StoreA(StartupSlot.Start);
        }

        public override bool HasFixedRoutines(MasterSystemLoweringContext context) => true;

        public override void EmitFixedRoutinesAndData(MasterSystemLoweringContext context)
        {
            context.Builder.Label(HelperLabel);
            context.Builder.LoadHlLabel(TableLabel);
            context.Builder.LoadAFromHl();
            context.Builder.Return();
            TableBank = context.RomData.TryGetPlacement(TableLabel, out var bank, out _) ? bank : 0;
        }

        public override void EmitVBlankWork(MasterSystemLoweringContext context)
        {
            context.Builder.LoadA(VBlankCounterSlot.Start);
            context.Builder.Emit(0x3C); // INC A
            context.Builder.StoreA(VBlankCounterSlot.Start);
        }

        public override bool TryEmitCall(FunctionCall call, MasterSystemLoweringContext context)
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

        public override bool TryEmitValueCall(FunctionCall call, MasterSystemLoweringContext context)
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

        public override bool TryEmitWordValueCall(FunctionCall call, MasterSystemLoweringContext context)
        {
            if (call.Name != "probe_read_word")
            {
                return false;
            }

            context.Builder.LoadHl(0x1234);
            return true;
        }

        public override void ValidateNarrowing(ExpressionSyntax expression, string destinationType, MasterSystemLoweringContext context) =>
            SawNarrowing = true;

        public override void EnterForBody(ForSyntax loop) => SawForBody = true;

        public override void EnterExpandedCall(FunctionCall call, FunctionSyntax function)
        {
            if (call.Name == "Touch")
            {
                SawExpandedCall = true;
            }
        }
    }

    private sealed class HardwarePrimitiveProbeExtension : MasterSystemMachineExtension
    {
        private const string VramBlobLabel = "test_sms_hw_vram_blob";
        private const string CramBlobLabel = "test_sms_hw_cram_blob";
        private const string DirtySatBlobLabel = "test_sms_hw_dirty_sat_blob";
        internal const ushort VramTargetAddress = 0x1000;

        // 260 bytes = 1 full 256-byte OTIR page + 4 tail bytes, exercising both loops in EmitVdpDataCopyFromHlBc.
        internal static readonly byte[] VramPayload = [.. Enumerable.Range(0, 260).Select(index => (byte)((index * 7 + 3) & 0xFF))];
        internal static readonly byte[] CramPayload = [0x15, 0x2A, 0x33, 0x0C];

        public override string Id => "test.sms.hw.probe";

        public Z80FamilyRamAllocation BootOrderSlot { get; private set; }

        public Z80FamilyRamAllocation HoldReleasedSlot { get; private set; }

        public override void CollectRomData(MasterSystemRomDataContext context)
        {
            context.RomData.Add(new Z80FamilyRomDataBlob(VramBlobLabel, VramPayload));
            context.RomData.Add(new Z80FamilyRomDataBlob(CramBlobLabel, CramPayload));
            context.RomData.Add(new Z80FamilyRomDataBlob(DirtySatBlobLabel, [0x42]));
        }

        public override void AllocateRam(IZ80FamilyRamAllocator ram)
        {
            BootOrderSlot = ram.Allocate("hw_boot_order", 1);
            HoldReleasedSlot = ram.Allocate("hw_hold_released", 1);
        }

        public override void EmitBootStateInitialization(MasterSystemLoweringContext context)
        {
            context.Builder.LoadAImmediate(1);
            context.Builder.StoreA(BootOrderSlot.Start);
        }

        public override void EmitStartupDisplayOff(MasterSystemLoweringContext context)
        {
            context.Builder.LoadA(BootOrderSlot.Start);
            context.Builder.Emit(0x3C); // INC A (must observe 1 -> 2)
            context.Builder.StoreA(BootOrderSlot.Start);
        }

        public override MasterSystemBootDisplayHold TryEmitBootDisplayHold(MasterSystemLoweringContext context) =>
            MasterSystemBootDisplayHold.HoldUntilRelease;

        public override void EmitDisplayHoldRelease(MasterSystemLoweringContext context)
        {
            var done = context.Builder.CreateLabel("hw_probe_release_done");
            context.Builder.LoadA(HoldReleasedSlot.Start);
            context.Builder.CompareImmediate(2);
            context.Builder.JumpRelative(0x28, done); // JR Z: already released
            context.Builder.Emit(0x3C); // INC A: 0 -> 1 on frame 1 (kept off), 1 -> 2 on frame 2 (turns display on)
            context.Builder.StoreA(HoldReleasedSlot.Start);
            context.Builder.CompareImmediate(2);
            context.Builder.JumpRelative(0x20, done); // JR NZ
            context.Hardware.EmitDisplayOnWithInterruptsOff();
            context.Builder.Label(done);
        }

        public override bool TryEmitCall(FunctionCall call, MasterSystemLoweringContext context)
        {
            if (call.Name != "probe_poke")
            {
                return false;
            }

            var builder = context.Builder;
            var hw = context.Hardware;
            builder.Emit(0xF3); // DI
            hw.EmitDisplayOffWithInterruptsOff();
            builder.LoadHl(hw.VramWriteCommand(VramTargetAddress));
            hw.EmitVdpControlWordFromHl();
            builder.LoadHlLabel(VramBlobLabel);
            builder.LoadBc((ushort)VramPayload.Length);
            hw.EmitVdpDataCopyFromHlBc("hw_probe_vram");
            builder.LoadHlLabel(CramBlobLabel);
            builder.Emit(0x06, (byte)CramPayload.Length); // LD B,len
            hw.EmitCramWriteFromHlB();
            // Dirty SAT entry 0 with a non-EndOfList byte so asserting $D0 proves EmitClearSpriteTable actually wrote it.
            builder.LoadHl(hw.VramWriteCommand(0x3F00));
            hw.EmitVdpControlWordFromHl();
            builder.LoadHlLabel(DirtySatBlobLabel);
            builder.LoadBc(1);
            hw.EmitVdpDataCopyFromHlBc("hw_probe_dirty_sat");
            hw.EmitClearSpriteTable(retainsSprites: false);
            builder.XorA();
            builder.StoreA(hw.FramePendingAddress);
            hw.EmitAwaitFrameInterrupt();
            hw.EmitDisplayOnWithInterruptsOff();
            builder.Emit(0xFB); // EI
            return true;
        }
    }

    private sealed class CameraSeamProbeExtension : MasterSystemMachineExtension
    {
        private const string RelocBlobLabel = "test_sms_reloc_blob";
        private static readonly Z80FamilyRomDataBlob RelocBlob = new(
            RelocBlobLabel,
            3,
            new Dictionary<string, int> { [RelocBlobLabel] = 0 },
            (address, _) =>
            {
                var payloadAddress = address + 2;
                return [(byte)(payloadAddress & 0xFF), (byte)(payloadAddress >> 8), 0xA5];
            });

        public override string Id => "test.sms.camera.seam.probe";

        public Z80FamilyRamAllocation NameTableCellSlot { get; private set; }

        public Z80FamilyRamAllocation RelocResultSlot { get; private set; }

        public Z80FamilyRamAllocation UnsignedModSlot { get; private set; }

        public Z80FamilyRamAllocation SignedModSlot { get; private set; }

        public override void CollectRomData(MasterSystemRomDataContext context) =>
            context.RomData.Add(RelocBlob);

        public override void AllocateRam(IZ80FamilyRamAllocator ram)
        {
            NameTableCellSlot = ram.Allocate("seam_name_table_cell", 1);
            RelocResultSlot = ram.Allocate("seam_reloc_result", 1);
            UnsignedModSlot = ram.Allocate("seam_umod", 1);
            SignedModSlot = ram.Allocate("seam_smod", 1);
        }

        public override bool HasFixedRoutines(MasterSystemLoweringContext context) => true;

        public override void EmitFixedRoutinesAndData(MasterSystemLoweringContext context) =>
            context.Hardware.EmitRomDataBlobIfFixed(RelocBlob);

        public override bool TryEmitCall(FunctionCall call, MasterSystemLoweringContext context)
        {
            if (call.Name != "probe_poke")
            {
                return false;
            }

            var builder = context.Builder;
            var hw = context.Hardware;

            // Dereference the self-referencing pointer in RelocBlob to verify address relocation.
            builder.LoadHlLabel(RelocBlobLabel);
            builder.Emit(0x5E); // LD E,(HL)
            builder.IncrementHl();
            builder.Emit(0x56); // LD D,(HL)
            builder.Emit(0x1A); // LD A,(DE)
            builder.StoreA(RelocResultSlot.Start);

            // Unsigned 45 mod 16 = 13.
            builder.LoadHl(45);
            hw.EmitHlModulo(16, null, signed: false);
            builder.LoadAFromL();
            builder.StoreA(UnsignedModSlot.Start);

            // Signed -3 mod 10 = 7 (floored); unsigned 65533 mod 10 would be 3.
            builder.LoadHl(unchecked((ushort)(-3)));
            hw.EmitHlModulo(10, null, signed: true);
            builder.LoadAFromL();
            builder.StoreA(SignedModSlot.Start);

            // Read VRAM cell (0, 0) ($3800) before clearing, write VDP register 7 = 0x07 from A, and clear the name table.
            builder.Emit(0xF3); // DI
            hw.EmitDisplayOffWithInterruptsOff();
            builder.LoadHl(hw.NameTableVramAddress); // VRAM read command (bits 15-14 = 00)
            hw.EmitVdpControlWordFromHl();
            builder.Emit(0xDB, 0xBE); // IN A,($BE)
            builder.StoreA(NameTableCellSlot.Start);
            builder.LoadAImmediate(0x07);
            hw.EmitRegisterWriteFromAWithInterruptsOff(7);
            hw.EmitClearNameTable(hw.NameTableRows);
            builder.XorA();
            builder.StoreA(hw.FramePendingAddress);
            hw.EmitAwaitFrameInterrupt();
            hw.EmitDisplayOnWithInterruptsOff();
            builder.Emit(0xFB); // EI
            return true;
        }
    }
}
