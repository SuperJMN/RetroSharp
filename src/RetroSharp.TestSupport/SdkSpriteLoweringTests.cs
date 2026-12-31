namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// How sprite draws lower on one target, the same on every target: where a draw's pieces show, how a
/// counted loop, an actor pool or a shared helper keeps each draw's pieces in sprites of its own, and
/// which program an expression argument builds. Each draw is of the shot asset (<see cref="WriteShot"/>)
/// and is read as the 8x8 cells the screen shows (<see cref="ProgramRun.ShownSprites"/>). Each target
/// project derives a sealed class that names its <see cref="ITargetUnderTest"/>; its machine's own
/// sprite rules, such as its sprite limits, stay in that class.
/// </summary>
[LongRunning]
public abstract class SdkSpriteLoweringTests
{
    protected const string Shot = "SpriteAsset Shot = Sprite.Asset(\"shot.aseprite\", 1);";

    internal abstract ITargetUnderTest Target { get; }

    [Theory]
    [InlineData("direct")]
    [InlineData("mixed")]
    [InlineData("nested")]
    public void Runtime_sprite_operands_preserve_indices_across_nested_fields(string operands)
    {
        var xOperand = operands == "nested" ? "selected.x" : "actors[i].x";
        var yOperand = operands == "direct" ? "actors[i].y" : "selected.y";
        var frameOperand = operands == "nested" ? "selected.frame" : "actors[i].frame";
        var source = $$"""
            import RetroSharp.Portable2D;
            {{Shot}}
            struct Actor { u8 x; u8 y; u8 frame; }
            struct Position { u8 x; u8 y; u8 frame; u8 padding; }
            struct Hidden { u8 value; }
            union Coordinate(Position, Hidden);
            struct Other { u8 before; Coordinate coordinate; u8 after; }
            void Main() {
                Video.Init();
                Actor actors[2];
                actors[1].x = 24;
                actors[1].y = 40;
                actors[1].frame = 1;
                Position position = { x: 24, y: 40, frame: 1, padding: 73 };
                Other others[3];
                others[2].coordinate = position;
                u8 i = 1;
                u8 j = 2;
                while (true) {
                    switch (others[j].coordinate) {
                        case Position selected {
                            Sprite.Draw(Shot, {{xOperand}}, {{yOperand}}, {{frameOperand}});
                        }
                        case Hidden hidden { }
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var run = Target.Run(source, WriteShot());
        run.RunFrames(10);

        Assert.Equal(new[] { (16, 40), (24, 40), (32, 40) }, run.ShownSprites.Select(cell => (cell.X, cell.Y)));
    }

    // A draw argument that is an expression, passed directly or through a helper's parameter, is stored in a local
    // of the type of the parameter it is passed to and draws where that local would (#1317): a signed position past
    // the left edge hides and a u8 sum past 255 stays past the right edge, as an i16 local would (#1523). An (i8) cast
    // stays on the call, so (i8)(f - 8) is -8 and hides as the cast of a local would.
    [Theory]
    [InlineData("Sprite.Draw(Shot, px + 180, py + 4, f + 1);", "32,64 40,64 48,64")]
    [InlineData("DrawShot(px + 180, py + 4, f, false);", "40,64 40,72")]
    [InlineData("Sprite.Draw(Shot, px + 40, 64, 0); Sprite.Draw(Shot, px + 180, 64, 0);", "40,64 40,72")]
    [InlineData("Sprite.Draw(Shot, ux + 10, 64, 0); Sprite.Draw(Shot, ux - 210, 64, 0);", "40,64 40,72")]
    [InlineData("DrawShot(40, 64, f, facing < 0);", "48,64 48,72 flipped")]
    [InlineData("Sprite.Draw(Shot, (i8)(f - 8), 64, 0); Sprite.Draw(Shot, (i8)(f + 40), 64, 0);", "40,64 40,72")]
    [InlineData("DrawShot((i8)(f - 8), 64, f, false); DrawShot(f + 40, 64, f, false);", "40,64 40,72")]
    public void Expression_draw_arguments_show_where_a_local_of_their_type_would(string draw, string expected)
    {
        var run = Target.Run(ExpressionDrawSource(draw), WriteShot());
        run.RunFrames(10);

        var cells = run.ShownSprites;
        var flipped = cells.Count != 0 && cells.All(cell => cell.FlipX);
        Assert.Equal(
            Target.MirrorsSpritesInTable ? expected : expected.Replace(" flipped", ""),
            string.Join(" ", cells.Select(cell => $"{cell.X},{cell.Y}").Order(StringComparer.Ordinal)) + (flipped ? " flipped" : ""));
    }

    [Theory]
    [InlineData("i16 x = px + 180; SpriteFrame frame = f + 1; Sprite.Draw(Shot, x, 64, frame);", "Sprite.Draw(Shot, px + 180, 64, f + 1);")]
    [InlineData("u8 c = f - 8; Sprite.Draw(Shot, (i8)c, 64, 0);", "Sprite.Draw(Shot, (i8)(f - 8), 64, 0);")]
    [InlineData("i16 x = px + 180; i16 y = py + 4; DrawShot(x, y, 0, false);", "DrawShot(px + 180, py + 4, 0, false);")]
    public void An_expression_draw_argument_matches_the_output_and_cost_of_its_handwritten_local(string handwritten, string expression)
    {
        var baseDirectory = WriteShot();

        var manual = Target.Build(ExpressionDrawSource(handwritten), baseDirectory);
        var inlined = Target.Build(ExpressionDrawSource(expression), baseDirectory);
        var baseline = Target.Run(manual);
        var actual = Target.Run(inlined);
        baseline.RunFrames(10);
        actual.RunFrames(10);
        Assert.Equal(baseline.ShownSprites, actual.ShownSprites);
        // Allow one extra byte for moving a result into the argument slot.
        Assert.True(inlined.CodeBytes <= manual.CodeBytes + 1, $"{inlined.CodeBytes} vs {manual.CodeBytes} bytes");
    }

    // Each frame shows only its own pieces, mirrored within the 16x16 logical box whose origin is 8 pixels in, and
    // a frame past the last one shows nothing.
    [Fact]
    public void Each_frame_shows_its_own_pieces_mirrored_inside_its_box_and_hides_the_ones_it_leaves()
    {
        const string source = $$"""
                              import RetroSharp.Portable2D;

                              {{Shot}}

                              void Main()
                              {
                                  Video.Init();
                                  u8 phase = 0;
                                  u8 frame = 0;
                                  u8 x = (u8)(Sprite.Width(Shot) + 8);
                                  bool flipX = false;
                                  bool flipY = false;
                                  while (true)
                                  {
                                      Sprite.DrawTransformed(Shot, x, 40, frame, flipX, flipY);
                                      Video.WaitVBlank();
                                      phase = phase + 1;
                                      if (phase == 1) { frame = 1; }
                                      if (phase == 2) { flipX = true; }
                                      if (phase == 3) { flipX = false; flipY = true; }
                                      if (phase == 4) { flipX = true; }
                                      if (phase == 5) { frame = 0; flipX = false; flipY = false; }
                                      if (phase == 6) { frame = 99; }
                                      if (phase == 7) { phase = 0; frame = 0; }
                                  }
                              }
                              """;

        var run = Target.Run(source, WriteShot());
        run.RunFrames(18);

        var states = run.PublishedSprites
            .Select(cells => string.Join(" ", cells.Select(cell => $"{cell.X},{cell.Y}{(cell.FlipX ? "x" : "")}{(cell.FlipY ? "y" : "")}")))
            .ToArray();
        string[] expected =
        [
            "24,40 24,48",
            "16,40 24,40 32,40",
            "40,40x 32,40x 24,40x",
            "16,48y 24,48y 32,48y",
            "40,48xy 32,48xy 24,48xy",
            "24,40 24,48",
            "",
        ];
        // A target that mirrors through tile copies shows no flip marks and lists a mirrored row's pieces in screen order.
        if (!Target.MirrorsSpritesInTable)
        {
            expected = [.. expected.Select(state => string.Join(" ", state.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(cell => cell.TrimEnd('x', 'y')).Order(StringComparer.Ordinal)))];
            states = [.. states.Select(state => string.Join(" ", state.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal)))];
        }

        Assert.True(
            Enumerable.Range(0, states.Length - expected.Length + 1).Any(start => expected.SequenceEqual(states.Skip(start).Take(expected.Length))),
            $"{Target.Name} published {string.Join(" | ", states)}.");
        run.AssertVideoSafe();
    }

    [Theory]
    [InlineData(3, "Sprite.Draw(Shot, x, 40, 0);", new[] { 40, 40, 72, 72, 104, 104 })]
    // Arms with the same pieces share bands: each pass shows in its own band, whichever arm drew it.
    [InlineData(3, "if (i == 1) { Sprite.Draw(Shot, x, 40, 0); } else { Sprite.Draw(Shot, x, 80, 0); }", new[] { 40, 40, 72, 72, 104, 104 })]
    // Mutually exclusive arms inside a counted loop share bands sized to the largest arm regardless of arm order
    // (#4563, #4544): smaller arms hide their spare pieces, and every pass stays in pass order on every target.
    [InlineData(2, "if (i == 1) { Sprite.Draw(Shot, x, 40, 1); } else { Sprite.Draw(Shot, x, 80, 0); }", new[] { 40, 40, 64, 72, 80 })]
    [InlineData(2, "if (i == 1) { Sprite.Draw(Shot, x, 80, 0); } else { Sprite.Draw(Shot, x, 40, 1); }", new[] { 32, 40, 48, 72, 72 })]
    public void A_draw_in_a_counted_loop_publishes_every_pass_in_a_band_of_its_own(int passes, string draw, int[] expectedX)
    {
        var source = $$"""
                       import RetroSharp.Portable2D;
                       {{Shot}}
                       void Main()
                       {
                           Video.Init();
                           while (true)
                           {
                               for (u8 i in 0..{{passes}})
                               {
                                   u8 x = 40 + i * 32;
                                   {{draw}}
                               }
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var run = Target.Run(source, WriteShot());
        run.RunFrames(12);

        Assert.Equal(expectedX, run.ShownSprites.Select(cell => cell.X));
    }

    // Mutually exclusive if/else-if/else arms inside a counted loop share bands sized to the largest arm even when
    // smaller arms come first (#4563, #4544): filling the target's sprite budget leaves no room for separate bands,
    // and drawing Big on pass 0 before Small on pass 1 catches missing band strides that would overwrite Big.
    [Fact]
    public void Counted_loop_if_else_arms_share_bands_when_a_smaller_arm_comes_before_a_larger_arm()
    {
        // On GB (8x16 sprites, 40 max), a 16x16 sprite takes 2 pieces and 20 passes fill all 40 sprites.
        // On NES/SMS/GG (8x8 sprites, 64 max), a 16x16 sprite takes 4 pieces and 16 passes fill all 64 sprites.
        var passes = Target.Id == "gb" ? 20 : 16;
        var directory = WriteSprite("small.png", [.. Enumerable.Repeat("11111111", 8)]);
        AddSprite(directory, "big.png", [.. Enumerable.Repeat(new string('1', 16), 16)]);

        var source = $$"""
            import RetroSharp.Portable2D;
            SpriteAsset Small = Sprite.Asset("small.png");
            SpriteAsset Big = Sprite.Asset("big.png");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    for (u8 i in 0..{{passes}})
                    {
                        u8 x = (i & 1) * 32 + 16;
                        u8 y = 16 + (i / 2) * 16;
                        if (i == 1)
                        {
                            Sprite.Draw(Small, x, y, 0);
                        }
                        else if (i == 0)
                        {
                            Sprite.Draw(Big, x, y, 0);
                        }
                        else if (i == 2)
                        {
                            Sprite.Draw(Small, x, y, 0);
                        }
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var run = Target.Run(source, directory);
        run.RunFrames(12);

        // Pass 0 draws Big (2x2 cells at (16, 16)), pass 1 draws Small (1 cell at (48, 16)),
        // pass 2 draws Small (1 cell at (16, 32)): 4 + 1 + 1 = 6 visible 8x8 cells on every target.
        var expected = new (int X, int Y)[] { (16, 16), (24, 16), (16, 24), (24, 24), (48, 16), (16, 32) };
        Assert.Equal(expected.Order(), run.ShownSprites.Select(cell => (cell.X, cell.Y)).Order());
    }

    // Sequential draws in one arm of a counted loop share bands by size with another arm regardless of draw order
    // (#4563): Small (1 piece) then Big (4 pieces on 8x8 targets, 2 on GB) in one arm and Big alone in the other
    // need 50 sprites (30 on GB) across 10 passes, whereas positional pairing would need 80 and overflow 64-sprite targets.
    [Fact]
    public void Counted_loop_if_else_arms_share_bands_by_size_when_draw_order_differs()
    {
        var directory = WriteSprite("small.png", [.. Enumerable.Repeat("11111111", 8)]);
        AddSprite(directory, "big.png", [.. Enumerable.Repeat(new string('1', 16), 16)]);

        const string source = """
            import RetroSharp.Portable2D;
            SpriteAsset Small = Sprite.Asset("small.png");
            SpriteAsset Big = Sprite.Asset("big.png");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    for (u8 i in 0..10)
                    {
                        u8 y = 16 + i * 16;
                        if (i == 0)
                        {
                            Sprite.Draw(Small, 16, y, 0);
                            Sprite.Draw(Big, 40, y, 0);
                        }
                        else if (i == 1)
                        {
                            Sprite.Draw(Big, 80, y, 0);
                        }
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var run = Target.Run(source, directory);
        run.RunFrames(12);

        var expected = new (int X, int Y)[]
        {
            (16, 16),
            (40, 16), (48, 16), (40, 24), (48, 24),
            (80, 32), (88, 32), (80, 40), (88, 40),
        };
        Assert.Equal(expected.Order(), run.ShownSprites.Select(cell => (cell.X, cell.Y)).Order());
    }

    // A union dispatching to an inherited default interface method expands the same method body at one call span
    // for every case (#4563): each case's draw gets its own placement site and renders on every target.
    [Fact]
    public void Union_default_interface_method_draws_show_for_every_case()
    {
        var directory = WriteSprite("small.png", [.. Enumerable.Repeat("11111111", 8)]);
        const string source = """
            import RetroSharp.Portable2D;
            SpriteAsset Small = Sprite.Asset("small.png");

            interface IShown
            {
                void Draw(u8 x, u8 y) { Sprite.Draw(Small, x, y, 0); }
            }

            struct Dot : IShown { u8 a; }
            struct Blob : IShown { u8 b; }
            union Shape(Dot, Blob) : IShown;

            void Main()
            {
                Video.Init();
                Shape shapes[2];
                Dot d;
                Blob b;
                shapes[0] = d;
                shapes[1] = b;
                while (true)
                {
                    for (u8 i in 0..2)
                    {
                        u8 x = 24 + i * 32;
                        shapes[i].Draw(x, 32);
                    }
                    Video.WaitVBlank();
                }
            }
            """;

        var run = Target.Run(source, directory);
        run.RunFrames(10);

        Assert.Equal(new[] { (24, 32), (56, 32) }, run.ShownSprites.Select(cell => (cell.X, cell.Y)).Order());
    }

    // A sprite draw with Effect.Blink expands the sprite-effect helper on every target without shifting the draw's
    // placement site (#4563): the sprite shows on visible blink frames and hides on off frames.
    [Fact]
    public void A_sprite_draw_with_blink_effect_builds_and_blinks_on_every_target()
    {
        var directory = WriteSprite("small.png", [.. Enumerable.Repeat("11111111", 8)]);
        const string source = """
            import RetroSharp.Portable2D;
            SpriteAsset Small = Sprite.Asset("small.png");

            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Small, 32, 64, 0, effect: Effect.Blink);
                }
            }
            """;

        var run = Target.Run(source, directory);
        var shownCounts = Enumerable.Range(10, 16)
            .Select(frame =>
            {
                run.RunFrames(frame);
                return run.ShownSprites.Count;
            })
            .ToArray();

        Assert.Contains(1, shownCounts);
        Assert.Contains(0, shownCounts);
    }

    // A draw in a loop that cannot band it builds inside a loop that never runs, which no pass of it overwrites
    // (#3849): the loop is judged with the loops around it, once, where the program is read whole.
    [Fact]
    public void A_draw_no_loop_bands_builds_inside_a_loop_that_never_runs()
    {
        var source = $$"""
                       import RetroSharp.Portable2D;
                       {{Shot}}
                       void Main()
                       {
                           Video.Init();
                           u8 n = 3;
                           while (true)
                           {
                               for (u8 a in 0..0)
                               {
                                   for (u8 i = 0; i < n; i += 1) { Sprite.Draw(Shot, 40, 40, 0); }
                               }
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var run = Target.Run(source, WriteShot());
        run.RunFrames(12);

        Assert.Empty(run.ShownSprites);
    }

    // The band of a draw is that of the loops the target emits it in, which end where the loop does (#3849): a draw
    // after a counted loop keeps sprites of its own, after the loop's bands, and a draw in a loop that waits for a
    // frame on every pass keeps one reservation for its hundred passes, which draw in a frame each.
    [Theory]
    [InlineData("for (u8 i in 0..2) { u8 x = 40 + i * 32; Sprite.Draw(Shot, x, 40, 0); } Sprite.Draw(Shot, 120, 40, 0); Video.WaitVBlank();", new[] { 40, 40, 72, 72, 120, 120 })]
    [InlineData("for (u8 t in 0..100) { Sprite.Draw(Shot, 40, 40, 0); Video.WaitVBlank(); }", new[] { 40, 40 })]
    public void A_draw_takes_the_band_of_the_loops_it_stands_in(string frames, int[] expectedX)
    {
        var source = $$"""
                       import RetroSharp.Portable2D;
                       {{Shot}}
                       void Main()
                       {
                           Video.Init();
                           while (true)
                           {
                               {{frames}}
                           }
                       }
                       """;

        var run = Target.Run(source, WriteShot());
        run.RunFrames(12);

        Assert.Equal(expectedX, run.ShownSprites.Select(cell => cell.X));
    }

    [Fact]
    public void Actor_slots_of_a_union_draw_each_active_case_in_a_band_of_its_own()
    {
        // The game's pool keeps a closed union of two actor types, filled with one of each around
        // an inactive slot: each active slot shows its own case where that case puts it.
        const string source = $$"""
                                import RetroSharp.Portable2D;
                                {{Shot}}
                                struct Crawler : IActor
                                {
                                    bool on; i16 x;
                                    pure bool IsActive() => on;
                                    pure i16 X() => x;
                                    pure i16 Y() => 40;
                                    void Draw(i16 sx, i16 sy) { Sprite.Draw(Shot, sx, sy, 0); }
                                }
                                struct Bat : IActor
                                {
                                    bool on; i16 x;
                                    pure bool IsActive() => on;
                                    pure i16 X() => x;
                                    pure i16 Y() => 80;
                                    void Draw(i16 sx, i16 sy) { Sprite.Draw(Shot, sx, sy, 0); }
                                }
                                union EnemySlot(Crawler, Bat) : IActor;
                                struct Demo : IGame
                                {
                                    ActorSlots<EnemySlot, 3> pool;
                                    void Start()
                                    {
                                        Crawler crawler = { on: true, x: 24 };
                                        Bat bat = { on: true, x: 88 };
                                        pool.slots[0] = crawler;
                                        pool.slots[2] = bat;
                                    }
                                    void Update() { }
                                    void Draw() { pool.Draw(0, 0); }
                                }
                                void Main()
                                {
                                    Demo game;
                                    Game.Run(ref game);
                                }
                                """;

        var run = Target.Run(source, WriteShot());
        run.RunFrames(12);

        var cells = run.ShownSprites;
        var crawler = cells.Where(cell => cell.Y < 70).ToArray();
        var bat = cells.Except(crawler).ToArray();
        int[] Slots(ShownCell[] pieces) => [.. pieces.Select(cell => cell.Slot).Distinct()];
        var crawlerSlots = Slots(crawler);
        var batSlots = Slots(bat);
        var band = crawlerSlots.Length;
        Assert.True(band > 0, "The active Crawler in slot 0 must show.");
        // Each active slot fills a whole band, and inactive slot 1 leaves the third hidden. The
        // passes start one slot later on each frame (#1373), so the bands keep the slot order from
        // the slot that starts: slot 2's band is two after slot 0's, wrapping.
        Assert.Equal(Enumerable.Range(crawlerSlots[0], band), crawlerSlots);
        Assert.Equal(Enumerable.Range(batSlots[0], band), batSlots);
        Assert.True(
            crawlerSlots[0] % band == 0 && batSlots[0] % band == 0,
            $"The pieces start at sprites {crawlerSlots[0]} and {batSlots[0]}, not at bands of {band}.");
        Assert.Equal(((crawlerSlots[0] / band) + 2) % 3, batSlots[0] / band);
        // Each case draws at its own Y() and its own x field.
        Assert.Equal((88 - 24, 80 - 40), (bat[0].X - crawler[0].X, bat[0].Y - crawler[0].Y));
    }

    [Fact]
    public void Every_call_of_a_shared_drawing_helper_keeps_its_own_sprites()
    {
        // Present is called once per enemy and reaches the draw through a helper of its own, so
        // each call must draw into sprites of its own instead of overwriting the other's (#1293).
        const string source = $$"""
                                import RetroSharp.Portable2D;
                                {{Shot}}
                                void DrawEnemy(u8 x, u8 y, u8 frame) {
                                    Sprite.Draw(Shot, x, y, frame);
                                }
                                void Present(u8 x, u8 y) {
                                    DrawEnemy(x, y, 0);
                                }
                                void Main() {
                                    Video.Init();
                                    u8 firstX = 40;
                                    u8 secondX = 110;
                                    u8 y = 64;
                                    while (true) {
                                        DrawEnemy(firstX, y, 0);
                                        DrawEnemy(secondX, y, 0);
                                        Present(firstX, 96);
                                        Present(secondX, 96);
                                        Video.WaitVBlank();
                                    }
                                }
                                """;

        var run = Target.Run(source, WriteShot());
        run.RunFrames(10);

        Assert.Equal(
            new HashSet<(int X, int Y)> { (40, 64), (40, 72), (110, 64), (110, 72), (40, 96), (40, 104), (110, 96), (110, 104) },
            run.ShownSprites.Select(cell => (cell.X, cell.Y)).ToHashSet());
    }

    // A frame computed at run time past the sprite's last shows nothing, on every target and through every body a
    // target lowers a draw to (#2005): a draw on its own, two draws of one shape (the NES shares their body) and a
    // draw in a counted loop. Box has two frames, a full square and then its top left cell alone; Ball, always shown,
    // is a copy whose tiles follow Box's, which a frame past Box's last would show. Each draw runs twice before the
    // frame ends, first with frame 0 and then with the second frame, so the second run must also hide the first's.
    [Theory]
    [InlineData("alone", 1, "40,64")]
    [InlineData("alone", 2, "")]
    [InlineData("twice", 1, "40,64 80,64")]
    [InlineData("twice", 2, "")]
    [InlineData("band", 1, "40,64 80,64")]
    [InlineData("band", 2, "")]
    [InlineData("band", 200, "")]
    public void A_runtime_frame_past_the_sprites_last_shows_nothing(string shape, int second, string expected)
    {
        var draw = shape switch
        {
            "alone" => "Sprite.Draw(Box, 40, 64, f);",
            "twice" => "Sprite.Draw(Box, 40, 64, f); Sprite.Draw(Box, 80, 64, f);",
            _ => "for (u8 i in 0..2) { Sprite.Draw(Box, xs[i], 64, f); }",
        };
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Box = Sprite.Asset("box.aseprite");
                       SpriteAsset Ball = Sprite.Asset("ball.aseprite");
                       void Main() {
                           Video.Init();
                           u8 xs[2];
                           xs[0] = 40; xs[1] = 80;
                           u8 f = 0;
                           u8 again = 0;
                           while (true) {
                               Sprite.Draw(Ball, 120, 120, 0);
                               {{draw}}
                               if (again == 0) {
                                   again = 1;
                                   f = {{second}};
                                   continue;
                               }
                               again = 0;
                               f = 0;
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var directory = WriteSprite(
            "box.aseprite",
            [.. Enumerable.Repeat(new string('1', 16), 16)],
            [.. Enumerable.Repeat(new string('1', 8) + new string('0', 8), 8), .. Enumerable.Repeat(new string('0', 16), 8)]);
        File.Copy(Path.Combine(directory, "box.aseprite"), Path.Combine(directory, "ball.aseprite"));
        var run = Target.Run(source, directory);
        run.RunFrames(10);

        Assert.Equal(
            $"120,120 120,128 128,120 128,128 {expected}".Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal),
            run.ShownSprites.Select(cell => $"{cell.X},{cell.Y}").Order(StringComparer.Ordinal));
    }

    // A draw argument the compiler works out after the draw's plan read it as a run-time value, here a parameter its
    // helper writes, draws as that value in a local would (#375, #412): a frame past the last shows nothing, and a
    // position keeps its sign and its high byte.
    [Theory]
    [InlineData("Show(77, 32);", "")]
    [InlineData("Show(0, 72);", "80,64")]
    [InlineData("Show(0, -20);", "")]
    [InlineData("Left(48);", "40,96")]
    [InlineData("Left(-4);", "")]
    public void A_draw_argument_worked_out_after_its_plan_draws_as_a_run_time_value(string call, string expected)
    {
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Box = Sprite.Asset("box.aseprite");
                       SpriteAsset Ball = Sprite.Asset("ball.aseprite");
                       void Show(u8 n, i16 x) { n = n + 1; x = x + 8; Sprite.Draw(Box, x, 64, n); }
                       void Left(i8 x) { x = x - 8; Sprite.Draw(Box, x, 96, 1); }
                       void Main() {
                           Video.Init();
                           while (true) {
                               Sprite.Draw(Ball, 120, 120, 0);
                               {{call}}
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var directory = WriteSprite(
            "box.aseprite",
            [.. Enumerable.Repeat(new string('1', 16), 16)],
            [.. Enumerable.Repeat(new string('1', 8) + new string('0', 8), 8), .. Enumerable.Repeat(new string('0', 16), 8)]);
        File.Copy(Path.Combine(directory, "box.aseprite"), Path.Combine(directory, "ball.aseprite"));
        var run = Target.Run(source, directory);
        run.RunFrames(10);

        Assert.Equal(
            $"120,120 120,128 128,120 128,128 {expected}".Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal),
            run.ShownSprites.Select(cell => $"{cell.X},{cell.Y}").Order(StringComparer.Ordinal));
    }

    // A site that drew in one frame and not in the next leaves the screen, whatever the sites around it do (#4516):
    // five draws in a column and a sixth beside it, and the game draws both, then only the sixth, then only the
    // five, then none, 64 frames each from its first wait, a few frames after power-on. So a site stops while one
    // before it goes on, and while one after it does.
    [Fact]
    public void A_site_that_stops_drawing_leaves_the_screen_while_the_others_stay()
    {
        const string Source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Box = Sprite.Asset("box.png");
                              void Main() {
                                  Video.Init();
                                  u8 frames = 0;
                                  while (true) {
                                      u8 phase = frames >> 6;
                                      if (phase == 0 || phase == 2) {
                                          Sprite.Draw(Box, 16, 8, 0);
                                          Sprite.Draw(Box, 16, 32, 0);
                                          Sprite.Draw(Box, 16, 56, 0);
                                          Sprite.Draw(Box, 16, 80, 0);
                                          Sprite.Draw(Box, 16, 104, 0);
                                      }
                                      if (phase < 2) { Sprite.Draw(Box, 80, 56, 0); }
                                      frames += 1;
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        var run = Target.Run(Source, WriteSprite("box.png", [.. Enumerable.Repeat(new string('1', 16), 16)]));
        var column = new[] { 8, 32, 56, 80, 104 }.SelectMany(y => Cells(16, y)).Order().ToArray();
        var alone = Cells(80, 56).Order().ToArray();

        Assert.Equal(column.Concat(alone).Order(), ShownAt(32));
        Assert.Equal(alone, ShownAt(96));
        Assert.Equal(column, ShownAt(160));
        Assert.Empty(ShownAt(224));

        (int X, int Y)[] ShownAt(int frame)
        {
            run.RunFrames(frame);
            return [.. run.ShownSprites.Select(cell => (cell.X, cell.Y)).Order()];
        }

        static (int X, int Y)[] Cells(int x, int y) => [(x, y), (x + 8, y), (x, y + 8), (x + 8, y + 8)];
    }

    // A site that draws again long after its last draw shows beside the others (#4516): the first draw runs on the
    // game's first step and then from its 256th on, as many steps later as the marks of the frames come back after
    // on the targets that keep one, where the second box moves. So every frame shows the second box alone where it
    // started, or both boxes with the second where it moved, and none the moved box alone.
    [Fact]
    public void A_site_that_draws_again_after_255_frames_shows_beside_the_others()
    {
        const string Source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Box = Sprite.Asset("box.png");
                              void Main() {
                                  Video.Init();
                                  u16 steps = 0;
                                  while (true) {
                                      if (steps < 300) { steps += 1; }
                                      if (steps == 1 || steps >= 256) { Sprite.Draw(Box, 16, 8, 0); }
                                      if (steps < 256) { Sprite.Draw(Box, 80, 56, 0); } else { Sprite.Draw(Box, 80, 88, 0); }
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        var run = Target.Run(Source, WriteSprite("box.png", [.. Enumerable.Repeat(new string('1', 16), 16)]));
        var pictures = Enumerable.Range(128, 256)
            .Select(frame =>
            {
                run.RunFrames(frame);
                return string.Join(" ", run.ShownSprites.Select(cell => $"{cell.X},{cell.Y}").Order(StringComparer.Ordinal));
            })
            .Distinct()
            .ToArray();

        Assert.Equal(
            new[] { "80,56 80,64 88,56 88,64", "16,16 16,8 24,16 24,8 80,88 80,96 88,88 88,96" },
            pictures);
    }

    // The arms of an if/else share the sprites they reserve, and a loop that goes round before its frame wait runs
    // both in one frame: first the dot's arm and two boxes, then the box's arm, which draws over the dot's sprites.
    // The frame shows the three boxes whole and no dot (#4516), and once the game stops drawing, nothing.
    [Fact]
    public void An_arm_that_runs_after_the_other_in_one_frame_draws_over_it_and_leaves_the_other_draws_whole()
    {
        const string Source = """
                              import RetroSharp.Portable2D;
                              SpriteAsset Box = Sprite.Asset("box.png");
                              SpriteAsset Dot = Sprite.Asset("dot.png");
                              void Main() {
                                  Video.Init();
                                  u8 run = 0;
                                  u8 frames = 0;
                                  while (true) {
                                      if (frames < 60) {
                                          if (run == 1) { Sprite.Draw(Box, 16, 96, 0); } else { Sprite.Draw(Dot, 96, 120, 0); }
                                          if (run == 0) {
                                              Sprite.Draw(Box, 56, 16, 0);
                                              Sprite.Draw(Box, 96, 16, 0);
                                              run = 1;
                                              continue;
                                          }
                                          run = 0;
                                          frames += 1;
                                      }
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        var directory = WriteSprite("box.png", [.. Enumerable.Repeat(new string('1', 16), 16)]);
        AddSprite(directory, "dot.png", [.. Enumerable.Repeat(new string('1', 8), 8)]);
        var run = Target.Run(Source, directory);

        run.RunFrames(30);
        Assert.Equal(
            new[] { (16, 96), (56, 16), (96, 16) }.SelectMany(box => new[] { box, (box.Item1 + 8, box.Item2), (box.Item1, box.Item2 + 8), (box.Item1 + 8, box.Item2 + 8) }).Order(),
            run.ShownSprites.Select(cell => (cell.X, cell.Y)).Order());

        run.RunFrames(150);
        Assert.Empty(run.ShownSprites);
    }

    private static string ExpressionDrawSource(string draw) => $$"""
        import RetroSharp.Portable2D;
        {{Shot}}
        void DrawShot(i16 x, i16 y, u8 frame, bool flip) {
            Sprite.Draw(Shot, x, y, frame, flip);
        }
        void Main() {
            Video.Init();
            i16 px = -140;
            i16 py = 60;
            u8 ux = 250;
            u8 f = 0;
            i8 facing = -1;
            while (true) {
                {{draw}}
                Video.WaitVBlank();
            }
        }
        """;

    // A draw in a counted loop writes each pass's pieces where the same draws one after the other would. A 32x64
    // frame is 16 pieces on the Game Boy (8x16) and 32 on the NES (8x8), more than the band staging held (14 and 9);
    // a 24-wide one is frost-arena's enemy. Each pass draws an element of an array: thing 1 is mirrored both ways
    // in frame 1, half past the left edge and half past the bottom one, so its signed X and Y hide pieces of its band.
    // Every cell of the two frames differs, so the cells' tiles tell which frame each pass shows.
    [Theory]
    [InlineData(24)]
    [InlineData(32)]
    public void A_draw_in_a_counted_loop_writes_more_pieces_than_the_old_staging_held_into_every_band(int width)
    {
        var baseDirectory = WriteSprite("big.aseprite", NumberedCells(width, 64, 0), NumberedCells(width, 64, 1));
        var bottom = Target.ScreenHeight - 32;
        string Program(string draws) => $$"""
            import RetroSharp.Portable2D;
            SpriteAsset Big = Sprite.Asset("big.aseprite");
            struct Thing { i16 x; i16 y; u8 frame; bool flipX; bool flipY; }
            void Main() {
                Video.Init();
                Thing things[2];
                things[0].x = 40; things[0].y = 8; things[0].frame = 0; things[0].flipX = false; things[0].flipY = false;
                things[1].x = -16; things[1].y = {{bottom}}; things[1].frame = 1; things[1].flipX = true; things[1].flipY = true;
                while (true) {
                    {{draws}}
                    Video.WaitVBlank();
                }
            }
            """;
        const string draw = "Sprite.DrawTransformed(Big, things[I].x, things[I].y, things[I].frame, things[I].flipX, things[I].flipY, 0);";

        IReadOnlyList<ShownCell> Shown(string source)
        {
            var run = Target.Run(source, baseDirectory);
            run.RunFrames(12);
            return run.ShownSprites;
        }

        // The same two draws one after the other, outside any loop, write fixed addresses.
        var expected = Shown(Program(draw.Replace("[I]", "[0]") + "\n" + draw.Replace("[I]", "[1]")));
        var banded = Shown(Program("for (u8 i in 0..2) { " + draw.Replace("[I]", "[i]") + " }"));

        var columns = width / 8;
        var whole = Enumerable.Range(0, columns).SelectMany(column => Enumerable.Range(0, 8).Select(row => (40 + (column * 8), 8 + (row * 8))));
        var clipped = Enumerable.Range(2, columns - 2).SelectMany(column => Enumerable.Range(0, 4).Select(row => ((column - 2) * 8, bottom + (row * 8))));
        Assert.True(
            expected.Select(cell => (cell.X, cell.Y)).ToHashSet().SetEquals(whole.Concat(clipped)),
            $"The two things no longer show every cell of thing 0 and only the on-screen cells of thing 1 on {Target.Name}: the test no longer draws more pieces than the staging held or clips both axes in a band.");
        Assert.Equal(expected, banded);
    }

    public static TheoryData<string, string, HashSet<(int X, int Y)>, HashSet<(int X, int Y)>> ExclusiveArmOrderCases()
    {
        static HashSet<(int X, int Y)> Box(int x, int y, int width, int height) =>
            Enumerable.Range(0, width / 8)
                .SelectMany(col => Enumerable.Range(0, height / 8).Select(row => (x + col * 8, y + row * 8)))
                .ToHashSet();

        const string bossArm = "boss.Draw(0, 0);";
        const string roomArm = """
            foes.Draw(0, 0);
            pickups.Draw(0, 0);
            Sprite.Draw(FoeArt, 80, 48, 0);
            """;
        var bossCells = Box(16, 16, 32, 80);
        var roomCells = Box(16, 16, 16, 16)
            .Concat(Box(48, 16, 16, 16))
            .Concat(Box(16, 48, 16, 16))
            .Concat(Box(80, 48, 16, 16))
            .ToHashSet();

        return new()
        {
            { bossArm, roomArm, bossCells, roomCells },
            { roomArm, bossArm, roomCells, bossCells },
        };
    }

    // Mutually exclusive if/else arms outside a loop share hardware sprites across actor pools with different pass
    // counts (here 1 pass of 32x80 = 20 sprites on GB / 40 on 8x8 targets vs a 4-slot union pool + 7-slot pool +
    // unbanded draw = 24 on GB / 48 on 8x8 targets, whose banded sum 42 / 84 exceeds every target's sprite limit).
    [Theory]
    [MemberData(nameof(ExclusiveArmOrderCases))]
    public void Exclusive_if_else_arms_share_hardware_sprites_across_actor_pools_with_different_pass_counts(
        string thenArm,
        string elseArm,
        HashSet<(int X, int Y)> firstExpected,
        HashSet<(int X, int Y)> secondExpected)
    {
        var directory = WriteSprite("boss.png", [.. Enumerable.Repeat(new string('1', 32), 80)]);
        AddSprite(directory, "foe.png", [.. Enumerable.Repeat(new string('1', 16), 16)]);

        var source = $$"""
            import RetroSharp.Portable2D;
            SpriteAsset BossArt = Sprite.Asset("boss.png");
            SpriteAsset FoeArt = Sprite.Asset("foe.png");

            struct Boss : IActor
            {
                bool on; i16 x; i16 y;
                pure bool IsActive() => on;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 sx, i16 sy) { Sprite.Draw(BossArt, sx, sy, 0); }
            }

            struct Slime : IActor
            {
                bool on; i16 x; i16 y;
                pure bool IsActive() => on;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeArt, sx, sy, 0); }
            }

            struct Bat : IActor
            {
                bool on; i16 x; i16 y;
                pure bool IsActive() => on;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeArt, sx, sy, 0); }
            }

            union Foe(Slime, Bat) : IActor;

            struct Pickup : IActor
            {
                bool on; i16 x; i16 y;
                pure bool IsActive() => on;
                pure i16 X() => x;
                pure i16 Y() => y;
                void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeArt, sx, sy, 0); }
            }

            struct Demo : IGame
            {
                ActorSlots<Boss, 1> boss;
                ActorSlots<Foe, 4> foes;
                ActorSlots<Pickup, 7> pickups;
                u8 ticks;

                void Start()
                {
                    boss.slots[0].on = true; boss.slots[0].x = 16; boss.slots[0].y = 16;
                    Slime s; s.on = true; s.x = 16; s.y = 16;
                    Bat b; b.on = true; b.x = 48; b.y = 16;
                    foes.slots[0] = s;
                    foes.slots[1] = b;
                    pickups.slots[0].on = true; pickups.slots[0].x = 16; pickups.slots[0].y = 48;
                }

                void Update()
                {
                    if (ticks < 30) { ticks += 1; }
                }

                void Draw()
                {
                    if (ticks < 14)
                    {
                        {{thenArm}}
                    }
                    else
                    {
                        {{elseArm}}
                    }
                }
            }

            void Main()
            {
                Demo game;
                Game.Run(ref game);
            }
            """;

        var run = Target.Run(source, directory);
        run.RunFrames(10);
        var firstShown = run.ShownSprites.Select(cell => (cell.X, cell.Y)).ToHashSet();
        Assert.Equal(firstExpected, firstShown);

        run.RunFrames(28);
        var secondShown = run.ShownSprites.Select(cell => (cell.X, cell.Y)).ToHashSet();
        Assert.Equal(secondExpected, secondShown);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_canvas_wider_than_the_screen_builds_when_its_drawing_fits()
    {
        var width = Target.ScreenWidth + 8;
        var baseDirectory = WriteSprite("wide.aseprite", [.. Enumerable.Repeat(new string('1', 8) + new string('0', width - 8), 16)]);
        var source = $$"""
            import RetroSharp.Portable2D;
            SpriteAsset Wide = Sprite.Asset("wide.aseprite", 1);
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Wide, 0, 0, 0);
                }
            }
            """;

        Assert.NotEmpty(Target.Compile(source, baseDirectory));
    }

    // The slot is checked before the art's palette is derived for it.
    [Fact]
    public void A_draw_in_a_palette_slot_the_target_lacks_is_rejected()
    {
        var baseDirectory = WriteSprite("hero.aseprite", [.. Enumerable.Repeat("11223333", 16)]);
        var slot = Target.SpritePaletteSlots;
        var source = $$"""
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 24, 32, 0, false, {{slot}});
                }
            }
            """;

        var exception = DiagnosticAssert.ThrowsCode(() => Target.Compile(source, baseDirectory), DiagnosticCodes.SdkOperationTarget);

        Assert.Equal($"{Target.Name} supports sprite palette slots 0..{slot - 1}, but 'Sprite.Draw' argument 6 requests slot {slot}. Choose a supported slot or omit the palette argument.", exception.Message);
        var span = exception.Diagnostics[0].Location;
        Assert.Equal($"{slot}", span.Document!.Text.Substring(span.Start, span.Length));
    }

    // An undrawn SpriteAsset consumes 0 sprite pattern tiles (and 0 palette entries) on every target
    // (pruned even when its raw art exceeds every target's tile budget and SMS/GG's 15-color sprite
    // palette: 560 distinct 8x8 tiles and 16+ opaque colors), while compile-time metadata queries such
    // as Sprite.Width still resolve from Portable2D.
    [Fact]
    public void Undrawn_sprite_asset_consumes_zero_sprite_tiles_and_still_answers_sprite_width()
    {
        var directory = WriteSprite("hero.png", [.. Enumerable.Repeat("11111111", 8)]);
        TestSprite.Write(Path.Combine(directory, "unused.aseprite"), 16, 8, 280, (x, y) =>
        {
            var tile = x / 8;
            var lx = x % 8;
            var id = tile + 1;
            if (lx == 0 && y == 0) return ((byte)0xFF, (byte)0xFF, (byte)0xFF);
            if (lx == 1 && y == 0) return ((byte)0xAA, (byte)0xAA, (byte)0xAA);
            if (tile < 16 && lx == 3 && y == 3) return ((byte)((tile % 4) * 85), (byte)((tile / 4) * 85), (byte)0);
            if (y is 1 or 2)
            {
                var bit = ((y - 1) * 8) + lx;
                return ((id >> bit) & 1) != 0 ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : null;
            }

            return null;
        });

        const string source = """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("hero.png");
            SpriteAsset Unused = Sprite.Asset("unused.aseprite");

            void Main()
            {
                Video.Init();
                u8 x = (u8)Sprite.Width(Unused);
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, x, 40, 0);
                }
            }
            """;

        var run = Target.Run(source, directory);
        run.RunFrames(10);

        Assert.NotEmpty(run.ShownSprites);
        Assert.Contains((16, 40), run.ShownSprites.Select(cell => (cell.X, cell.Y)));
        Assert.All(run.ShownSprites, cell => Assert.Equal(16, cell.X));
    }

    // A drawing that lies one pixel lower in its second frame keeps the first one's tiles (#348), and every frame still
    // shows its own picture: in each orientation, over each edge of the screen, and however the draw is lowered: alone,
    // twice through a shared body, in a counted loop's bands, or with a constant frame.
    [Theory]
    [InlineData("alone")]
    [InlineData("twice")]
    [InlineData("band")]
    [InlineData("constant")]
    [InlineData("upright")]
    [InlineData("boxed")]
    public void A_drawing_that_moves_down_a_pixel_shares_its_tiles_and_keeps_its_picture(string shape)
    {
        string[] still = [.. Enumerable.Range(0, 15).Select(MovingRow), new string('0', 16)];
        string[] moved = [new string('0', 16), .. still[..15]];
        string[][] frames = [still, moved];
        var directory = WriteSprite("hero.aseprite", shape == "boxed" ? (0, 8, 16, 8) : null, frames);
        var top = shape == "boxed" ? 8 : 0;
        var draw = shape switch
        {
            "twice" => "Sprite.DrawTransformed(Hero, x, y, f, flipX, false); Sprite.DrawTransformed(Hero, x2, y, f, flipX, false);",
            "band" => "for (u8 i in 0..2) { Sprite.DrawTransformed(Hero, xs[i], y, f, flipX, flipY); }",
            "constant" => "if (f == 0) { Sprite.DrawTransformed(Hero, x, y, 0, flipX, flipY); } else { Sprite.DrawTransformed(Hero, x, y, 1, flipX, flipY); }",
            "upright" => "Sprite.Draw(Hero, x, y, f);",
            _ => "Sprite.DrawTransformed(Hero, x, y, f, flipX, flipY);",
        };
        var source = $$"""
                       import RetroSharp.Portable2D;
                       SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                       void Main() {
                           Video.Init();
                           i16 x = 40;
                           i16 x2 = 80;
                           i16 y = 40;
                           u8 f = 0;
                           bool flipX = false;
                           bool flipY = false;
                           i16 xs[2];
                           while (true) {
                               Video.WaitVBlank();
                               xs[0] = x; xs[1] = x2;
                               {{draw}}
                           }
                       }
                       """;
        var run = Target.Run(source, directory);
        var frame = 10;
        run.RunFrames(frame);
        (int X, int Y)[] places =
        [
            (40, 40),
            (40, -5),
            (40, 0),
            (40, -1),
            (40, Target.ScreenHeight - 6),
            (Target.ScreenWidth - 6, 40),
            (-5, 40),
        ];
        var pairs = shape is "twice" or "band";
        foreach (var (x, y) in places)
        {
            for (var flips = 0; flips < (shape switch { "upright" => 1, "twice" => 2, _ => 4 }); flips++)
            {
                var (flipX, flipY) = ((flips & 1) != 0, (flips & 2) != 0);
                var tiles = new List<int[]>();
                for (var f = 0; f < 2; f++)
                {
                    run.SetWord("x", x);
                    run.SetWord("y", y);
                    run.SetByteAt(run.Variables["f"].Address, f);
                    run.SetByteAt(run.Variables["flipX"].Address, flipX ? 1 : 0);
                    run.SetByteAt(run.Variables["flipY"].Address, flipY ? 1 : 0);
                    run.RunFrames(frame += 4);

                    var expected = ShownPicture(frames[f], x, y, top, flipX, flipY);
                    if (pairs)
                    {
                        foreach (var (at, color) in ShownPicture(frames[f], 80, y, top, flipX, flipY))
                        {
                            expected[at] = color;
                        }
                    }

                    var context = $"{Target.Id} {shape}: frame {f} at {x},{y}, flipX {flipX}, flipY {flipY}";
                    AssertPicture(context, expected, Picture(run));
                    tiles.Add([.. run.ShownSprites.Select(cell => cell.Tile).Distinct().Order()]);
                }

                if ((x, y) == (40, 40))
                {
                    Assert.True(tiles[0].SequenceEqual(tiles[1]), $"{Target.Id} {shape}: frames show tiles {string.Join(",", tiles[0])} and {string.Join(",", tiles[1])}");
                }
            }
        }

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // The widest frame fills every cell, so a target may draw all frames with one list, though a constant frame keeps only
    // the hardware sprites it shows (SpriteBudgetConformanceCases): each still shows its picture, in a draw of its own, in two
    // alike and in the passes of a loop, and none writes over the sprites of another.
    [Fact]
    public void Constant_and_run_time_frames_of_different_widths_show_their_pictures_side_by_side()
    {
        string[][] frames =
        [
            [.. Enumerable.Repeat("1111111122222222", 16)],
            [.. Enumerable.Repeat("2222222200000000", 16)],
            [.. Enumerable.Repeat("0000000011111111", 16)],
        ];
        var run = Target.Run(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            void Main() {
                Video.Init();
                u8 f = 2;
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, 16, 0);
                    Sprite.Draw(Hero, 80, 16, f);
                    Sprite.Draw(Hero, 40, 40, 1);
                    Sprite.Draw(Hero, 40, 64, 2);
                    Sprite.Draw(Hero, 80, 64, 2);
                    for (u8 i in 0..2) { Sprite.Draw(Hero, 40 + i * 40, 88, 1); }
                }
            }
            """,
            WriteSprite("hero.aseprite", frames));
        run.RunFrames(10);

        var expected = new[] { (40, 16, 0), (80, 16, 2), (40, 40, 1), (40, 64, 2), (80, 64, 2), (40, 88, 1), (80, 88, 1) }
            .SelectMany(draw => ShownPicture(frames[draw.Item3], draw.Item1, draw.Item2, 0, flipX: false, flipY: false))
            .ToDictionary();
        AssertPicture(Target.Id, expected, Picture(run));
        run.AssertVideoSafe();
    }

    // Black is a color, and the darkest one a target has: the second frame's cells do not start below its black first row,
    // though the rest of its drawing is the first one's a pixel lower.
    [Fact]
    public void A_drawing_that_moves_down_under_a_black_row_shows_that_row()
    {
        string[] still = [.. Enumerable.Range(1, 8).Select(MovingRow), .. Enumerable.Repeat(new string('0', 16), 8)];
        string[] moved = [new string('3', 16), .. still[..15]];
        var run = Target.Run(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Hero = Sprite.Asset("hero.aseprite", 1);
            void Main() {
                Video.Init();
                while (true) {
                    Video.WaitVBlank();
                    Sprite.Draw(Hero, 40, 40, 0);
                    Sprite.Draw(Hero, 80, 40, 1);
                }
            }
            """,
            WriteSprite("hero.aseprite", still, moved));
        run.RunFrames(10);

        var expected = ShownPicture(still, 40, 40, 0, flipX: false, flipY: false);
        foreach (var (at, color) in ShownPicture(moved, 80, 40, 0, flipX: false, flipY: false))
        {
            expected[at] = color;
        }

        AssertPicture(Target.Id, expected, Picture(run));
    }

    // A pixel shows from half opaque on, and a color looks the same in every frame, also beside colors that make it the
    // lightest of one frame and the darkest of another.
    [Fact]
    public void A_sheet_shows_its_half_opaque_pixels_and_each_color_alike_in_every_frame()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sdk-sprite-lowering", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestSprite.Write(Path.Combine(directory, "hero.aseprite"), 8, 16, 2, (x, _) => (x % 8) switch
        {
            0 or 1 => ((byte)150, (byte)150, (byte)150, (byte)128),
            2 or 3 when x < 8 => ((byte)60, (byte)60, (byte)60, (byte)255),
            2 or 3 => ((byte)250, (byte)250, (byte)250, (byte)255),
            _ => ((byte)255, (byte)255, (byte)255, (byte)127),
        });
        var run = Target.Run(
            $$"""
              import RetroSharp.Portable2D;
              SpriteAsset Hero = Sprite.Asset("hero.aseprite", 1);
              void Main() {
                  Video.Init();
                  while (true) {
                      Video.WaitVBlank();
                      Sprite.Draw(Hero, 40, 40, 0);
                      Sprite.Draw(Hero, 80, 40, 1);
                  }
              }
              """,
            directory);
        run.RunFrames(10);

        var shown = Picture(run);
        Assert.Equal([40, 41, 42, 43, 80, 81, 82, 83], shown.Keys.Select(at => at.X).Distinct().Order());
        Assert.Equal(shown[(40, 40)], shown[(80, 40)]);
        Assert.Equal(3, new[] { shown[(40, 40)], shown[(42, 40)], shown[(82, 40)] }.Distinct().Count());
    }

    // A sprite of 300 frames and a smaller one, each paged when it has many drawings, and one whose frame 298 fills only
    // eight lines of the left of its box, so its pieces stand elsewhere. Both draw the same frame, so the smaller one shows nothing past its last.
    [Theory]
    [InlineData(300, false, 2)]
    [InlineData(300, true, 2)]
    [InlineData(8, false, 70)]
    public void A_sprite_of_300_frames_shows_those_past_255_beside_one_of_few(int drawings, bool moves, int foeFrames) =>
        AssertShowsBeside(drawings, moves, foeFrames);

    protected void AssertShowsBeside(int drawings, bool moves, int foeFrames)
    {
        string[][] hero = [.. Enumerable.Range(0, 300).Select(frame => NumberedDrawing(frame % drawings))];
        hero[298] = moves ? LowerLeft(hero[298]) : hero[298];
        string[][] foe = [.. Enumerable.Range(0, foeFrames).Select(frame => NumberedDrawing(299 - frame))];
        var directory = Directory.CreateTempSubdirectory("retrosharp-wide-paged").FullName;
        Sprite(hero).Tag("early", 0, 63).Tag("late", 236, 299).Write(directory, "hero.aseprite");
        Sprite(foe).Write(directory, "foe.aseprite");
        var build = Target.Build(
            """
              import RetroSharp.Portable2D;
              SpriteAsset Hero = Sprite.Asset("hero.aseprite", 1);
              SpriteAsset Foe = Sprite.Asset("foe.aseprite", 1);
              AnimationClip Early = Animation.Clip(Hero, "early");
              AnimationClip Late = Animation.Clip(Hero, "late");
              void Main() {
                  Video.Init();
                  u8 at = 0;
                  bool late = false;
                  bool flipX = false;
                  bool flipY = false;
                  while (true) {
                      Video.WaitVBlank();
                      SpriteFrame frame = late ? Animation.Pose(Late, at) : Animation.Pose(Early, at);
                      Sprite.DrawTransformed(Hero, 40, 48, frame, flipX, flipY);
                      Sprite.DrawTransformed(Foe, 96, 48, frame, flipX, flipY);
                  }
              }
              """,
            directory);
        Assert.Equal(
            new[] { ("Foe", foeFrames), ("Hero", drawings) }.Where(sprite => sprite.Item2 >= 70).Select(sprite => sprite.Item1),
            build.ReportSections.Sprites().Assets.Where(asset => asset.Residency == "paged").Select(asset => asset.Name).Order());
        var run = Target.Run(build);
        var shownFrames = 30;
        run.RunFrames(shownFrames);

        // Frames 236, 255, 256, 299 and 298 of the file, one of the first in between, and a pose of neither.
        foreach (var (late, at) in new[] { (1, 0), (1, 19), (0, 20), (1, 20), (0, 0), (1, 63), (1, 62), (1, 64), (0, 63) })
        {
            for (var flips = 0; flips < 4; flips++)
            {
                var (flipX, flipY) = ((flips & 1) != 0, (flips & 2) != 0);
                run.SetByteAt(run.Variables["at"].Address, at);
                run.SetByteAt(run.Variables["late"].Address, late);
                run.SetByteAt(run.Variables["flipX"].Address, flipX ? 1 : 0);
                run.SetByteAt(run.Variables["flipY"].Address, flipY ? 1 : 0);
                run.RunFrames(shownFrames += 8);

                IEnumerable<KeyValuePair<(int X, int Y), int>> Shown(string[][] frames, int x) =>
                    at < 64 && at + (late * 236) < frames.Length ? ShownPicture(frames[at + (late * 236)], x, 48, 0, flipX, flipY) : [];
                AssertPicture(
                    $"{Target.Id}: late {late}, at {at}, flipX {flipX}, flipY {flipY}",
                    Shown(hero, 40).Concat(Shown(foe, 96)).ToDictionary(),
                    Picture(run));
            }
        }

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();

        static TestAseprite Sprite(string[][] drawings) =>
            drawings.Aggregate(new TestAseprite(16, 16).Layer("only"), (art, rows) => art.Frame(34, TestAseprite.Cel.Of(0, 0, 0, rows)));
    }

    // A byte numbers 256 frames and goes round them, and the number of a drawing the tag does not have is none of theirs.
    [Theory]
    [InlineData(256, "(u8)(at + 254)", new[] { 0 })]
    [InlineData(256, "Animation.Pose(Last, at)", new int[0])]
    [InlineData(300, "(u16)(at + 298)", new int[0])]
    public void A_sprite_of_as_many_frames_as_a_byte_numbers_or_more_shows_its_last_and_nothing_past_it(int frames, string frame, int[] past)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-last-frame").FullName;
        Enumerable.Range(0, frames)
            .Aggregate(new TestAseprite(16, 16).Layer("only"), (art, frame) => art.Frame(100, TestAseprite.Cel.Of(0, 0, 0, LowerLeft(NumberedDrawing(frame % 7)))))
            .Tag("last", frames - 2, frames - 1).Write(directory, "meter.aseprite");
        var run = Target.Run(Target.Build(
            $$"""
              import RetroSharp.Portable2D;
              SpriteAsset Meter = Sprite.Asset("meter.aseprite", 1);
              AnimationClip Last = Animation.Clip(Meter, "last");
              void Main() {
                  Video.Init();
                  u8 at = 1;
                  while (true) { Video.WaitVBlank(); Sprite.Draw(Meter, 40, 48, {{frame}}); }
              }
              """,
            directory));

        run.RunFrames(20);
        AssertPicture($"{Target.Id}: the last", ShownPicture(LowerLeft(NumberedDrawing((frames - 1) % 7)), 40, 48, 0, false, false), Picture(run));
        var shownFrames = 20;
        foreach (var at in new[] { 2, 3, 60, 130, 200 })
        {
            run.SetByteAt(run.Variables["at"].Address, at);
            run.RunFrames(shownFrames += 5);
            AssertPicture($"{Target.Id}: {at} past", past.SelectMany(first => ShownPicture(LowerLeft(NumberedDrawing((first + at - 2) % 7)), 40, 48, 0, false, false)).ToDictionary(), Picture(run));
        }
    }

    // 128 drawings with another look for each: a byte numbers the 256, but not the pose past the last.
    [Fact]
    public void A_variant_of_a_drawing_the_tag_does_not_have_shows_nothing()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-variant-past").FullName;
        var art = new TestAseprite(16, 16).Layer("look", type: 1).Layer("a", type: 1, level: 1).Layer("only", level: 2).Layer("b", 0, type: 1, level: 1).Layer("only", level: 2);
        Enumerable.Range(0, 128)
            .Aggregate(art, (file, frame) => file.Frame(100, TestAseprite.Cel.Of(2, 0, 0, NumberedDrawing(frame % 7)), TestAseprite.Cel.Of(4, 0, 0, NumberedDrawing(7 + (frame % 7)))))
            .Tag("last", 126, 127).Write(directory, "meter.aseprite");
        var run = Target.Run(Target.Build(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Meter = Sprite.Asset("meter.aseprite", 1);
            AnimationClip Last = Animation.Clip(Meter, "last");
            void Main() {
                Video.Init();
                u8 at = 1;
                while (true) { Video.WaitVBlank(); Sprite.Draw(Meter, 40, 48, Sprite.Variant(Meter, "look/b", Animation.Pose(Last, at))); }
            }
            """,
            directory));

        run.RunFrames(20);
        AssertPicture($"{Target.Id}: the last", ShownPicture(NumberedDrawing(7 + (127 % 7)), 40, 48, 0, false, false), Picture(run));
        run.SetByteAt(run.Variables["at"].Address, 2);
        run.RunFrames(25);
        AssertPicture($"{Target.Id}: past the last", [], Picture(run));
    }

    // A sprite paged into video memory loads each frame's tiles as it shows it, and a frame cut from the row its drawing
    // moved to shows its own picture too, in each orientation.
    [Fact]
    public void A_paged_sprite_whose_drawing_moves_down_a_pixel_keeps_its_pictures()
    {
        string[][] drawings = [.. Enumerable.Range(0, 67).Select(NumberedDrawing)];
        string[][] frames = [drawings[0], Lowered(drawings[0]), .. drawings[1..], Lowered(drawings[66])];
        var build = Target.Build(
            $$"""
              import RetroSharp.Portable2D;
              SpriteAsset Hero = Sprite.Asset("hero.aseprite", 1);
              void Main() {
                  Video.Init();
                  u8 f = 0;
                  bool flipX = false;
                  bool flipY = false;
                  while (true) {
                      Video.WaitVBlank();
                      Sprite.DrawTransformed(Hero, 40, 48, f, flipX, flipY);
                  }
              }
              """,
            WriteSprite("hero.aseprite", frames));
        Assert.Equal("paged", Assert.Single(build.ReportSections.Sprites().Assets).Residency);
        var run = Target.Run(build);
        var shownFrames = 10;
        run.RunFrames(shownFrames);

        foreach (var f in new[] { 1, 0, 40, frames.Length - 1, frames.Length - 2 })
        {
            for (var flips = 0; flips < 4; flips++)
            {
                var (flipX, flipY) = ((flips & 1) != 0, (flips & 2) != 0);
                run.SetByteAt(run.Variables["f"].Address, f);
                run.SetByteAt(run.Variables["flipX"].Address, flipX ? 1 : 0);
                run.SetByteAt(run.Variables["flipY"].Address, flipY ? 1 : 0);
                run.RunFrames(shownFrames += 8);

                AssertPicture($"{Target.Id}: frame {f}, flipX {flipX}, flipY {flipY}", ShownPicture(frames[f], 40, 48, 0, flipX, flipY), Picture(run));
            }
        }

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // The public sample of #348: its ghost's two frames, four 8x8 tiles each, take the tiles of one.
    [Fact]
    public void The_bobbing_sprite_sample_stores_its_drawing_once()
    {
        var build = Target.Build(
            File.ReadAllText(TestRepository.File("samples/bobbing-sprite/bobbing.rcs")),
            TestRepository.Path("samples/bobbing-sprite"));

        Assert.Equal(4, Assert.Single(build.ReportSections.Sprites().Assets).Tiles);
    }

    // A slice named box is the sprite's box: its corner stands at the draw's position, its width is the sprite's, and a flip
    // mirrors the drawing around it (#366).
    [Fact]
    public void An_aseprite_sprite_stands_by_the_slice_that_marks_its_box()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-aseprite-box").FullName;
        new TestAseprite(24, 24).Layer("only")
            .Frame(100, TestAseprite.Cel.Of(0, 0, 0, [.. Enumerable.Repeat(new string('1', 24), 24)]))
            .Slice("box", (0, 5, 4, 10, 16))
            .Write(directory, "hero.aseprite");
        var run = Target.Run(
            Target.Build(
                """
                import RetroSharp.Portable2D;
                SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                void Main() {
                    Video.Init();
                    u8 frames = 0;
                    while (true) {
                        Video.WaitVBlank();
                        Sprite.Draw(Hero, 30 + Sprite.Width(Hero), 40, 0, frames >= 60);
                        if (frames < 60) { frames += 1; }
                    }
                }
                """,
                directory));

        run.RunFrames(30);
        Assert.Equal((35, 58, 36, 59), Edges());
        run.RunFrames(120);
        Assert.Equal((31, 54, 36, 59), Edges());

        (int Left, int Right, int Top, int Bottom) Edges()
        {
            var shown = Picture(run).Keys;
            return (shown.Min(at => at.X), shown.Max(at => at.X), shown.Min(at => at.Y), shown.Max(at => at.Y));
        }
    }

    [Fact]
    public void The_named_animations_sample_plays_each_tag_of_its_file()
    {
        var run = Target.Run(Target.Build(
            File.ReadAllText(TestRepository.File($"{NamedAnimationsScenario.Folder}/animations.rcs")),
            TestRepository.Path(NamedAnimationsScenario.Folder)));
        var frames = 20;
        run.RunFrames(frames);

        NamedAnimationsScenario.AssertPlays(
            right =>
            {
                run.Held.Clear();
                if (right) run.Held.Add("right");
                run.RunFrames(++frames);
                return Picture(run);
            },
            walk: ([6, 6, 6, 6], 4),
            rest: ([60, 6], 2));

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void The_character_parts_sample_walks_blinks_and_changes_shield_with_the_shared_file_drawn_whole()
    {
        var build = Target.Build(
            File.ReadAllText(TestRepository.File($"{CharacterPartsScenario.Folder}/character-parts.rcs")),
            TestRepository.Path(CharacterPartsScenario.Folder));
        Assert.Equal("whole", Assert.Single((BuildReportSpriteForm[])build.ReportSections.Single(section => section.Name == "spriteForms").Content).Chosen.Form);
        var run = Target.Run(build);
        var frames = 20;
        run.RunFrames(frames);

        CharacterPartsScenario.AssertPlays(
            buttons =>
            {
                run.Held.Clear();
                run.Held.UnionWith(buttons);
                run.RunFrames(++frames);
                return Picture(run);
            },
            side: 4,
            front: 3);

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // A number past the tag's drawings shows nothing, whatever frame of the file follows them.
    [Fact]
    public void A_pose_is_the_drawing_of_its_tag_at_a_constant_or_a_run_time_number()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-poses").FullName;
        AnimationPosesScenario.WriteArt(directory);
        var run = Target.Run(Target.Build(AnimationPosesScenario.Source, directory));
        run.RunFrames(10);

        var shown = Picture(run);
        AnimationPosesScenario.AssertShown((x, y) => shown.ContainsKey((x, y)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_point_of_the_art_is_where_the_frame_and_the_flips_of_a_draw_put_it(bool ownFile)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-points").FullName;
        SpritePointsScenario.WriteArt(directory, ownFile ? Target.Id : null);
        var run = Target.Run(Target.Build(SpritePointsScenario.Source, directory));
        run.RunFrames(10);

        var shown = Picture(run);
        SpritePointsScenario.AssertShown(ownFile, (x, y) => shown.ContainsKey((x, y)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_animation_over_another_shows_the_parts_of_both_in_both_facings(bool ownFile)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-over").FullName;
        AnimationsOverScenario.WriteArt(directory, ownFile ? Target.Id : null);
        var run = Target.Run(Target.Build(AnimationsOverScenario.Source, directory));
        run.RunFrames(10);

        var shown = Picture(run);
        AnimationsOverScenario.AssertShown((x, y) => shown.TryGetValue((x, y), out var color) ? color : null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_variant_put_on_a_character_is_all_it_shows_of_its_part_in_every_frame(bool ownFile)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-variants").FullName;
        SpriteVariantsScenario.WriteArt(directory, ownFile ? Target.Id : null);
        var run = Target.Run(Target.Build(SpriteVariantsScenario.Source, directory));
        var frames = 10;
        run.RunFrames(frames);

        SpriteVariantsScenario.AssertPlays(() =>
        {
            run.RunFrames(++frames);
            var shown = Picture(run);
            return (x, y) => shown.TryGetValue((x, y), out var color) ? color : null;
        });

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_character_of_68_drawings_shows_each_of_two_swords_with_each_of_two_shields_in_all_of_them()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-wide").FullName;
        WideFramesScenario.WriteCombinations(directory);

        AssertPlaysWide(WideFramesScenario.Combinations, directory, WideFramesScenario.CombinationsShown);
    }

    [Fact]
    public void An_animation_of_the_last_frames_of_a_file_of_300_plays_alone_and_under_another()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-wide").FullName;
        WideFramesScenario.WriteAnimations(directory);

        AssertPlaysWide(WideFramesScenario.Animations, directory, WideFramesScenario.AnimationsShown);
    }

    private void AssertPlaysWide(string source, string directory, int looks)
    {
        var run = Target.Run(Target.Build(source, directory));
        var frames = 10;
        run.RunFrames(frames);

        SpriteVariantsScenario.AssertPlays(() =>
        {
            run.RunFrames(++frames);
            var shown = Picture(run);
            return (x, y) => shown.TryGetValue((x, y), out var color) ? color : null;
        }, looks, frames: 200);

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // Without a variant the report says nothing of them.
    [Fact]
    public void The_report_gives_the_frames_and_the_tiles_that_each_variant_the_program_uses_adds()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-variants").FullName;
        SpriteVariantsScenario.WriteKnight(directory);

        // Game Boy stores the two cells of the frame together, so the head comes again with the sword.
        SpriteVariantsScenario.AssertReported(Target.Build(SpriteVariantsScenario.ReportSource, directory).ReportSections, tiles: Target.Id == "gb" ? 2 : 1);
        Assert.DoesNotContain(
            Target.Build("import RetroSharp.Portable2D; SpriteAsset Knight = Sprite.Asset(\"knight.aseprite\"); void Main() { Video.Init(); Sprite.Draw(Knight, 40, 40, 1); }", directory).ReportSections,
            section => section.Name is "spriteVariants" or "spriteForms");
    }

    [Fact]
    public void The_report_says_that_a_character_with_parts_is_drawn_whole_why_and_what_it_takes()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-forms").FullName;
        // A hat of two colors, eight columns in a box of twelve, two sprites tall but on Game Boy.
        new TestAseprite(12, 16).Layer("hat", type: 1).Layer("red", type: 1, level: 1).Layer("drawing", level: 2).Layer("blue", layerFlags: 0, type: 1, level: 1).Layer("drawing", level: 2)
            .Frame(100, TestAseprite.Cel.Of(2, 0, 0, [.. Enumerable.Repeat("11111112", 16)]), TestAseprite.Cel.Of(4, 0, 0, [.. Enumerable.Repeat("11122222", 16)]))
            .Write(directory, "cap.aseprite");

        var sections = Target.Build(
            """
            import RetroSharp.Portable2D;
            SpriteAsset Cap = Sprite.Asset("cap.aseprite");
            void Main() {
                Video.Init();
                bool on = false;
                while (true) {
                    on = !on;
                    Sprite.Draw(Cap, 40, 40, on ? Sprite.Variant(Cap, "hat/blue", 0) : 0, on);
                    Video.WaitVBlank();
                }
            }
            """, directory).ReportSections;

        var cap = Assert.Single((BuildReportSpriteForm[])sections.Single(section => section.Name == "spriteForms").Content);
        Assert.Equal("Cap", cap.Name);
        Assert.Contains("draws every character whole; in parts is not available there", cap.DecidedBy);
        Assert.Null(cap.Other);
        // A Game Boy sprite takes two tiles. A Master System stores each hat mirrored too, whose columns fall in two sprites.
        Assert.Equal(Target.Id switch
        {
            "gb" => new BuildReportSpriteFormCost("whole", 4, null, 1, 1, 8),
            "nes" => new BuildReportSpriteFormCost("whole", 2, null, 2, 1, 8),
            _ => new BuildReportSpriteFormCost("whole", 6, null, 4, 2, 16),
        }, cap.Chosen);
    }

    protected static string[] Lowered(string[] rows) => [new string('0', rows[0].Length), .. rows[..^1]];

    // The cell of a 16x16 drawing that starts at its row 5: a cut from there takes fewer tiles than one from the top.
    private static string[] LowerLeft(string[] rows) => [.. rows.Select((row, y) => y is < 5 or > 12 ? new string('0', 16) : row[..8] + "00000000")];

    // A 16x16 drawing over 15 rows, for a number below 512, none of whose 8x8 tiles is one of another number's, nor of its own other cells.
    protected static string[] NumberedDrawing(int number) =>
        [.. Enumerable.Range(0, 16).Select(y => new string([.. Enumerable.Range(0, 16).Select(x => (x % 8, y % 8) switch
        {
            _ when y == 15 => '0',
            (0, _) or (_, 0) => '3',
            (var bit, 2) => (number >> (bit - 1) & 1) != 0 ? '1' : '2',
            (var bit and < 3, 6) => (number >> (bit + 6) & 1) != 0 ? '1' : '2',
            (var cell, 4) => cell == 1 + (x / 8) + (y / 8 * 2) ? '1' : '2',
            var (column, row) => (column + (row * 2)) % 3 == 0 ? '1' : '2',
        })]))];

    // Row y of a drawing none of whose tiles repeats or mirrors another.
    private static string MovingRow(int y) =>
        new([.. Enumerable.Range(0, 16).Select(x => x == 0 || y == 0 || (x == 1 + y && y < 14) ? '3' : ((x * 7) + (y * y) + (x * y)) % 5 < 2 ? '1' : '2')]);

    // The lines the NES's overscan crops, where a piece that starts above the screen is hidden whole.
    private int FirstLine => Target.Id == "nes" ? 8 : 0;

    // The pixels a 16-pixel frame shows on the screen, with its logical box, whose first row is `top`, mirrored in place. A
    // column of pieces that starts left of the leftmost sprite the target shows is hidden whole.
    private Dictionary<(int X, int Y), int> ShownPicture(string[] rows, int x, int y, int top, bool flipX, bool flipY)
    {
        (byte R, byte G, byte B)[] palette = [default, (0xFF, 0xFF, 0xFF), (0x75, 0x75, 0x75), (0, 0, 0)];
        var shown = new Dictionary<(int X, int Y), int>();
        // The NES shows no sprite on its first line, so a frame with a row of pieces there shows a line lower (#2364).
        var lowered = Target.Id == "nes" && (y - (flipY ? 0 : top)) is 0 or -8 ? 1 : 0;
        for (var row = 0; row < 16; row++)
        {
            for (var column = 0; column < 16; column++)
            {
                if (rows[row][column] == '0')
                {
                    continue;
                }

                var left = flipX ? 15 - column : column;
                var at = (X: x + left, Y: y + lowered + (flipY ? 15 - row : row - top));
                if (x + (left / 8 * 8) >= Target.LeftmostSpriteX && at.X >= 0 && at.X < Target.ScreenWidth && at.Y >= FirstLine && at.Y < Target.ScreenHeight)
                {
                    var (r, g, b) = palette[rows[row][column] - '0'];
                    shown[at] = Target.ExpectedSpriteColor(r, g, b);
                }
            }
        }

        return shown;
    }

    // The pixels the sprites of the last published table show on the screen.
    private protected Dictionary<(int X, int Y), int> Picture(ProgramRun run)
    {
        var shown = new Dictionary<(int X, int Y), int>();
        foreach (var cell in run.ShownSprites)
        {
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var at = (X: cell.X + x, Y: cell.Y + y);
                    if (at.X >= 0 && at.X < Target.ScreenWidth && at.Y >= FirstLine && at.Y < Target.ScreenHeight && run.SpritePixelColor(cell, x, y) is >= 0 and var color)
                    {
                        Assert.True(shown.TryAdd(at, color), $"{Target.Id}: two sprites show pixel {at}.");
                    }
                }
            }
        }

        return shown;
    }

    private static void AssertPicture(string context, Dictionary<(int X, int Y), int> expected, Dictionary<(int X, int Y), int> actual)
    {
        var wrong = expected.Keys.Union(actual.Keys)
            .Where(at => expected.GetValueOrDefault(at, -1) != actual.GetValueOrDefault(at, -1))
            .Order()
            .ToArray();
        Assert.True(wrong.Length == 0, $"{context}: {wrong.Length} of {expected.Count} pixels differ, first {string.Join(" ", wrong.Take(4).Select(at => $"{at}: {expected.GetValueOrDefault(at, -1)} vs {actual.GetValueOrDefault(at, -1)}"))}");
    }

    // A frame whose 8x8 cells all differ: cell c has its column c % 8 and its row (c / 8 + frame) % 8 set.
    protected static string[] NumberedCells(int width, int height, int frame) =>
        [.. Enumerable.Range(0, height)
            .Select(y => new string([.. Enumerable.Range(0, width)
                .Select(x =>
                {
                    var cell = ((y / 8) * (width / 8)) + (x / 8);
                    return x % 8 == cell % 8 || y % 8 == ((cell / 8) + frame) % 8 ? '1' : '0';
                })]))];

    // Two 32x16 frames: frame 0 is an 8x16 column at x 8, frame 1 a 24x8 row at the top whose lower
    // half is blank, so it needs fewer pieces than the 16x16 logical box would.
    protected static string WriteShot()
    {
        var column = new string('0', 8) + new string('1', 8) + new string('0', 16);
        var row = new string('1', 24) + new string('0', 8);
        return WriteSprite(
            "shot.aseprite",
            (8, 0, 16, 16),
            [.. Enumerable.Repeat(column, 16)],
            [.. Enumerable.Repeat(row, 8), .. Enumerable.Repeat(new string('0', 32), 8)]);
    }

    // A new directory holding one sprite, each row of its frames a string of colors from '0', which is clear.
    protected static string WriteSprite(string fileName, params string[][] frames) => WriteSprite(fileName, box: null, frames);

    protected static string WriteSprite(string fileName, (int X, int Y, int Width, int Height)? box, params string[][] frames)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sdk-sprite-lowering", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestSprite.Write(Path.Combine(directory, fileName), Tones, frames, box);
        return directory;
    }

    protected static void AddSprite(string directory, string fileName, params string[][] frames) =>
        TestSprite.Write(Path.Combine(directory, fileName), Tones, frames);

    private static readonly (byte R, byte G, byte B, byte A)[] Tones = [(0, 0, 0, 0), (0xFF, 0xFF, 0xFF, 0xFF), (0x75, 0x75, 0x75, 0xFF), (0, 0, 0, 0xFF)];
}
