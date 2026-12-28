namespace RetroSharp.TestSupport;

using System.Text.Json;
using Xunit;

/// <summary>
/// Programs over a 4x4 Tiled world whose tiles carry game-defined kinds (#1442), which every target runs
/// alike: Scene.TileKindAt reads a tile's kind by the name the game's enum TileKind gives it, the kinds
/// leave the collision queries' answers as they were, and the walk Scene.TouchTiles answers gives each tile
/// with a kind its box covers, with the tile and the side of the box, for the game's own dispatch.
/// </summary>
/// <remarks>
/// The world, 8x8 tiles from top to bottom: sky; sky, Wind, sky, sky; Mud (solid), sky, sky, sky; ground,
/// ground, Mud (solid), ground. Ground is solid; Wind is not; no tile is a hazard or a platform.
/// </remarks>
internal static class TileKindPrograms
{
    public const string MapFileName = "kinds.tmj";

    private const string Kinds = "enum TileKind { None, Mud, Wind }";

    // gid 1 sky, 2 ground, 3 Wind (sky art), 4 Mud (ground art).
    private static readonly Lazy<string> Directory = new(() => WriteWorld(4, 4, [1, 1, 1, 1, 1, 3, 1, 1, 4, 1, 1, 1, 2, 2, 4, 2]));

    // 24x40 tiles: Wind at column 3 row 10, a ground floor on rows 38 and 39 with Mud at column 5.
    private static readonly Lazy<string> TallDirectory = new(() => WriteWorld(24, 40, Enumerable.Range(0, 24 * 40)
        .Select(cell => (Column: cell % 24, Row: cell / 24) switch
        {
            { Row: >= 38, Column: 5 } => 4,
            { Row: >= 38 } => 2,
            { Row: 10, Column: 3 } => 3,
            _ => 1,
        })
        .ToArray()));

    // 300x24 tiles, wider than the 256 columns of a byte: Wind at columns 3 and 255 of row 10, Mud at columns 256 and
    // 299 of rows 20 and 23, and Wind at column 44 of row 23, where a column read as a byte would land from 300.
    private static readonly Lazy<string> WideDirectory = new(() => WriteWorld(300, 24, Enumerable.Range(0, 300 * 24)
        .Select(cell => (Column: cell % 300, Row: cell / 300) switch
        {
            { Row: 10, Column: 3 or 255 } => 3,
            { Row: 20, Column: 256 } => 4,
            { Row: 23, Column: 299 } => 4,
            { Row: 23, Column: 44 } => 3,
            _ => 1,
        })
        .ToArray()));

    /// <summary>The directory of the world, written once per test run.</summary>
    public static string WorldDirectory => Directory.Value;

    /// <summary>
    /// The directory of a world taller than 32 rows, which the Game Boy and the NES read through their world
    /// pack's collision lookup (<see cref="PackedCollisionLookup"/>) once a camera scrolls it.
    /// </summary>
    public static string TallWorldDirectory => TallDirectory.Value;

    /// <summary>The directory of a world 300 tiles wide, whose columns from the 256th a byte cannot name.</summary>
    public static string WideWorldDirectory => WideDirectory.Value;

    // The wide world as "kinds.tmj" and, beside it as "narrow.tmj", a 40x24 one with Mud at column 3 of row 10.
    private static readonly Lazy<string> WideAndNarrowDirectory = new(() => WriteWorld(
        40, 24, [.. Enumerable.Range(0, 40 * 24).Select(cell => cell == 10 * 40 + 3 ? 4 : 1)], beside: WideDirectory.Value, fileName: "narrow.tmj"));

    /// <summary>The directory of <see cref="WideWorldDirectory"/>'s world and, beside it, a narrow one.</summary>
    public static string WideAndNarrowWorldDirectory => WideAndNarrowDirectory.Value;

