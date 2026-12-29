namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Scene.SetTile calls and named tiles that cannot work stop the build with a message that says what to write
/// instead (#1502): a call without a string name, with an empty one, or naming more tiles than a program keeps, the
/// tiles its collectibles show once collected included; a name no world holds, or that two tiles hold; a tile of a kind
/// the game collects that names no tile to show once collected (#3710); worlds whose tile collides differently or whose tiles have different sizes; and, on the Game Boy, a world
/// tall enough that its camera streams rows. The checks of the SDK and the shared model are alike on every target,
/// so the Game Boy runs them.
/// </summary>
public sealed class SetTileDiagnosticTests
{
    // Tile 0 sky named "sky", 1 solid ground, 2 a solid wall named "wall", 3 Coin collected into sky.
    private static readonly object[] GoodTiles =
    [
        Tile(0, ("name", "sky")),
        Tile(1, ("retrosharpCollision", "Solid")),
        Tile(2, ("retrosharpCollision", "Solid"), ("name", "wall")),
        Tile(3, ("kind", "Coin"), ("collected", "sky")),
    ];

    private const string NotAName = "Scene.SetTile argument 3 is not a compile-time constant string. Write the value directly as a literal or a constant expression.";
    private const string NoTileNamedDoor = "Scene.SetTile draws the tile named 'door', and no tile of the program's scenes has that name; give the tile a string property 'name' with the value 'door' in Tiled.";

