namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The follow keeps the camera inside the active scene, so over scenes no taller than the playfield it never moves the
/// camera vertically and no row streams, while a call that places the camera's Y moves it over the same scenes (#3654).
/// </summary>
public sealed class FollowCameraAxesTests
{
    // Over the remembered worlds, 64 columns by 8 rows.
    [Theory]
    [InlineData(true, ScrollAxes.Horizontal)]
    [InlineData(false, ScrollAxes.Horizontal | ScrollAxes.Vertical)]
    public void The_camera_moves_vertically_over_short_scenes_only_where_a_call_places_its_y(bool follows, ScrollAxes moving)
    {
        // Without the follow, the game places the camera on its target each frame, before it changes scene.
        var source = SetTilePrograms.RememberedGame(follows)
            .Replace("if (frames == 13)", follows ? "if (frames == 13)" : "Camera.SetPosition(target.X(), target.Y()); if (frames == 13)", StringComparison.Ordinal);

        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, SetTilePrograms.RememberedWorldDirectory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);

        Assert.Equal(moving, GameBoyLibraryStaticSetup.Of(program).StaticSetup.Camera.MovingAxes);
    }

    // The follow over a scene as tall as the screen, 18 rows, the program's one: it keeps the camera's Y still, but the
    // follow's vertical range counts the playfield above a HUD, not the screen, so it moves the camera vertically once a
    // HUD row takes the screen's last rows; and a scene that repeats vertically has no top or bottom to keep it within.
    [Theory]
    [InlineData("", "", ScrollAxes.Horizontal)]
    [InlineData("Hud.Print(Ui, 1, 0, \"0\");", "", ScrollAxes.Horizontal | ScrollAxes.Vertical)]
    [InlineData("", "Scene.RepeatVertically();", ScrollAxes.Horizontal | ScrollAxes.Vertical)]
    // A declaration in the arm a constant condition does not take is none, for the follow as for the scene (#3904).
    [InlineData("", "const bool Loops = false; if (Loops) { Scene.RepeatVertically(); }", ScrollAxes.Horizontal)]
    public void The_follow_moves_the_camera_vertically_over_a_scene_taller_than_the_playfield_or_one_that_repeats(string hud, string repeat, ScrollAxes moving)
    {
        var directory = CollectiblePrograms.Worlds("collectibles", 16, 32, 9, ("level.tmj", Enumerable.Repeat(1, 32 * 9).ToArray(), null));
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, y) => x == y ? ((byte)0, (byte)0, (byte)0) : null);
        var source = $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "0");
            SceneAsset Level = Scene.Load("level.tmj");

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct FollowGame : IGame
            {
                Target target;

                void Start()
                {
                    Camera.Follow(target);
                    {{hud}}
                }

                void Draw() { }

                void Update() { target.x += 1; target.y += 1; }
            }

            void Main()
            {
                {{repeat}}
                FollowGame game;
                Game.Run(ref game);
            }
            """;

        // The program builds, so its camera is one a game can have.
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);

        Assert.Equal(moving, GameBoyLibraryStaticSetup.Of(program).StaticSetup.Camera.MovingAxes);
    }
}
