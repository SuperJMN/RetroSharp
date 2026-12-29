namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Scene.Collect calls and collectible tiles that cannot work stop the build with a message that says what to
/// write instead (#1444): a call in a game without tile kinds, of a kind the game does not declare or not
/// known when the game is compiled, with a box that is not a small constant; a collectible tile that names no replacement, or one no tile
/// of its tileset is named, or that several are; a replacement with other collision flags, of the same kind, or
/// placed nowhere in the world, or placed only flipped; a world with more collectibles than a byte numbers;
/// worlds that collect a kind into replacements of different kinds; and, on the Game Boy, a world tall enough
/// that its camera streams rows. A game that does not collect builds whatever its 'name' and 'collected'
/// properties hold. The checks of the SDK and the shared model are alike on every target, so the Game Boy
/// runs them.
/// </summary>
public sealed class CollectibleDiagnosticTests
{
    private const string Kinds = "enum TileKind { None, Coin, Gem }";

    // Tile 0 sky named "sky", 1 solid ground, 2 Coin collected into sky.
    private static readonly object[] GoodTiles =
    [
        Tile(0, ("name", "sky")),
        Tile(1, ("retrosharpCollision", "Solid")),
        Tile(2, ("kind", "Coin"), ("collected", "sky")),
    ];

    public static TheoryData<string, string, string, string> Programs => new()
    {
        {
            "Scene.Collect in a game without tile kinds",
            "",
            Collect("Scene.Collect(0, 0, 8, 8, 1)"),
            "'Scene.Collect' argument 5 on Game Boy needs a tile kind"
        },
        {
            "a kind the game does not declare",
            Kinds,
            Collect("Scene.Collect(0, 0, 8, 8, 3)"),
            "'Scene.Collect' argument 5 on Game Boy cannot use kind 3. Choose a TileKind from 1 to 2 (Coin, Gem)."
        },
        {
            "a kind known only at run time",
            Kinds,
            "i16 kind = 1;\n" + Collect("Scene.Collect(0, 0, 8, 8, kind)"),
            "Scene.Collect argument 5 is not a compile-time constant integer. Write the value directly as a literal or a constant expression."
        },
        {
            "a box of runtime size",
            Kinds,
            "i16 width = 8;\n" + Collect("Scene.Collect(0, 0, width, 8, TileKind.Coin)"),
            "Scene.Collect argument 3 is not a compile-time constant integer. Write the value directly as a literal or a constant expression."
        },
        {
            "a box larger than 32 pixels",
            Kinds,
            Collect("Scene.Collect(0, 0, 40, 8, TileKind.Coin)"),
            "'Scene.Collect' argument 3 must be between 1 and 32 on Game Boy."
        },
    };

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_collect_call_that_cannot_work_stops_the_build(string what, string kinds, string body, string message) =>
        AssertError(what, Program(kinds, body), World(GoodTiles), message);

    public static TheoryData<string, object[], int, int[]?, string> Worlds => new()
    {
        {
            "a collectible tile that names no replacement",
            [Tile(0, ("name", "sky")), Tile(1), Tile(2, ("kind", "Coin"))],
            8,
            null,
            "tile 2 is a 'Coin' tile, which the game collects with Scene.Collect, but names no tile to show once collected; give it a string property 'collected'"
        },
        {
            "a replacement name no tile has",
            [Tile(0, ("name", "sky")), Tile(1), Tile(2, ("kind", "Coin"), ("collected", "air"))],
            8,
            null,
            "tile 2 shows the tile named 'air' once collected, but no tile of tileset 'tiles' has that name; give the replacement tile a string property 'name' with the value 'air'."
        },
        {
            "a name two tiles have",
            [Tile(0, ("name", "sky")), Tile(1, ("name", "sky")), Tile(2, ("kind", "Coin"), ("collected", "sky"))],
            8,
            null,
            "tile 2 shows the tile named 'sky' once collected, and tileset 'tiles' names tiles 0 and 1 so; give each tile a name of its own."
        },
        {
            "a replacement with other collision flags",
            [Tile(0), Tile(1, ("name", "ground"), ("retrosharpCollision", "Solid")), Tile(2, ("kind", "Coin"), ("collected", "ground"))],
            8,
            null,
            "tile 2 is collected into tile 1 ('ground'), whose collision flags (Solid) differ from its own (Empty)"
        },
        {
            "a replacement of the collectible's own kind",
            [Tile(0, ("name", "sky"), ("kind", "Coin")), Tile(1), Tile(2, ("kind", "Coin"), ("collected", "sky"))],
            8,
            [3, 1, 1, 2, 1, 1, 1, 1],
            "is collected into tile 0 ('sky'), which is a 'Coin' tile too; a collected cell must stop being 'Coin'"
        },
        {
            "a replacement placed nowhere in the scene",
            [Tile(0), Tile(1, ("name", "ground")), Tile(2, ("kind", "Coin"), ("collected", "ground"))],
            8,
            [1, 3, 1, 1, 1, 1, 1, 1],
            "shows tile 1 of tileset 'tiles' ('ground') where a collectible was collected, but none of its scene cells uses that tile; a collected cell shows the replacement tile as the scene shows it, so place it in the scene layer at least once."
        },
        {
            "a 'collected' property that is not a string",
            [Tile(0, ("name", "sky")), Tile(1), RawTile(2, ("kind", "string", "Coin"), ("collected", "int", 0))],
            8,
            null,
            "tile 2 is a 'Coin' tile, which the game collects with Scene.Collect, but names no tile to show once collected; give it a string property 'collected'"
        },
    };

