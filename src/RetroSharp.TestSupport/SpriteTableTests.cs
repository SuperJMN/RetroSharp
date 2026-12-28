namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// What the sprite tables a program publishes show, on every target (#1999): ActorSlots on a line with
/// more sprites than the hardware draws (#1373), the pieces of a draw that lie off the screen, a counted
/// loop inside a frame loop, and samples/actor-slots-behaviors. Each target project derives a sealed class
/// that names its <see cref="ITargetUnderTest"/> and its line limit; the tables come from
/// <see cref="ProgramRun.PublishedSprites"/>, one per frame on the Master System and one per OAM DMA on the others, and every run must reset never and write
/// video memory only where the hardware allows.
/// </summary>
public abstract class SpriteTableTests
{
    // The scout walks 304 px at 2 px a frame: there and back takes about 304 frames.
    private const int BehaviorsFrames = 700;

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The sprites the hardware draws on one line.</summary>
    protected abstract int LineLimit { get; }

    [Theory]
    [MemberData(nameof(SpriteLineRotationScenario.Pools), MemberType = typeof(SpriteLineRotationScenario))]
    public void Every_actor_shows_on_an_overloaded_line_within_one_turn(int actors)
    {
        var run = Target.Run(SpriteLineRotationScenario.Source(actors), SpriteLineRotationScenario.AssetDirectory());

        run.RunFrames(30 + actors);

        SpriteLineRotationScenario.AssertEveryActorShows(Target.Name, actors, LineLimit, [.. run.PublishedSprites.TakeLast(actors)]);
        AssertSafe(run);
    }

    [Fact]
    public void A_piece_off_the_screen_is_hidden_and_never_wraps_to_the_opposite_edge()
    {
        var run = Target.Run(SpriteClippingScenario.Source, SpriteClippingScenario.AssetDirectory());

        run.RunFrames(10);

        SpriteClippingScenario.AssertShowsOnlyThePiecesOnTheScreen(Target.Name, Target.ScreenWidth, Target.ScreenHeight, run.ShownSprites);
        AssertSafe(run);
    }

    [Fact]
    public void A_piece_starting_in_the_hud_rows_is_hidden()
    {
        var playfieldHeight = PlayfieldHeight(hudRows: 2);
        var run = Target.Run(SpriteClippingScenario.HudSource, SpriteClippingScenario.HudAssetDirectory());

        run.RunFrames(10);

        SpriteClippingScenario.AssertHidesPiecesStartingInTheHud(Target.Name, playfieldHeight, run.ShownSprites);
        AssertSafe(run);
    }

