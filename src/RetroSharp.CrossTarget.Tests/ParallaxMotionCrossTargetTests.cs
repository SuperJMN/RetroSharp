extern alias targetGameBoy;
extern alias targetNes;

namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Language.Frontend;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.MegaDrive;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;
using Xunit;

/// <summary>
/// The routine of <see cref="LayerMotion.Place"/> on the processor of every target, against positions worked out by hand.
/// Each console places every case as it starts, one after another through the same camera and scratch bytes.
/// </summary>
public sealed class ParallaxMotionCrossTargetTests
{
    private const string Source = "void Main() { while (true) { } }";

    // camera + (factor - 1) * (camera + view / 2 - origin) - offset, to the nearest pixel.
    private static readonly (double Factor, double Offset, double Origin, int View, int Scene, int Camera, int Expected)[] Cases =
    [
        // The layers of samples/parallax/landscape on its way out and back, and after a jump.
        (0, 0, 128, 160, 576, 48, 48),
        (0, 0, 128, 160, 576, 148, 48),
        (0.15, 0, 128, 160, 576, 48, 48),
        (0.15, 0, 128, 160, 576, 148, 63),
        (0.15, 0, 128, 160, 576, 48, 48),
        (0.3, 0, 128, 160, 576, 148, 78),
        (0.6, 0, 128, 160, 576, 148, 108),
        (1, 0, 128, 160, 576, 148, 148),
        (1.4, 0, 128, 160, 576, 148, 188),
        // Across the camera's low byte, to the scene's end and left of the layer.
        (0.15, 0, 128, 160, 576, 255, 79), // 79.05
        (0.15, 0, 128, 160, 576, 256, 79), // 79.2
        (0.15, 0, 128, 160, 576, 416, 103), // 103.2
        (1.4, 0, 128, 160, 576, 416, 563), // 563.2
        (1.4, 0, 128, 160, 576, 0, -19), // -19.2
        // A scene of 96 pixels shown centred, where the camera is negative.
        (0.5, 0, 0, 160, 96, -32, -56),
        (1.4, 0, 0, 160, 96, -32, -13), // -12.8
        (0.15, 0, 8, 160, 96, -32, -66),
        // Halves, a layer that moves against the camera, and the end of the longest scene.
        (0.15, 0, 128, 160, 576, 38, 47), // 46.5
        (0.15, 0, 128, 160, 576, 238, 77), // 76.5
        (1, -2.5, 0, 160, 576, 255, 258), // 257.5
        (-0.5, 0, 0, 160, 576, 300, -270),
        (0.6, 24, 0, 256, 32760, 32504, 19427), // 19427.2
        (0.999, 0, 0, 160, 32760, 32000, 31968), // 31967.92
    ];

    public static TheoryData<string> Targets => ParallaxSamples.Targets;

    [Theory]
    [MemberData(nameof(Targets))]
    public void Every_console_places_a_layer_where_its_factor_says(string target)
    {
        var (rom, results, bigEndian) = Build(target);
        using var screen = ConsoleScreen.PowerOn(target, rom);
        for (var frame = 0; frame < 30; frame++)
        {
            screen.RunFrame();
        }

        int Position(int index)
        {
            var (first, second) = (screen.ByteAt(results + (index * 2)), screen.ByteAt(results + (index * 2) + 1));
            return bigEndian ? (short)(first << 8 | second) : (short)(second << 8 | first);
        }

        Assert.Equal(Cases.Select(at => (at, at.Expected)), Cases.Select((at, index) => (at, Position(index))));
    }

    private static (byte[] Rom, int Results, bool BigEndian) Build(string target)
    {
        switch (target)
        {
            case "gb":
                var gameBoy = new GameBoyPlacer();
                return (targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSource(
                    Portable2DFrontend.Instance, Source, machineExtensions: new([gameBoy])), gameBoy.Ram.Results, false);
            case "nes":
                var nes = new NesPlacer();
                return (targetNes::RetroSharp.NES.NesRomCompiler.CompileSource(
                    Portable2DFrontend.Instance, Source, machineExtensions: new([nes])), nes.Ram.Results, false);
            case "sms" or "gg":
                var sega = new MasterSystemPlacer();
                return (MasterSystemRomCompiler.CompileSource(
                    Portable2DFrontend.Instance, Source,
                    profile: target == "gg" ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem,
                    machineExtensions: new([sega])), sega.Ram.Results, false);
            default:
                var megaDrive = new MegaDrivePlacer();
                var program = Portable2DFrontend.Instance.Prepare(new(Source, MegaDriveRomCompiler.Intrinsics, MegaDriveRomCompiler.Capabilities));
                return (MegaDriveRomCompiler.Compile(program, megaDrive).Rom, 0xFF0000 | megaDrive.Ram.Results, true);
        }
    }

