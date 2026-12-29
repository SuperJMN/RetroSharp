namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A program whose Scene.SetTile or Scene.Collect a target does not redraw, its world's directory, and the message its
/// build fails with on a target, by the target's name ("Game Boy", "NES", "Master System", "Game Gear"), or null on a
/// target that redraws it, where it builds.
/// </summary>
internal sealed record WorldRedrawConformanceCase(string Name, string Source, Func<string> Directory, Func<string, string?> Rejection)
{
    /// <summary>The file name of the map whose scene layer a rejection points to, or null for one placed elsewhere.</summary>
    public string? MapNote { get; init; }

    /// <summary>The code of a rejection that stands at the program's text, and that text, or null for one placed elsewhere.</summary>
    public (string Code, string Text)? AtSource { get; init; }

    public override string ToString() => Name;
}

/// <summary>
/// What Scene.SetTile and Scene.Collect do not redraw is refused alike on every target (#1620, #1647): the Game Boy,
/// NES and Master System test projects each build every case, so a target that refuses one differently, or not at
/// all, fails here. The refusals live in <c>WorldTileChangePlan</c> and <c>WorldCollectiblePlan</c>; a message differs only
/// by the target's name and what it redraws in one vertical blank, and a target whose camera redraws what another's
/// does not builds the case.
/// </summary>
internal static class WorldRedrawConformanceCases
{
    private static string SetTile(string body) => Program("", SetTilePrograms.MapFileName, body);

    private static string Collect(string body) => Program("enum TileKind { None, Coin }", CollectiblePrograms.MapFileName, body);

    private static string Program(string kinds, string map, string body) => $$"""
        {{kinds}}
        void Main()
        {
            Scene.Load("{{map}}");
            {{body}}
            while (true) { }
        }
        """;

    // A game whose camera streams the columns of the collectibles world while it collects and changes tiles.
    public static string CollectAndSetTileUnderCamera => $$"""
        enum TileKind { None, Coin }

        SceneAsset Level = Scene.Load("{{CollectiblePrograms.MapFileName}}");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct CollectGame : IGame
        {
            Target target;
            u8 coins;
            bool set;

            void Start()
            {
                target.x = 32;
                target.y = 16;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                coins = (u8)Scene.Collect(48, 0, 16, 16, TileKind.Coin);
                set = Scene.SetTile(0, 0, "sky");
            }
        }

        void Main()
        {
            CollectGame game;
            Game.Run(ref game);
        }
        """;

    // A game whose camera follows a spot both ways over the collectibles world and runs an update under it.
    private static string FollowGame(string update) => $$"""
        enum TileKind { None, Coin }
        SceneAsset Level = Scene.Load("{{CollectiblePrograms.MapFileName}}");
        struct Spot : ICameraTarget { i16 x; i16 y; pure i16 X() => x; pure i16 Y() => y; }
        struct TallGame : IGame
        {
            Spot spot;
            u8 coins;
            bool set;
            void Start() { Camera.Follow(spot); }
            void Update() { {{update}} }
            void Draw() { }
        }
        void Main() { TallGame game; Game.Run(ref game); }
        """;

    private const string FollowCollect = "coins += (u8)Scene.Collect(spot.x, spot.y, 8, 8, TileKind.Coin);";

    private const string FollowSetTile = "set = Scene.SetTile(spot.x, spot.y, \"sky\");";