    /// <summary>
    /// A game that activates the wide world, reads the kind at columns below and from 256 and past its end, activates
    /// the narrow one and reads those pixels again and a kind of its own, as <see cref="WideThenNarrowValues"/> says.
    /// </summary>
    public const string WideThenNarrowGame = """
        import RetroSharp.Portable2D;

        SceneAsset Wide = Scene.Load("kinds.tmj");
        SceneAsset Narrow = Scene.Load("narrow.tmj");

        enum TileKind { None, Mud, Wind }

        void Main()
        {
            Video.Init();
            Scene.BeginActivate(Wide);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Video.WaitVBlank();
            i16 wideWind = Scene.TileKindAt(24, 80);
            i16 wideMud = Scene.TileKindAt(2048, 160);
            i16 widePast = Scene.TileKindAt(2400, 184);
            Scene.BeginActivate(Narrow);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            Video.WaitVBlank();
            i16 narrowOwn = Scene.TileKindAt(24, 80);
            i16 narrowMud = Scene.TileKindAt(2048, 160);
            i16 narrowPast = Scene.TileKindAt(2400, 184);
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    /// <summary>What <see cref="WideThenNarrowGame"/> leaves: the narrow world has mud where the wide one has wind, and none where the wide one has mud.</summary>
    public const string WideThenNarrowValues = "wideWind=2 wideMud=1 widePast=0 narrowOwn=1 narrowMud=0 narrowPast=0";

    /// <summary>
    /// The routine of the Game Boy's world pack runtime that gives the address of a cell of its compiled collision
    /// plane, whose rows the Game Boy reads in place to tell a walk of Scene.TouchTiles which hold a kind (#3703).
    /// </summary>
    public const string CompiledCollisionAddress = "worldpack_compiled_collision_address";

    /// <summary>The routine of the Game Boy's and the NES's world pack runtime that reads a tile's flags.</summary>
    public const string PackedCollisionLookup = "worldpack_collision_lookup";

    /// <summary>
    /// A game over the tall world that reads two kinds and a solid tile every frame, and walks a box of columns 2..5
    /// and rows 9..39, which meets the Wind at row 10 and the Mud of rows 38 and 39, as <see cref="TallWorldValues"/>
    /// says.
    /// </summary>
    public const string TallWorldGame = """
        import RetroSharp.Portable2D;

        BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
        SceneAsset Level = Scene.Load("kinds.tmj");

        enum TileKind { None, Mud, Wind }

        struct Spot : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct TallGame : IGame
        {
            Spot spot;
            i16 mud;
            i16 wind;
            i16 sky;
            i16 solid;
            i16 walkKinds;
            i16 walkRows;
            u8 frames;

            void Start() { Camera.Follow(spot); }

            void Update()
            {
                frames += 1;
                spot.y = frames;
                mud = Scene.TileKindAt(40, 305);
                wind = Scene.TileKindAt(24, 80);
                sky = Scene.TileKindAt(32, 80);
                solid = Scene.AabbTiles(40, 304, 8, 8, 1);

                // The walk's answers reach the fields once it ends, so a frame that ends within it reads a whole walk.
                i16 kinds = 0;
                i16 rows = 0;
                TileTouch touch = Scene.TouchTiles(16, 72, 32, 248);
                while (touch.Next())
                {
                    kinds = kinds * 4 + touch.kind;
                    rows += touch.contact.row;
                }
                walkKinds = kinds;
                walkRows = rows;
            }

            void Draw() { }
        }

