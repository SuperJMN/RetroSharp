namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

// The Master System draws sprites from a signed X and hides the pieces left of the screen, so an
// ActorSlots pool draws an actor that starts left of the camera by what of it reaches the screen. A
// position left of the world's start is placed on the page before it, not wrapped to the right.
// The Game Gear draws in the same way into the VDP image, whose 48 pixels left of its LCD window
// show a sprite's columns that cross into the window.
public sealed class MasterSystemActorLeftEdgeTests
{
    private const string ArtDirectory = "samples/shared/platformer-assets/sprites";
    private const string Art = "crawler.nes.png";
    private const int Size = 16;
    private const int Y = 40;

    // The sweeps move an actor one pixel left every LoopsPerX loops, from SweepStartX to SweepEndX.
    private const int SweepStartX = 8;
    private const int SweepEndX = -24;
    private const int LoopsPerX = 4;
    private const int BootFrames = 10;

    // The loops a program waits for its camera to reach its position before it sweeps.
    private const int CameraSettleLoops = 90;
    private const int SweepFrames = BootFrames + 10 + ((SweepStartX - SweepEndX + 2) * LoopsPerX);

    // The other actor of a pool of more than one, well inside the screen on both machines.
    private const int OtherX = 100;

    // An ActorSlots actor that draws its crawler at its screen position, facing left or not, while
    // any of it can reach the screen.
    private static readonly string Walker = $$"""
        struct Walker : IActor
        {
            i16 x;
            bool left;
            pure bool IsActive() => true;
            pure i16 X() => x;
            pure i16 Y() => {{Y}};
            void Draw(i16 screenX, i16 screenY)
            {
                if (screenX >= -{{Size}} && screenX <= Viewport.Width && screenY >= -{{Size}} && screenY <= Viewport.Height)
                {
                    Sprite.DrawTransformed(Crawler, screenX, screenY, 0, left, false, 0);
                }
            }
        }
        """;

    /// <summary>
    /// An actor placed at an X, unflipped or facing left, shows exactly the pieces of its art that
    /// start on the screen: at -4 and -6 its right part, with nothing at the right edge; at 100 all
    /// of it; at 250 its left column only.
    /// </summary>
    [Theory]
    [InlineData(-4, false)]
    [InlineData(-4, true)]
    [InlineData(-6, false)]
    [InlineData(100, true)]
    [InlineData(250, false)]
    public void An_actor_shows_the_part_of_it_on_the_screen(int x, bool facingLeft)
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Crawler = Sprite.Asset("{{Art}}", {{Size}}, {{Size}});

            {{Walker}}