    // A world of 4x2 tiles of 32x32: sky ("sky") and a wall ("wall") at column 1 of row 0.
    private static readonly Lazy<string> LargeTileDirectory = new(() =>
    {
        var art = Path.Combine(TestTemp.Directory("collectibles"), "large-tiles.png");
        var written = Path.Combine(Path.GetDirectoryName(art)!, $"{Guid.NewGuid():N}.tmp");
        TestPng.Write(written, 96, 32, (x, _) => x is >= 32 and < 64 ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)0, (byte)255));
        File.Move(written, art, overwrite: true);
        return CollectiblePrograms.Worlds(art, 32, 4, 2, (SetTilePrograms.MapFileName, [1, 2, 1, 1, 1, 1, 1, 1], [NamedTile(0, "sky"), NamedTile(1, "wall")]));
    });

    // A world of 16x10 tiles of 16x16 (samples/shared/collectibles): ground on row 9 and nine Coins down column 3.
    private static readonly Lazy<string> CoinColumnDirectory = new(() => CoinColumn(9, 10));

    // A world of 16x8 tiles of 16x16, no taller than any screen: ground on row 7 and seven Coins down column 3, 14
    // collected tiles.
    private static readonly Lazy<string> SevenCoinColumnDirectory = new(() => CoinColumn(7, 8));

    private static string CoinColumn(int coins, int rows) => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, rows,
        (CollectiblePrograms.MapFileName, Enumerable.Range(0, 16 * rows).Select(cell => (Column: cell % 16, Row: cell / 16) switch
        {
            { Row: var row } when row == rows - 1 => 2,
            { Column: 3, Row: var row } when row < coins => 3,
            _ => 1,
        }).ToArray(), null));

    // A world of 48x15 tiles of 16x16, 30 rows of 8x8: taller than the Game Boy's, the Master System's and the Game
    // Gear's screens, whose cameras stream its rows, and as tall as the NES's, whose camera scrolls it only sideways.
    // Ground on row 14, and Coins on one row or down one column.
    private static string TallWorld(Func<int, int, bool> coin, object[]? tiles = null) => CollectiblePrograms.Worlds(
        "collectibles", 16, 48, 15,
        (CollectiblePrograms.MapFileName, Enumerable.Range(0, 48 * 15).Select(cell => (Column: cell % 48, Row: cell / 48) switch
        {
            { Row: 14 } => 2,
            var (column, row) when coin(column, row) => 3,
            _ => 1,
        }).ToArray(), tiles));

    // Seven Coins down column 10, 14 collected tiles in a column.
    private static readonly Lazy<string> TallSevenCoinColumnDirectory = new(() => TallWorld((column, row) => column == 10 && row is >= 2 and <= 8));

    // The coin picture marked remembered (#3329) down column 10, four cells; no tile is a Coin.
    private static readonly Lazy<string> TallRememberedColumnDirectory = new(() => TallWorld((column, row) => column == 10 && row is >= 2 and <= 5, RememberedTiles));

    // The same four remembered cells down column 3 of a world of 16x8 tiles of 16x16, which no target streams without
    // a camera, ground on row 7.
    private static readonly Lazy<string> NarrowRememberedColumnDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, 8,
        (CollectiblePrograms.MapFileName, Enumerable.Range(0, 16 * 8).Select(cell => (Column: cell % 16, Row: cell / 16) switch
        {
            { Row: 7 } => 2,
            { Column: 3, Row: >= 2 and <= 5 } => 3,
            _ => 1,
        }).ToArray(), RememberedTiles)));

    private static readonly object[] RememberedTiles =
        [NamedTile(0, "sky"), new { id = 2, properties = new[] { new { name = "remembered", type = "bool", value = true } } }];

    // Nine Coins down column 10, 18 collected tiles in a column.
    private static readonly Lazy<string> TallCoinColumnDirectory = new(() => TallWorld((column, row) => column == 10 && row is >= 2 and <= 10));

    // A world of 16x20 tiles of 16x16, 32 columns and 40 rows of 8x8: as wide as the Game Boy's tilemap, no wider than
    // the Master System's and the NES's screens, and taller than every screen. Ground on row 19 and a Coin at column 5
    // of row 3.
    private static readonly Lazy<string> NarrowTallDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 16, 20,
        (CollectiblePrograms.MapFileName, Enumerable.Range(0, 16 * 20).Select(cell => (Column: cell % 16, Row: cell / 16) switch
        {
            { Row: 19 } => 2,
            { Column: 5, Row: 3 } => 3,
            _ => 1,
        }).ToArray(), null)));

    // A world of 2x130 tiles of 16x16, 260 rows of 8x8: four rows taller than the 256 a changed or collected cell's
    // row counts (WorldCollectiblePlan.CellRows). A Coin at column 0 of row 129, past them.
    private static readonly Lazy<string> OverTallDirectory = new(() => CollectiblePrograms.Worlds(
        "collectibles", 16, 2, 130,
        (CollectiblePrograms.MapFileName, Enumerable.Range(0, 2 * 130).Select(cell => cell == 2 * 129 ? 3 : 1).ToArray(), null)));

    private static object NamedTile(int id, string name) => new { id, properties = new[] { new { name = "name", type = "string", value = name } } };

    public static IReadOnlyList<WorldRedrawConformanceCase> All { get; } =
    [
        new(
            "Scene.SetTile in a scene that repeats vertically",
            SetTile("""Scene.RepeatVertically(); bool set = Scene.SetTile(16, 16, "sky");"""),
            () => SetTilePrograms.QueueWorldDirectory,
            _ => "Scene.SetTile changes tiles of a scene that repeats vertically (Scene.RepeatVertically), where each change would show in every repeat; change tiles in a scene that does not repeat.")
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, """Scene.SetTile(16, 16, "sky")"""),
        },
        new(
            "Scene.SetTile of a tile larger than one vertical blank redraws",
            SetTile("""bool set = Scene.SetTile(0, 0, "wall");"""),
            () => LargeTileDirectory.Value,
            target => target switch
            {
                "NES" => "Scene.SetTile draws tiles of 32x32 pixels, 16 NES tiles to redraw in one vertical blank; it redraws at most 4, so draw the scene with tiles of at most 16x16 pixels.",
                _ => $"Scene.SetTile draws tiles of 32x32 pixels, 16 {target} tiles to redraw in one vertical blank; it redraws at most 8, so draw the scene with tiles of at most 16x32 or 32x16 pixels.",
            })
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, """Scene.SetTile(0, 0, "wall")"""),
        },
        new(
            "Scene.Collect in a scene that repeats vertically",
            Collect("Scene.RepeatVertically(); u8 coins = (u8)Scene.Collect(16, 16, 16, 16, TileKind.Coin);"),
            () => CollectiblePrograms.QueueWorldDirectory,
            _ => "Scene.Collect collects tiles of a scene that repeats vertically (Scene.RepeatVertically), where each collectible would show in every repeat; collect in a scene that does not repeat.")
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, "Scene.Collect(16, 16, 16, 16, TileKind.Coin)"),
        },
        new(
            "Scene.Collect over more collectibles in one column than a streamed column redraws",
            Collect("u8 coins = (u8)Scene.Collect(48, 0, 16, 16, TileKind.Coin);"),
            () => CoinColumnDirectory.Value,
            target => target switch
            {
                "Game Boy" or "NES" => $"Tiled map 'collectibles.tmj' holds 9 collectibles of 2 tiles in column 3, 18 tiles a streamed column may redraw; a streamed {target} column redraws at most {(target == "Game Boy" ? 16 : 8)} beside it in one vertical blank, so spread the collectibles over more columns.",
                // A Master System or Game Gear column is staged with every collected cell it shows (#4715).
                _ => null,
            })
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "Scene.Collect(48, 0, 16, 16, TileKind.Coin)"),
            MapNote = CollectiblePrograms.MapFileName,
        },
        new(
            "Scene.SetTile beside more collectibles in one column than a streamed column redraws with the changed tiles",
            CollectAndSetTileUnderCamera,
            () => SevenCoinColumnDirectory.Value,
            target => target switch
            {
                "NES" => "Tiled map 'collectibles.tmj' holds 7 collectibles of 2 tiles in column 3, 14 tiles a streamed column may redraw; a streamed NES column redraws at most 8 beside it in one vertical blank, so spread the collectibles over more columns.",
                // A Game Boy column's list has room for its 16 collected tiles beside a changed tile in every row (#4712),
                // and a Master System or Game Gear column is staged with every cell it shows (#4715).
                _ => null,
            })
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "Scene.Collect(48, 0, 16, 16, TileKind.Coin)"),
            MapNote = CollectiblePrograms.MapFileName,
        },
        new(
            "Scene.Collect over more collectibles in one column of a scene taller than the screen than a streamed column redraws",
            FollowGame(FollowCollect),
            () => TallCoinColumnDirectory.Value,
            target => target switch
            {
                "Game Boy" => "Tiled map 'collectibles.tmj' holds 9 collectibles of 2 tiles in column 10, 18 tiles a streamed column may redraw; a streamed Game Boy column redraws at most 16 beside it in one vertical blank, so spread the collectibles over more columns.",
                "NES" => "Tiled map 'collectibles.tmj' holds 9 collectibles of 2 tiles in column 10, 18 tiles a streamed column may redraw; a streamed NES column redraws at most 8 beside it in one vertical blank, so spread the collectibles over more columns.",
                _ => null,
            })
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "Scene.Collect(spot.x, spot.y, 8, 8, TileKind.Coin)"),
            MapNote = CollectiblePrograms.MapFileName,
        },
        new(
            "Scene.SetTile beside more collectibles in one column of a scene taller than the screen than a streamed column redraws with the changed tiles",
            FollowGame(FollowCollect + " " + FollowSetTile),
            () => TallSevenCoinColumnDirectory.Value,
            target => target switch
            {
                "NES" => "Tiled map 'collectibles.tmj' holds 7 collectibles of 2 tiles in column 10, 14 tiles a streamed column may redraw; a streamed NES column redraws at most 8 beside it in one vertical blank, so spread the collectibles over more columns.",
                _ => null,
            })
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "Scene.Collect(spot.x, spot.y, 8, 8, TileKind.Coin)"),
            MapNote = CollectiblePrograms.MapFileName,
        },
        new(
            "Scene.SetTile in a scene that remembers four cells in one column a camera streams",
            FollowGame(FollowSetTile),
            () => TallRememberedColumnDirectory.Value,
            // A streamed column takes every changed cell it holds, on every target (#4712, #4715, #4717).
            _ => null),
        new(
            "Scene.SetTile with remembered cells crowding a column no camera streams",
            Program("", CollectiblePrograms.MapFileName, """bool set = Scene.SetTile(0, 0, "sky");"""),
            () => NarrowRememberedColumnDirectory.Value,
            _ => null),
        new(
            "Scene.Collect in a scene taller than the camera redraws collected tiles in",
            FollowGame(FollowCollect),
            () => NarrowTallDirectory.Value,
            target => target switch
            {
                "Game Boy" => "Scene.Collect collects tiles of a scene 40 tiles tall; the Game Boy camera redraws collected tiles in a scene at most 32 tiles tall or wider than 32 tiles, so make the scene at most 32 tiles tall or wider than 32 tiles.",
                "NES" => null,
                _ => null,
            })
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, "Scene.Collect(spot.x, spot.y, 8, 8, TileKind.Coin)"),
        },
        new(
            "Scene.Collect and Scene.SetTile in a scene taller than the screen that no camera scrolls",
            Collect("""u8 coins = (u8)Scene.Collect(80, 48, 16, 16, TileKind.Coin); bool set = Scene.SetTile(0, 0, "sky");"""),
            () => NarrowTallDirectory.Value,
            _ => null),
        new(
            "Scene.SetTile in a scene taller than the camera redraws changed tiles in",
            FollowGame(FollowSetTile),
            () => NarrowTallDirectory.Value,
            target => target switch
            {
                "Game Boy" => "Scene.SetTile changes tiles of a scene 40 tiles tall; the Game Boy camera redraws changed tiles in a scene at most 32 tiles tall or wider than 32 tiles, so make the scene at most 32 tiles tall or wider than 32 tiles.",
                "NES" => null,
                _ => null,
            })
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, """Scene.SetTile(spot.x, spot.y, "sky")"""),
        },
        // A cell's row is a byte on every target, so a scene of more rows is refused whether or not a camera scrolls
        // it (#1691), instead of leaving the cells past the 256th out of reach.
        new(
            "Scene.Collect in a scene taller than 256 rows of 8x8 tiles",
            Collect("u8 coins = (u8)Scene.Collect(0, 2064, 16, 16, TileKind.Coin);"),
            () => OverTallDirectory.Value,
            _ => "Tiled map 'collectibles.tmj' is 260 tiles of 8x8 tall, and Scene.Collect finds a cell in the first 256 rows of a scene; make the scene at most 256 tiles of 8x8 tall.")
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "Scene.Collect(0, 2064, 16, 16, TileKind.Coin)"),
            MapNote = CollectiblePrograms.MapFileName,
        },
        new(
            "Scene.SetTile in a scene taller than 256 rows of 8x8 tiles",
            Collect("""bool set = Scene.SetTile(16, 2064, "sky");"""),
            () => OverTallDirectory.Value,
            _ => "Tiled map 'collectibles.tmj' is 260 tiles of 8x8 tall, and Scene.SetTile finds a cell in the first 256 rows of a scene; make the scene at most 256 tiles of 8x8 tall.")
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "Scene.SetTile(16, 2064, \"sky\")"),
            MapNote = CollectiblePrograms.MapFileName,
        },
        // Scene.Collect takes the cells of a scene, so a program that shows none is refused at the call (#4638).
        new(
            "Scene.Collect in a program that shows no scene",
            """
            enum TileKind { None, Coin }
            void Main()
            {
                u8 coins = (u8)Scene.Collect(0, 0, 16, 16, TileKind.Coin);
                while (true) { }
            }
            """,
            () => CollectiblePrograms.QueueWorldDirectory,
            _ => "Scene.Collect changes the tiles of a scene, and the program shows none; load one from a Tiled map.")
        {
            AtSource = (RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, "Scene.Collect(0, 0, 16, 16, TileKind.Coin)"),
        },
        // A scene of Scene.Map is a scene too, whose cells hold no kind, so a collect in it takes nothing and builds.
        new(
            "Scene.Collect in a scene of Scene.Map",
            """
            enum TileKind { None, Coin }
            void Main()
            {
                Scene.Column(0, 0, 4);
                Scene.Map(1, 11, 2);
                u8 coins = (u8)Scene.Collect(0, 0, 16, 16, TileKind.Coin);
                while (true) { }
            }
            """,
            () => CollectiblePrograms.QueueWorldDirectory,
            _ => null),
    ];

    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var conformanceCase in All)
            {
                names.Add(conformanceCase.Name);
            }

            return names;
        }
    }

    public static WorldRedrawConformanceCase Named(string name) => All.Single(conformanceCase => conformanceCase.Name == name);

    /// <summary>
    /// Builds the case's program on a target and checks that it fails with the target's message, with a note at the map where
    /// the case names one (<see cref="WorldRedrawConformanceCase.MapNote"/>) and at the program's text with its code where it
    /// names that (<see cref="WorldRedrawConformanceCase.AtSource"/>), or builds.
    /// </summary>
    public static void Assert(WorldRedrawConformanceCase conformanceCase, string target, Action<string, string> build)
    {
        if (conformanceCase.Rejection(target) is not { } rejection)
        {
            build(conformanceCase.Source, conformanceCase.Directory());
            return;
        }

        var error = Xunit.Assert.ThrowsAny<Exception>(() => build(conformanceCase.Source, conformanceCase.Directory()));
        Xunit.Assert.True(
            error.Message.Contains(rejection, StringComparison.Ordinal),
            $"{target} rejected '{conformanceCase.Name}' with '{error.Message}', expected a message containing '{rejection}'.");
        if (conformanceCase.MapNote is { } map)
        {
            var diagnostic = Xunit.Assert.Single(Xunit.Assert.IsType<RetroSharp.Core.CompilerDiagnosticException>(error).Diagnostics);
            Xunit.Assert.Contains(diagnostic.Notes, note => Path.GetFileName(note.Location.Document?.Path) == map);
        }

        if (conformanceCase.AtSource is var (code, text))
        {
            var located = Xunit.Assert.IsType<RetroSharp.Core.CompilerDiagnosticException>(error);
            DiagnosticAssert.Located(located, code, located.Diagnostics[0].Location.Document!.Text, text);
        }
    }
}
