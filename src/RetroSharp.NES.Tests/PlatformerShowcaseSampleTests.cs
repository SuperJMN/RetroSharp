namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>samples/platformer-showcase on the NES, as <see cref="PlatformerShowcaseScenario"/> plays it.</summary>
public sealed class PlatformerShowcaseSampleTests
{
    [Fact]
    public void The_hero_climbs_bounces_is_hurt_takes_coins_and_goes_through_both_doors()
    {
        var directory = TestRepository.Directory(PlatformerShowcaseScenario.SampleDirectory);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, PlatformerShowcaseScenario.SourcePath)),
            directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([
                TestRepository.Directory("sdk/RetroSharp.Portable2D"),
                TestRepository.Directory("sdk/RetroSharp.Kinematics")]),
            sdkLibraryImports: [Portable2DTestLibrary.Import, "RetroSharp.Kinematics"]);
        new PlatformerShowcaseScenario(new Machine(build)).Run();
    }

    private sealed class Machine(NesRomBuildResult build) : PlatformerShowcaseMachine
    {
        private readonly NesTestCpu cpu = new(build.Rom);
        private readonly ushort activeWorld = build.RamAddress("world activation.ActiveWorld");
        private readonly Dictionary<string, ushort> variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        private const int PpuMask = 0x2001;
        private const int RenderingBits = 0x18;
        private int checkedPpuWrites;
        private int checkedOamWrites;

        public override ISet<string> Held => cpu.Held;

        public override int RingColumns => 64;

        // Where the playing theme loops, pointer and bank, which Music.Play sets and the theme keeps.
        public override int Theme =>
            cpu.Ram(build.RamAddress("audio.MusicLoopPointerLow"))
            | cpu.Ram(build.RamAddress("audio.MusicLoopPointerHigh")) << 8
            | cpu.Ram(build.RamAddress("audio.MusicLoopBank")) << 16;

        public override int ActiveWorld => cpu.Ram(activeWorld) is var world and not 255 ? world + 1 : 0;

        public override bool DisplayOn => cpu.RenderingEnabled;

        public override int Byte(string variable) => cpu.Ram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Ram(variables[variable]) | cpu.Ram((ushort)(variables[variable] + 1)) << 8);

        // World column c lives in ring column c mod 64 of the two horizontal name tables, its rows from the row the
        // image starts the meadow and the cave at: 18 rows of the NES's 30, which the image shows from 6 rows above
        // their first, as the follow streams no row over them (#3666).
        public override int ShownTile(int column, int row) =>
            cpu.PpuVram((ushort)(0x2000 + ((column & 32) != 0 ? 0x400 : 0) + (row - build.Report.ImageStartRow) * 32 + (column & 31)));

        // The sprites the PPU shows: OAM entries whose 8x8 or 8x16 piece starts on a picture line.
        public override IReadOnlyList<PixelBox> Sprites() => NesGameplayPerceptionTests.Sprites(cpu);

        public override (int X, int Y) ShownCamera() => NesShownCamera.Read(cpu, build.Report, build.Report.ImageStartRow);

        public override void Frame(string context)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            Assert.True(cpu.ResetCount == 1, $"{context}: the game reset.");
            // A world activation turns rendering off and on again only in the vertical blank.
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
