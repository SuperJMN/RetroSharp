namespace RetroSharp.FrameBudget.Tests;

/// <summary>
/// A program over <c>samples/shared/emberwick</c>'s world with a font of capitals, digits and signs, for the cost tests
/// of the run-time prints: a spot starts at 160, 120 and goes right one pixel a step, which the camera follows where
/// <c>follows</c> says so, scrolling the map; the HUD's row holds HP 10 from the start. The step's own statements follow
/// the spot's move, with <c>spot.x</c> 161 on the first step and <c>n</c>, a byte, the steps taken.
/// </summary>
internal static class EmberwickWalkProgram
{
    internal static readonly string[] World =
    [
        "samples/shared/emberwick/assets/maps/world.tmj",
        "samples/shared/emberwick/assets/tilesets/world.tsj",
        "samples/shared/emberwick/assets/tilesets/world.png",
        "samples/shared/emberwick/assets/fonts/font.png",
    ];

    internal static readonly InputScript Idle = InputScript.Parse(
        """{ "warmupSteps": 20, "measuredSteps": 30, "hold": [] }""",
        "idle script");

    internal static string Source(string update, bool follows = true) =>
        $$"""
        import RetroSharp.Portable2D;

        SceneAsset World = Scene.Load("assets/maps/world.tmj");
        FontAsset Ui = Font.Asset("assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        enum TileKind { None, Chest, Bush, Heart, Gem, Key, Lock }

        struct Spot : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct WalkGame : IGame
        {
            Spot spot;
            u8 n;

            void Start()
            {
                spot.x = 160;
                spot.y = 120;
                {{(follows ? "Camera.Follow(spot);" : "")}}
                Hud.Print(Ui, 1, 0, "HP 10");
            }

            void Update()
            {
                spot.x += 1;
                n += 1;
                {{update}}
            }

            void Draw()
            {
            }
        }

        void Main()
        {
            WalkGame game;
            Game.Run(ref game);
        }
        """;
}
