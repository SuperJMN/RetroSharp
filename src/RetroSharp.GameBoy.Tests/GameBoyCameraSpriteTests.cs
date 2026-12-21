namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <see cref="CameraSpriteScenario"/> on the Game Boy (#1566): the camera's SCX and SCY reach the screen in the
/// frame wait that publishes the sprites drawn with that camera, so a sprite at a world place stays on it
/// while the view pans, and the scroll never changes on a line the PPU draws.
/// </summary>
[LongRunning]
public sealed class GameBoyCameraSpriteTests
{
    private const byte MidPicture = 72;

    // The follow eases the camera 2 pixels a frame toward its target.
    [Fact]
    public void A_sprite_at_a_world_place_stays_on_it_while_the_followed_camera_pans() =>
        Run(CameraSpriteScenario.Follow(2));

    // The sample's world is packed, and its camera commits a column a vertical blank: 8 pixels a frame. A pan
    // asked at 16 walks 8 pixels a frame, so the camera never runs ahead of the scroll it shows (#1576).
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(16)]
    public void A_sprite_at_a_world_place_stays_on_it_while_the_game_pans_the_camera(int speed) =>
        Run(CameraSpriteScenario.SetPosition(speed));

    // A loop of the game's own applies the camera after each frame wait, draws, then sets the next position.
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(16)]
    public void A_sprite_at_a_world_place_stays_on_it_while_its_own_loop_pans_the_camera(int speed) =>
        Run(CameraSpriteScenario.OwnLoop(speed));

    // Camera.X() and Camera.Y() read the camera the screen shows with no Camera.Follow and no Camera.Init (#1717).
    [Fact]
    public void A_sprite_drawn_where_the_camera_reads_stays_on_its_world_place() =>
        Run(CameraSpriteScenario.ReadsCamera(8));

    // A loop of the game's own that sets and applies the camera after its work, while the picture draws, pans as
    // smoothly as Game.Run up to the 4 pixels a frame the camera guarantees: its step shows on every frame, whether it
    // waits for the frame before its work or after its drawing (#2089).
    [Theory]
    [InlineData(2, false)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void A_loop_that_applies_the_camera_after_its_own_work_pans_its_whole_step_on_every_frame(int speed, bool waitsLast)
    {
        var program = CameraSpriteScenario.OwnLoopSetPositionFirst(speed, waitsLast: waitsLast);
        CameraSpriteScenario.Run(Machine.Compile(program.Source), "Game Boy", program, smooth: true);
    }

    // A loop of the game's own that stops applying the camera while an edge waits still runs once a frame: each frame
    // wait commits the waiting edge in its own vertical blank (#1714, #2089).
    [Fact]
    public void A_loop_that_stops_applying_the_camera_while_an_edge_waits_runs_once_a_frame()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset Hero = Sprite.Asset("../shared/managed-world/hero.png", 16, 16);
                              BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
                              SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
                              SceneAsset Room = Scene.Load("../shared/managed-world/room.tmx");

                              void Main()
                              {
                                  Video.Init();
                                  Camera.Init(64, 0, 18);
                                  i16 x = 0;
                                  u8 ticks = 0;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      if (ticks < 100) { Camera.Apply(); }
                                      Sprite.DrawWorld(Hero, 260, 64, 0);
                                      if (ticks < 250) { ticks += 1; }
                                      if (ticks > 60 && ticks <= 100) { x += 8; Camera.SetPosition(x, 0); }
                                  }
                              }
                              """;
        AssertRunsOnceAFrame(source, 120);
    }

    // A loop that applies the camera after its own work, while the picture draws, runs once a frame as well: the
    // application takes no vertical blank, so each frame wait takes one of its own (#2051, #2089).
    [Fact]
    public void A_loop_that_applies_the_camera_after_its_own_work_runs_once_a_frame() =>
        AssertRunsOnceAFrame(CameraSpriteScenario.OwnLoopSetPositionFirst(8).Source, 160);

    // The pan of the loop in the second test repeats every 160 frames; a wait that slipped by a frame is made up within it.
    private static void AssertRunsOnceAFrame(string source, int frames)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, TestRepository.Path(CameraSpriteScenario.BaseDirectory));
        var cpu = new GameBoyTestCpu(build.Rom) { Marks = build.Report.CodeMarks, CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        for (var frame = 0; frame < 140; frame++)
        {
            cpu.RunPhysicalFrame();
        }

        var completions = cpu.VBlankWaitCompletions;
        for (var frame = 0; frame < frames; frame++)
        {
            cpu.RunPhysicalFrame();
        }

        Assert.Equal(frames, cpu.VBlankWaitCompletions - completions);
    }

    // A world's commit resets the camera, and the frames after it show the new world's camera; the Game
    // Boy's packed camera walks 8 pixels a call, and a skipped frame wait can show two walks in one frame.
    [Fact]
    public void A_world_change_shows_the_new_worlds_camera_from_its_first_frames() =>
        CameraSpriteWorldChangeScenario.Run(Machine.Compile(CameraSpriteWorldChangeScenario.Program), "Game Boy", cameraStep: 16);

    // While the packed camera pans 8 pixels a frame the game draws its marker on some frames only; a frame wait
    // that skips its publication is watched by the tiled animation tests (#1684).
    [Fact]
    public void A_sprite_the_game_does_not_draw_leaves_the_screen_while_the_packed_camera_pans() =>
        SpriteHideScenario.Run(Machine.Compile(SpriteHideScenario.Program), "Game Boy");

    // The packed camera pans over the frozen games' worlds (#1676), 4 pixels a frame across and 4 up and down, where
    // both axes move their whole step on every running frame, with no stalled frame (#1714), and at its top speed, 8
    // pixels a frame across, alone or with 4 or 8 up and down, where the column and the row of a diagonal step share
    // one vertical blank and the picture may stutter (#1821). The markers stay on their world places and every cell the
    // screen shows holds the world's tile. A busy game's commit starts on every line of the picture, and its copies
    // still never reach a line the screen draws. A game that sets a tile in each update shows each cell's tile by the
    // frame after the camera it was set with. At (4,4) the busy game never advances more than its step: no
    // iteration runs twice in one frame (#2051). A frame whose
    // update overran publishes nothing and is held; the animation watch skips it. Near its peak the busy game's update
    // outlasts the frame, so its holds are out of its budget (measured in #2051).
    [Theory]
    [InlineData("runner", 4, 4)]
    [InlineData("runner", 4, 4, true)]
    [InlineData("runner", 4, 4, false, true)]
    [InlineData("runner-lift", 4, 4, true)]
    [InlineData("runner-lift", 4, 4)]
    [InlineData("runner", 8, 4, true)]
    [InlineData("runner-lift", 8, 8, true)]
    [InlineData("runner", 8, 0, false, true)]
    [InlineData("runner", 8, 8, false, true)]
    [InlineData("runner-lift", 8, 4, false, true)]
    public void Sprites_at_world_places_stay_on_them_while_the_camera_pans_a_frozen_world_at_its_top_speed(string game, int speed, int rise, bool busy = false, bool sets = false)
    {
        var program = CameraSpriteTopSpeedScenario.Program(game, speed, (160, 144), rise, busy, sets);
        var video = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            program.Source, program.Directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var world = video.LibraryImage.Map!;
        Assert.True(world.StreamY == 0, "The scene no longer starts at background row 0, where the scene check reads it.");
        var animated = program.Speed <= CameraSpriteTopSpeedScenario.SmoothSpeed && program.Rise <= CameraSpriteTopSpeedScenario.SmoothSpeed;
        var watch = animated ? new AnimationWatch(world.Animations, video.UsesSplitVideoTileRegions ? 0x9000 : 0x8000) : null;
        var tiles = GameBoyLibraryStaticSetup.Of(video).Map(world.RuntimeId).Tiles;
        CameraSpriteTopSpeedScenario.Run(Machine.Compile(program.Source, program.Directory, world, watch, tiles), "Game Boy", program);
    }

    // Over a world written in source the camera's queue takes two columns a frame and, where the column and the row
    // take turns, one row: a jump walks at most 16 pixels a frame across and 8 down (#1790, #1791).
    [Fact]
    public void A_camera_set_far_away_walks_there_within_its_step()
    {
        var (source, targets) = CameraJumpScenario.Program((160, 144));
        CameraJumpScenario.Run(Machine.Compile(source), "Game Boy", targets, (16, 8));
    }

    private static void Run(CameraSpriteProgram program) =>
        CameraSpriteScenario.Run(Machine.Compile(program.Source), "Game Boy", program);

    // With a world, each frame the picture shows checks every cell the screen shows against the world.
    private sealed class Machine(
        GameBoyRomBuildResult build,
        GameBoyTestCpu cpu,
        Portable2DGameBoyMapImage? world = null,
        AnimationWatch? animation = null,
        RetroSharp.Sdk.Portable2D.SceneTileTable? tiles = null) : CameraSpriteMachine
    {
        private const ushort Scy = 0xFF42;
        private const ushort Scx = 0xFF43;
        private int checkedIoWrites;
        private int checkedVramWrites;
        private (int X, int Y)? lastShown;
        private int shownDmaTransfers;

        public static Machine Compile(
            string source,
            string? directory = null,
            Portable2DGameBoyMapImage? world = null,
            AnimationWatch? animation = null,
            RetroSharp.Sdk.Portable2D.SceneTileTable? tiles = null)
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory ?? TestRepository.Path(CameraSpriteScenario.BaseDirectory));
            // LY reads 0 while the LCD is off, as on the DMG; the boot ROM hands over with the LCD on.
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
            cpu.SetIoRegister(0xFF40, 0x91);
            return new Machine(build, cpu, world, animation, tiles);
        }

        public override (int X, int Y) Scroll => (cpu.IoRegister(Scx), cpu.IoRegister(Scy));

        // The packed camera commits one column a vertical blank, so it walks 8 pixels a frame (#1576).
        public override int MaximumCameraStep => 8;

        public override bool DisplayOn => (cpu.IoRegister(0xFF40) & 0x80) != 0;

        // The held camera is two bytes the game writes one after the other, and a physical frame may end between them
        // (a busy game does, by chance of its timing): a high byte a step behind shows as a camera 256 pixels off. The
        // camera moves at most a step a frame, so each sample is taken as the X within 128 pixels of the last one: the
        // shown camera follows the low byte, which the scroll registers show, from frame to frame.
        public override (int X, int Y) ShownCamera(string context)
        {
            var (x, y) = GameBoyShownCamera.Read(cpu, build, context);
            if (lastShown is { } last)
            {
                x = last.X + ((x - last.X + 128) % 256 + 256) % 256 - 128;
            }

            lastShown = (x, y);
            return (x, y);
        }

        public override (int Width, int Height) Screen => (160, 144);

        public override int TilemapCell(int column, int row) => cpu.Vram((ushort)(0x9800 + (row * 32) + column));

        public override int SceneTile(int number, int cell) => tiles!.Of(number, cell);

        // LCDC bit 2 makes every object 16 lines tall.
        public override IReadOnlyList<PixelBox> Pieces
        {
            get
            {
                var height = (cpu.IoRegister(0xFF40) & 0x04) != 0 ? 16 : 8;
                return Enumerable.Range(0, 40)
                    .Select(slot => (Y: cpu.Oam((ushort)(0xFE00 + (slot * 4))) - 16, X: cpu.Oam((ushort)(0xFE01 + (slot * 4))) - 8))
                    .Where(piece => piece.Y > -height && piece.Y < 144 && piece.X is > -8 and < 160)
                    .Select(piece => new PixelBox(piece.X, piece.Y, 8, height))
                    .ToArray();
            }
        }

        public override void AssertShowsTheWorld(string context)
        {
            if (world is not null)
            {
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, world, context, shown: ShownCamera(context));
            }

            // A frame without a sprite publication is a held one: the game's update overran the frame.
            var held = cpu.OamDmaTransfers.Count == shownDmaTransfers;
            shownDmaTransfers = cpu.OamDmaTransfers.Count;
            animation?.Frame(cpu, context, ShownCamera(context).Y, held);
        }

        public override void AssertAnimationRan(string target) => animation?.AssertRan(target);

        public override void Frame(string context)
        {
            cpu.RunPhysicalFrame();
            cpu.RunUntilLy(MidPicture);
            Assert.True(cpu.ResetCount == 0, $"{context}: the game reset.");
            var vram = cpu.VramWrites.Skip(checkedVramWrites).Where(write => write.Unsafe).ToArray();
            Assert.True(vram.Length == 0, $"{context}: a VRAM write reached the picture while it was drawn.");
            var scroll = cpu.IoWrites.Skip(checkedIoWrites)
                .Where(write => write.Register is Scx or Scy && write.LcdEnabled && write.Ly is < 144)
                .ToArray();
            Assert.True(scroll.Length == 0, $"{context}: the program wrote ${scroll.FirstOrDefault().Register:X4} on visible line {scroll.FirstOrDefault().Ly}.");
            checkedIoWrites = cpu.IoWrites.Count;
            checkedVramWrites = cpu.VramWrites.Count;
        }
    }

    /// <summary>
    /// What the screen shows of the world's animated tiles, frame by frame (ADR 0017 D1): each tile of a root is a whole
    /// pattern of one of its frames, the tiles of a root show different frames for at most 1 displayed frame, or 2 beside
    /// a vertical change of direction, and each root's picture keeps changing within the longest frame it lasts, the
    /// game being late by as much again.
    /// </summary>
    private sealed class AnimationWatch(IReadOnlyList<GameBoyTileAnimation> animations, int patternBase)
    {
        private readonly int[] mixed = new int[animations.Count];
        private readonly bool[] mixedAtBounce = new bool[animations.Count];
        private readonly string[] shown = new string[animations.Count];
        private readonly int[] unchanged = new int[animations.Count];
        private readonly int[] changes = new int[animations.Count];
        // A root waits for its turn in a lap over all the roots at the 2 tiles a VBlank the camera guarantees, one begin
        // charged to each root.
        private readonly int lapFrames = (animations.Sum(definition => definition.StableTileIds.Count) + 1) / 2 + animations.Count;
        private int? lastY;
        private int direction;
        private int sinceBounce = int.MaxValue;

        public void Frame(GameBoyTestCpu cpu, string context, int cameraY, bool held)
        {
            Assert.NotEmpty(animations); // a world that lost its animated roots would pass vacuously
            var bounced = false;
            if (lastY is { } before && cameraY != before)
            {
                var now = Math.Sign(cameraY - before);
                bounced = direction != 0 && now != direction;
                direction = now;
            }

            lastY = cameraY;
            sinceBounce = bounced ? 0 : sinceBounce == int.MaxValue || held ? sinceBounce : sinceBounce + 1;
            for (var root = 0; root < animations.Count; root++)
            {
                var definition = animations[root];
                string Pattern(int tile) => Convert.ToHexString(
                    Enumerable.Range(0, 16).Select(offset => cpu.Vram((ushort)(patternBase + tile * 16 + offset))).ToArray());

                // For each tile of the root, the frames whose pattern it shows.
                var shownFrames = Enumerable.Range(0, definition.StableTileIds.Count)
                    .Select(index => Enumerable.Range(0, definition.Frames.Count)
                        .Where(frame => Pattern(definition.StableTileIds[index]) == Pattern(definition.Frames[frame].SourceTileIds[index]))
                        .ToArray())
                    .ToArray();
                var tornTile = Array.FindIndex(shownFrames, frames => frames.Length == 0);
                Assert.True(tornTile < 0, $"{context}: tile {tornTile} of animated root {root} shows no whole pattern of any of its frames.");
                if (held)
                {
                    continue; // the picture of the frame before stays: nothing was published
                }

                var together = shownFrames.Skip(1).Aggregate(shownFrames[0].AsEnumerable(), (frames, next) => frames.Intersect(next)).Any();
                if (together)
                {
                    mixed[root] = 0;
                }
                else
                {
                    mixedAtBounce[root] = mixed[root] == 0 ? sinceBounce <= 1 : mixedAtBounce[root] || bounced;
                    mixed[root]++;
                    var allowed = mixedAtBounce[root] ? 2 : 1;
                    Assert.True(mixed[root] <= allowed, $"{context}: the tiles of animated root {root} have shown different frames for {mixed[root]} displayed frames, at most {allowed} allowed.");
                }

                var state = string.Join(",", definition.StableTileIds.Select(tile => Pattern(tile)));
                if (state == shown[root])
                {
                    unchanged[root]++;
                    var longest = definition.Frames.Max(frame => frame.DurationTicks);
                    Assert.True(unchanged[root] <= 2 * longest + lapFrames, $"{context}: animated root {root} has shown the same picture for {unchanged[root]} displayed frames; its longest frame lasts {longest}.");
                }
                else
                {
                    shown[root] = state;
                    unchanged[root] = 0;
                    changes[root]++;
                }
            }
        }

        public void AssertRan(string target)
        {
            Assert.NotEmpty(changes);
            for (var root = 0; root < changes.Length; root++)
            {
                Assert.True(changes[root] > 20, $"{target}: animated root {root} changed its picture {changes[root]} times in the pan.");
            }
        }
    }
}