    [Theory]
    [MemberData(nameof(Worlds))]
    public void A_collectible_world_that_cannot_work_stops_the_build(string what, object[] tiles, int size, int[]? data, string message) =>
        AssertCollectibleError(what, World(tiles, size, data), message);

    private static CompilerDiagnosticException AssertCollectibleError(string what, string directory, string message)
    {
        const string coin = "Scene.Collect(0, 0, 8, 8, TileKind.Coin)";
        var source = Program(Kinds, "i16 gems = Scene.Collect(0, 0, 8, 8, TileKind.Gem);\n" + Collect(coin));
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(directory, "main.rcs"), source)]);
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            program, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]));
        Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{what}: {error.Message}");
        DiagnosticAssert.Located(error, DiagnosticCodes.ResourceContentInvalid, source, coin);
        return error;
    }

    [Fact]
    public void Too_many_collectibles_points_to_the_collect_call_and_the_full_layer()
    {
        // Only the two kinds the calls fold to count. The last Gem is collectible 256, and Dust is never collected.
        int[] cells = [.. Enumerable.Repeat(3, 128), .. Enumerable.Repeat(4, 128), .. Enumerable.Repeat(5, 31), 1];
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 32, 9, ("collect.tmj", cells, null));
        const string call = "Scene.Collect(8, 16, 8, 8, (TileKind.Gem))";
        var source = Program("enum TileKind { None, Coin, Gem, Dust }", Collect($"Scene.Collect(8, 16, 8, 8, TileKind.Coin) + {call}"));
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(directory, "main.rcs"), source)]);
        var error = DiagnosticAssert.Throws(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            program, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]), DiagnosticCodes.ResourceLimitExceeded, source, call);
        Assert.Contains("holds 256 collectibles", error.Message);
        Assert.Contains("at most 255", error.Message);
        var note = Assert.Single(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "collect.tmj"));
        Assert.Contains("tilelayer", note.Location.Document!.Text.Substring(note.Location.Start, note.Location.Length));
    }

    [Fact]
    public void A_bad_replacement_in_an_external_tileset_points_to_its_collected_property()
    {
        var directory = World(GoodTiles);
        var path = Path.Combine(directory, "collect.tmj");
        var map = JsonNode.Parse(File.ReadAllText(path))!;
        var art = TestRepository.File("samples/shared/tile-pieces/tiles.png");
        const string property = """<property name="collected" value="air"/>""";
        var tiles = Path.Combine(directory, "tiles.tsx");
        File.WriteAllText(tiles, $$"""
            <tileset name="tiles" tilewidth="8" tileheight="8" tilecount="7" columns="7">
            <image source="{{art}}" width="56" height="8"/>
            <tile id="2"><properties><property name="kind" value="Coin"/>
            {{property}}
            </properties></tile>
            </tileset>
            """);
        map["tilesets"] = new JsonArray(new JsonObject { ["firstgid"] = 1, ["source"] = "tiles.tsx" });
        File.WriteAllText(path, map.ToJsonString());

        var error = AssertCollectibleError("unresolved replacement", directory, "no tile of tileset 'tiles' has that name");
        var at = Assert.Single(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == tiles).Location;
        Assert.Equal(property, at.Document!.Text.Substring(at.Start, at.Length));
    }

    // A camera that follows the runner both ways over a world taller than the screen streams rows and columns of 19 and
    // 21 tiles (#1503). Each redraws its collected tiles beside its own writes in one vertical blank, from the line the
    // commit starts on: a row of 23 tiles (21 and one on each side, for a column that enters while it waits) holds at
    // most 15 of them over a map in the fixed bank, a column all 16 its list holds; WorldRedrawConformanceCases refuses
    // one more. A tall world whose rows and columns hold as many collectibles as they redraw builds.
    [Fact]
    public void A_tall_world_whose_streamed_edges_hold_as_many_collectibles_as_they_redraw_builds()
    {
        var tall = World(GoodTiles, 8, Enumerable.Range(0, 48 * 24).Select(cell => (cell / 48 == 3 && cell % 48 < 15) || (cell % 48 == 30 && cell / 48 < 16) ? 3 : 1).ToArray(), width: 48, height: 24);
        Assert.NotEmpty(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(FollowGame, tall, sdkLibraryImports: [Portable2DTestLibrary.Import]).Rom);
    }

    // A camera that streams rows over a world taller than the screen never streams the rows of a world as tall as the
    // screen, so a row of that world holds as many collectibles as it likes: a game that activates such a world with a
    // row of 24 coins beside one 40 tiles tall builds. The tall world is taller than the 32-row tilemap too, so it takes
    // the packed camera, whose redraws keep its rows apart.
    [Fact]
    public void A_world_as_tall_as_the_screen_beside_a_tall_one_holds_any_collectibles_in_a_row()
    {
        var tall = World(GoodTiles, 8, Enumerable.Range(0, 48 * 40).Select(cell => (cell / 48 == 3 && cell % 48 < 15) || (cell % 48 == 30 && cell / 48 < 16) ? 3 : 1).ToArray(), width: 48, height: 40);
        World(GoodTiles, 8, Enumerable.Range(0, 48 * 18).Select(cell => cell / 48 == 3 && cell % 48 < 24 ? 3 : 1).ToArray(), width: 48, height: 18, directory: tall, fileName: "second.tmj");
        var source = FollowGame
            .Replace("SceneAsset Level = Scene.Load(\"collect.tmj\");", "SceneAsset Level = Scene.Load(\"collect.tmj\");\nSceneAsset Screen = Scene.Load(\"second.tmj\");", StringComparison.Ordinal)
            .Replace("TileKind.Coin); }", "TileKind.Coin); if (coins == 20) { Scene.Activate(Screen); } }", StringComparison.Ordinal);
        Assert.NotEmpty(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, tall, sdkLibraryImports: [Portable2DTestLibrary.Import]).Rom);
    }

    // A managed game whose camera follows a spot both ways and collects under it.
    private static readonly string FollowGame = $$"""
        {{Kinds}}
        SceneAsset Level = Scene.Load("collect.tmj");
        struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
        struct TallGame : IGame
        {
            Spot spot;
            u8 coins;
            void Start() { Camera.Follow(spot); }
            void Update() { coins += (u8)Scene.Collect(spot.x, spot.y, 8, 8, TileKind.Coin); }
            void Draw() { }
        }
        void Main() { TallGame game; Game.Run(ref game); }
        """;

    // The world import refuses flipped and rotated tiles on every target, a replacement's placement among them,
    // so a collected cell always shows the replacement as authored.
    [Fact]
    public void A_flipped_replacement_is_refused_with_the_world()
    {
        var directory = World(GoodTiles);
        var path = Path.Combine(directory, "collect.tmj");
        var map = JsonNode.Parse(File.ReadAllText(path))!;
        map["layers"]![0]!["data"]![2] = 0x80000001u;
        File.WriteAllText(path, map.ToJsonString());
        AssertError("a horizontally flipped sky tile", Program(Kinds, Collect("Scene.Collect(0, 0, 8, 8, TileKind.Coin)")), directory, "uses flipped or rotated Tiled tiles, which are not supported yet.");
    }

    // A collected cell reads as its replacement's kind whatever world is active.
    [Fact]
    public void Worlds_that_collect_a_kind_into_replacements_of_different_kinds_are_refused()
    {
        var directory = World(GoodTiles);
        World(
            [Tile(0, ("name", "sky")), Tile(1, ("name", "gem"), ("kind", "Gem")), Tile(2, ("kind", "Coin"), ("collected", "gem"))],
            data: [1, 3, 2, 1, 1, 1, 1, 1],
            directory: directory,
            fileName: "second.tmj");
        var source = TwoWorlds("enum TileKind { None, Coin, Gem, Dust }",
            "i16 dust = Scene.Collect(0, 0, 8, 8, TileKind.Dust);\n" + Collect("Scene.Collect(0, 0, 8, 8, TileKind.Coin)"));
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(directory, "main.rcs"), source)]);
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            program, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]));
        Assert.Contains(
            "The scenes collect tile kind Coin into replacement tiles of different kinds; give the replacement tiles one kind, or none, in every scene.",
            error.Message,
            StringComparison.Ordinal);
        DiagnosticAssert.Located(error, DiagnosticCodes.SdkOperationTarget, source, "Scene.Collect(0, 0, 8, 8, TileKind.Coin)");
        Assert.Contains(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "collect.tmj") && note.Message.Contains("'sky'"));
        Assert.Contains(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "second.tmj") && note.Message.Contains("'Gem'"));
    }

    // A game that never collects may use the 'name' and 'collected' properties for data of its own: values that
    // are no tile names do not stop its build, from a map's own tileset or an external one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_game_that_does_not_collect_builds_whatever_its_name_properties_hold(bool external)
    {
        object[] tiles =
        [
            RawTile(0, ("name", "int", 3)),
            RawTile(1, ("name", "string", "")),
            RawTile(2, ("collected", "bool", true), ("name", "string", "  ")),
        ];
        var directory = World(tiles);
        if (external)
        {
            var path = Path.Combine(directory, "collect.tmj");
            var map = JsonNode.Parse(File.ReadAllText(path))!;
            var art = Path.Combine(TestRepository.Root(), "samples", "shared", "tile-pieces", "tiles.png");
            File.WriteAllText(Path.Combine(directory, "tiles.tsx"), $$"""
                <?xml version="1.0" encoding="UTF-8"?>
                <tileset version="1.10" name="tiles" tilewidth="8" tileheight="8" tilecount="7" columns="7">
                 <image source="{{art}}" width="56" height="8"/>
                 <tile id="0"><properties><property name="name" type="int" value="3"/></properties></tile>
                 <tile id="1"><properties><property name="name" value=""/></properties></tile>
                 <tile id="2"><properties><property name="collected" type="bool" value="true"/><property name="name" value="  "/></properties></tile>
                </tileset>
                """);
            map["tilesets"] = new JsonArray(new JsonObject { ["firstgid"] = 1, ["source"] = "tiles.tsx" });
            File.WriteAllText(path, map.ToJsonString());
        }

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            Program(Kinds, "i16 kind = Scene.TileKindAt(8, 0);"), directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.NotEmpty(build.Rom);
    }

    private static void AssertError(string what, string source, string directory, string message)
    {
        var error = Assert.ThrowsAny<Exception>(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]));
        Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{what}: {error.Message}");
    }

    private static string Collect(string call) => $"i16 taken = {call};";

    private static string Program(string kinds, string body) => $$"""
        {{kinds}}

        void Main()
        {
            Scene.Load("collect.tmj");
            {{body}}
            while (true) { }
        }
        """;

    // A program that activates collect.tmj, collects, then activates second.tmj.
    private static string TwoWorlds(string kinds, string body) => $$"""
        {{kinds}}

        SceneAsset First = Scene.Load("collect.tmj");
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

    private static object RawTile(int id, params (string Name, string Type, object Value)[] properties) =>
        new { id, properties = properties.Select(property => new { name = property.Name, type = property.Type, value = property.Value }).ToArray() };

    private static object Tile(int id, params (string Name, string Value)[] properties) =>
        new { id, properties = properties.Select(property => new { name = property.Name, type = "string", value = property.Value }).ToArray() };

    // A world of the tile-pieces art in 'size'-pixel tiles, 8x1 tiles by default: sky, a Coin, sky, ground.
    private static string World(object[] tiles, int size = 8, int[]? data = null, int width = 8, int height = 1, string? directory = null, string fileName = "collect.tmj")
    {
        data ??= [1, 3, 1, 2, 1, 1, 1, 1];
        if (data.Length != width * height)
        {
            width = 32;
            height = data.Length / 32;
        }

        var art = Path.Combine(TestRepository.Root(), "samples", "shared", "tile-pieces", "tiles.png");
        var columns = 56 / size;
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
                    tilecount = Math.Max(columns, 1) * Math.Max(8 / size, 1),
                    columns = Math.Max(columns, 1),
                    image = art,
                    imagewidth = 56,
                    imageheight = 8,
                    tiles,
                },
            },
            layers = new[]
            {
                new { id = 1, name = "scene", type = "tilelayer", width, height, x = 0, y = 0, opacity = 1, visible = true, data },
            },
        };
        directory ??= Path.Combine(Path.GetTempPath(), "retrosharp-collectible-diagnostics", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, fileName), JsonSerializer.Serialize(map));
        return directory;
    }
}
