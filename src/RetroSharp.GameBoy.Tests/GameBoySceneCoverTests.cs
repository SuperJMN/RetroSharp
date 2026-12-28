namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.Cover on the Game Boy (#3705), in the programs samples/pause-screen is not: what a covered scene refuses
/// while its camera goes on unseen, a program that runs its own loop, and a scene request made over the page.
/// </summary>
[LongRunning]
public sealed class GameBoySceneCoverTests
{
    private const ushort Lcdc = 0xFF40;

    // A game without a HUD or text moves its camera's target under the page and asks for a tile change and a
    // collection there, then again once the scene is back.
    private const string HoldsProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");

        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;
            u8 setCovered;
            u8 tookCovered;
            u8 setAfter;
            u8 tookAfter;

            void Start()
            {
                walker.x = 288;
                walker.y = 224;
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
                if (frame == 20) { Scene.Cover(); }
                if (frame > 20 && frame <= 40) { walker.x += 2; }
                if (frame == 30)
                {
                    setCovered = Scene.SetTile(320, 224, "floor") ? 2 : 1;
                    tookCovered = Scene.Collect(352, 192, 16, 16, TileKind.Gem) + 1;
                }
                if (frame == 40) { Scene.Uncover(); }
                if (frame == 60)
                {
                    setAfter = Scene.SetTile(320, 224, "floor") ? 2 : 1;
                    tookAfter = Scene.Collect(352, 192, 16, 16, TileKind.Gem) + 1;
                }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void A_covered_scene_refuses_tile_changes_and_collections_while_its_camera_goes_on_unseen()
    {
        var run = Run(HoldsProgram, "samples/pause-screen");
        int Camera() => run.Cpu.Wram(run.Build.RamAddress("camera.XLow"));
        var cameraAtCover = -1;

        var pageFrames = run.FramesUntil("game.frame", 80, () =>
        {
            Assert.True(!run.ShowsPage || run.Scroll == (0, 0), $"The page shows scrolled to {run.Scroll}, not from its first cell.");
            if (cameraAtCover < 0 && run.ShowsPage)
            {
                cameraAtCover = Camera();
            }
        });

        Assert.InRange(pageFrames, 19, 21);
        Assert.Equal(1, run.Byte("game.setCovered"));
        Assert.Equal(1, run.Byte("game.tookCovered"));
        Assert.Equal(2, run.Byte("game.setAfter"));
        Assert.True(run.Byte("game.tookAfter") > 1, "The gem was not there to take once the scene was back, so the covered collection is not shown refused.");
        // The camera followed its target under the page, and the scene shows where the camera is.
        Assert.True(Camera() != cameraAtCover, "The camera did not move under the page, so the run does not show the page's scroll kept apart from it.");
        Assert.Equal(Camera(), run.Scroll.X);
        run.AssertSafe();
    }

    // A program with its own loop, which draws nothing, covers its scene for forty frame waits.
    private const string OwnLoopProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("animated.tmj");
            u8 waits = 0;
            while (true)
            {
                Video.WaitVBlank();
                waits += 1;
                if (waits == 40) { Scene.Cover(); }
                if (waits == 80) { Scene.Uncover(); }
            }
        }
        """;

    [Fact]
    public void A_program_with_its_own_loop_shows_the_page_from_its_next_frame_wait()
    {
        var directory = TileAnimationScenario.WriteWorld();
        try
        {
            var run = Run(OwnLoopProgram, directory);
            var frames = new List<(int Waits, bool Page)>();

            run.FramesUntil("waits", 120, () => frames.Add((run.Byte("waits"), run.ShowsPage)));

            // The wait that follows the cover shows the page, and the one that follows the uncover the scene.
            Assert.Equal(Enumerable.Range(41, 40), frames.Where(frame => frame.Page).Select(frame => frame.Waits));
            run.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A game asks for another scene while its scene is covered, and covers again while that request is pending.
    private const string RequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("stage1.tmj");
        SceneAsset Second = Scene.Load("stage2.tmj");

        struct Probe : IGame
        {
            u8 frame;
            u8 coveredBefore;
            u8 coveredAfterRequest;
            u8 coveredWhilePending;
            u8 second;

            void Start() { Scene.Activate(First); }

            void Update()
            {
                frame += 1;
                if (frame == 20) { Scene.Cover(); }
                if (frame == 30)
                {
                    coveredBefore = Scene.IsCovered() ? 2 : 1;
                    Scene.Activate(Second);
                    coveredAfterRequest = Scene.IsCovered() ? 2 : 1;
                    Scene.Cover();
                    coveredWhilePending = Scene.IsCovered() ? 2 : 1;
                }
                if (Scene.IsActive(Second)) { second = 1; }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void A_scene_request_closes_the_page_and_a_cover_waits_for_no_pending_scene()
    {
        var run = Run(RequestProgram, "samples/shared/world-activation");
        var left = false;
        var shown = 0;

        var pageFrames = run.FramesUntil("game.frame", 60, () =>
        {
            // Once the page has gone after the request, no frame shows it again, the new scene's first included.
            var page = run.DisplayOn && run.ShowsPage;
            left |= run.Byte("game.coveredAfterRequest") != 0 && !page;
            shown += run.DisplayOn && left ? 1 : 0;
            Assert.False(left && page, "The page shows again after the request closed it.");
        });

        Assert.InRange(pageFrames, 9, 12);
        Assert.True(shown > 0, "No frame had a picture after the request, so the run does not show the new scene.");
        Assert.Equal(2, run.Byte("game.coveredBefore"));
        Assert.Equal(1, run.Byte("game.coveredAfterRequest"));
        Assert.Equal(1, run.Byte("game.coveredWhilePending"));
        Assert.Equal(1, run.Byte("game.second"));
        run.AssertSafe();
    }

    // A program with its own loop requests a scene over the page.
    private const string OwnRequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("stage1.tmj");
        SceneAsset Second = Scene.Load("stage2.tmj");

        void Main()
        {
            Video.Init();
            u8 waits = 0;
            u8 covered = 0;
            u8 loaded = 0;
            bool loading = false;
            while (true)
            {
                Video.WaitVBlank();
                waits += 1;
                if (loading && Scene.AdvanceActivation()) { loading = false; loaded = 1; }
                if (waits == 20) { Scene.Cover(); }
                if (waits == 30)
                {
                    Scene.BeginActivate(Second);
                    covered = Scene.IsCovered() ? 2 : 1;
                    loading = true;
                }
            }
        }
        """;

    [Fact]
    public void A_scene_request_of_a_program_with_its_own_loop_closes_the_page()
    {
        var run = Run(OwnRequestProgram, "samples/shared/world-activation");
        var afterLoad = new List<bool>();

        var pageFrames = run.FramesUntil("waits", 80, () =>
        {
            if (run.Byte("loaded") == 1 && run.DisplayOn)
            {
                afterLoad.Add(run.ShowsPage);
            }
        });

        Assert.InRange(pageFrames, 9, 12);
        Assert.Equal(1, run.Byte("covered"));
        Assert.NotEmpty(afterLoad);
        Assert.DoesNotContain(true, afterLoad);
        run.AssertSafe();
    }

    // A game turns the page: it uncovers and covers in the same update, and prints the next page. The first page keeps
    // more cells than one frame blanks.
    private const string TurnProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Probe : IGame
        {
            u8 frame;

            void Start() { }

            void Update()
            {
                frame += 1;
                if (frame == 20)
                {
                    Scene.Cover(hud: HUD);
                    Text.Print(Ui, 0, 2, "ABCDEFGHIJKLMNOPQRST");
                    Text.Print(Ui, 0, 3, "ABCDEFGHIJKLMNOPQRST");
                }
                if (frame == 40) { Scene.Uncover(); Scene.Cover(hud: HUD); Text.Print(Ui, 0, 6, "TSRQ"); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // A program without a HUD that asks to cover the HUD's rows covers what it would without asking (#4281).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Uncovering_and_covering_in_one_update_turns_the_page_where_it_shows(bool hud)
    {
        var run = Run(TurnProgram.Replace("HUD", hud ? "true" : "false", StringComparison.Ordinal), "samples/pause-screen");
        run.FramesUntil("game.frame", 39, () => { });
        Assert.True(run.ShowsPage, "The first page does not show.");
        Assert.Equal(40, run.PageRow(2).Concat(run.PageRow(3)).Count(tile => tile != 0));

        // The page stays on screen while its text goes, over more than one frame, and the next page's comes.
        var blanking = 0;
        run.FramesUntil("game.frame", 60, () =>
        {
            Assert.True(run.ShowsPage, "The page left the screen as it turned.");
            blanking += run.PageRow(2).Concat(run.PageRow(3)).Count(tile => tile != 0) is > 0 and < 40 ? 1 : 0;
        });

        Assert.True(blanking > 0, "No frame showed the page partly blanked, so the turn's blanking did not span frames.");
        Assert.Equal(0, run.PageRow(2).Concat(run.PageRow(3)).Count(tile => tile != 0));
        Assert.Equal(4, run.PageRow(6).Count(tile => tile != 0));
        run.AssertSafe();
    }

    // A game shows a box of two full lines over its last two rows and then the next message in it: it uncovers and
    // covers the same rows in one update, and prints. The first message keeps more cells than one frame blanks.
    private const string TurnBoxProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Probe : IGame
        {
            u8 frame;

            void Start() { }

            void Update()
            {
                frame += 1;
                if (frame == 20)
                {
                    Scene.Cover(rows: 2);
                    Text.Print(Ui, 0, 16, "ABCDEFGHIJKLMNOPQRST");
                    Text.Print(Ui, 0, 17, "ABCDEFGHIJKLMNOPQRST");
                }
                if (frame == 40) { Scene.Uncover(); Scene.Cover(rows: 2); Text.Print(Ui, 0, 16, "TSRQ"); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void Uncovering_and_covering_the_same_rows_in_one_update_changes_the_box_text_where_it_shows()
    {
        var run = Run(TurnBoxProgram, "samples/pause-screen");
        ushort[] box = [.. Enumerable.Repeat((ushort)0x9800, 16 * 8), .. Enumerable.Repeat((ushort)0x9C00, 2 * 8)];
        run.FramesUntil("game.frame", 39, () => { });
        Assert.Equal(box, run.Maps());
        Assert.Equal(40, run.PageRow(16).Concat(run.PageRow(17)).Count(tile => tile != 0));

        // The box stays on screen, over its two rows, while its text goes, over more than one frame, and the next comes.
        var blanking = 0;
        run.FramesUntil("game.frame", 60, () =>
        {
            Assert.Equal(box, run.Maps());
            blanking += run.PageRow(16).Concat(run.PageRow(17)).Count(tile => tile != 0) is > 4 and < 40 ? 1 : 0;
        });

        Assert.True(blanking > 0, "No frame showed the box partly blanked, so the change's blanking did not span frames.");
        Assert.Equal(4, run.PageRow(16).Count(tile => tile != 0));
        Assert.Equal(0, run.PageRow(17).Count(tile => tile != 0));
        run.AssertSafe();
    }

    // A game fills two rows of the page, prints a third and uncovers in the same update, and covers again on the next
    // with another row: more cells than one frame blanks.
    private const string ReopenProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Probe : IGame
        {
            u8 frame;

            void Start() { }

            void Update()
            {
                frame += 1;
                if (frame == 20)
                {
                    Scene.Cover();
                    Text.Print(Ui, 0, 2, "ABCDEFGHIJKLMNOPQRST");
                    Text.Print(Ui, 0, 3, "ABCDEFGHIJKLMNOPQRST");
                }
                if (frame == 40) { Text.Print(Ui, 0, 9, "ABCDEFGHIJKLMNOPQRST"); Scene.Uncover(); }
                if (frame == 41) { Scene.Cover(); Text.Print(Ui, 0, 6, "TSRQPONMLKJIHGFEDCBA"); }
                if (frame == 70) { Scene.Uncover(); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void A_page_opened_again_at_once_shows_blank_first_and_its_dropped_prints_reach_neither_page_nor_scene()
    {
        var run = Run(ReopenProgram, "samples/pause-screen");
        run.FramesUntil("game.frame", 15, () => { });
        var scene = run.Background();
        var first = 0;
        var second = 0;

        run.FramesUntil("game.frame", 90, () =>
        {
            if (!run.ShowsPage)
            {
                return;
            }

            var rows = Enumerable.Range(0, 18).Where(row => run.PageRow(row).Any(tile => tile != 0)).ToArray();
            if (run.Byte("game.frame") <= 41)
            {
                // The first page takes its two rows over the frames their cells need; the row printed with the uncover
                // never shows.
                Assert.Subset(new HashSet<int> { 2, 3 }, rows.ToHashSet());
                first = Math.Max(first, run.PageRow(2).Concat(run.PageRow(3)).Count(tile => tile != 0));
            }
            else
            {
                // The second shows once the first's cells are blank, with its own row alone.
                Assert.Subset(new HashSet<int> { 6 }, rows.ToHashSet());
                second = Math.Max(second, run.PageRow(6).Count(tile => tile != 0));
            }
        });

        Assert.Equal(40, first);
        Assert.Equal(20, second);
        Assert.False(run.ShowsPage, "The scene did not show again after the last uncover.");
        Assert.Equal(scene, run.Background());
        run.AssertSafe();
    }

    // A program with its own loop covers the last three rows of its screen, then the whole screen, then the three rows
    // again, and uncovers; a step under each of the first two covers spends more than a frame.
    private const string BandProgram = """
        import RetroSharp.Portable2D;

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        void Main()
        {
            Video.Init();
            Scene.Load("assets/maps/zone.tmj");
            u8 waits = 0;
            while (true)
            {
                Video.WaitVBlank();
                waits += 1;
                if (waits == 20) { Scene.Cover(rows: 3); }
                if (waits == 30 || waits == 45)
                {
                    u16 spin = 0;
                    while (spin < 2000) { spin += 1; }
                }
                if (waits == 40) { Scene.Cover(); }
                if (waits == 50) { Scene.Cover(rows: 3); }
                if (waits == 60) { Scene.Uncover(); }
            }
        }
        """;

    [Fact]
    public void A_band_shows_the_page_from_its_row_down_and_the_whole_page_takes_its_place_through_late_frames()
    {
        var run = Run(BandProgram, "samples/pause-screen");
        var scene = Enumerable.Repeat((ushort)0x9800, 144).ToArray();
        var whole = Enumerable.Repeat((ushort)0x9C00, 144).ToArray();
        ushort[] band = [.. scene.Take(15 * 8), .. whole.Take(3 * 8)];
        var frames = new List<(int Waits, ushort[] Maps)>();

        run.FramesUntil("waits", 70, () =>
        {
            if (run.DisplayOn)
            {
                frames.Add((run.Byte("waits"), run.Maps()));
            }
        });

        // The wait after a step publishes what the step asked for, and the frame after that wait draws it, by when the
        // count is two past the step's. The frames of a long step draw what the frame before them drew.
        Assert.All(frames, frame => Assert.Equal(
            frame.Waits switch { > 21 and <= 41 => band, > 41 and <= 51 => whole, > 51 and <= 61 => band, _ => scene },
            frame.Maps));
        Assert.True(frames.Count(frame => frame.Waits == 30) > 1, "The long step under the band took one frame: no frame came late.");
        Assert.True(frames.Count(frame => frame.Waits == 45) > 1, "The long step under the whole page took one frame: no frame came late.");
        Assert.Equal(0, run.Cpu.InterruptEnable);
        run.AssertSafe();
    }

    // A game whose camera stands off the cell grid on both axes covers the last three rows of its scene, and one of
    // its updates under the cover spends more than a frame.
    private const string LateBandProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");

        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;

            void Start()
            {
                walker.x = 291;
                walker.y = 229;
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
                if (frame == 20) { Scene.Cover(rows: 3); }
                if (frame == 30)
                {
                    u16 spin = 0;
                    while (spin < 2000) { spin += 1; }
                }
                if (frame == 40) { Scene.Uncover(); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void A_frame_that_comes_late_under_a_band_draws_the_scrolled_scene_above_it_and_the_page_below()
    {
        var run = Run(LateBandProgram, "samples/pause-screen");
        run.FramesUntil("game.frame", 15, () => { });
        Assert.True(run.Scroll.X % 8 != 0 && run.Scroll.Y % 8 != 0, $"The scroll is {run.Scroll}: the scene is not off the cell grid on both axes.");
        var scene = run.ShownBackground();
        var bandFrames = 0;
        var late = 0;
        var before = run.Byte("game.frame");

        run.FramesUntil("game.frame", 50, () =>
        {
            var band = run.Maps()[143] == 0x9C00;
            bandFrames += band ? 1 : 0;
            late += band && run.Byte("game.frame") == before ? 1 : 0;
            before = run.Byte("game.frame");
            // The scene above the band never moves, and under an open band the page's rows are blank.
            var shown = run.ShownBackground();
            Assert.Equal(scene.Take(15 * 8 * 160), shown.Take(15 * 8 * 160));
            Assert.Equal(band ? Enumerable.Repeat(shown[^1], 3 * 8 * 160) : scene.Skip(15 * 8 * 160), shown.Skip(15 * 8 * 160));
        });

        Assert.True(late > 0, "No frame came late under the band.");
        Assert.InRange(bandFrames, 20 + late, 21 + late);
        Assert.Equal(0, run.Cpu.InterruptEnable);
        run.AssertSafe();
    }

    // A program with its own loop covers more rows than its screen has: the cover is the whole screen's.
    private const string TallBandProgram = """
        import RetroSharp.Portable2D;

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        void Main()
        {
            Video.Init();
            Scene.Load("assets/maps/zone.tmj");
            u8 waits = 0;
            u8 rows = ROWS;
            while (true)
            {
                Video.WaitVBlank();
                waits += 1;
                if (waits == 20) { Scene.Cover(rows); }
            }
        }
        """;

    [Theory]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(255)]
    public void A_cover_of_the_screens_rows_or_more_covers_the_whole_screen(int rows)
    {
        var run = Run(TallBandProgram.Replace("ROWS", $"{rows}", StringComparison.Ordinal), "samples/pause-screen");

        run.FramesUntil("waits", 30, () => { });

        Assert.Equal(Enumerable.Repeat((ushort)0x9C00, 144), run.Maps());
        Assert.Equal(0, run.Cpu.InterruptEnable);
        run.AssertSafe();
    }

    // A program with its own loop covers the last two rows of its scene and, in one step with no frame wait, asks for
    // another scene and loads it, and works for a few frames past the load before it waits for the next.
    private const string OwnBandRequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("stage1.tmj");
        SceneAsset Second = Scene.Load("stage2.tmj");

        void Main()
        {
            Video.Init();
            u8 waits = 0;
            u8 loaded = 0;
            while (true)
            {
                Video.WaitVBlank();
                waits += 1;
                if (waits == 20) { Scene.Cover(rows: 2); }
                if (waits == 30)
                {
                    Scene.BeginActivate(Second);
                    while (!Scene.AdvanceActivation()) { }
                    loaded = 1;
                    u16 work = 0;
                    while (work < 6000) { work += 1; }
                }
            }
        }
        """;

    [Fact]
    public void A_scene_loaded_in_one_step_under_a_band_shows_whole_from_its_first_frame()
    {
        var run = Run(OwnBandRequestProgram, "samples/shared/world-activation");
        var bandFrames = 0;
        var afterLoad = 0;

        run.FramesUntil("waits", 50, () =>
        {
            if (!run.DisplayOn)
            {
                return;
            }

            // The frame drawn last when the step that loads ends was drawn before it: the frames after it are the
            // loaded scene's.
            var band = run.Maps()[143] == 0x9C00;
            afterLoad += run.Byte("loaded") == 1 ? 1 : 0;
            bandFrames += band && afterLoad <= 1 ? 1 : 0;
            Assert.False(afterLoad > 1 && band, "The band shows over the scene loaded under it.");
        });

        Assert.InRange(bandFrames, 8, 11);
        Assert.True(afterLoad > 10, $"Only {afterLoad} frames showed the scene loaded.");
        run.AssertSafe();
    }

    // A game covers the last two rows of its scene and asks for another scene while they are covered.
    private const string BandRequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("stage1.tmj");
        SceneAsset Second = Scene.Load("stage2.tmj");

        struct Probe : IGame
        {
            u8 frame;
            u8 requested;

            void Start() { Scene.Activate(First); }

            void Update()
            {
                frame += 1;
                if (frame == 20) { Scene.Cover(rows: 2); }
                if (frame == 30)
                {
                    Scene.Activate(Second);
                    requested = 1;
                }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void A_scene_request_closes_the_band_and_the_new_scene_shows_whole()
    {
        var run = Run(BandRequestProgram, "samples/shared/world-activation");
        var bandFrames = 0;
        var after = 0;

        run.FramesUntil("game.frame", 60, () =>
        {
            if (!run.DisplayOn)
            {
                return;
            }

            var band = run.Maps()[143] == 0x9C00;
            Assert.Equal(Enumerable.Repeat((ushort)0x9800, 16 * 8), run.Maps().Take(16 * 8));
            bandFrames += band ? 1 : 0;
            after += run.Byte("game.requested") != 0 && !band ? 1 : 0;
            Assert.False(after != 0 && band, "The band shows again after the request closed it.");
        });

        Assert.InRange(bandFrames, 8, 12);
        Assert.True(after > 10, $"Only {after} frames showed the scene after the request.");
        Assert.Equal(0, run.Cpu.InterruptEnable);
        run.AssertSafe();
    }

    // A game with a two-row HUD, whose second row shows a number, covers ROWS rows of its playfield and the HUD's rows,
    // prints in the box down to the screen's last row, at a constant row and at a row it computes, prints the HUD's
    // number again while covered, and uncovers; it prints the HUD no more after that.
    private const string HudCoverProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Probe : IGame
        {
            u8 frame;
            u8 hudRows;
            u8 lives;
            i16 last;

            void Start()
            {
                hudRows = Hud.Rows;
                lives = 3;
                last = Viewport.Height / 8 + 1;
            }

            void Update()
            {
                frame += 1;
                if (frame < 50)
                {
                    Hud.Print(Ui, 0, 0, "HP");
                    Hud.Print(Ui, 0, 1, $"LV{lives}");
                }
                if (frame == 20)
                {
                    Scene.Cover(rows: ROWS, hud: true);
                    Text.Print(Ui, 0, Viewport.Height / 8 - 1, "BOX");
                    Text.Print(Ui, 0, Viewport.Height / 8, "HUDROW");
                    Text.Print(Ui, 4, last, "LAST");
                }
                if (frame == 30) { lives = 7; }
                if (frame == 50) { Scene.Uncover(); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Theory]
    [InlineData(4)]
    [InlineData(0)]
    public void A_cover_of_the_huds_rows_shows_the_page_to_the_screens_last_row_and_the_hud_again_as_last_printed(int rows)
    {
        var run = Run(HudCoverProgram.Replace("ROWS", $"{rows}", StringComparison.Ordinal), "samples/pause-screen");
        var top = rows == 0 ? 0 : 16 - rows;

        // The HUD as the scene shows it before the cover: its rows' tiles in the window, the scene above it.
        run.FramesUntil("game.frame", 15, () => { });
        Assert.Equal(2, run.Byte("game.hudRows"));
        Assert.True(run.ShowsHud(), "The HUD does not show before the cover.");
        var hud = run.ShownRows(16, 2);
        Assert.True(hud[0][0] != 0 && hud[0][1] != 0 && hud[1][2] != 0, "The HUD's text does not show before the cover.");

        // Each frame shows the scene and the HUD, the page from its row down to the screen's last with its text, or the
        // scene and the HUD with the number printed while covered; nothing else, and in that order.
        var shown = new List<char>();
        run.FramesUntil("game.frame", 70, () =>
        {
            if (run.ShowsHud() && run.ShownRows(16, 2) is var rowsShown && rowsShown[0].SequenceEqual(hud[0]))
            {
                var changed = rowsShown[1][2] != hud[1][2];
                Assert.True(rowsShown[1].Take(2).SequenceEqual(hud[1].Take(2)) && rowsShown[1].Skip(3).SequenceEqual(hud[1].Skip(3)), "The HUD's second row changed beyond its number.");
                shown.Add(changed ? 'A' : 'S');
                return;
            }

            Assert.True(run.ShowsPageDown(top), $"Frame {shown.Count}: neither the scene with its HUD nor the page from row {top} down shows.");
            var page = run.ShownRows(top, 18 - top);
            byte[] Row(int row) => page[row - top];
            Assert.True(Row(15).Take(3).All(tile => tile != 0) && Row(16).Take(6).All(tile => tile != 0) && Row(17).Skip(4).Take(4).All(tile => tile != 0),
                $"Frame {shown.Count}: the page shows without its text.");
            Assert.True(Row(17).Take(4).All(tile => tile == 0) && Row(17).Skip(8).All(tile => tile == 0) && Row(16).Skip(6).All(tile => tile == 0),
                $"Frame {shown.Count}: the page's HUD rows show more than the text printed there: a HUD print reached the page.");
            shown.Add('P');
        });

        Assert.Matches("^S+P+A+$", string.Concat(shown));
        run.AssertSafe();
    }

    // A game with a two-row HUD fills the HUD's rows of a box over them, then shows the next message, above them: it
    // uncovers and covers again in one update.
    private const string HudTurnProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Probe : IGame
        {
            u8 frame;

            void Start() { }

            void Update()
            {
                frame += 1;
                Hud.Print(Ui, 0, 0, "HP");
                Hud.Print(Ui, 0, 1, "LV");
                if (frame == 20)
                {
                    Scene.Cover(rows: 2, hud: true);
                    Text.Print(Ui, 0, Viewport.Height / 8, "ABCDEFGHIJKLMNOPQRST");
                    Text.Print(Ui, 0, Viewport.Height / 8 + 1, "ABCDEFGHIJKLMNOPQRST");
                }
                if (frame == 40) { Scene.Uncover(); Scene.Cover(rows: 2, hud: true); Text.Print(Ui, 0, Viewport.Height / 8 - 1, "TSRQ"); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void Turning_a_page_over_the_huds_rows_blanks_them_where_it_shows()
    {
        var run = Run(HudTurnProgram, "samples/pause-screen");
        run.FramesUntil("game.frame", 39, () => { });
        Assert.True(run.ShowsPageDown(14), "The first page does not show over the HUD's rows.");
        Assert.Equal(40, run.ShownRows(16, 2).SelectMany(row => row).Count(tile => tile != 0));

        run.FramesUntil("game.frame", 60, () => Assert.True(run.ShowsPageDown(14), "The page left the screen as it turned."));

        var page = run.ShownRows(15, 3);
        Assert.Equal(4, page[0].Count(tile => tile != 0));
        Assert.Equal(0, page[1].Concat(page[2]).Count(tile => tile != 0));
        run.AssertSafe();
    }

    // A program with its own loop and a HUD covers the scene and the HUD's rows, then, in one step with no frame wait,
    // asks for another scene and loads it, and works for a few frames past the load before it waits for the next, so the
    // frames the commit's display shows before any frame wait publishes show the new scene too.
    private const string HudRequestProgram = """
        import RetroSharp.Portable2D;

        SceneAsset First = Scene.Load("stage1.tmj");
        SceneAsset Second = Scene.Load("stage2.tmj");
        FontAsset Ui = Font.Asset("../emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        void Main()
        {
            Video.Init();
            u8 waits = 0;
            u8 loaded = 0;
            Hud.Print(Ui, 0, 1, "HP");
            while (true)
            {
                Video.WaitVBlank();
                waits += 1;
                if (waits == 20) { Scene.Cover(hud: true); }
                if (waits == 30)
                {
                    Scene.BeginActivate(Second);
                    while (!Scene.AdvanceActivation()) { }
                    loaded = 1;
                    u16 work = 0;
                    while (work < 6000) { work += 1; }
                }
            }
        }
        """;

    [Fact]
    public void A_scene_loaded_in_one_step_over_a_page_over_the_huds_rows_shows_with_its_hud_from_its_first_frame()
    {
        var run = Run(HudRequestProgram, "samples/shared/world-activation");
        var covered = 0;
        var after = 0;
        var loaded = false;

        // A frame drawn whole after the new scene loaded, the display on, shows it with its HUD.
        run.FramesUntil("waits", 60, () =>
        {
            var window = run.DisplayOn && Enumerable.Range(0, 144).All(run.Cpu.ShownWindow);
            covered += run.DisplayOn && run.ShowsPage && !window ? 1 : 0;
            if (loaded && run.DisplayOn)
            {
                after++;
                Assert.True(window && !run.ShowsPage, $"Frame {after} of the new scene shows no HUD, or the page.");
            }

            loaded = run.Byte("loaded") == 1;
        });

        Assert.True(covered > 0, "No frame showed the page over the HUD's rows, so the run does not request a scene over it.");
        Assert.True(after > 10, $"Only {after} frames showed the new scene.");
        run.AssertSafe();
    }

    [Fact]
    public void Hud_rows_reads_none_without_a_hud()
    {
        var run = Run(HoldsProgram.Replace("u8 frame;", "u8 frame;\n    u8 hudRows;", StringComparison.Ordinal)
            .Replace("Camera.Follow(walker);", "Camera.Follow(walker);\n        hudRows = Hud.Rows + 5;", StringComparison.Ordinal), "samples/pause-screen");

        run.FramesUntil("game.frame", 2, () => { });

        Assert.Equal(5, run.Byte("game.hudRows"));
    }

    // A line printed over a scrolling scene on the Game Boy (#4788): it comes back after Scene.Cover/Scene.Uncover
    // unless the camera's columns or rows scrolled over its cells, and the page's print over the same cells never
    // bleeds onto the scene.
    [Theory]
    [InlineData("")]
    [InlineData("if (walker.x > 12) { walker.x -= 6; }")]
    [InlineData("if (walker.y > 12) { walker.y -= 6; }")]
    public void A_line_printed_over_a_scene_the_camera_streams_comes_back_unless_the_camera_wrote_over_it(string walk)
    {
        var run = Run(SceneCoverPrintScenario.Source(walk), "samples/pause-screen");
        SceneCoverPrintScenario.AssertLineComesBackUnlessOverwritten(
            walk,
            (symbol, target, onFrame) => run.FramesUntil(symbol, target, onFrame),
            () => run.DisplayOn,
            () => run.Maps().All(map => map == 0x9C00),
            () => [.. Enumerable.Range(0, 4).Select(offset => (int)run.Cpu.Vram((ushort)(0x9800 + (2 * 32) + 4 + offset)))],
            run.ShownBackground,
            run.AssertSafe);
    }

    private static Probe Run(string source, string directory)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            Path.IsPathRooted(directory) ? directory : TestRepository.Directory(directory),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(Lcdc, 0x91); // the display on, as the boot ROM leaves it
        return new Probe(
            build,
            cpu,
            build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => (ushort)variable.Address, StringComparer.Ordinal));
    }

    private sealed class Probe(GameBoyRomBuildResult build, GameBoyTestCpu cpu, IReadOnlyDictionary<string, ushort> variables)
    {
        public GameBoyRomBuildResult Build => build;

        public GameBoyTestCpu Cpu => cpu;

        // Whether the display is on and showed the last frame: not one during which the LCD came on.
        public bool DisplayOn => (cpu.IoRegister(Lcdc) & 0x80) != 0 && cpu.ShownLines is not null;

        public bool ShowsPage => (cpu.IoRegister(Lcdc) & 0x08) != 0;

        public (int X, int Y) Scroll => (cpu.IoRegister(0xFF43), cpu.IoRegister(0xFF42));

        public int Byte(string name) => cpu.Wram(variables[name]);

        // The tiles of a row of the spare page, the second map's from its first row: these programs have no HUD.
        public byte[] PageRow(int row) => [.. Enumerable.Range(0, 20).Select(column => cpu.Vram((ushort)(0x9C00 + (row * 32) + column)))];

        // The background's shade at each pixel of the last frame drawn, as its line drew it.
        public uint[] ShownBackground() => [.. from y in Enumerable.Range(0, 144) from x in Enumerable.Range(0, 160) select cpu.ShownBackgroundShade(x, y)];

        // The tiles each of `count` screen rows from `first` showed in the last frame drawn, window or background.
        public byte[][] ShownRows(int first, int count) =>
            [.. Enumerable.Range(first, count).Select(row => Enumerable.Range(0, 20).Select(column => cpu.ShownTile(column * 8, row * 8)).ToArray())];

        // Whether the last frame drew the scene from the scrolled map with the HUD in the window over its last two rows.
        public bool ShowsHud() =>
            cpu.IoRegister(0xFF4A) == 128 && Enumerable.Range(0, 144).All(line => cpu.ShownWindow(line) && (line >= 128 || cpu.ShownBackgroundMap(line) == 0x9800));

        // Whether the last frame drew the scene down to screen row `top` and the page from there to the last line, with
        // no window.
        public bool ShowsPageDown(int top) =>
            Enumerable.Range(0, 144).All(line => !cpu.ShownWindow(line) && cpu.ShownBackgroundMap(line) == (line >= top * 8 ? 0x9C00 : 0x9800));

        // The tile map each line of the last frame drew its background from.
        public ushort[] Maps() => [.. Enumerable.Range(0, 144).Select(cpu.ShownBackgroundMap)];

        // The background's shade at each pixel of the screen.
        public uint[] Background() => [.. from y in Enumerable.Range(0, 144) from x in Enumerable.Range(0, 160) select cpu.BackgroundShade(x, y)];


        // Runs frame by frame until the program's counter reaches `last`, with `each` after every frame; answers how
        // many of the frames showed the page.
        public int FramesUntil(string counter, int last, Action each)
        {
            var pageFrames = 0;
            for (var frame = 0; Byte(counter) < last; frame++)
            {
                Assert.True(frame < 600, $"'{counter}' did not reach {last} in 600 frames: it is {Byte(counter)}.");
                cpu.RunPhysicalFrame();
                pageFrames += ShowsPage ? 1 : 0;
                each();
            }

            return pageFrames;
        }

        public void AssertSafe()
        {
            Assert.Equal(0, cpu.ResetCount);
            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        }
    }
}
