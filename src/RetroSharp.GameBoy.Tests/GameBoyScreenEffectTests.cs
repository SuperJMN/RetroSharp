namespace RetroSharp.GameBoy.Tests;

using Xunit;

/// <summary>Screen.Play on the Game Boy: the cases every target shares come from <see cref="ScreenEffectTests"/>.</summary>
public sealed class GameBoyScreenEffectTests : ScreenEffectTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // A loop of the game's own whose work after Scene.AdvanceActivation takes frames, so that its first frame wait comes
    // late, shows room B's colors on every frame that shows room B's map: the commit holds the LCD off until a frame wait
    // has written the colors the screen's source took after it (#4954). The Glow keeps the palettes in source.
    [Fact]
    public void A_loop_of_the_games_own_that_waits_late_after_an_activation_shows_the_scenes_colors_from_its_first_frame()
    {
        var run = Target.Run(LateLoopSource, RoomBWithItsOwnBackdrop());
        var frame = 0;
        void To(int phase)
        {
            while (run.Byte("game.phase") < phase && frame < 900)
            {
                run.RunFrames(++frame);
            }

            Assert.True(run.Byte("game.phase") >= phase, $"the game reached phase {run.Byte("game.phase")} of {phase} by frame {frame}");
        }

        To(1);
        var roomA = run.BackgroundCells;
        var roomAColors = run.ShownColors[0];
        var shownB = new List<int>();
        while (run.Byte("game.phase") < 3 && frame < 900)
        {
            run.RunFrames(++frame);
            if (run.DisplayOn && !run.BackgroundCells.SequenceEqual(roomA))
            {
                shownB.Add(run.ShownColors[0]);
            }
        }

        To(3);
        var roomBColors = run.ShownColors[0];
        Assert.NotEqual(roomAColors, roomBColors);
        Assert.NotEmpty(shownB);
        Assert.All(shownB, colors => Assert.Equal(roomBColors, colors));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    private const string LateLoopSource = """
        import RetroSharp.Portable2D;

        SpriteAsset Hero = Sprite.Asset("assets/hero.png", 16, 16);
        SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);

        SceneAsset RoomA = Scene.Load("assets/room-a.tmx");
        SceneAsset RoomB = Scene.Load("assets/room-b.tmx");

        struct LateLoop
        {
            u8 phase;
            u16 spins;
        }

        void Main()
        {
            Video.Init();
            LateLoop game;
            Scene.BeginActivate(RoomA);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            for (u8 frame in 0..20) { Sprite.Draw(Hero, 72, 64, 0, effect: Effect.Glow); Video.WaitVBlank(); }
            game.phase = 1;
            Scene.BeginActivate(RoomB);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            while (game.spins < 3000) { game.spins += 1; }
            game.phase = 2;
            for (u8 frame in 0..20) { Sprite.Draw(Hero, 72, 64, 0, effect: Effect.Glow); Video.WaitVBlank(); }
            game.phase = 3;
            while (true) { Video.WaitVBlank(); }
        }
        """;
}
