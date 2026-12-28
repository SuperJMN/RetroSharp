namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Screen.Play, the same on every target (#2395): a managed game plays Effect.FadeOut, Effect.FadeIn and Effect.Flash
/// from Update, an if and a helper, and the screen shows each at its start, middle and end; a scene activated while
/// the screen is black stays black until the fade in, which, like the flash, gives the game's colors back exactly.
/// Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class ScreenEffectTests
{
    internal abstract ITargetUnderTest Target { get; }

    [Fact]
    public void Fades_and_a_flash_show_their_start_middle_and_end_and_give_the_game_its_colors_back()
    {
        // Room B has a tileset and a backdrop of its own, so that its colors differ from room A's.
        var fixture = RoomBWithItsOwnBackdrop();
        var reference = ColorsWithoutEffects(fixture);

        var run = Target.Run(Source, fixture);
        var frame = 0;
        void To(int update)
        {
            while (run.Byte("game.updates") < update && frame < 900)
            {
                run.RunFrames(++frame);
            }

            Assert.True(run.Byte("game.updates") >= update, $"the game reached update {run.Byte("game.updates")} of {update} by frame {frame}");
        }

        bool Playing() => run.Byte("game.playing") != 0;
        bool All(int color) => run.ShownColors.All(shown => shown == color);

        To(19);
        var colors = run.ShownColors;
        Assert.Equal(reference.RoomA, colors);
        Assert.NotEqual(reference.RoomA, reference.RoomB);
        Assert.False(All(run.Black) || All(run.White), "the game's colors are all black or all white, so the test cannot see a fade");

        // FadeOut over 16 frames, played in Update's if at update 20.
        To(21);
        Assert.Equal(colors, run.ShownColors);
        Assert.True(Playing());
        To(28);
        Assert.NotEqual(colors, run.ShownColors);
        Assert.False(All(run.Black), "the fade out reached black by its middle");
        Assert.True(Playing());
        To(38);
        Assert.True(All(run.Black), "the fade out ended short of black");
        Assert.False(Playing());

        // Room B, activated at update 50, shows black on every frame until the fade in.
        while (run.Byte("game.updates") < 60 && frame < 900)
        {
            run.RunFrames(++frame);
            Assert.True(!run.DisplayOn || All(run.Black), $"frame {frame} shows colors while the screen is faded out");
        }

        Assert.True(run.Byte("game.roomB") != 0, "room B never became active, so the test no longer activates a scene in the dark");

        // FadeIn over 16 frames, played by a helper at update 60.
        To(61);
        Assert.True(All(run.Black));
        To(68);
        Assert.False(All(run.Black) || run.ShownColors.SequenceEqual(reference.RoomB), "the fade in shows no step between black and the game's colors");
        To(78);
        Assert.Equal(reference.RoomB, run.ShownColors);
        Assert.False(Playing());

        // Flash for 8 frames, played straight in Update at update 90.
        To(91);
        Assert.True(All(run.White), "the flash shows no white");
        Assert.True(Playing());
        To(100);
        Assert.Equal(reference.RoomB, run.ShownColors);
        Assert.False(Playing());

        // FadeOut at update 110, then room A activated and FadeIn played in the same Update, 130: the effect waits for
        // the activation, so the first update after it still plays and shows the start of the fade, and the fade
        // ends on room A's colors, not room B's.
        To(129);
        Assert.True(All(run.Black));
        To(131);
        Assert.True(Playing(), "the fade in ended while room A was still being activated");
        Assert.NotEqual(reference.RoomA, run.ShownColors);
        To(142);
        Assert.True(Playing(), "the fade in lost frames while room A was being activated");
        To(152);
        Assert.Equal(reference.RoomA, run.ShownColors);
        Assert.False(Playing());

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // Room B, activated at update 50 while the screen shows the game's colors, shows its own colors on the first frame
    // that shows its map: the screen effect's colors of a scene come after its activation, never the scene's before.
    [Fact]
    public void A_scene_activated_while_the_screen_shows_its_colors_shows_its_own_from_its_first_frame()
    {
        var fixture = RoomBWithItsOwnBackdrop();
        var reference = ColorsWithoutEffects(fixture);
        var source = Source.Replace("if (updates == 20) { Screen.Play(Effect.FadeOut, 16); }", "", StringComparison.Ordinal);
        Assert.NotEqual(Source, source);

        var run = Target.Run(source, fixture);
        var frame = 0;
        while (run.Byte("game.updates") < 50 && frame < 900)
        {
            run.RunFrames(++frame);
        }

        var roomA = run.BackgroundCells;
        Assert.Equal(reference.RoomA, run.ShownColors);
        var shownB = 0;
        while (run.Byte("game.updates") < 59 && frame < 900)
        {
            run.RunFrames(++frame);
            if (!run.DisplayOn || run.BackgroundCells.SequenceEqual(roomA))
            {
                continue;
            }

            shownB++;
            Assert.Equal(reference.RoomB, run.ShownColors);
        }

        Assert.True(run.Byte("game.roomB") != 0, "room B never became active");
        Assert.True(shownB > 0, "no frame showed room B's map");
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // A camera that stopped following shows the scene before the game's next frame wait, which the screen effect's
    // colors of the new scene must not wait for: room B stays black from the first frame that shows it.
    [Fact]
    public void A_scene_activated_in_the_dark_under_a_stopped_camera_stays_black()
    {
        var run = Target.Run(StoppedCameraSource, RoomBWithItsOwnBackdrop());
        var frame = 0;
        while (run.Byte("game.updates") < 40 && frame < 900)
        {
            run.RunFrames(++frame);
        }

        Assert.True(run.ShownColors.All(shown => shown == run.Black), "the fade out ended short of black");
        while (run.Byte("game.updates") < 60 && frame < 900)
        {
            run.RunFrames(++frame);
            Assert.True(!run.DisplayOn || run.ShownColors.All(shown => shown == run.Black), $"frame {frame} shows colors while the screen is faded out");
        }

        Assert.True(run.Byte("game.roomB") != 0, "room B never became active, so the test no longer activates a scene in the dark");
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_flash_of_0_frames_shows_one_white_frame_and_a_sprite_effect_brought_at_run_time_ends_the_effect()
    {
        var run = Target.Run(EdgeSource, ManagedGameFixture.DirectoryPath("transitions"));
        var frame = 0;
        var whiteFrames = 0;
        void To(int update)
        {
            while (run.Byte("game.updates") < update && frame < 900)
            {
                run.RunFrames(++frame);
                whiteFrames += run.DisplayOn && run.ShownColors.All(shown => shown == run.White) ? 1 : 0;
            }

            Assert.True(run.Byte("game.updates") >= update, $"the game reached update {run.Byte("game.updates")} of {update} by frame {frame}");
        }

        To(19);
        var colors = run.ShownColors;
        Assert.Equal(0, whiteFrames);

        // Flash over 0 frames, played at update 20, counts as 1.
        To(30);
        Assert.Equal(1, whiteFrames);
        Assert.Equal(colors, run.ShownColors);

        // FadeOut over 16 frames at update 30, then Effect.Blink, which no screen plays, from a byte at update 38.
        To(37);
        Assert.NotEqual(colors, run.ShownColors);
        To(40);
        Assert.Equal(colors, run.ShownColors);
        Assert.Equal(0, run.Byte("game.playing"));
    }

    // A fade played by a parameter's default advances (#2962): the default runs at the call that leaves its argument out,
    // and Game.Run steps the effect it plays though only the default plays one.
    [Fact]
    public void A_fade_played_by_a_parameters_default_advances_to_black()
    {
        var run = Target.Run(DefaultSource, ManagedGameFixture.DirectoryPath("transitions"));
        var frame = 0;
        void To(int update)
        {
            while (run.Byte("game.updates") < update && frame < 900)
            {
                run.RunFrames(++frame);
            }

            Assert.True(run.Byte("game.updates") >= update, $"the game reached update {run.Byte("game.updates")} of {update} by frame {frame}");
        }

        bool All(int color) => run.ShownColors.All(shown => shown == color);

        To(19);
        var colors = run.ShownColors;
        Assert.False(All(run.Black), "the game's colors are all black, so the test cannot see a fade");
        Assert.Equal(0, run.Byte("game.playing"));

        // Step() at update 20 leaves its argument to Fade(), which plays FadeOut over 16 frames.
        To(28);
        Assert.NotEqual(colors, run.ShownColors);
        Assert.False(All(run.Black), "the fade out reached black by its middle");
        Assert.NotEqual(0, run.Byte("game.playing"));
        To(38);
        Assert.True(All(run.Black), "the fade out ended short of black");
        Assert.Equal(0, run.Byte("game.playing"));

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // A game that activates no scene shows the colors it boots with, and a flash gives them back: the screen effect
    // takes them at boot as it takes a scene's at its activation (#4954).
    [Fact]
    public void A_flash_in_a_game_without_a_scene_gives_the_game_its_colors_back()
    {
        var run = Target.Run(SceneLessSource, ManagedGameFixture.DirectoryPath("transitions"));
        var frame = 0;
        void To(int update)
        {
            while (run.Byte("game.updates") < update && frame < 900)
            {
                run.RunFrames(++frame);
            }

            Assert.True(run.Byte("game.updates") >= update, $"the game reached update {run.Byte("game.updates")} of {update} by frame {frame}");
        }

        To(19);
        var colors = run.ShownColors;
        Assert.False(colors.All(shown => shown == run.White), "the game's colors are all white, so the test cannot see a flash");

        // Flash for 8 frames, played at update 20.
        To(21);
        Assert.True(run.ShownColors.All(shown => shown == run.White), "the flash shows no white");
        To(30);
        Assert.Equal(colors, run.ShownColors);

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Theory]
    [InlineData("Blink")]
    [InlineData("Glow")]
    public void A_sprite_effect_on_the_screen_fails_naming_the_effects_the_screen_plays(string effect)
    {
        var source = Source.Replace("Screen.Play(Effect.Flash, 8)", $"Screen.Play(Effect.{effect}, 8)", StringComparison.Ordinal);

        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source, ManagedGameFixture.DirectoryPath("transitions")), DiagnosticCodes.PluginSourceError);

        Assert.Contains($"Screen.Play cannot play Effect.{effect}: it is a sprite effect, and the screen plays FadeOut, FadeIn and Flash. Write Screen.Play(Effect.Flash, frames) for the whole screen, or draw one sprite with effect: Effect.{effect}.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_program_with_its_own_loop_cannot_play_a_screen_effect()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Screen.Play(Effect.FadeOut, 16);
                while (true) { Video.WaitVBlank(); }
            }
            """;

        var error = DiagnosticAssert.Throws(() => Target.Compile(source), DiagnosticCodes.PluginSourceError, source, "Screen.Play(Effect.FadeOut, 16)");

        Assert.Contains("Screen.Play requires managed Game.Run", error.Message, StringComparison.Ordinal);
    }

    // The transitions fixture with room B drawn from a tileset of other colors and over a black backdrop.
    internal static string RoomBWithItsOwnBackdrop()
    {
        var directory = Path.Combine(Path.GetTempPath(), "screen-effect-" + Guid.NewGuid().ToString("N"));
        var source = ManagedGameFixture.DirectoryPath("transitions");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(directory, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var room = Path.Combine(directory, "assets", "room-b.tmx");
        File.WriteAllText(room, File.ReadAllText(room)
            .Replace("tiles.tsx", "tiles-b.tsx", StringComparison.Ordinal)
            .Replace("<map ", "<map backgroundcolor=\"#000000\" ", StringComparison.Ordinal));
        return directory;
    }

    // The colors each room shows in the same game without a Screen.Play: what a fade in or a flash must give back.
    private (IReadOnlyList<int> RoomA, IReadOnlyList<int> RoomB) ColorsWithoutEffects(string fixture)
    {
        var source = Source
            .Replace("Screen.Play(Effect.FadeOut, 16);", "", StringComparison.Ordinal)
            .Replace("Screen.Play(Effect.FadeIn, 16);", "", StringComparison.Ordinal)
            .Replace("Screen.Play(Effect.Flash, 8);", "", StringComparison.Ordinal)
            .Replace("Screen.IsPlaying()", "false", StringComparison.Ordinal);
        var run = Target.Run(source, fixture);
        var frame = 0;
        IReadOnlyList<int> At(int update)
        {
            while (run.Byte("game.updates") < update && frame < 900)
            {
                run.RunFrames(++frame);
            }

            Assert.True(run.Byte("game.updates") >= update, "the game without effects never reached update " + update);
            return run.ShownColors;
        }

        var roomA = At(19);
        return (roomA, At(100));
    }

    // The edges of Screen.Play: frames 0, and an effect that comes from a byte at run time and is a sprite effect.
    private const string EdgeSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        SceneAsset RoomA = Scene.Load("assets/room-a.tmx");

        struct EdgeGame : IGame
        {
            u8 updates;
            u8 sprite;
            bool playing;

            void Start() { Scene.Activate(RoomA); sprite = 1; }

            void Update()
            {
                updates += 1;
                if (updates == 20) { Screen.Play(Effect.Flash, 0); }
                if (updates == 30) { Screen.Play(Effect.FadeOut, 16); }
                if (updates == 38) { Screen.Play((Effect)sprite, 16); }
                playing = Screen.IsPlaying();
            }

            void Draw() { Sprite.DrawWorld(Hero, 72, 64, 0); }
        }

        void Main()
        {
            EdgeGame game;
            Game.Run(ref game);
        }
        """;

    // A game whose camera follows its player until update 10, fades out at 20 and activates room B at 50.
    private const string StoppedCameraSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        SceneAsset RoomA = Scene.Load("assets/room-a.tmx");
        SceneAsset RoomB = Scene.Load("assets/room-b.tmx");

        struct Player : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct StoppedCameraGame : IGame
        {
            Player player;
            u8 updates;
            bool roomB;

            void Start()
            {
                player.x = 72;
                player.y = 64;
                Scene.Activate(RoomA);
                Camera.Follow(player);
            }

            void Update()
            {
                updates += 1;
                if (updates == 10) { Camera.StopFollow(); }
                if (updates == 20) { Screen.Play(Effect.FadeOut, 16); }
                if (updates == 50) { Scene.Activate(RoomB); }
                roomB = Scene.IsActive(RoomB);
            }

            void Draw() { Sprite.DrawWorld(Hero, player.x, player.y, 0); }
        }

        void Main()
        {
            StoppedCameraGame game;
            Game.Run(ref game);
        }
        """;

    // A game that activates no scene, draws a sprite and plays a flash at update 20.
    private const string SceneLessSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        struct SceneLessGame : IGame
        {
            u8 updates;

            void Start() { }

            void Update()
            {
                updates += 1;
                if (updates == 20) { Screen.Play(Effect.Flash, 8); }
            }

            void Draw() { Sprite.Draw(Hero, 72, 64, 0); }
        }

        void Main()
        {
            SceneLessGame game;
            Game.Run(ref game);
        }
        """;

    // A game whose only Screen.Play is in the default value of Step's parameter, which Update leaves out once.
    private const string DefaultSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        SceneAsset RoomA = Scene.Load("assets/room-a.tmx");

        inline u8 Fade() { Screen.Play(Effect.FadeOut, 16); return 1; }
        void Step(u8 n = Fade()) { }

        struct DefaultGame : IGame
        {
            u8 updates;
            bool playing;

            void Start() { Scene.Activate(RoomA); }

            void Update()
            {
                updates += 1;
                if (updates == 20) { Step(); }
                playing = Screen.IsPlaying();
            }

            void Draw() { Sprite.DrawWorld(Hero, 72, 64, 0); }
        }

        void Main()
        {
            DefaultGame game;
            Game.Run(ref game);
        }
        """;

    // The transitions fixture's rooms, a game that counts its updates and plays each effect once, and the flash's
    // update guarded the other way round, so that the play itself stands straight in Update.
    internal const string Source = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        SceneAsset RoomA = Scene.Load("assets/room-a.tmx");
        SceneAsset RoomB = Scene.Load("assets/room-b.tmx");

        struct FadingGame : IGame
        {
            u8 updates;
            bool playing;
            bool roomB;

            void FadeIn() { Screen.Play(Effect.FadeIn, 16); }

            void Start() { Scene.Activate(RoomA); }

            void Update()
            {
                updates += 1;
                if (updates == 20) { Screen.Play(Effect.FadeOut, 16); }
                if (updates == 50) { Scene.Activate(RoomB); }
                if (updates == 60) { FadeIn(); }
                if (updates == 110) { Screen.Play(Effect.FadeOut, 16); }
                if (updates == 130) { Scene.Activate(RoomA); Screen.Play(Effect.FadeIn, 16); }
                playing = Screen.IsPlaying();
                roomB = Scene.IsActive(RoomB);
                if (updates != 90) { return; }
                Screen.Play(Effect.Flash, 8);
                playing = Screen.IsPlaying();
            }

            void Draw() { Sprite.DrawWorld(Hero, 72, 64, 0); }
        }

        void Main()
        {
            FadingGame game;
            Game.Run(ref game);
        }
        """;
}
