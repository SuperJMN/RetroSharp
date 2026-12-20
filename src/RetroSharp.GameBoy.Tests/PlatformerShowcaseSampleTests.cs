namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>samples/platformer-showcase on the Game Boy, as <see cref="PlatformerShowcaseScenario"/> plays it.</summary>
public sealed class PlatformerShowcaseSampleTests
{
    private const int Lcdc = 0xFF40;

    [Fact]
    public void The_hero_climbs_bounces_is_hurt_takes_coins_and_goes_through_both_doors()
    {
        var directory = TestRepository.Directory(PlatformerShowcaseScenario.SampleDirectory);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, PlatformerShowcaseScenario.SourcePath)),
            directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([
                TestRepository.Directory("sdk/RetroSharp.Portable2D"),
                TestRepository.Directory("sdk/RetroSharp.Kinematics")]),
            sdkLibraryImports: [Portable2DTestLibrary.Import, "RetroSharp.Kinematics"]);
        new PlatformerShowcaseScenario(new Machine(build)).Run();
    }

    private sealed class Machine(GameBoyRomBuildResult build) : PlatformerShowcaseMachine
    {
        // LY reads 0 while the LCD is off, as on the DMG, so a frame wait the LCD held off by a commit
        // would never end (#1507); the boot ROM hands over with the LCD on.
        private readonly GameBoyTestCpu cpu = HandedOver(new(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true });
        private readonly Dictionary<string, ushort> variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

        private static GameBoyTestCpu HandedOver(GameBoyTestCpu cpu)
        {
            cpu.SetIoRegister(Lcdc, 0x91);
            return cpu;
        }

        public override ISet<string> Held => cpu.Held;

        public override int RingColumns => 32;

        // The music's data pointer and bank, which Music.Play sets to the theme's data.
        public override int Theme =>
            cpu.Wram(build.RamAddress("audio.MusicDataPointerLow"))
            | cpu.Wram(build.RamAddress("audio.MusicDataPointerHigh")) << 8
            | cpu.Wram(build.RamAddress("audio.MusicDataBank")) << 16;

        public override int ActiveWorld => cpu.Wram(build.RamAddress("world activation.ActiveWorld"));

        public override bool DisplayOn => (cpu.IoRegister(Lcdc) & 0x80) != 0;

        public override int Byte(string variable) => cpu.Wram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Wram(variables[variable]) | cpu.Wram((ushort)(variables[variable] + 1)) << 8);

        // Every world lies in one map at its origin column, which the camera streams into tilemap column
        // c mod 32, its rows from the top.
        public override int ShownTile(int column, int row)
        {
            var origin = cpu.Wram(build.RamAddress("world activation.OriginTileXLow"))
                | cpu.Wram(build.RamAddress("world activation.OriginTileXHigh")) << 8;
            return cpu.Vram((ushort)(0x9800 + (row % 32) * 32 + (origin + column) % 32));
        }

        // The sprites the LCD shows: OAM entries whose 8x8 or 8x16 piece reaches the screen.
        public override IReadOnlyList<PixelBox> Sprites()
        {
            var height = (cpu.IoRegister(Lcdc) & 0x04) != 0 ? 16 : 8;
            var sprites = new List<PixelBox>();
            if ((cpu.IoRegister(Lcdc) & 0x82) != 0x82)
            {
                return sprites;
            }

            for (var slot = 0; slot < 40; slot++)
            {
                var piece = new PixelBox(cpu.Oam((ushort)(0xFE01 + (slot * 4))) - 8, cpu.Oam((ushort)(0xFE00 + (slot * 4))) - 16, 8, height);
                if (piece.X + 8 > 0 && piece.X < 160 && piece.Y + height > 0 && piece.Y < 144)
                {
                    sprites.Add(piece);
                }
            }

            return sprites;
        }

        // The world lies in the map holding both at its origin, which the scroll includes.
        public override (int X, int Y) ShownCamera()
        {
            var (x, y) = GameBoyShownCamera.Read(cpu, build, "the showcase");
            return (x - (cpu.Wram(build.RamAddress("world activation.OriginPixelXLow")) | cpu.Wram(build.RamAddress("world activation.OriginPixelXHigh")) << 8), y);
        }

        public override void Frame(string context)
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, $"{context}: the game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"{context}: a VRAM write reached the picture while it was drawn.");
            Assert.False(cpu.OamWrites.Any(write => write.Unsafe), $"{context}: an OAM write reached the picture while it was drawn.");
        }
    }
}
