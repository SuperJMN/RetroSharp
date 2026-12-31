namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>samples/tiled-triggers on the NES, as <see cref="TiledTriggersScenario"/> plays it.</summary>
public sealed class TiledTriggersSampleTests
{
    [Fact]
    public void Doors_switch_rooms_and_music_and_signs_show_while_the_player_stands_by()
    {
        var directory = TestRepository.Directory(TiledTriggersScenario.SampleDirectory);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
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
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            TiledTriggersScenario.WithDoorActivation(File.ReadAllText(Path.Combine(directory, TiledTriggersScenario.SourcePath)), Enum.Parse<DoorActivation>(activation)),
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        TiledTriggersScenario.RunThroughTheDoors(new Machine(build));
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
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport($"{layers.Source}\n// {run}", layers.Directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
            return build.Report.FixedPayloadBytes + build.Report.ProgramR6Bytes;
        }

        var fewBytes = 0;
        var manyBytes = 0;
        BuildTime.StaysInProportion(run => fewBytes = Bytes(few, run), run => manyBytes = Bytes(many, run), "Two layers of 255 trigger objects");

        // Two rooms of 251 more objects each, the most a scene takes.
        var perObject = (manyBytes - fewBytes) / 502.0;
        Assert.True(perObject <= MaxBytesPerObject, $"A trigger object costs {perObject:0.#} bytes of ROM; the ceiling is {MaxBytesPerObject}.");
    }

    private sealed class Machine(NesRomBuildResult build) : TiledTriggersMachine
    {
        private readonly NesTestCpu cpu = new(build.Rom);
        private readonly ushort activeWorld = build.RamAddress("world activation.ActiveWorld");
        private readonly Dictionary<string, ushort> variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        private const int PpuMask = 0x2001;
        private const int RenderingBits = 0x18;
        private int checkedPpuWrites;
        private int checkedOamWrites;

        public override ISet<string> Held => cpu.Held;

        public override int ScreenWidth => 256;

        // Where the playing theme loops, which Music.Play sets from the theme's data.
        public override int Theme =>
            cpu.Ram(build.RamAddress("audio.MusicLoopPointerLow")) | cpu.Ram(build.RamAddress("audio.MusicLoopPointerHigh")) << 8;

        // The NES numbers worlds from 0, with 255 for none.
        public override int ActiveWorld => cpu.Ram(activeWorld) is var world and not 255 ? world + 1 : 0;

        public override bool DisplayOn => cpu.RenderingEnabled;

        public override int ScrollX => cpu.ScrollX;

        public override int Byte(string variable) => cpu.Ram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Ram(variables[variable]) | cpu.Ram((ushort)(variables[variable] + 1)) << 8);

        public override IReadOnlyList<PixelBox> Sprites() => NesGameplayPerceptionTests.Sprites(cpu);

        // The rooms, shorter than the screen, show from the row their image starts at, above their first (#3666).
        public override int ScrollY => build.Report.ImageStartRow * 8;

        public override void Frame(string context)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            Assert.True(cpu.ResetCount == 1, $"{context}: the game reset.");
            // A world activation turns rendering off at the vertical blank after the door asks for it (#3454),
            // and on again only in the vertical blank, so the first picture of the new room is whole (#1507).
            var unsafeWrites = cpu.PpuWrites.Skip(checkedPpuWrites)
                .Where(write => cpu.IsUnsafe(write with { RenderingEnabled = write.RenderingEnabled || (write.Register == PpuMask && (write.Value & RenderingBits) != 0) }))
                .ToArray();
            Assert.True(unsafeWrites.Length == 0, $"{context}: a PPU write reached the picture while it was drawn: {string.Join(", ", unsafeWrites.Take(4))}.");
            Assert.False(cpu.OamWrites.Skip(checkedOamWrites).Any(cpu.IsUnsafe),
                $"{context}: an OAM write reached the picture while it was drawn.");
            checkedPpuWrites = cpu.PpuWrites.Count;
            checkedOamWrites = cpu.OamWrites.Count;
        }
    }
}
