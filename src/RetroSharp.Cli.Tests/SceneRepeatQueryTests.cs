namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using Xunit;

/// <summary>
/// Scene.AabbTiles and Scene.AabbHitTop answer the authored scene, at world pixels, while the screen of a scene that
/// repeats (Scene.RepeatHorizontally, Scene.RepeatVertically) shows it again past its edges: a player who walks past
/// them finds no floor where the screen shows one. The build warns at each such query the author writes, on every
/// target, naming the camera query that finds what the screen shows (#4054); a query a library makes for the author is
/// the library's to answer.
/// </summary>
public sealed class SceneRepeatQueryTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-scene-repeat-query-");

    public void Dispose() => workspace.Delete(recursive: true);

    // A player who walks right without end over the scene, landing on its floor with the scene queries, and stopped by
    // a wall the author's function asks for twice, warned once at the function's query. Kinematics' SceneTiles, which
    // asks Scene.AabbTiles in its own source, the camera queries, and the same program over a scene that shows once, or
    // whose declaration stands in an arm that never runs, do not warn.
    [Theory]
    [InlineData("Scene.RepeatHorizontally();", "horizontally", "width")]
    [InlineData("Scene.RepeatVertically();", "vertically", "height")]
    [InlineData("Scene.RepeatHorizontally(); Scene.RepeatVertically();", "horizontally and vertically", "width or height")]
    [InlineData("if (false) { Scene.RepeatHorizontally(); }", null, null)]
    [InlineData("", null, null)]
    public void A_scene_query_the_author_writes_over_a_repeating_scene_warns_on_every_target(string repeat, string? repeats, string? edge)
    {
        var project = WriteProject($$"""
            bool Wall(i16 x, i16 y) { return Scene.AabbTiles(x, y, 8, 8, CollisionFlag.Solid); }
            void Main()
            {
                Video.Init();
                {{Floor}}
                {{repeat}}
                i16 x = 0;
                i16 y = 0;
                SceneTiles tiles;
                while (true)
                {
                    Video.WaitVBlank();
                    x += 1;
                    if (!Scene.AabbTiles(x, y + 1, 8, 8, CollisionFlag.Solid)) { y += 1; }
                    i16 top = Scene.AabbHitTop(x, y, 8, 8, CollisionFlag.Solid);
                    if (top >= 0) { y = top - 8; }
                    if (Wall(x + 8, y) || Wall(x - 1, y)) { x -= 1; }
                    if (tiles.Hits(x, y, 8, 8, CollisionFlag.Solid)) { y -= 1; }
                    if (Camera.AabbOverlaps(64, y, 8, 8, CollisionFlag.Solid)) { y -= 1; }
                    y = Camera.AabbHitTop(64, y, 8, 8, CollisionFlag.Solid);
                    Camera.SetPosition(x - 64, y - 64);
                    Camera.Apply();
                }
            }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        string Words(string query, string camera) =>
            $"warning: {query} answers the authored scene, which this program repeats {repeats}, so past its {edge} it finds nothing "
            + $"where the screen shows the scene again. Ask {camera}, which takes the box's screen X and finds what the screen shows.";
        Assert.Equal(
            repeats is not null
                ? Lines(
                    $"{Source}:4:34: {Words("Scene.AabbTiles", "Camera.AabbOverlaps")}",
                    $"{Source}:17:14: {Words("Scene.AabbTiles", "Camera.AabbOverlaps")}",
                    $"{Source}:18:19: {Words("Scene.AabbHitTop", "Camera.AabbHitTop")}")
                : "",
            stderr);
        Assert.Equal((0, Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok")), (exitCode, stdout));
    }

    // Scene.Strip composes a scene that repeats vertically, so a scene query over it warns as over Scene.RepeatVertically.
    [Fact]
    public void A_scene_query_over_a_strip_warns_that_the_strip_repeats_vertically()
    {
        var project = WriteProject($$"""
            void Main()
            {
                Video.Init();
                Scene.Strip("{{TestRepository.File("samples/world-strip/assets/backgrounds/corridor.png")}}", border: 16, fill: 8);
                i16 y = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    if (!Scene.AabbTiles(24, y, 8, 8, CollisionFlag.Solid)) { y -= 1; }
                    Camera.SetPosition(0, y);
                    Camera.Apply();
                }
            }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(
            Lines($"{Source}:12:14: warning: Scene.AabbTiles answers the authored scene, which this program repeats vertically, so past its height it finds "
                + "nothing where the screen shows the scene again. Ask Camera.AabbOverlaps, which takes the box's screen X and finds what the screen shows."),
            stderr);
        Assert.Equal((0, Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok")), (exitCode, stdout));
    }

    // A scene of 32 columns, as wide as the widest screen, and 4 rows, whose last is a solid floor, written in one line.
    private static readonly string Floor =
        string.Concat(Enumerable.Range(0, 32).Select(column => $"Scene.Column({column}, 1, 2, 3, 4); Scene.Flags({column}, 0, 0, 0, 1); "))
        + "Scene.Map(32, 0, 4);";

    private string Source => Path.Combine(workspace.FullName, "main.rcs");

    private string WriteProject(string program)
    {
        File.WriteAllText(Source, $"import RetroSharp.Portable2D;\nimport RetroSharp.Kinematics;\n\n{program}\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        File.WriteAllText(project, $$"""
            { "targets": ["gb", "nes", "sms", "gg"], "libraries": ["RetroSharp.Portable2D", "RetroSharp.Kinematics"],
              "libraryPaths": [{{JsonSerializer.Serialize(TestRepository.Directory("sdk/RetroSharp.Kinematics"))}}], "sources": ["main.rcs"] }
            """);
        return project;
    }

    private static (int ExitCode, string Stdout, string Stderr) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = CliRunner.Run(args, stdout, stderr);
        DiagnosticLocationGuard.AssertLocated(stderr.ToString());
        return (exitCode, stdout.ToString(), DiagnosticLocationGuard.WithoutCodes(stderr.ToString()));
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(line => line + Environment.NewLine));
}
