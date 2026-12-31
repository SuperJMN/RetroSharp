namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>samples/tiled-triggers on the Game Boy, as <see cref="TiledTriggersScenario"/> plays it.</summary>
public sealed class TiledTriggersSampleTests
{
    [Fact]
    public void Doors_switch_rooms_and_music_and_signs_show_while_the_player_stands_by()
    {
        var directory = TestRepository.Directory(TiledTriggersScenario.SampleDirectory);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, TiledTriggersScenario.SourcePath)),
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        TiledTriggersScenario.Run(new Machine(build));
    }

    // Under Camera.Follow the door's world can be requested from anywhere (#1497): from a function outside
    // every class that the door's handler calls, or from an actor's step that the game runs.
    [Theory]
    [InlineData("Helper")]
    [InlineData("Actor")]
    public void A_world_requested_from_a_helper_or_an_actor_starts_with_the_camera_on_the_player(string activation)
    {
        var directory = TestRepository.Directory(TiledTriggersScenario.SampleDirectory);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            TiledTriggersScenario.WithDoorActivation(File.ReadAllText(Path.Combine(directory, TiledTriggersScenario.SourcePath)), Enum.Parse<DoorActivation>(activation)),
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        TiledTriggersScenario.RunThroughTheDoors(new Machine(build));
    }

    // A banked program's code depends on whether the layout reserves a switchable program bank: with one, its banked
    // map reads call a shared reader instead of switching banks inline. At the edge of bank 0 the build without that
    // bank needs it and the build with it fits bank 0 (#4595): the build keeps the bank, ends, and the game plays.
    [Fact]
    public void A_program_that_fits_bank_0_only_with_a_tail_bank_keeps_it_and_plays()
    {
        var edge = new TailBankEdge();

        var build = edge.Build(edge.WithTailBank.ProgramBytes);

        var placement = build.Report.ProgramPlacement!;
        Assert.Equal(1, placement.SwitchableProgramBanks);
        Assert.True(placement.ProgramBytes <= edge.WithTailBank.ProgramBytes, $"The program takes {placement.ProgramBytes} bytes, past bank 0's {edge.WithTailBank.ProgramBytes}.");
        TiledTriggersScenario.Run(new Machine(build));
    }

    // Past bank 0 the same shrink can cross a later bank's edge: the build without a tail bank needs two, and the build
    // with one fits it. The layout then reserves one, as many as the program fills, with no bank left empty (#4595).
    [Fact]
    public void A_program_that_needs_fewer_tail_banks_once_it_has_one_reserves_only_those_it_fills()
    {
        var edge = new TailBankEdge();
        var fixedBankBytes = edge.WithTailBank.ProgramBytes - GameBoyBankCrossing.DataBankBytes;
        Assert.True(
            edge.WithoutTailBank.ProgramBytes - fixedBankBytes > GameBoyBankCrossing.DataBankBytes,
            $"The program without a tail bank takes {edge.WithoutTailBank.ProgramBytes} bytes, which bank 0's {fixedBankBytes} and one bank of {GameBoyBankCrossing.DataBankBytes} hold: the test no longer crosses a later bank's edge.");

        var placement = edge.Build(fixedBankBytes, GameBoyBankCrossing.DataBankBytes).Report.ProgramPlacement!;

        GameBoyBankCrossing.AssertFillsEveryProgramBank(placement);
    }

    // The sample built banked with a test capacity: its program without a tail bank, and with one once bank 0 is
    // lowered to half of it, which is smaller.
    private sealed class TailBankEdge
    {
        private readonly string directory = TestRepository.Directory(TiledTriggersScenario.SampleDirectory);

        public TailBankEdge()
        {
            WithoutTailBank = Build(null).Report.ProgramPlacement!;
            WithTailBank = Build(WithoutTailBank.ProgramBytes / 2).Report.ProgramPlacement!;
            Assert.True(
                WithTailBank.Slices().Any(slice => slice.Bank == 1 && slice.Length > 0),
                "The program measured with a tail bank fits the lowered bank 0: the test no longer measures it with that bank in use.");
            Assert.True(
                WithoutTailBank.SwitchableProgramBanks == 0 && WithTailBank.SwitchableProgramBanks == 1 && WithTailBank.ProgramBytes < WithoutTailBank.ProgramBytes,
                $"The program takes {WithoutTailBank.ProgramBytes} bytes with no tail bank and {WithTailBank.ProgramBytes} with one: the test no longer straddles a build that shrinks when it takes a tail bank.");
        }

        public GameBoyProgramPlacement WithoutTailBank { get; }

        public GameBoyProgramPlacement WithTailBank { get; }

        public GameBoyRomBuildResult Build(int? fixedBankBytes, int? switchableBankBytes = null) =>
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                File.ReadAllText(Path.Combine(directory, TiledTriggersScenario.SourcePath)),
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                programCapacity: GameBoyBankCrossing.Mbc1 with { FixedBankProgramBytes = fixedBankBytes, SwitchableBankProgramBytes = switchableBankBytes });
    }

    // What a trigger object costs (#1445): its ROM columns, a byte for each that differs between objects,
    // and no code of its own, so a layer of many objects stays small and builds about as fast as a few.
    // Doors and signs in turn take about 8 bytes each: the bytes of their four edges that differ, their type
    // and the sign's message.
    private const double MaxBytesPerObject = 10;

    [Fact]
    public void Each_trigger_object_costs_a_few_bytes_and_a_large_layer_builds_about_as_fast_as_a_small_one()
    {
        var repository = Path.GetDirectoryName(TestRepository.Directory(TiledTriggersScenario.SampleDirectory))!;
        repository = Path.GetDirectoryName(repository)!;
        var few = TiledTriggersScenario.Scaled(repository, 4, mixed: true);
        var many = TiledTriggersScenario.Scaled(repository, 255, mixed: true);
        int Bytes((string Source, string Directory) layers, int run)
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport($"{layers.Source}\n// {run}", layers.Directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
            return build.Report.ProgramPlacement!.ProgramBytes;
        }

        var fewBytes = 0;
        var manyBytes = 0;
        BuildTime.StaysInProportion(run => fewBytes = Bytes(few, run), run => manyBytes = Bytes(many, run), "Two layers of 255 trigger objects");

        // Two rooms of 251 more objects each, the most a scene takes.
        var perObject = (manyBytes - fewBytes) / 502.0;
        Assert.True(perObject <= MaxBytesPerObject, $"A trigger object costs {perObject:0.#} bytes of ROM; the ceiling is {MaxBytesPerObject}.");
    }

    private sealed class Machine(GameBoyRomBuildResult build) : TiledTriggersMachine
    {
        // LY reads 0 while the LCD is off, as on the DMG, so a frame wait the LCD held off by a commit
        // would never end (#1507); the boot ROM hands over with the LCD on.
        private readonly GameBoyTestCpu cpu = HandedOver(new(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true });

        private static GameBoyTestCpu HandedOver(GameBoyTestCpu cpu)
        {
            cpu.SetIoRegister(0xFF40, 0x91);
            return cpu;
        }
        private readonly Dictionary<string, ushort> variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

        public override ISet<string> Held => cpu.Held;

        public override int ScreenWidth => 160;

        // The music's data pointer and bank, which Music.Play sets to the theme's data.
        public override int Theme =>
            cpu.Wram(build.RamAddress("audio.MusicDataPointerLow"))
            | cpu.Wram(build.RamAddress("audio.MusicDataPointerHigh")) << 8
            | cpu.Wram(build.RamAddress("audio.MusicDataBank")) << 16;

        public override int ActiveWorld => cpu.Wram(build.RamAddress("world activation.ActiveWorld"));

        public override bool DisplayOn => (cpu.IoRegister(0xFF40) & 0x80) != 0;

        // SCX, less the active room's origin in the map that holds every room.
        public override int ScrollX => (cpu.IoRegister(0xFF43) - cpu.Wram(build.RamAddress("world activation.OriginPixelXLow"))) & 0xFF;

        public override int Byte(string variable) => cpu.Wram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Wram(variables[variable]) | cpu.Wram((ushort)(variables[variable] + 1)) << 8);

        public override IReadOnlyList<PixelBox> Sprites() => GameBoyGameplayPerceptionTests.Sprites(cpu);

        public override void Frame(string context)
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, $"{context}: the game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"{context}: a VRAM write reached the picture while it was drawn.");
            Assert.False(cpu.OamWrites.Any(write => write.Unsafe), $"{context}: an OAM write reached the picture while it was drawn.");
        }
    }
}
