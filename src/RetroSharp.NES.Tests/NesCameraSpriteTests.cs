namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <see cref="CameraSpriteScenario"/> on the NES (#1566): the frame boundary restores the scroll of the camera
/// the sprites it copies to OAM were drawn with, so a sprite at a world place stays on it while the view pans,
/// and no PPU register changes while the picture is drawn.
/// </summary>
public sealed class NesCameraSpriteTests
{
    private const int MidPicture = 120;

    // The follow eases the camera 2 pixels a frame toward its target.
    [Fact]
    public void A_sprite_at_a_world_place_stays_on_it_while_the_followed_camera_pans() =>
        Run(CameraSpriteScenario.Follow(2));

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public void A_sprite_at_a_world_place_stays_on_it_while_the_game_pans_the_camera(int speed) =>
        Run(CameraSpriteScenario.SetPosition(speed));

    // A loop of the game's own applies the camera after each frame wait, draws, then sets the next position.
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public void A_sprite_at_a_world_place_stays_on_it_while_its_own_loop_pans_the_camera(int speed) =>
        Run(CameraSpriteScenario.OwnLoop(speed));

    // Camera.X() and Camera.Y() read the camera the screen shows with no Camera.Follow and no Camera.Init (#1717).
    [Fact]
    public void A_sprite_drawn_where_the_camera_reads_stays_on_its_world_place() =>
        Run(CameraSpriteScenario.ReadsCamera(8));

    // A loop of the game's own sets the position after each frame wait and applies it at once, while the
    // picture is drawn (#1575): the application writes nothing to the PPU and leaves the edge and the scroll to
    // the next frame wait, whichever way that frame wait commits the camera's columns. The sample's room is as
    // wide as the nametable ring, so its packed camera streams no column; the static band's case widens it to
    // 128 columns, which the camera streams through its lead. A late loop works twelve times as long, over a frame,
    // so it reaches every frame wait after its vertical blank began, and the picture still follows it (#1655): it
    // makes fewer than two steps in three frames, and the others more.
    [Theory]
    [InlineData(2, Commit.StaticBand, false)]
    [InlineData(8, Commit.StaticBand, false)]
    [InlineData(8, Commit.StaticBand, true)]
    [InlineData(2, Commit.PackedEdge, false)]
    [InlineData(8, Commit.PackedEdge, false)]
    [InlineData(2, Commit.SourceWorld, false)]
    [InlineData(8, Commit.SourceWorld, false)]
    public void A_sprite_at_a_world_place_stays_on_it_while_its_own_loop_sets_and_applies_the_camera_after_the_wait(int speed, Commit commit, bool late)
    {
        var program = CameraSpriteScenario.OwnLoopSetPositionFirst(speed, sourceWorld: commit == Commit.SourceWorld);
        const string Work = "for (u8 work = 0; work < 150; work++) { busy += work; }";
        const string Draw = "Sprite.DrawWorld(Hero, 260, 64, 0);";
        program = program with
        {
            Source = Replace(
                Replace(Replace(program.Source, "u8 busy = 0;", "u8 busy = 0;\nu16 steps = 0;"), Work, $"for (u8 round = 0; round < {(late ? 12 : 1)}; round++) {{ {Work} }}"),
                Draw,
                $"{Draw}\nsteps += 1;"),
        };
        if (commit == Commit.StaticBand)
        {
            program = program with
            {
                Source = Replace(Replace(program.Source, RoomPath, WideRoom()), "Camera.Init(64, 0, 18);", "Camera.Init(128, 0, 18);"),
            };
        }

        var directory = TestRepository.Path(CameraSpriteScenario.BaseDirectory);
        var build = commit == Commit.PackedEdge
            ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(program.Source, directory)
            : ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(program.Source, directory);
        var symbols = build.Report.CodeSymbols;
        var shape = !symbols.Keys.Any(label => label.StartsWith("nes_packed_", StringComparison.Ordinal)) ? Commit.SourceWorld
            : symbols.ContainsKey(NesPackedCameraRuntimeEmitter.StageStaticColumnsLabel) ? Commit.StaticBand
            : Commit.PackedEdge;
        Assert.True(shape == commit, $"The build commits the camera's columns as {shape}, not as {commit}, so the test no longer covers that frame wait.");
        var cpu = new NesTestCpu(build.Rom);
        CameraSpriteScenario.Run(new Machine(cpu, build), "NES", program);
        var stepsAddress = build.Report.UserVariables.First(variable => variable.Name.EndsWith("steps", StringComparison.Ordinal)).Address;
        var steps = cpu.Ram(stepsAddress) | (cpu.Ram((ushort)(stepsAddress + 1)) << 8);
        Assert.True(
            late == (steps * 3 < cpu.PhysicalFrames * 2),
            $"The loop made {steps} steps in {cpu.PhysicalFrames} frames, so it is no longer {(late ? "late at every frame wait" : "on time")}.");
    }

    // A sprite the game does not draw leaves the screen, and a pose shown never shows again (#1684).
    [Fact]
    public void A_sprite_the_game_does_not_draw_leaves_the_screen_while_the_camera_pans() =>
        SpriteHideScenario.Run(Machine.Compile(SpriteHideScenario.Program), "NES");

    // A world's commit resets the camera, and the frames after it show the new world's camera; the NES
    // walks the camera at most 8 pixels a frame.
    [Fact]
    public void A_world_change_shows_the_new_worlds_camera_from_its_first_frames() =>
        CameraSpriteWorldChangeScenario.Run(Machine.Compile(CameraSpriteWorldChangeScenario.Program), "NES", cameraStep: 8);

    // A jump walks at most one column and one row a frame, 8 pixels on each axis (#1790), to y -8 too, above a world of
    // 40 rows, which leaves the four-screen name tables 20 empty rows above it (#3601). Its 64 columns fill the ring
    // without declaring Scene.RepeatHorizontally(), so the still ring stops x at 0 instead of wrapping onto column 63 (#3902).
    [Fact]
    public void A_camera_set_far_away_walks_there_within_its_step()
    {
        var (source, targets) = CameraJumpScenario.Program((256, 240));
        CameraJumpScenario.Run(Machine.Compile(source), "NES", [targets[0], targets[1], (0, targets[2].Y), (0, targets[3].Y)], (8, 8));
    }

    // The camera pans over the frozen games' worlds (#1676), 4 pixels a frame across and 4 up and down, where both
    // axes move their whole step on every running frame, and at its top speed, 16 pixels a frame through its lead,
    // where the picture may stutter (#1821): the markers stay on their world places. Over runner-lift's world, whose
    // waterfall and grass animate through CHR banks, every column the picture shows holds the world and every
    // animation keeps changing its pattern; runner's world animates by rewriting its tiles, and NesColumnLeadTests
    // checks its picture at the top speed.
    [Theory]
    [InlineData(4, 4)]
    [InlineData(16, 0)]
    public void Sprites_at_world_places_stay_on_them_while_the_camera_pans_runners_world(int speed, int rise)
    {
        var program = CameraSpriteTopSpeedScenario.Program("runner", speed, (256, 240), rise);
        CameraSpriteTopSpeedScenario.Run(Machine.Of(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(program.Source, program.Directory)), "NES", program);
    }

    [Fact]
    public void Sprites_at_world_places_stay_on_them_and_the_screen_shows_the_world_while_the_camera_pans_runner_lifts_world_at_its_top_speed()
    {
        var program = CameraSpriteTopSpeedScenario.Program("runner-lift", 16, (256, 240));
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(program.Source, program.Directory);
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                program.Source, program.Directory, sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null)
            .VideoProgram.LibraryMap()!;
        Assert.True(
            pack.LoweredWorld.StreamY == 0 && pack.LoweredWorld.Height <= NesPackedCameraRuntime.NameTableRows && pack.Animations.UsesChrBanks,
            "The scene no longer streams from row 0 within the nametable's rows, where the scene check reads it, or no longer animates through CHR banks.");
        var machine = Machine.Of(build, pack);
        CameraSpriteTopSpeedScenario.Run(machine, "NES", program);
        Assert.True(machine.FewestAnimationPatterns >= 2, $"An animation of the scene showed {machine.FewestAnimationPatterns} pattern while the camera panned.");
    }

    private const string RoomPath = "../shared/managed-world/room.tmx";

    private static string Replace(string source, string oldValue, string newValue)
    {
        Assert.True(source.Contains(oldValue, StringComparison.Ordinal), $"The scenario's program no longer holds '{oldValue}', so the test cannot change it.");
        return source.Replace(oldValue, newValue, StringComparison.Ordinal);
    }

    // The sample's 64x40 room with each row written twice, 128 columns wide, in a directory named by its content,
    // its tileset read from the sample.
    private static string WideRoom()
    {
        var room = Path.Combine(TestRepository.Path(CameraSpriteScenario.BaseDirectory), RoomPath);
        var tileset = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(room)!, "tiles.tsx"));
        var lines = File.ReadAllLines(room)
            .Select(line => line.Replace("width=\"64\"", "width=\"128\"", StringComparison.Ordinal)
                .Replace("source=\"tiles.tsx\"", $"source=\"{tileset}\"", StringComparison.Ordinal))
            .Select(line => line.Length > 0 && char.IsDigit(line[0]) && line.EndsWith(',') ? line + line
                : line.Length > 0 && char.IsDigit(line[0]) ? line + "," + line
                : line)
            .ToArray();
        var text = string.Join("\n", lines);
        Assert.True(text.Contains("width=\"128\"", StringComparison.Ordinal) && text.Contains(tileset, StringComparison.Ordinal), "The sample's room no longer reads as the test widens it.");
        var name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16];
        var directory = Path.Combine(TestTemp.Directory("camera-sprite"), name);
        var path = Path.Combine(directory, "room.tmx");
        if (!File.Exists(path) || File.ReadAllText(path) != text)
        {
            Directory.CreateDirectory(directory);
            var written = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            File.WriteAllText(written, text);
            File.Move(written, path, overwrite: true);
        }

        return path;
    }

    /// <summary>How the frame wait commits the camera's columns.</summary>
    public enum Commit
    {
        /// <summary>The packed camera's static band, through its unrolled commit, over a room wider than the ring.</summary>
        StaticBand,

        /// <summary>The packed camera's generic commit edge (MMC3 with four-screen nametables).</summary>
        PackedEdge,

        /// <summary>The plain camera over a world written in source.</summary>
        SourceWorld,
    }

    private static void Run(CameraSpriteProgram program) =>
        CameraSpriteScenario.Run(Machine.Compile(program.Source), "NES", program);

    // With a world, each frame the picture shows checks that every column it shows holds the world's tiles and
    // palettes in all its rows and, while the picture moves, keeps the patterns the first cell of each animation
    // shows; the world must stream from row 0 and fit the nametable's rows.
    private sealed class Machine(NesTestCpu cpu, NesRomBuildResult build, NesTiledWorldPack? pack = null) : CameraSpriteMachine
    {
        private readonly HashSet<string>[] animationPatterns = (pack?.Animations.Definitions ?? []).Select(_ => new HashSet<string>()).ToArray();
        private int checkedX = -1;

        private const int PpuMask = 0x2001;
        private const int RenderingBits = 0x18;
        private const int HiddenY = 0xEF;
        private int checkedPpuWrites;

        public static Machine Compile(string source) =>
            Of(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, TestRepository.Path(CameraSpriteScenario.BaseDirectory)));

        public static Machine Of(NesRomBuildResult build, NesTiledWorldPack? pack = null) => new(new NesTestCpu(build.Rom), build, pack);

        // The world pixel the PPU's scroll shows at the screen's top-left corner.
        public override (int X, int Y) Scroll => NesShownCamera.Read(cpu, build.Report);

        public override int ScrollRange => 512;

        // The PPU shows a sprite from the line after its OAM Y.
        public override bool DisplayOn => cpu.RenderingEnabled;

        public override (int X, int Y) ShownCamera(string context) => NesShownCamera.Read(cpu, build.Report);

        public override (int Width, int Height) Screen => (256, 240);

        public override IReadOnlyList<PixelBox> Pieces
        {
            get
            {
                var height = (cpu.PpuControl & 0x20) != 0 ? 16 : 8;
                return Enumerable.Range(0, 64)
                    .Select(slot => (Y: (int)cpu.Oam((byte)(slot * 4)), X: (int)cpu.Oam((byte)((slot * 4) + 3))))
                    .Where(piece => piece.Y < HiddenY)
                    .Select(piece => new PixelBox(piece.X, piece.Y + 1, 8, height))
                    .ToArray();
            }
        }

        public override void Frame(string context)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(MidPicture);
            Assert.True(cpu.ResetCount == 1, $"{context}: the game reset.");
            var unsafeWrites = cpu.PpuWrites.Skip(checkedPpuWrites)
                .Where(write => cpu.IsUnsafe(write with { RenderingEnabled = write.RenderingEnabled || (write.Register == PpuMask && (write.Value & RenderingBits) != 0) }))
                .ToArray();
            Assert.True(unsafeWrites.Length == 0, $"{context}: a PPU write reached the picture while it was drawn: {string.Join(", ", unsafeWrites.Take(4))}.");
            checkedPpuWrites = cpu.PpuWrites.Count;
        }

        // The fewest patterns an animation's first tile showed on the frames checked.
        public int FewestAnimationPatterns => animationPatterns.Length == 0 ? 0 : animationPatterns.Min(patterns => patterns.Count);

        public override void AssertShowsTheWorld(string context)
        {
            if (pack is not null)
            {
                var world = pack.LoweredWorld;
                var camera = NesShownCamera.Read(cpu, build.Report);
                var moving = camera.X != checkedX;
                checkedX = camera.X;
                var background = (cpu.PpuControl & 0x10) != 0 ? 0x1000 : 0;
                foreach (var (definition, patterns) in pack.Animations.Definitions.Zip(animationPatterns).Where(_ => moving))
                {
                    var placement = pack.AnimationPlacements.First(placement => placement.AnimationId == definition.Id);
                    var tile = world.WorldTileIds[(placement.SourceY * pack.Animations.MetatileHeight * world.Width) + (placement.SourceX * pack.Animations.MetatileWidth)];
                    patterns.Add(Convert.ToHexString(Enumerable.Range(0, 64).Select(offset => cpu.PpuVram((ushort)(background + (tile * 16) + offset))).ToArray()));
                }

                NesNameTableRing.AssertShowsTheWorld(cpu, world, camera.X, context);
            }
        }
    }
}
