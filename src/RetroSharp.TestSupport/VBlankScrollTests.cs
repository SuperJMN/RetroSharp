namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// Hardware background scroll (<c>vblank_scroll_set</c>) and Portable2D's <c>Tilemap.SetScroll</c> across Game Boy,
/// NES, Master System and Game Gear (#1183, #3346, #4818): frame waits publish the scroll with the sprites in VBlank,
/// non-waiting programs apply it safely, coordinates wrap at each machine's background map size, and the retired
/// undeclared <c>scroll_set</c> is rejected as undeclared on every target.
/// </summary>
public abstract class VBlankScrollTests
{
    protected const int LateFrames = 30;
    protected const int LateX = 8;
    protected const int LateY = 16;

    internal const string HeroFile = "hero.png";
    internal const int HeroSize = 8;
    protected const int HeroWorldX = 100;
    protected const int HeroWorldY = 64;
    protected const int PanFrames = 2 * 64;

    protected const string LateSource = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            u8 frames = 0;
            while (true)
            {
                Video.WaitVBlank();
                if (frames >= 30) { Tilemap.SetScroll(8, 16); }
                else { frames = frames + 1; }
            }
        }
        """;

    protected static readonly string NoWaitSource = $$"""
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Tilemap.SetScroll({{LateX}}, {{LateY}});
            while (true) { }
        }
        """;

    internal const string PanSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("hero.png");

        void Main()
        {
            Video.Init();
            u8 view = 0;
            u8 step = 0;
            while (true)
            {
                Video.WaitVBlank();
                Tilemap.SetScroll(view, view);
                Sprite.Draw(Hero, 100 - view, 64 - view, 0);
                if (step < 16) { view = view + 2; }
                else if (step >= 32 && step < 48) { view = view - 2; }
                step = step + 1;
                if (step >= 64) { step = 0; }
            }
        }
        """;

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The logical background scroll (x, y) shown on screen, decoded from the target's hardware scroll registers.</summary>
    internal virtual (int X, int Y) LogicalScroll(ProgramRun run) => (run.ShownScrollX, run.ShownScrollY);

    /// <summary>Hardware background height in pixels at which raw Y scroll wraps (GB 256, NES 240, SMS/GG 224).</summary>
    protected abstract int BackgroundWrapHeight { get; }

    /// <summary>
    /// Whether the target's single hardware tilemap wraps horizontally at 256 px (GB, SMS, GG); false on NES, where
    /// 2-screen vertical mirroring puts nametable $2400 beside $2000 (512 px wide).
    /// </summary>
    protected virtual bool WrapsHorizontally => true;

    [Fact]
    public void Vblank_scroll_set_from_source_without_portable2d_scrolls_wraps_and_preserves_eval_order_safely()
    {
        // Pure source library over vblank_scroll_set and vblank_wait, with no Portable2D import or plugin (#4818).
        var library = new SdkLibraryRegistry(
        [
            new SdkLibrary(
                "Test.HardwareScroll",
                _ => """
                    [intrinsic("vblank_scroll_set")]
                    extern void hw_scroll_set(u8 x, u8 y);

                    [intrinsic("vblank_wait")]
                    extern void hw_wait();

                    static class HwScroll
                    {
                        static u8 nextX = 12;

                        static u8 TakeYAndMutateX(u8 y)
                        {
                            // Mutating nextX while evaluating argument 2 must not clobber argument 1 (12).
                            nextX = 99;
                            return y;
                        }

                        static void SetEvalOrder()
                        {
                            hw_scroll_set(nextX, HwScroll.TakeYAndMutateX(20));
                        }

                        static void SetRaw(u8 x, u8 y)
                        {
                            hw_scroll_set(x, y);
                        }

                        static void Wait()
                        {
                            hw_wait();
                        }
                    }
                    """),
        ]);

        const string source = """
            import Test.HardwareScroll;

            void Main()
            {
                u8 frame = 0;
                while (true)
                {
                    HwScroll.Wait();
                    frame = (u8)(frame + 1);
                    if (frame == 12)
                    {
                        HwScroll.SetEvalOrder();
                    }
                    else if (frame == 28)
                    {
                        // Y = 244 wraps past NES (240 -> 4) and SMS/GG (224 -> 20), and stays 244 on GB (256).
                        HwScroll.SetRaw(33, 244);
                    }
                }
            }
            """;

        var rom = Target.CompileWithoutSdkPlugins(source, library, ["Test.HardwareScroll"]);
        var run = Target.Run(new TargetBuild(rom, [], null, 0));

        // Phase 1: boot scroll stays (0, 0) before the first vblank_scroll_set.
        run.RunFrames(6);
        Assert.Equal((0, 0), LogicalScroll(run));

        // Phase 2: left-to-right argument evaluation keeps x = 12 (not mutated 99) and y = 20.
        run.RunFrames(24);
        Assert.Equal((12, 20), LogicalScroll(run));

        // Phase 3: wrapped Y and updated X take effect cleanly.
        run.RunFrames(42);
        Assert.Equal((33, 244 % BackgroundWrapHeight), LogicalScroll(run));
        AssertSafe(run);
    }

    [Fact]
    public void Tilemap_set_scroll_keeps_boot_scroll_until_first_call()
    {
        var run = Target.Run(LateSource);
        var frames = new List<(int ScrollX, int ScrollY)>();
        for (var frame = 1; frame <= 2 * LateFrames; frame++)
        {
            run.RunFrames(frame);
            frames.Add(LogicalScroll(run));
        }

        AssertBootScrollUntilTheFirstSet(frames, Target.Name);
        AssertSafe(run);
    }

    [Fact]
    public void Tilemap_set_scroll_without_frame_waits_applies_safely()
    {
        var run = Target.Run(NoWaitSource);
        run.RunFrames(10);

        Assert.Equal((LateX, LateY), LogicalScroll(run));
        AssertSafe(run);
    }

    [Fact]
    public void Tilemap_set_scroll_without_frame_waits_survives_runtime_tilemap_write()
    {
        // Loop forces a runtime Tilemap.Set (not static setup) so NES runs TilemapDrainNowLabel -> scroll restore.
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Tilemap.SetScroll(16, 24);
                u8 col = 2;
                while (col < 4)
                {
                    Tilemap.Set(col, 2, 1);
                    col = (u8)(col + 1);
                }
                while (true) { }
            }
            """;

        var run = Target.Run(source);
        run.RunFrames(12);

        Assert.Equal((16, 24), LogicalScroll(run));
        AssertSafe(run);
    }

    [Fact]
    public void Tilemap_set_scroll_survives_scene_cover_and_uncover()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Tilemap.SetScroll(8, 16);
                u8 frame = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    frame = (u8)(frame + 1);
                    if (frame == 20)
                    {
                        Scene.Cover();
                    }
                    else if (frame == 40)
                    {
                        Scene.Uncover();
                    }
                }
            }
            """;

        var run = Target.Run(source);
        run.RunFrames(15);
        Assert.Equal((8, 16), LogicalScroll(run));

        // Whole spare page shows at (0, 0) without overwriting the shadow.
        run.RunFrames(36);
        Assert.Equal((0, 0), LogicalScroll(run));

        // Uncovering restores the shadow scroll.
        run.RunFrames(60);
        Assert.Equal((8, 16), LogicalScroll(run));
        AssertSafe(run);
    }

    protected void AssertRejectsBandCoverWithVBlankScroll()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Tilemap.SetScroll(8, 16);
                while (true)
                {
                    Video.WaitVBlank();
                    Scene.Cover(rows: 4);
                }
            }
            """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Build(source), DiagnosticCodes.TargetConstructUnsupported);
        Assert.Contains("vblank_scroll_set", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Scene.Cover(rows)", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Scene.Cover()", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tilemap_set_scroll_moves_rendered_background_tiles_and_follows_target_surface_wrap()
    {
        var wrapY = BackgroundWrapHeight - 8;
        var source = $$"""
            import RetroSharp.Portable2D;

            FontAsset Block = Font.Asset("block.png", "X");

            void Main()
            {
                Video.Init();
                Text.Print(Block, 0, 0, "X");
                Text.Print(Block, 5, 0, "X");
                Text.Print(Block, 5, 5, "X");
                u8 frame = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    frame = (u8)(frame + 1);
                    if (frame == 18)
                    {
                        Tilemap.SetScroll(16, 24);
                    }
                    else if (frame == 32)
                    {
                        Tilemap.SetScroll(16, {{wrapY}});
                    }
                    else if (frame == 48)
                    {
                        Tilemap.SetScroll(248, {{wrapY}});
                    }
                }
            }
            """;

        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-vblank-scroll-img-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            // One solid black 8x8 glyph 'X' over a white backdrop so rendered pixels differ on every target.
            TestPng.Write(Path.Combine(directory, "block.png"), 8, 8, (_, _) => ((byte)0x00, (byte)0x00, (byte)0x00, (byte)0xFF));

            var run = Target.Run(source, directory);

            // Phase 1: boot scroll (0, 0) renders cells (0, 0), (5, 0), (5, 5) in place and backdrop at (20, 20).
            run.RunFrames(12);
            var backdrop = run.ScreenPixel(20, 20);
            Assert.NotEqual(backdrop, run.ScreenPixel(4, 4));
            Assert.NotEqual(backdrop, run.ScreenPixel(44, 4));
            Assert.NotEqual(backdrop, run.ScreenPixel(44, 44));

            // Phase 2: scroll (16, 24) shifts cell (5, 5) to screen pixel (28, 20) and vacates (44, 44).
            run.RunFrames(30);
            Assert.Equal((16, 24), LogicalScroll(run));
            Assert.NotEqual(backdrop, run.ScreenPixel(28, 20));
            Assert.Equal(backdrop, run.ScreenPixel(44, 44));

            // Phase 3: scroll (16, wrapY) wraps cell (5, 0) vertically onto screen pixel (28, 12) on every target.
            run.RunFrames(46);
            Assert.Equal((16, wrapY), LogicalScroll(run));
            Assert.NotEqual(backdrop, run.ScreenPixel(28, 12));
            Assert.Equal(backdrop, run.ScreenPixel(28, 20));

            // Phase 4: scroll (248, wrapY) wraps cell (0, 0) horizontally onto (12, 12) on single-map targets
            // (GB/SMS/GG), while NES's 2-screen vertical mirroring shows blank nametable $2400 there.
            run.RunFrames(62);
            Assert.Equal((248, wrapY), LogicalScroll(run));
            Assert.Equal(WrapsHorizontally, run.ScreenPixel(12, 12) != backdrop);

            AssertSafe(run);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Tilemap_set_scroll_preserves_scroll_alongside_runtime_tilemap_writes()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                u8 col = 0;
                while (true)
                {
                    Tilemap.Set(col, 2, 1);
                    Tilemap.SetScroll(16, 24);
                    Video.WaitVBlank();
                    col = (u8)((col + 1) & 7);
                }
            }
            """;

        var run = Target.Run(source);
        for (var frame = 12; frame <= 26; frame++)
        {
            run.RunFrames(frame);
            Assert.Equal((16, 24), LogicalScroll(run));
        }

        AssertSafe(run);
    }

    [Fact]
    public void Vblank_scroll_set_after_camera_apply_wins_before_frame_wait()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1);
                Scene.Map(1, 0, 18);
                while (true)
                {
                    Camera.SetPosition(0, 0);
                    Camera.Apply();
                    Tilemap.SetScroll(20, 12);
                    Video.WaitVBlank();
                }
            }
            """;

        var run = Target.Run(source);
        run.RunFrames(14);
        Assert.Equal((20, 12), LogicalScroll(run));
        AssertSafe(run);
    }

    [Fact]
    public void Retired_scroll_set_is_an_undeclared_function()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                scroll_set(0, 0);
            }
            """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Build(source), DiagnosticCodes.UndeclaredCall);
        Assert.StartsWith("Function 'scroll_set' called in function 'Main' is not declared;", exception.Message, StringComparison.Ordinal);
    }

    protected static void AssertBootScrollUntilTheFirstSet(IReadOnlyList<(int ScrollX, int ScrollY)> frames, string target)
    {
        var first = frames.ToList().FindIndex(frame => frame != (0, 0));
        Assert.True(first >= LateFrames - 2, $"{target}: the scroll left the boot scroll on frame {first}, before the first Tilemap.SetScroll.");
        Assert.All(frames.Skip(first), frame => Assert.Equal((LateX, LateY), frame));
    }

    protected static void AssertSpriteStaysInTheWorld(IReadOnlyList<(int ScrollX, int ScrollY, (int X, int Y)? Sprite)> frames, string target)
    {
        var moves = 0;
        for (var frame = 0; frame < frames.Count; frame++)
        {
            var (scrollX, scrollY, sprite) = frames[frame];
            Assert.True(sprite is not null, $"{target} frame {frame}: the sprite does not show.");
            var world = (X: (sprite!.Value.X + scrollX) & 0xFF, Y: (sprite.Value.Y + scrollY) & 0xFF);
            Assert.True(
                world == (HeroWorldX, HeroWorldY),
                $"{target} frame {frame}: the sprite shows at scene {world.X},{world.Y} under scroll {scrollX},{scrollY}, not at {HeroWorldX},{HeroWorldY}.");
            if (frame > 0 && frames[frame - 1].ScrollX != scrollX)
            {
                moves++;
            }
        }

        var scrolls = frames.Select(frame => frame.ScrollX).Distinct().Count();
        Assert.True(
            moves >= 2 * 2 * 16 - 4 && scrolls > 16,
            $"{target}: the view moved on {moves} frames over {scrolls} positions, so the run no longer pans.");
    }

    internal static void AssertSafe(ProgramRun run)
    {
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }
}