        void Main()
        {
            TallGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>What <see cref="TallWorldGame"/> leaves once it has run a few frames.</summary>
    public const string TallWorldValues = "game.mud=1 game.wind=2 game.sky=0 game.solid=1 game.walkKinds=37 game.walkRows=87";

    /// <summary>
    /// A game over the wide world that reads the kind under pixels of columns below 256, at 255 and 256, at the last
    /// column and past it, and walks a box of columns 254..256 and rows 9..20, which meets the Wind at column 255 and
    /// the Mud at column 256, as <see cref="WideWorldValues"/> says.
    /// </summary>
    public const string WideWorldGame = """
        import RetroSharp.Portable2D;

        BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
        SceneAsset Level = Scene.Load("kinds.tmj");

        enum TileKind { None, Mud, Wind }

        struct Spot : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct WideGame : IGame
        {
            Spot spot;
            i16 windLow;
            i16 windLast255;
            i16 mudFirst256;
            i16 mudLast;
            i16 skyAt256;
            i16 pastEnd;
            i16 walkKinds;
            i16 walkColumns;
            u8 frames;

            void Start() { Camera.Follow(spot); }

            void Update()
            {
                frames += 1;
                spot.x = frames;
                windLow = Scene.TileKindAt(24, 80);
                windLast255 = Scene.TileKindAt(2040, 80);
                mudFirst256 = Scene.TileKindAt(2048, 160);
                mudLast = Scene.TileKindAt(2392, 184);
                skyAt256 = Scene.TileKindAt(2048, 80);
                pastEnd = Scene.TileKindAt(2400, 184);

                // The walk's answers reach the fields once it ends, so a frame that ends within it reads a whole walk.
                i16 kinds = 0;
                i16 columns = 0;
                TileTouch touch = Scene.TouchTiles(2032, 72, 24, 96);
                while (touch.Next())
                {
                    kinds = kinds * 4 + touch.kind;
                    columns = columns * 16 + (touch.contact.column - 250);
                }
                walkKinds = kinds;
                walkColumns = columns;
            }

            void Draw() { }
        }

        void Main()
        {
            WideGame game;
            Game.Run(ref game);
        }
        """;

    /// <summary>What <see cref="WideWorldGame"/> leaves once it has run a few frames.</summary>
    public const string WideWorldValues = "game.windLow=2 game.windLast255=2 game.mudFirst256=1 game.mudLast=1 game.skyAt256=0 game.pastEnd=0 game.walkKinds=9 game.walkColumns=86";

    /// <summary>Checks <paramref name="values"/> through a target's reader of the game's variables.</summary>
    public static void AssertWorldValues(string target, Func<string, int> value, string values = TallWorldValues)
    {
        foreach (var (name, expected) in CodegenRun<object>.Expectations(values))
        {
            Xunit.Assert.True(value(name) == expected, $"{target}: {name} is {value(name)}, not {expected}.");
        }
    }

    // 12x3 tiles of sky with Wind at column 2 of row 0, Mud at columns 2 and 9 of row 1 and Wind at column 11 of row 2.
    private static readonly Lazy<string> SpreadDirectory = new(() => WriteWorld(12, 3, Enumerable.Range(0, 12 * 3)
        .Select(cell => cell switch { 2 or 24 + 11 => 3, 12 + 2 or 12 + 9 => 4, _ => 1 })
        .ToArray()));

    // 2x2 tiles of sky with Wind at column 1 row 0: kinds and no collision flag.
    private static readonly Lazy<string> KindOnlyDirectory = new(() => WriteWorld(2, 2, [1, 3, 1, 1]));

    /// <summary>A program and the values it leaves on every target, over the world it names, the 4x4 one by default.</summary>
    public sealed record Case(string Name, string Source, string Values, Func<string>? World = null)
    {
        public string Directory => World?.Invoke() ?? WorldDirectory;

        public override string ToString() => Name;
    }

    public static IReadOnlyList<Case> All { get; } =
    [
        new(
            "Scene.TileKindAt reads each tile's kind by name, also as an index, and the kinds leave the collision queries as they were",
            Program(
                "const u8 Points[] = [5, 7, 9];",
                """
                i16 left = -1;
                i16 mud = Scene.TileKindAt(0, 16);
                u8 mudPoints = Points[(u8)Scene.TileKindAt(0, 16)];
                i16 wind = Scene.TileKindAt(15, 8);
                i16 ground = Scene.TileKindAt(24, 24);
                i16 floorMud = Scene.TileKindAt(20, 31);
                i16 outsideLeft = Scene.TileKindAt(left, 16);
                i16 outsideBelow = Scene.TileKindAt(0, 32);
                bool isMud = Scene.TileKindAt(0, 16) == TileKind.Mud;
                bool isWind = Scene.TileKindAt(8, 8) == TileKind.Wind;
                i16 solidMud = Scene.AabbTiles(0, 16, 8, 8, 1);
                i16 solidWind = Scene.AabbTiles(8, 8, 8, 8, 1);
                i16 hazard = Scene.AabbTiles(0, 0, 32, 32, 2);
                i16 platform = Scene.AabbTiles(0, 0, 32, 32, 4);
                i16 mudTop = Scene.AabbHitTop(0, 0, 8, 32, 1);
                i16 floorTop = Scene.AabbHitTop(16, 0, 8, 32, 1);
                """),
            // Mud is 1 and Wind 2, their positions in TileKind; Wind's code (2 << 3) never answers a query for
            // the hazard flag (2), nor Mud's (1 << 3) one for the solid flag alone.
            "mud=1 mudPoints=7 wind=2 ground=0 floorMud=1 outsideLeft=0 outsideBelow=0 isMud=1 isWind=1 "
            + "solidMud=1 solidWind=0 hazard=0 platform=0 mudTop=16 floorTop=24"),
        new(
            "Scene.TouchTiles walks each tile with a kind its box covers, with the tile and the side that touches it",
            Program(
                Handlers,
                """
                Body body;
                Touch(ref body, 0, 8, 16, 24);
                u8 firstMud = body.mud;
                u8 firstSide = body.mudSide;
                i16 firstColumn = body.mudColumn;
                i16 firstRow = body.mudRow;
                u8 topWind = body.windSide;
                Touch(ref body, 0, 0, 16, 24);
                u8 rightWind = body.windSide;
                Touch(ref body, 0, 0, 24, 24);
                u8 insideWind = body.windSide;
                Touch(ref body, 9, 17, 16, 15);
                Touch(ref body, -4, -4, 8, 8);
                Touch(ref body, 40, 40, 8, 8);
                i16 solidAfter = Scene.AabbTiles(0, 16, 8, 8, 1);
                i16 topAfter = Scene.AabbHitTop(0, 0, 8, 32, 1);
                """),
            // The first box covers columns 0..1 and rows 1..3: the Wind in its top row (Top, 1) and the Mud on
            // its left column (Left, 3). The next two cover rows 0..2, so the Wind lies in the second's last
            // column (Right, 4) and strictly inside the third (Inside, 0), and the Mud in their bottom row. The
            // fourth, unaligned, covers columns 1..3 and rows 2..3: the floor's Mud in its bottom row (Bottom,
            // 2). The last two lie outside the world.
            "firstMud=1 firstSide=3 firstColumn=0 firstRow=2 topWind=1 rightWind=4 insideWind=0 "
            + "body.mud=4 body.mudSide=2 body.mudColumn=2 body.mudRow=3 body.wind=3 solidAfter=1 topAfter=16"),
        new(
            "Scene.TouchTiles touches nothing with an empty box, and ends at the far end of the coordinates",
            Program(
                Handlers,
                """
                Body body;
                i16 none = 0;
                i16 back = -2;
                Touch(ref body, 4, 12, 0, 24);
                Touch(ref body, 4, 12, 16, 0);
                Touch(ref body, 4, 12, -2, 24);
                Touch(ref body, 4, 12, none, 24);
                Touch(ref body, 4, 12, back, 24);
                Touch(ref body, 4, 12, 16, none);
                Touch(ref body, 32760, 0, 8, 8);
                Touch(ref body, 0, 32760, 8, 8);
                Touch(ref body, 32764, 32764, 16, 16);
                u8 walked = 1;
                """),
            // Each of the first six boxes starts inside a tile, so it would reach the Mud or the Wind if its
            // empty or negative size were walked; the last three end at or past 32767, where a walk that stepped
            // its coordinate past the box's end would wrap and never stop.
            "body.mud=0 body.wind=0 walked=1"),
        new(
            "a game's 31st kind keeps every bit of its code",
            Program(
                "enum TileKind { None, " + string.Concat(Enumerable.Range(1, 29).Select(kind => $"Other{kind}, ")) + "Mud, Wind }",
                "",
                """
                i16 mud = Scene.TileKindAt(0, 16);
                i16 wind = Scene.TileKindAt(8, 8);
                bool isWind = Scene.TileKindAt(8, 8) == TileKind.Wind;
                i16 solidMud = Scene.AabbTiles(0, 16, 8, 8, 1);
                i16 solidWind = Scene.AabbTiles(8, 8, 8, 8, 7);
                """),
            // Wind's code, 31, fills bits 3..7 and none of the flags.
            "mud=30 wind=31 isWind=1 solidMud=1 solidWind=0"),
        new(
            "a scene whose tiles carry kinds and no collision flag answers its kinds",
            Program(
                "",
                """
                i16 wind = Scene.TileKindAt(8, 0);
                i16 sky = Scene.TileKindAt(0, 0);
                i16 solid = Scene.AabbTiles(0, 0, 16, 16, 7);
                """),
            "wind=2 sky=0 solid=0",
            () => KindOnlyDirectory.Value),
        new(
            "Scene.TouchTiles walks its box row by row from the top and left to right, past the rows and tiles without a kind",
            Program(
                "",
                """
                i16 kinds = 0;
                i16 cells = 0;
                i16 sides = 0;
                TileTouch touch = Scene.TouchTiles(0, 0, 32, 32);
                while (touch.Next())
                {
                    kinds = kinds * 4 + touch.kind;
                    cells = cells * 16 + touch.contact.column * 4 + touch.contact.row;
                    sides = sides * 8 + (u8)touch.contact.side;
                }
                i16 last = touch.kind;
                bool again = touch.Next();
                """),
            // The box is the world: the Wind (2) at column 1 of row 1, strictly inside (0); the Mud (1) at column 0
            // of row 2, in its first column (Left, 3); and the floor's Mud at column 2 of row 3, in its last row
            // (Bottom, 2). The first row has no kind, the Wind is followed by two tiles without one in its row, and
            // the walk's end leaves no kind and stays ended.
            "kinds=37 cells=1323 sides=26 last=0 again=0"),
        new(
            "Scene.TouchTiles walks the tiles of a box that reaches past every edge of the scene, and none outside it",
            Program(
                "",
                """
                i16 kinds = 0;
                i16 cells = 0;
                i16 sides = 0;
                u8 touched = 0;
                TileTouch touch = Scene.TouchTiles(-12, -12, 60, 60);
                while (touch.Next())
                {
                    touched += 1;
                    kinds = kinds * 4 + touch.kind;
                    cells = cells * 16 + touch.contact.column * 4 + touch.contact.row;
                    sides = sides * 8 + (u8)touch.contact.side;
                }
                """),
            // The box covers columns and rows -2..5, two tiles past the scene each way: the same three tiles, at
            // their columns and rows in the scene, all strictly inside the box.
            "touched=3 kinds=37 cells=1323 sides=0"),
        new(
            "two walks of Scene.TouchTiles alive at once each keep their own place",
            Program(
                """
                u8 Count(i16 x, i16 y, i16 width, i16 height)
                {
                    u8 count = 0;
                    TileTouch inner = Scene.TouchTiles(x, y, width, height);
                    while (inner.Next()) { count += 1; }
                    return count;
                }
                """,
                """
                i16 kinds = 0;
                u8 inside = 0;
                TileTouch outer = Scene.TouchTiles(0, 0, 32, 32);
                while (outer.Next())
                {
                    kinds = kinds * 4 + outer.kind;
                    inside += Count(0, 8, 16, 16);
                }
                """),
            // The outer walk meets the same three tiles in order while, at each, another walk over columns 0..1 of
            // rows 1..2 counts the Wind and the first Mud.
            "kinds=37 inside=6"),
        new(
            "Scene.TouchTiles meets the tiles of a wide box from left of the scene, in its first columns and past its eighth",
            Program(
                "",
                """
                i16 kinds = 0;
                i16 columns = 0;
                i16 sides = 0;
                TileTouch touch = Scene.TouchTiles(-16, 0, 112, 16);
                while (touch.Next())
                {
                    kinds = kinds * 4 + touch.kind;
                    columns = columns * 16 + touch.contact.column;
                    sides = sides * 8 + (u8)touch.contact.side;
                }
                i16 far = 0;
                TileTouch farTouch = Scene.TouchTiles(0, 16, 96, 8);
                while (farTouch.Next()) { far = far * 16 + farTouch.contact.column; }
                """),
            // The box covers columns -2..11 of rows 0..1: the Wind (2) at column 2, the box's fifth, in its top row
            // (Top, 1), then in its bottom row (Bottom, 2) the Mud (1) below it and the Mud at column 9, its twelfth,
            // past the eighth and after the first tile with a kind of its row (#4773). The last box covers columns 0..11
            // of row 2, whose one kind, the Wind at column 11, lies past its eighth.
            "kinds=37 columns=553 sides=82 far=11",
            () => SpreadDirectory.Value),
    ];

    public static TheoryData<string> Names
    {
        get
        {
            var names = new TheoryData<string>();
            foreach (var program in All)
            {
                names.Add(program.Name);
            }

            return names;
        }
    }

    public static Case Named(string name) => All.Single(program => program.Name == name);

    /// <summary>Runs the program on a target, built over the world, and checks its values.</summary>
    public static void Assert<TMachine>(Case program, Func<string, string, CodegenRun<TMachine>> run) =>
        run(program.Source, program.Directory).AssertValues(program.Values);

    private const string Handlers = """
        struct Body
        {
            u8 mud;
            u8 wind;
            u8 mudSide;
            u8 windSide;
            i16 mudColumn;
            i16 mudRow;
        }

        void OnTouchMud(ref Body body, TileContact contact)
        {
            body.mud += 1;
            body.mudSide = (u8)contact.side;
            body.mudColumn = contact.column;
            body.mudRow = contact.row;
        }

        void OnTouchWind(ref Body body, TileContact contact)
        {
            body.wind += 1;
            body.windSide = (u8)contact.side;
        }

        // The game's dispatch over the walk Scene.TouchTiles answers.
        inline void Touch(ref Body body, i16 x, i16 y, i16 width, i16 height)
        {
            TileTouch touch = Scene.TouchTiles(x, y, width, height);
            while (touch.Next())
            {
                if (touch.kind == TileKind.Mud) { OnTouchMud(ref body, touch.contact); }
                else if (touch.kind == TileKind.Wind) { OnTouchWind(ref body, touch.contact); }
            }
        }
        """;

    private static string Program(string declarations, string body) => Program(Kinds, declarations, body);

    private static string Program(string kinds, string declarations, string body) => $$"""
        {{kinds}}

        {{declarations}}

        void Main()
        {
            Scene.Load("{{MapFileName}}");
            {{body}}
            u8 done = 1;
            while (true) { }
        }
        """;

    private static string WriteWorld(int width, int height, int[] data, string? beside = null, string fileName = MapFileName)
    {
        var tiles = Path.Combine(TestRepository.Root(), "samples", "shared", "managed-world", "tiles.png");
        object Tileset(int firstGid, string name, object[] tileProperties) => new
        {
            firstgid = firstGid,
            name,
            tilewidth = 8,
            tileheight = 8,
            tilecount = 2,
            columns = 2,
            image = tiles,
            imagewidth = 16,
            imageheight = 8,
            tiles = tileProperties,
        };
        object Property(string name, string value) => new { name, type = "string", value };

        var map = new
        {
            type = "map",
            version = "1.10",
            orientation = "orthogonal",
            renderorder = "right-down",
            infinite = false,
            width,
            height,
            tilewidth = 8,
            tileheight = 8,
            properties = new[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
            tilesets = new[]
            {
                Tileset(1, "ground", [new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") } }]),
                Tileset(3, "kinds",
                [
                    new { id = 0, properties = new[] { Property("kind", "Wind") } },
                    new { id = 1, properties = new[] { Property("kind", "Mud"), Property("retrosharpCollision", "Solid") } },
                ]),
            },
            layers = new[]
            {
                new
                {
                    id = 1,
                    name = "scene",
                    type = "tilelayer",
                    width,
                    height,
                    x = 0,
                    y = 0,
                    opacity = 1,
                    visible = true,
                    data,
                },
            },
        };

        // One directory per world, named by its content, so the test process writes it once and its classes share it;
        // the file is written whole and moved into place, so a reader never sees half.
        var json = JsonSerializer.Serialize(map);
        var name = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)))[..16];
        var directory = beside ?? Path.Combine(TestTemp.Directory("tile-kinds"), name);
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path) || File.ReadAllText(path) != json)
        {
            System.IO.Directory.CreateDirectory(directory);
            var written = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            File.WriteAllText(written, json);
            File.Move(written, path, overwrite: true);
        }

        return directory;
    }
}