    // Each error is placed on the argument that names the tile; a name used twice, at its first call.
    public static TheoryData<string, string, string, string, string> Calls => new()
    {
        {
            "an empty name",
            "Scene.SetTile(0, 0, \"  \");",
            DiagnosticCodes.SdkArgumentForm,
            "\"  \"",
            "Scene.SetTile names the tile it draws with an empty string; write the tile's 'name' property in Tiled, as Scene.SetTile(x, y, \"open-door\")."
        },
        {
            "more tiles than a program names",
            string.Concat(Enumerable.Range(0, 34).Select(index => $"Scene.SetTile(0, 0, \"tile{index}\");\n")),
            DiagnosticCodes.SdkArgumentOutOfRange,
            "\"tile32\"",
            "Scene.SetTile draws 34 different tiles; a program names at most 32."
        },
        {
            "a name Tiled spells without the spaces around it",
            "Scene.SetTile(0, 0, \" wall \");",
            DiagnosticCodes.SdkArgumentOutOfRange,
            "\" wall \"",
            "Scene.SetTile draws the tile named ' wall ', and no tile of the program's scenes has that name"
        },
        {
            "a name no tile has",
            "Scene.SetTile(0, 0, \"wall\");\nScene.SetTile(8, 0, \"door\");\nScene.SetTile(0, 0, \"door\");",
            DiagnosticCodes.SdkArgumentOutOfRange,
            "\"door\"",
            NoTileNamedDoor
        },
        {
            "a name written as a named argument",
            "Scene.SetTile(0, 0, tile: \"door\");",
            DiagnosticCodes.SdkArgumentOutOfRange,
            "\"door\"",
            NoTileNamedDoor
        },
        {
            "a call without its tile",
            "Scene.SetTile(0, \"sky\");",
            DiagnosticCodes.CallArgumentMismatch,
            "Scene.SetTile(0, \"sky\")",
            "parameter 'tile' has no default value"
        },
        {
            "a positional argument after a named one",
            "Scene.SetTile(tile: \"sky\", 0, 0);",
            DiagnosticCodes.CallArgumentMismatch,
            "0",
            "cannot use positional arguments after named arguments"
        },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public void A_set_tile_call_that_cannot_work_stops_the_build_at_its_tile(string what, string body, string code, string located, string message) =>
        AssertLocated(what, Program(body), World(GoodTiles), code, located, message);

    // Only a compile-time constant string names a tile: any other argument stops the build at it.
    public static TheoryData<string, string, string> NotNames => new()
    {
        { "a number", Program("Scene.SetTile(0, 0, 1);"), "1" },
        { "a local", Program("i16 tile = 1;\nScene.SetTile(0, 0, tile);"), "tile" },
    };

    [Theory]
    [MemberData(nameof(NotNames))]
    public void An_argument_that_is_not_a_string_stops_the_build_at_it(string what, string source, string located) =>
        AssertLocated(what, source, World(GoodTiles), DiagnosticCodes.SdkArgumentNotConstant, located, NotAName);

    public static TheoryData<string, object[], int, int[]?, string> Worlds => new()
    {
        {
            "a name two tiles have",
            [Tile(0, ("name", "sky")), Tile(1, ("name", "sky"))],
            8,
            null,
            "names tile 0 of tileset 'tiles' and tile 1 of tileset 'tiles' 'sky'; Scene.SetTile draws the one tile with that name, so give each tile a name of its own."
        },
    };

    [Theory]
    [MemberData(nameof(Worlds))]
    public void A_world_whose_tiles_set_tile_cannot_change_stops_the_build(string what, object[] tiles, int size, int[]? data, string message)
    {
        var directory = World(tiles, size, data);
        var error = AssertLocated(what, Program("Scene.SetTile(0, 0, \"wall\");\nScene.SetTile(0, 0, \"sky\");"),
            directory, DiagnosticCodes.ResourceContentInvalid, "\"sky\"", message);
        var notes = error.Diagnostics[0].Notes.Where(note => note.Location.Document?.Path == Path.Combine(directory, "settile.tmj")).ToArray();
        Assert.Equal(2, notes.Length);
        Assert.NotEqual(notes[0].Location, notes[1].Location);
        Assert.All(notes, note => Assert.Equal("\"sky\"", note.Location.Document!.Text.Substring(note.Location.Start, note.Location.Length)));
    }

    [Fact]
    public void A_tile_of_a_kind_the_game_collects_that_names_no_collected_tile_is_refused()
    {
        object[] tiles = [Tile(0, ("name", "sky")), Tile(1), Tile(2, ("kind", "Coin"), ("collected", "sky")), Tile(3, ("kind", "Coin"), ("name", "coin"))];
        AssertLocated(
            "a coin Scene.SetTile draws that names no tile to show once collected",
            Program("enum TileKind { None, Coin }", "i16 taken = Scene.Collect(0, 0, 8, 8, TileKind.Coin);\nScene.SetTile(0, 0, \"coin\");"),
            World(tiles, data: [1, 3, 1, 2, 1, 1, 1, 1]),
            DiagnosticCodes.ResourceContentInvalid,
            "\"coin\"",
            "tileset 'tiles' tile 3 ('coin') is a 'Coin' tile, which the game collects with Scene.Collect, but names no tile to show once collected; give it a string property 'collected' naming another tile of the tileset, which has that name in its own 'name' property.");
    }

    // The tile a drawn collectible shows once collected takes a number of its own, which counts among the 32 (#3710).
    [Fact]
    public void Tiles_collected_cells_show_count_among_the_tiles_a_program_names()
    {
        object[] tiles = [.. GoodTiles, Tile(4, ("kind", "Coin"), ("collected", "sky"), ("name", "coin"))];
        var body = "i16 taken = Scene.Collect(0, 0, 8, 8, TileKind.Coin);\nScene.SetTile(0, 0, \"coin\");\n"
            + string.Concat(Enumerable.Range(0, 31).Select(index => $"Scene.SetTile(0, 0, \"tile{index}\");\n"));
        var error = AssertLocated(
            "a coin whose collected tile is the 33rd",
            Program("enum TileKind { None, Coin }", body),
            World(tiles),
            DiagnosticCodes.SdkArgumentOutOfRange,
            "\"coin\"",
            "Scene.SetTile draws 32 different tiles, and Scene.Collect turns those of a kind it collects into 1 tile more; a program names at most 32.");
        Assert.Contains(error.Diagnostics[0].Notes, note => note.Location.Document?.Text.Substring(note.Location.Start, note.Location.Length) == "\"sky\"");
    }

    [Fact]
    public void Worlds_whose_named_tile_collides_differently_are_refused()
    {
        var directory = World(GoodTiles);
        World([Tile(0, ("name", "sky")), Tile(1), Tile(2, ("name", "wall"))], directory: directory, fileName: "second.tmj");
        var error = AssertLocated(
            "a wall that is solid in one scene and empty in the other",
            TwoWorlds("Scene.SetTile(0, 0, \"wall\");"),
            directory,
            DiagnosticCodes.SdkOperationTarget,
            "\"wall\"",
            "Scene.SetTile draws the tile named 'wall', which collides as Solid in scene 'First' and as Empty in scene 'Second'; give the tile one collision and one kind in every scene.");
        Assert.Equal(["settile.tmj", "second.tmj"], error.Diagnostics[0].Notes.Select(note => Path.GetFileName(note.Location.Document?.Path)));
    }

    [Fact]
    public void The_same_tile_with_different_kinds_names_the_kind_as_written()
    {
        var directory = World(GoodTiles);
        World([Tile(0, ("name", "sky"), ("kind", "Dust"))], directory: directory, fileName: "second.tmj");
        var error = AssertLocated(
            "sky has a kind in one scene",
            "enum TileKind { None, Coin, Dust }\n" + TwoWorlds("""Scene.SetTile(0, 0, "sky");"""),
            directory, DiagnosticCodes.SdkOperationTarget, "\"sky\"", "kind 'Dust'");
        var at = Assert.Single(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "second.tmj")).Location;
        Assert.Equal("\"Dust\"", at.Document!.Text.Substring(at.Start, at.Length));
    }