    [Fact]
    public void Ship_entering_ship_and_diving_enemy_do_not_draw_in_the_hud_rows()
    {
        var directory = TestRepository.Path("benchmarks/ship");
        var source = File.ReadAllText(Path.Combine(directory, "src", "rules.rcs"))
            + "\n"
            + File.ReadAllText(Path.Combine(directory, "src", "main.rcs"));
        var playfieldHeight = PlayfieldHeight(hudRows: 2);
        // On Master System and Game Gear under a scrolling camera, the two-row HUD reserves the first 16 sprite slots.
        var hudSlots = Target.Id is "sms" or "gg" ? 16 : 0;
        var run = Target.Run(source, directory);

        bool sawEnteringPlayerInHud = false;
        bool sawDivingEnemyInHud = false;
        bool sawActorInPlayfield = false;

        bool prevPlayerDrawn = false;
        int prevPlayerY = 0;
        bool prevEnemyAlive = false;
        int prevEnemyY = 0;

        for (var frame = 1; frame <= 450; frame++)
        {
            run.RunFrames(frame);
            if (run.PublishedSprites.Count == 0)
            {
                continue;
            }

            var actorPieces = run.ShownSprites
                .Where(cell => cell.Slot >= hudSlots)
                .GroupBy(cell => cell.Slot)
                .Select(slot => (Slot: slot.Key, X: slot.First().X, TopY: slot.Min(cell => cell.Y)))
                .ToArray();

            if (actorPieces.Any(piece => piece.TopY < playfieldHeight))
            {
                sawActorInPlayfield = true;
            }

            var inHud = actorPieces.Where(piece => piece.TopY >= playfieldHeight).ToArray();
            Assert.True(
                inHud.Length == 0,
                $"{Target.Name} ship frame {frame}: actor piece(s) started in the HUD rows (playfieldHeight={playfieldHeight}): "
                + $"{string.Join(" ", inHud)} (prevPlayerDrawn={prevPlayerDrawn} prevPlayerY={prevPlayerY} prevEnemyAlive={prevEnemyAlive} prevEnemyY={prevEnemyY}).");

            if (prevPlayerDrawn && prevPlayerY >= playfieldHeight)
            {
                sawEnteringPlayerInHud = true;
            }

            if (prevEnemyAlive && prevEnemyY >= playfieldHeight)
            {
                sawDivingEnemyInHud = true;
            }

            var playerAlive = run.Byte("game.playerAlive") != 0;
            var invincible = run.Byte("game.invincible") != 0;
            var gameFrame = run.Byte("game.frame");
            var playerBlast = run.Byte("game.blasts.slots[0].active") != 0;
            prevPlayerDrawn = playerAlive && (!invincible || (gameFrame & 4) != 0);
            prevPlayerY = run.Signed("game.playerY");
            prevEnemyAlive = run.Byte("game.enemyAlive") != 0;
            prevEnemyY = run.Signed("game.enemyY");

            // Deploy the next ship once the player's blast ends, on a visible blink frame so its entry is drawn.
            run.Held.Clear();
            if (!playerAlive && !playerBlast && (gameFrame & 4) != 0)
            {
                run.Held.Add("a");
            }

            if (sawEnteringPlayerInHud && sawDivingEnemyInHud && sawActorInPlayfield)
            {
                break;
            }
        }

        Assert.True(sawEnteringPlayerInHud, $"{Target.Name} ship never drew an entering player ship at or below playfieldHeight={playfieldHeight}: the test no longer exercises it.");
        Assert.True(sawDivingEnemyInHud, $"{Target.Name} ship never drew a diving enemy at or below playfieldHeight={playfieldHeight}: the test no longer exercises it.");
        Assert.True(sawActorInPlayfield, $"{Target.Name} ship never showed an actor inside the playfield: the test no longer exercises it.");
        AssertSafe(run);
    }

    private int PlayfieldHeight(int hudRows) => Target.ScreenHeight - ((hudRows + (Target.Id == "nes" ? 1 : 0)) * 8);

    // A program that draws nothing uploads no video image on the Master System, so it shows what boot leaves.
    [Fact]
    public void A_program_without_a_scene_shows_the_same_light_backdrop()
    {
        var withSprites = Target.Run(SpriteClippingScenario.Source, SpriteClippingScenario.AssetDirectory());
        var drawingNothing = Target.Run("import RetroSharp.Portable2D; void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }");

        withSprites.RunFrames(10);
        drawingNothing.RunFrames(10);

        Assert.True(withSprites.BackdropIsLight, $"{Target.Name} shows a dark backdrop behind sprites when the program declares no scene (#2346).");
        Assert.True(drawingNothing.BackdropIsLight, $"{Target.Name} shows a dark backdrop when the program declares no scene and draws nothing (#2346).");
    }

    // The backdrop is the map's backgroundcolor on every target (#2360); a map without one is covered above.
    [Theory]
    [InlineData("#000000", false)]
    [InlineData("#ffffff", true)]
    public void A_scene_shows_the_backgroundcolor_of_its_map_as_the_backdrop(string backgroundColor, bool light) =>
        AssertSceneBackdrop(backgroundColor, light, activated: false);

