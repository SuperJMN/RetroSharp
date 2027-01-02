namespace RetroSharp.GameBoy.Tests;

using System.Text.Json.Nodes;
using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The game analyzer reads each declared scene's animated tiles from the host's reading of its map (#4945): each
/// animation's frames' durations in 60 Hz ticks, in the order of the plan the Game Boy's import builds for the same
/// program, the tiles the program only draws with Scene.SetTile included.
/// </summary>
public sealed class SceneAnimationReadingTests
{
    private const string Library = "RetroSharp.Test.BankData";

    // Tile 5, which the maps place, animates through tiles 5, 4 and 2.
    private static readonly object Placed =
        new { id = 5, animation = new[] { new { tileid = 5, duration = 100 }, new { tileid = 4, duration = 100 }, new { tileid = 2, duration = 200 } } };

    // Tile 1, named "glow", which no map places, animates through tiles 1 and 6.
    private static readonly object Glow = new
    {
        id = 1,
        properties = new[] { new { name = "name", type = "string", value = "glow" } },
        animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 6, duration = 500 } },
    };

    // Tile 3 animates through tiles 3 and 0.
    private static readonly object Blink =
        new { id = 3, animation = new[] { new { tileid = 3, duration = 50 }, new { tileid = 0, duration = 1000 } } };

    [Fact]
    public void Each_declared_scene_reads_the_animations_the_import_builds_for_it()
    {
        var directory = CollectiblePrograms.Worlds(
            "tile-pieces",
            8,
            20,
            18,
            ("one.tmj", Stripes(20, 18, 3, 4, 6), [Placed]),
            ("two.tmj", Stripes(20, 18, 4, 6), [Placed, Blink]));
        const string declarations = """
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");
            """;
        const string body = """
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { }
            Scene.BeginActivate(Two);
            while (!Scene.AdvanceActivation()) { }
            """;

        var (read, imported) = ReadAndImport(Program(declarations, body), directory);

        Assert.Equal([[6, 6, 12]], imported["One"]);
        Assert.Equal([[3, 60], [6, 6, 12]], imported["Two"]);
        Assert.Equal(imported, read);
    }

    // A scene the program loads with the statement Scene.Load("...") is a resource of the analyzer's view as a declared
    // one is, named by its call (#4946).
    [Fact]
    public void The_scene_a_statement_loads_reads_the_animations_the_import_builds_for_it()
    {
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 20, 18, ("one.tmj", Stripes(20, 18, 3, 4, 6), [Placed]));

        var (read, imported) = ReadAndImport(Program("", """Scene.Load("one.tmj");"""), directory);

        Assert.Equal([[6, 6, 12]], imported["Scene.Load(\"one.tmj\")"]);
        Assert.Equal(imported, read);
    }

    // The import animates a tile only Scene.SetTile draws as it animates a placed one (#3332), and orders it among them
    // by its tile, so the reading has it too, first here.
    [Fact]
    public void A_scene_reads_the_animated_tile_only_SetTile_draws()
    {
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 20, 18, ("one.tmj", Stripes(20, 18, 3, 4, 6), [Placed, Glow]));
        const string declarations = """SceneAsset One = Scene.Load("one.tmj");""";

        var (read, imported) = ReadAndImport(Program(declarations, """Scene.SetTile(0, 0, "glow");"""), directory);

        Assert.Equal([[15, 30], [6, 6, 12]], imported["One"]);
        Assert.Equal(imported, read);
    }

    // The Game Boy draws a layer at another speed with the scene, so the tiles the scene hides of it never show: the import
    // spends no animation on them, and the reading has none.
    [Fact]
    public void A_scene_reads_no_animation_of_a_tile_it_hides_of_a_layer_drawn_with_it()
    {
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 20, 18, ("one.tmj", Stripes(20, 18, 3, 6), [Placed, Blink]));
        var map = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "one.tmj")))!;
        var behind = map["layers"]![0]!.DeepClone();
        behind["name"] = "behind";
        behind["parallaxx"] = 0.5;
        behind["data"] = new JsonArray([.. Stripes(20, 18, 4).Select(gid => JsonValue.Create(gid))]);
        map["layers"]!.AsArray().Insert(0, behind);
        File.WriteAllText(Path.Combine(directory, "layers.tmj"), map.ToJsonString());

        var (read, imported) = ReadAndImport(Program("""SceneAsset One = Scene.Load("layers.tmj");""", ""), directory);

        Assert.Equal([[6, 6, 12]], imported["One"]);
        Assert.Equal(imported, read);
    }

    // A tile only Scene.SetTile draws can take a scene past the animations a map can have: the analyses read the map again
    // with it, and the reading reports the limit at the scene's declaration, as any reading of the map does (#2584).
    [Fact]
    public void A_scene_whose_SetTile_tile_passes_the_animation_limit_is_reported_at_its_declaration()
    {
        var tiles = Enumerable.Range(1, 33)
            .Select(tile => (object)new
            {
                id = tile,
                properties = new[] { new { name = "name", type = "string", value = $"t{tile}" } },
                animation = new[] { new { tileid = tile, duration = 100 }, new { tileid = 0, duration = 100 } },
            })
            .ToArray();
        var directory = CollectiblePrograms.Worlds(PatternTiles(40), 8, 20, 18, ("one.tmj", Stripes(20, 18, [.. Enumerable.Range(2, 32)]), tiles));
        const string declarations = """SceneAsset One = Scene.Load("one.tmj");""";

        var exception = Assert.Throws<CompilerDiagnosticException>(() => ReadAndImport(Program(declarations, """Scene.SetTile(0, 0, "t33");"""), directory));

        var diagnostic = exception.Diagnostics[0];
        Assert.Equal(DiagnosticCodes.ResourceLimitExceeded, diagnostic.Code);
        Assert.Contains("uses 33 animated tile roots", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal("resource 'One' declared here", Assert.Single(diagnostic.Notes).Message);
    }

    // What the analyzer read of each declared scene, the last analysis's, and what the Game Boy imported of it: each
    // animation's frames' durations.
    private static (Dictionary<string, int[][]> Read, Dictionary<string, int[][]> Imported) ReadAndImport(string source, string directory)
    {
        var read = new Dictionary<string, int[][]>(StringComparer.Ordinal);
        var plugins = BankReadTests.PluginWith(analysis =>
        {
            foreach (var scene in analysis.View.Declarations.Where(symbol => symbol.Kind == SdkPluginSymbolKind.Global))
            {
                read[scene.Name] = [.. Portable2DTiledMap.Read(analysis, scene).Animations.Select(frames => frames.ToArray())];
            }
        });
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import, Library],
            sdkPluginRegistry: plugins);
        var imported = program.LibraryImage.Maps.ToDictionary(
            map => map.Name!,
            map => map.Animations.Select(animation => animation.Frames.Select(frame => (int)frame.DurationTicks).ToArray()).ToArray(),
            StringComparer.Ordinal);
        return (read, imported);
    }

    private static string Program(string declarations, string body) =>
        $$"""
            import RetroSharp.Portable2D;
            import {{Library}};

            {{declarations}}

            void Main()
            {
                Video.Init();
                {{body}}
                while (true) { Video.WaitVBlank(); }
            }
            """;

    private static int[] Stripes(int width, int height, params int[] tiles) =>
        [.. Enumerable.Range(0, width * height).Select(cell => tiles[(cell % width + cell / width) % tiles.Length])];

    // The given number of tiles, each of its own pattern: tile n shows the bits of n in black and white along its top row.
    private static string PatternTiles(int count)
    {
        var path = Path.Combine(TestTemp.Directory("scene-animations"), $"pattern-tiles-{count}.png");
        TestPng.Write(path, count * 8, 8, (x, y) =>
        {
            byte gray = y == 0 && ((x / 8) >> (x % 8) & 1) != 0 ? (byte)0 : (byte)255;
            return (gray, gray, gray);
        });
        return path;
    }
}