    [Fact]
    public void Worlds_of_different_tile_sizes_are_refused()
    {
        var directory = World(GoodTiles);
        World(GoodTiles, size: 16, data: [1, 3, 1, 1], directory: directory, fileName: "second.tmj");
        var error = AssertLocated(
            "a scene of 8x8 tiles and one of 16x16",
            TwoWorlds("Scene.SetTile(0, 0, \"wall\");"),
            directory,
            DiagnosticCodes.SdkOperationTarget,
            "Scene.SetTile(0, 0, \"wall\")",
            "Scene.SetTile changes the tiles of scenes of different tile sizes ('First' 8x8, 'Second' 16x16); give the scenes whose tiles it draws one tile size.");
        Assert.Equal(["settile.tmj", "second.tmj"], error.Diagnostics[0].Notes.Select(note => Path.GetFileName(note.Location.Document?.Path)));
    }

    [Fact]
    public void The_row_limit_points_to_a_call_that_draws_in_the_tall_scene()
    {
        var directory = World([Tile(0, ("name", "sky"))], size: 16);
        World([Tile(0, ("name", "wall"))], size: 16, data: Enumerable.Repeat(1, 129).ToArray(),
            width: 1, height: 129, directory: directory, fileName: "second.tmj");
        var error = AssertLocated(
            "only the second scene holds the wall",
            TwoWorlds("""Scene.SetTile(0, 0, "sky"); Scene.SetTile(0, 0, "wall");"""),
            directory, DiagnosticCodes.ResourceLimitExceeded, """Scene.SetTile(0, 0, "wall")""", "first 256 rows");
        Assert.Contains(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "second.tmj"));
    }

    // A camera that follows the runner both ways over a world taller than the screen streams its rows with their
    // changed cells (#1503).
    [Fact]
    public void A_tall_world_whose_camera_streams_rows_redraws_its_changed_cells_in_them()
    {
        var tall = World(GoodTiles, 8, Enumerable.Range(0, 48 * 24).Select(cell => cell % 48 == 5 ? 3 : 1).ToArray(), width: 48, height: 24);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            """
            SceneAsset Level = Scene.Load("settile.tmj");
            struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
            struct TallGame : IGame
            {
                Spot spot;
                void Start() { Camera.Follow(spot); }
                void Update() { Scene.SetTile(spot.x, spot.y, "wall"); }
                void Draw() { }
            }
            void Main() { TallGame game; Game.Run(ref game); }
            """,
            tall,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.Contains(build.Report.CodeSymbols, symbol => symbol.Name == "settile_row_fill");
    }

    // A game that does not set tiles keeps the ROM it had: its 'name' properties name nothing Scene.SetTile reads.
    [Fact]
    public void A_game_that_does_not_set_tiles_has_no_change_runtime()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            Program("i16 solid = Scene.AabbTiles(8, 0, 8, 8, 1) ? 1 : 0;".Replace("? 1 : 0", "", StringComparison.Ordinal)),
            World(GoodTiles),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.DoesNotContain(build.Report.CodeSymbols, symbol => symbol.Name.StartsWith("settile_", StringComparison.Ordinal));
        Assert.DoesNotContain(build.Report.CodeSymbols, symbol => symbol.Name.StartsWith("collect_", StringComparison.Ordinal));
    }

    // Built as the build command builds a file, with the map of where the program comes from, so the error has a place in it.
    private static CompilerDiagnosticException AssertLocated(string what, string source, string directory, string code, string located, string message)
    {
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(directory, "main.rcs"), source)]);
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            program, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]));
        Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{what}: {error.Message}");
        return DiagnosticAssert.Located(error, code, source, located);
    }

    private static string Program(string body) => Program("", body);

    private static string Program(string kinds, string body) => $$"""
        {{kinds}}
        void Main()
        {
            Scene.Load("settile.tmj");
            {{body}}
            while (true) { }
        }
        """;

    // A program that activates settile.tmj, then second.tmj.
    private static string TwoWorlds(string body) => $$"""
        SceneAsset First = Scene.Load("settile.tmj");
        SceneAsset Second = Scene.Load("second.tmj");

        void Main()
        {
            Scene.BeginActivate(First);
            while (!Scene.AdvanceActivation()) { }
            {{body}}
            Scene.BeginActivate(Second);
            while (!Scene.AdvanceActivation()) { }
            while (true) { }
        }
        """;

    private static object Tile(int id, params (string Name, string Value)[] properties) =>
        new { id, properties = properties.Select(property => new { name = property.Name, type = "string", value = property.Value }).ToArray() };

    // A world of 'size'-pixel tiles of seven shades in a sheet of its own, 8x1 tiles by default: sky, a wall, sky, ground.
    private static string World(object[] tiles, int size = 8, int[]? data = null, int width = 8, int height = 1, string? directory = null, string fileName = "settile.tmj")
    {
        data ??= [1, 3, 1, 2, 1, 1, 1, 1];
        if (data.Length != width * height)
        {
            width = data.Length;
            height = 1;
        }

        directory ??= Path.Combine(Path.GetTempPath(), "retrosharp-settile-diagnostics", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var art = $"tiles{size}.png";
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, art, size, size, 0, 1, 2, 3, 1, 2, 3);
        const int columns = 7;
        var map = new
        {
            type = "map",
            version = "1.10",
            orientation = "orthogonal",
            renderorder = "right-down",
            infinite = false,
            width,
            height,
            tilewidth = size,
            tileheight = size,
            properties = new[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
            tilesets = new[]
            {
                new
                {
                    firstgid = 1,
                    name = "tiles",
                    tilewidth = size,
                    tileheight = size,
                    tilecount = columns,
                    columns,
                    image = art,
                    imagewidth = columns * size,
                    imageheight = size,
                    tiles,
                },
            },
            layers = new[]
            {
                new { id = 1, name = "scene", type = "tilelayer", width, height, x = 0, y = 0, opacity = 1, visible = true, data },
            },
        };
        File.WriteAllText(Path.Combine(directory, fileName), JsonSerializer.Serialize(map));
        return directory;
    }
}