    /// <summary>
    /// A program that loads a scene, or that activates one over a scene of the opposite color, shows the backdrop
    /// of the map's backgroundcolor.
    /// </summary>
    protected void AssertSceneBackdrop(string backgroundColor, bool light, bool activated)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.TestSupport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            WriteEmptyRoom(directory, "room.tmj", backgroundColor);
            WriteEmptyRoom(directory, "other.tmj", light ? "#000000" : "#ffffff");
            var source = activated
                ? "import RetroSharp.Portable2D; SceneAsset Other = Scene.Load(\"other.tmj\"); SceneAsset Room = Scene.Load(\"room.tmj\"); void Main() { Scene.BeginActivate(Other); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } Scene.BeginActivate(Room); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } while (true) { Video.WaitVBlank(); } }"
                : "import RetroSharp.Portable2D; void Main() { Scene.Load(\"room.tmj\"); Video.Init(); while (true) { Video.WaitVBlank(); } }";
            var run = Target.Run(source, directory);

            run.RunFrames(10);

            Assert.Equal(light, run.BackdropIsLight);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    protected static void WriteEmptyRoom(string directory, string fileName, string backgroundColor)
    {
        var tiles = TestRepository.Path("samples/shared/managed-world/tiles.png");
        File.WriteAllText(
            Path.Combine(directory, fileName),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 20, "height": 18, "tilewidth": 8, "tileheight": 8,
                "backgroundcolor": "{{backgroundColor}}",
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2,
                                "image": "{{tiles}}", "imagewidth": 16, "imageheight": 8 } ],
                "layers": [ { "type": "tilelayer", "name": "scene", "width": 20, "height": 18, "data": [{{string.Join(',', Enumerable.Repeat(0, 360))}}] } ]
              }
              """);
    }

    [Fact]
    public void A_counted_loop_inside_a_frame_loop_shows_every_pass()
    {
        var run = Target.Run(FrameLoopBandScenario.Source, FrameLoopBandScenario.AssetDirectory());

        run.RunFrames(21);
        var first = run.ShownSprites;
        run.RunFrames(22);
        var second = run.ShownSprites;

        FrameLoopBandScenario.AssertEveryPassShows(Target.Name, first, second);
        AssertSafe(run);
    }

    [Fact]
    public void Hounds_chase_the_scout_sentries_pace_and_drops_fall()
    {
        var directory = TestRepository.Path("samples/actor-slots-behaviors");
        var run = Target.Run(File.ReadAllText(Path.Combine(directory, "src", "main.rcs")), directory, EnemyMotionProgram.Registry());
        WorldPoint At(string actor) => new(run.Signed($"{actor}.x"), run.Signed($"{actor}.y"));
        var observation = new ActorSlotsBehaviorsObservation(
            scout: () => At("game.scout"),
            hound: slot => At($"game.hounds.slots[{slot}].motion"),
            sentry: slot => At($"game.sentries.slots[{slot}].motion"),
            drop: slot => At($"game.drops.slots[{slot}].motion"),
            dropActive: slot => run.Byte($"game.drops.slots[{slot}].live") != 0,
            shots: () => run.Byte("game.shots"),
            screenWidth: Target.ScreenWidth,
            screenHeight: Target.ScreenHeight);

        run.RunFrames(30);
        observation.Start();
        for (var frame = 0; frame < BehaviorsFrames; frame++)
        {
            run.RunFrames(31 + frame);
            observation.Observe(frame, run.ShownSprites);
        }

        observation.AssertSeen();
        AssertSafe(run);
    }

    [Fact]
    public void Hardware_board_library_shows_its_tiles_and_moves_the_sprite_with_the_pad_without_plugins()
    {
        var source = File.ReadAllText(TestRepository.File("samples/hardware-board/src/main.rcs"));
        var libraries = SdkLibraryRegistry.FromDirectories([TestRepository.Directory("samples/hardware-board/lib")]);
        var rom = Target.CompileWithoutSdkPlugins(source, libraries, ["Tiny.Board"]);
        var run = Target.Run(new TargetBuild(rom, [], null, 0));

        run.RunFrames(12);

        Assert.True(run.DisplayOn);
        var (entry, color) = Target.Id switch
        {
            "gb" => (0, 216),
            "nes" => (1, 33),
            "sms" => (1, 12),
            "gg" => (1, 240),
            _ => throw new NotSupportedException(Target.Id),
        };
        Assert.Equal(color, run.ShownColors[entry]);
        Assert.Equal([1, 2], run.BackgroundCells.Skip(10 * 32 + 10).Take(2));
        Assert.Equal([2, 1], run.BackgroundCells.Skip(11 * 32 + 10).Take(2));
        Assert.Contains(run.ShownSprites, cell => cell.X == 32 && cell.Y == 40 && run.SpritePixelColor(cell, 4, 4) >= 0);
        run.Held.Add("right");
        run.RunFrames(18);
        Assert.Contains(run.ShownSprites, cell => cell.X == 48 && cell.Y == 40);
        run.Held.Clear();
        run.RunFrames(24);
        Assert.Contains(run.ShownSprites, cell => cell.X == 32 && cell.Y == 40);
        AssertSafe(run);
    }

    [Fact]
    public void Sprite_entry_set_from_source_without_portable2d_draws_updates_and_hides_sprites_safely()
    {
        // Pure source library over sprite_entry_set and vblank_wait, with no Portable2D import or plugin (#4823).
        var library = new SdkLibraryRegistry(
        [
            new SdkLibrary(
                "Test.HardwareSprites",
                _ => """
                    [intrinsic("sprite_entry_set")]
                    extern void hw_sprite_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);

                    [intrinsic("vblank_wait")]
                    extern void hw_wait();

                    [target("gb")] u8 OriginX() { return 8; }
                    [target("nes")] u8 OriginX() { return 0; }
                    [target("sms")] u8 OriginX() { return 0; }
                    [target("gg")] u8 OriginX() { return 48; }

                    [target("gb")] u8 OriginY() { return 16; }
                    [target("nes")] u8 OriginY() { return 255; }
                    [target("sms")] u8 OriginY() { return 255; }
                    [target("gg")] u8 OriginY() { return 23; }

                    [target("gb")] u8 HiddenY() { return 0; }
                    [target("nes")] u8 HiddenY() { return 240; }
                    [target("sms")] u8 HiddenY() { return 224; }
                    [target("gg")] u8 HiddenY() { return 224; }

                    [target("gb")] u8 FlipXAttr() { return 32; }
                    [target("nes")] u8 FlipXAttr() { return 64; }
                    [target("sms")] u8 FlipXAttr() { return 0; }
                    [target("gg")] u8 FlipXAttr() { return 0; }

                    [target("gb")] u8 OutOfRangeIndex() { return 40; }
                    [target("nes")] u8 OutOfRangeIndex() { return 64; }
                    [target("sms")] u8 OutOfRangeIndex() { return 64; }
                    [target("gg")] u8 OutOfRangeIndex() { return 64; }

                    static class HwSprites
                    {
                        static u8 attrCalls = 0;

                        static u8 NextFlipXAttr()
                        {
                            attrCalls = (u8)(attrCalls + 1);
                            return FlipXAttr();
                        }

                        static u8 AttrCalls()
                        {
                            return attrCalls;
                        }

                        static void Place(u8 index, u8 screenX, u8 screenY, u8 tile, u8 attrs)
                        {
                            hw_sprite_set(index, (u8)(OriginX() + screenX), (u8)(OriginY() + screenY), tile, attrs);
                        }

                        static void Hide(u8 index)
                        {
                            hw_sprite_set(index, 0, HiddenY(), 0, 0);
                        }
                    }
                    """),
        ]);

        const string source = """
            import Test.HardwareSprites;

            void Main()
            {
                u8 baseX = 24;
                u8 baseY = 32;
                // Sparse slot 2 with runtime expressions and side-effecting attrs passed directly to the intrinsic.
                hw_sprite_set(2, (u8)(OriginX() + baseX), (u8)(OriginY() + baseY), 2, HwSprites.NextFlipXAttr());
                // Out-of-range index must be dropped without corrupting slot 0 or drawing a ghost sprite.
                hw_sprite_set(OutOfRangeIndex(), 99, 99, 2, 0);
                u8 frame = 0;
                while (true)
                {
                    hw_wait();
                    frame = (u8)(frame + 1);
                    if (frame == 10)
                    {
                        // Move slot 2 and place slot 0 at X offset driven by AttrCalls (proving attrs was evaluated).
                        HwSprites.Place(2, (u8)(baseX + 16), (u8)(baseY + 8), 2, 0);
                        HwSprites.Place(0, (u8)(8 + (HwSprites.AttrCalls() * 8)), 16, 2, 0);
                        // Re-verify out-of-range indices cannot overwrite slot 0 (64 wraps 64*4 mod 256 on GB/NES and hits $C140 on SMS).
                        hw_sprite_set(OutOfRangeIndex(), 99, 99, 2, 0);
                        hw_sprite_set(64, 99, 99, 2, 0);
                    }
                    if (frame == 20)
                    {
                        HwSprites.Hide(2);
                    }
                }
            }
            """;

        var rom = Target.CompileWithoutSdkPlugins(source, library, ["Test.HardwareSprites"]);
        var run = Target.Run(new TargetBuild(rom, [], null, 0));

        // Phase 1 (before frame 10): only slot 2 is shown at (24, 32), with FlipX where hardware supports it.
        run.RunFrames(10);
        var phase1 = run.ShownSprites;
        Assert.NotEmpty(phase1);
        Assert.All(phase1, cell => Assert.Equal(2, cell.Slot));
        Assert.Contains(phase1, cell => cell.X == 24 && cell.Y == 32 && run.SpritePixelColor(cell, 4, 4) >= 0);
        if (Target.MirrorsSpritesInTable)
        {
            Assert.All(phase1, cell => Assert.True(cell.FlipX, $"{Target.Name}: expected FlipX attribute to be written to hardware OAM."));
        }

        // Phase 2 (frames 10..19): slot 2 moved to (40, 40) without FlipX, slot 0 shown at (16, 16) (proving attrCalls == 1 and OOB index dropped).
        run.RunFrames(20);
        var phase2 = run.ShownSprites;
        var slot0 = phase2.Where(cell => cell.Slot == 0).ToArray();
        var slot2 = phase2.Where(cell => cell.Slot == 2).ToArray();
        Assert.NotEmpty(slot0);
        Assert.NotEmpty(slot2);
        Assert.Equal(phase2.Count, slot0.Length + slot2.Length);
        Assert.Contains(slot0, cell => cell.X == 16 && cell.Y == 16 && run.SpritePixelColor(cell, 4, 4) >= 0);
        Assert.Contains(slot2, cell => cell.X == 40 && cell.Y == 40 && !cell.FlipX);

        // Phase 3 (frame 20+): slot 2 hidden, slot 0 persists across vblank_wait without being auto-hidden.
        run.RunFrames(30);
        var phase3 = run.ShownSprites;
        Assert.NotEmpty(phase3);
        Assert.All(phase3, cell => Assert.Equal(0, cell.Slot));
        Assert.Contains(phase3, cell => cell.X == 16 && cell.Y == 16);
        AssertSafe(run);
    }

    [Fact]
    public void Sprite_entry_set_coexists_with_portable2d_sprite_draw()
    {
        const string source = """
            import RetroSharp.Portable2D;

            [intrinsic("sprite_entry_set")]
            extern void hw_sprite_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);

            [target("gb")] u8 OriginX() { return 8; }
            [target("nes")] u8 OriginX() { return 0; }
            [target("sms")] u8 OriginX() { return 0; }
            [target("gg")] u8 OriginX() { return 48; }

            [target("gb")] u8 OriginY() { return 16; }
            [target("nes")] u8 OriginY() { return 255; }
            [target("sms")] u8 OriginY() { return 255; }
            [target("gg")] u8 OriginY() { return 23; }

            [target("gb")] u8 RawTile() { return 2; }
            [target("nes")] u8 RawTile() { return 2; }
            [target("sms")] u8 RawTile() { return 0; }
            [target("gg")] u8 RawTile() { return 0; }

            SpriteAsset Box = Sprite.Asset("box.png", 16, 16);

            void Main()
            {
                Video.Init();
                // Write a persistent raw hardware entry at high slot 30 once before the loop.
                hw_sprite_set(30, (u8)(OriginX() + 72), (u8)(OriginY() + 48), RawTile(), 0);
                u8 frame = 0;
                while (true)
                {
                    if (frame < 12)
                    {
                        Sprite.Draw(Box, 24, 24, 0);
                    }
                    Video.WaitVBlank();
                    frame = (u8)(frame + 1);
                }
            }
            """;

        var run = Target.Run(source, SpriteClippingScenario.AssetDirectory());

        // While Sprite.Draw runs, both the logical sprite (low slot) and raw slot 30 are shown.
        run.RunFrames(10);
        var withLogical = run.ShownSprites;
        Assert.Contains(withLogical, cell => cell.Slot < 30 && cell.X == 24 && cell.Y == 24);
        Assert.Contains(withLogical, cell => cell.Slot == 30 && cell.X == 72 && cell.Y == 48);

        // Once Sprite.Draw stops running, Portable2D hides the logical sprite while raw slot 30 persists.
        run.RunFrames(22);
        var rawOnly = run.ShownSprites;
        Assert.NotEmpty(rawOnly);
        Assert.All(rawOnly, cell => Assert.Equal(30, cell.Slot));
        Assert.Contains(rawOnly, cell => cell.X == 72 && cell.Y == 48);
        AssertSafe(run);
    }

    [Fact]
    public void Sprite_entry_set_is_cleared_by_scene_activation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.TestSupport", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            WriteEmptyRoom(directory, "one.tmj", "#ffffff");
            WriteEmptyRoom(directory, "two.tmj", "#ffffff");
            const string source = """
                import RetroSharp.Portable2D;

                [intrinsic("sprite_entry_set")]
                extern void hw_sprite_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs);

                [target("gb")] u8 OriginX() { return 8; }
                [target("nes")] u8 OriginX() { return 0; }
                [target("sms")] u8 OriginX() { return 0; }
                [target("gg")] u8 OriginX() { return 48; }

                [target("gb")] u8 OriginY() { return 16; }
                [target("nes")] u8 OriginY() { return 255; }
                [target("sms")] u8 OriginY() { return 255; }
                [target("gg")] u8 OriginY() { return 23; }

                [target("gb")] u8 RawTile() { return 1; }
                [target("nes")] u8 RawTile() { return 2; }
                [target("sms")] u8 RawTile() { return 2; }
                [target("gg")] u8 RawTile() { return 2; }

                SceneAsset One = Scene.Load("one.tmj");
                SceneAsset Two = Scene.Load("two.tmj");

                void Main()
                {
                    Video.Init();
                    u8 ready = 0;
                    u8 done = 0;
                    Scene.BeginActivate(One);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    hw_sprite_set(30, (u8)(OriginX() + 48), (u8)(OriginY() + 48), RawTile(), 0);
                    Video.WaitVBlank();
                    ready = 1;
                    Video.WaitVBlank();
                    Scene.BeginActivate(Two);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    Video.WaitVBlank();
                    done = 1;
                    while (true)
                    {
                        Video.WaitVBlank();
                    }
                }
                """;

            var run = Target.Run(source, directory);

            // Before activating Two, raw slot 30 is visible on scene One.
            run.RunUntil("ready", 1);
            var before = run.ShownSprites;
            Assert.NotEmpty(before);
            Assert.All(before, cell => Assert.Equal(30, cell.Slot));

            // After activating Two, raw slot 30 is cleared on every target so nothing ghosts across scenes.
            run.RunUntil("done", 1);
            Assert.Empty(run.ShownSprites);
            AssertSafe(run);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertSafe(ProgramRun run)
    {
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }
}