    // The bytes the cases share, and the routine of each with the camera it reads.
    private readonly record struct PlacerRam(ushort Start)
    {
        internal const int Bytes = 2 + LayerMotion.ScratchBytes;

        internal static int TotalBytes => Bytes + (Cases.Length * 2);

        internal ushort Results => (ushort)(Start + Bytes);

        internal void EmitAll(Action<int, ushort> store, Action<RuntimeRoutine> emit, bool bigEndian = false)
        {
            for (var index = 0; index < Cases.Length; index++)
            {
                var (factor, offset, origin, view, scene, at, _) = Cases[index];
                var camera = Word(Start, bigEndian);
                store((byte)at, camera.Low);
                store((byte)(at >> 8), camera.High);
                emit(LayerMotion.Create(factor, offset, origin, view, 0, scene)!.Value
                    .Place(camera, Word((ushort)(Results + (index * 2)), bigEndian), (ushort)(Start + 2)));
            }
        }

        private static RuntimeWord Word(ushort address, bool bigEndian) =>
            bigEndian ? new((ushort)(address + 1), address) : new(address, (ushort)(address + 1));
    }

    private sealed class GameBoyPlacer : GameBoyMachineExtension
    {
        public override string Id => "test.gb.placer";

        internal PlacerRam Ram { get; private set; }

        public override void AllocateRam(IZ80FamilyRamAllocator ram) => Ram = new(ram.Allocate("placer", PlacerRam.TotalBytes).Start);

        public override void EmitStartupBeforeMain(GameBoyLoweringContext context) => Ram.EmitAll(
            (value, address) =>
            {
                context.Builder.LoadAImmediate(value);
                context.Builder.StoreA(address);
            },
            context.Expressions.EmitRuntime);
    }

    private sealed class MasterSystemPlacer : MasterSystemMachineExtension
    {
        public override string Id => "test.sms.placer";

        internal PlacerRam Ram { get; private set; }

        public override void AllocateRam(IZ80FamilyRamAllocator ram) => Ram = new(ram.Allocate("placer", PlacerRam.TotalBytes).Start);

        public override void EmitStartupBeforeMain(MasterSystemLoweringContext context) => Ram.EmitAll(
            (value, address) =>
            {
                context.Builder.LoadAImmediate(value);
                context.Builder.StoreA(address);
            },
            context.Expressions.EmitRuntime);
    }

    private sealed class NesPlacer : NesMachineExtension
    {
        public override string Id => "test.nes.placer";

        internal PlacerRam Ram { get; private set; }

        public override void AllocateRam(INesRamAllocator ram, NesRamSetup setup) => Ram = new(ram.Allocate("placer", PlacerRam.TotalBytes).Start);

        public override void EmitStartupBeforeRender(NesLoweringContext context) => Ram.EmitAll(
            (value, address) =>
            {
                context.Builder.LoadAImmediate(value);
                context.Builder.StoreAAbsolute(address);
            },
            context.Expressions.EmitRuntime);
    }

    // The Mega Drive compiles routines after the program, so its start calls them.
    private sealed class MegaDrivePlacer : MegaDriveMachineExtension
    {
        private Vdp video = null!;

        public override string Id => "test.md.placer";

        internal PlacerRam Ram { get; private set; }

        public override void Configure(IFrontendProgram program, SharedBodyPlan bodies, Vdp vdp)
        {
            video = vdp;
            vdp.Patterns(new byte[32], new byte[2], 0);
            var ram = new RamBlockFields("placer");
            var bytes = ram.Field(PlacerRam.TotalBytes);
            vdp.Reserve(ram);
            Ram = new(bytes);
        }

        public override void Initialize() => video.Rom.Reference(0x4EB9, "$place"); // JSR

        public override bool EmitRoutines(bool waits)
        {
            video.Rom.Label("$place");
            Ram.EmitAll(
                (value, address) =>
                {
                    video.Rom.Instruction(0x11FC, value); // MOVE.B #value,address
                    video.Rom.Word(address);
                },
                video.EmitRuntime,
                bigEndian: true);
            video.Rom.Word(0x4E75); // RTS
            return false;
        }
    }
}