            void Main()
            {
                Video.Init();
                ActorSlots<Walker, 1> enemies;
                enemies.slots[0].x = {{x}};
                enemies.slots[0].left = {{(facingLeft ? "true" : "false")}};
                while (true)
                {
                    Video.WaitVBlank();
                    enemies.Draw(0, 0);
                }
            }
            """,
            gameGear: false);
        var machine = MasterSystemManagedGame.NewMachine(compiled);
        for (var frame = 0; frame < 20; frame++)
        {
            MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
        }

        var expected = SpriteArt.Load(TestRepository.Path($"{ArtDirectory}/{Art}"), Size, Size).Pieces(0, facingLeft, x, Y);
        Assert.NotEmpty(expected);
        Assert.Equal(Flatten(expected), Flatten(ShownPieces(machine)));
    }

    /// <summary>
    /// An actor under a camera scrolled into the world's second page, its left edge at world X 256
    /// on the Master System and 260 on the Game Gear: the actor walks from the camera's page to the
    /// one before it, and shows by its X from the camera's left edge, which on the Game Gear is its
    /// LCD window's left edge.
    /// </summary>
    [Theory]
    [InlineData(false, 256)]
    [InlineData(true, 260)]
    public void An_actor_under_a_scrolled_camera_shows_from_the_cameras_left_edge(bool gameGear, int cameraX)
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Crawler = Sprite.Asset("{{Art}}", {{Size}}, {{Size}});

            {{Walker}}

            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2, 3, 4);
                Scene.Map(64, 10, 4);
                Camera.Init(64, 10, 4);
                ActorSlots<Walker, 1> enemies;
                enemies.slots[0].x = {{cameraX + SweepStartX}};
                u8 settle = {{CameraSettleLoops}};
                u8 hold = 0;
                while (true)
                {
                    Camera.SetPosition({{cameraX}}, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    enemies.Draw({{cameraX}}, 0);
                    if (settle != 0)
                    {
                        settle -= 1;
                    }
                    else if (enemies.slots[0].x > {{cameraX + SweepEndX}})
                    {
                        hold += 1;
                        if (hold == {{LoopsPerX}}) { hold = 0; enemies.slots[0].x -= 1; }
                    }
                }
            }
            """,
            gameGear);
        var art = SpriteArt.Load(TestRepository.Path($"{ArtDirectory}/{Art}"), Size, Size);
        Sweep(compiled, gameGear, art, x => [(x, false)], xVariable: "enemies.slots[0].x", cameraX: cameraX);
    }

    /// <summary>
    /// The runner-lift shape that showed #1178 on the Game Gear: an ActorSlots pool whose actor
    /// draws itself with Sprite.DrawTransformed at a signed screen X, facing left, while it walks
    /// off the LCD window's left edge. At X -4 and -12, where the crawler vanished whole, and at every
    /// X down to -15 the window shows the columns of it still inside.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_actor_slot_drawn_transformed_shows_its_columns_left_in_the_window(bool gameGear)
    {
        var compiled = Compile(
            $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Crawler = Sprite.Asset("{{Art}}", {{Size}}, {{Size}});

            struct Walker : IActor
            {
                i16 x;
                pure bool IsActive() => true;
                pure i16 X() => x;
                pure i16 Y() => {{Y}};
                void Draw(i16 screenX, i16 screenY)
                {
                    if (screenX >= -{{Size}} && screenX <= Viewport.Width && screenY >= -{{Size}} && screenY <= Viewport.Height)
                    {
                        Sprite.DrawTransformed(Crawler, screenX, screenY, 0, true, false, 0);
                    }
                }
            }

            struct Demo : IGame
            {
                ActorSlots<Walker, 2> enemies;
                u8 hold;
                void Start() { enemies.slots[0].x = {{SweepStartX}}; enemies.slots[1].x = {{OtherX}}; }
                void Update()
                {
                    if (enemies.slots[0].x > {{SweepEndX}})
                    {
                        hold += 1;
                        if (hold == {{LoopsPerX}}) { hold = 0; enemies.slots[0].x -= 1; }
                    }
                }
                void Draw() { enemies.Draw(0, 0); }
            }

            void Main()
            {
                Demo game;
                Game.Run(ref game);
            }
            """,
            gameGear);
        var art = SpriteArt.Load(TestRepository.Path($"{ArtDirectory}/{Art}"), Size, Size);
        Sweep(compiled, gameGear, art, x => [(x, true), (OtherX, true)], xVariable: "game.enemies.slots[0].x");
    }

    // Plays a sweep and checks, at each frame where the swept X has held for the last three loops,
    // that the sprites inside the screen (the LCD window on the Game Gear) are the frame 0 pieces of
    // the actors, at their screen X and facing, the swept X gives. It requires the X to have been
    // checked from 4 down to -20.
    private static MasterSystemTestMachine Sweep(
        MasterSystemCompileResult compiled,
        bool gameGear,
        SpriteArt art,
        Func<int, (int X, bool FacingLeft)[]> actors,
        string xVariable = "x",
        int cameraX = 0)
    {
        var address = Variables(compiled)[xVariable];
        var machine = MasterSystemManagedGame.NewMachine(compiled, gameGear);
        var (windowX, windowY) = gameGear ? (MasterSystemGameGearCameraTests.WindowX, MasterSystemGameGearCameraTests.WindowY) : (0, 0);
        var (width, height) = gameGear ? (MasterSystemGameGearCameraTests.WindowWidth, MasterSystemGameGearCameraTests.WindowHeight) : (256, ScreenHeight);
        bool Inside(SpritePiece piece) =>
            piece.X + 8 > windowX && piece.X < windowX + width && piece.Y + 8 > windowY && piece.Y < windowY + height;

        var history = new List<int>();
        var checkedXs = new HashSet<int>();
        var settle = cameraX == 0 ? 0 : CameraSettleLoops;
        for (var frame = 0; frame < SweepFrames + settle; frame++)
        {
            MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
            if (frame < BootFrames + settle)
            {
                continue;
            }

            history.Add(SignedWord(machine, address) - cameraX);
            if (history.Count < 3 || history[^3..].Distinct().Count() != 1)
            {
                continue;
            }

            var x = history[^1];
            Assert.True(
                MasterSystemCameraTests.AppliedCamera(machine, compiled) == (cameraX, 0),
                $"frame {frame}: the camera is at {MasterSystemCameraTests.AppliedCamera(machine, compiled)}, not ({cameraX}, 0): the sweep no longer runs under it");
            var wanted = actors(x)
                .SelectMany(actor => art.Pieces(0, actor.FacingLeft, actor.X + windowX, Y + windowY))
                .Where(Inside)
                .OrderBy(piece => piece.Y)
                .ThenBy(piece => piece.X);
            Assert.True(
                Flatten(wanted).SequenceEqual(Flatten(ShownPieces(machine).Where(Inside))),
                $"frame {frame}, X {x}: expected pieces at {Positions(wanted)}, shown at {Positions(ShownPieces(machine).Where(Inside))}");
            checkedXs.Add(x);
        }

        Assert.True(
            Enumerable.Range(-20, 25).All(checkedXs.Contains),
            $"the sweep no longer holds every X from 4 to -20; checked {string.Join(", ", checkedXs.Order())}");
        return machine;
    }

    private static string Positions(IEnumerable<SpritePiece> pieces) =>
        string.Join(" ", pieces.Select(piece => $"({piece.X},{piece.Y})"));

    private static MasterSystemCompileResult Compile(string source, bool gameGear) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            TestRepository.Path(ArtDirectory),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
}
