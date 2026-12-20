namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// Camera.Init and Camera.VerticalScrollMax refuse alike on every target, with the one text of
/// <c>SdkCameraInit</c> (#1850), a camera call compiles wherever it stands in the source against a Camera.Init
/// anywhere in the program (#1859), and a program that names no Camera.Init has the camera over its scene (#1717):
/// the Game Boy, NES and Master System test projects each run every case. Only the numbers differ, as each target's
/// screen shows its own number of rows and its background holds its own.
/// </summary>
internal static class CameraSetupConformanceCases
{
    private static string Program(int rows, string camera, string afterQuery = "", int streamY = 0, string? flags = null) => $$"""
        void Main()
        {
            Video.Init();
            Scene.Column(0, {{Cells(rows)}});
            Scene.Flags(0, {{flags ?? Cells(rows)}});
            Scene.Map(1, {{streamY}}, {{rows}});
            {{camera}}
            i16 observed = Camera.VerticalScrollMax();
            {{afterQuery}}
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private static string Cells(int rows) => string.Join(", ", Enumerable.Repeat(0, rows));

    // A world 32 columns wide and 4 rows tall, as wide as the widest screen so that the camera starts at X 0 on every
    // target (#3524), whose column 1 holds a hazard on row 1: a hazard box at screen X 0 tells a camera at X 8 (a hit)
    // from one at X 0 (a miss).
    private const string Strip = """
        Scene.Column(0, 1, 1, 1, 1);
        Scene.Column(1, 1, 1, 1, 1);
        Scene.Column(2, 1, 1, 1, 1);
        Scene.Column(3, 1, 1, 1, 1);
        Scene.Flags(1, 0, 2, 0, 0);
        Scene.Map(32, 0, 4);
        """;

    // A program over Strip that moves the camera to X 8 a frame at a time, wherever that falls against Camera.Init.
    private static string OverStrip(string body) => $$"""
        void MoveTo(i16 x)
        {
            u8 frames = 0;
            while (frames < 4) { Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
        }

        void Main()
        {
            Video.Init();
            {{Strip}}
            {{body}}
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    private const string AtEight = "Camera.AabbTiles(0, 8, 8, 8, 2)";

    private const string TooTall = "which exceeds its 8-bit result; use a scene, or a Camera.Init height, of at most";

    /// <summary>
    /// The case of a HUD of two rows over a scene of 30 rows that no camera moves (#3237): the playfield is the screen less
    /// the HUD's rows, so <c>Viewport.Height</c> is 16 pixels less, and the camera stops with the scene's last row on the
    /// playfield's last, above the HUD: 128 and 112 on the Game Boy and the Game Gear, whose screens show 18 rows.
    /// </summary>
    public const string HudPlayfieldCase = "A HUD's rows are not playfield: the viewport and the camera's vertical limit leave them out";

    // The directory of the HUD case: a scene of 32x30 sky cells of samples/shared/tile-pieces, level.tmj, beside
    // samples/text-print's font.
    private static readonly Lazy<string> HudFiles = new(() => RuntimeTilemapSetCases.WithFont(
        CollectiblePrograms.Worlds("tile-pieces", 8, 32, 30, ("level.tmj", Enumerable.Repeat(1, 32 * 30).ToArray(), null))));

    // A scene of 80x40 sky cells beside the font, for the HUD case whose camera moves: wider than the NES's name tables,
    // so its camera, which moves both axes, streams columns, as runner's does.
    private static readonly Lazy<string> TallHudFiles = new(() => RuntimeTilemapSetCases.WithFont(
        CollectiblePrograms.Worlds("tile-pieces", 8, 80, 40, ("level.tmj", Enumerable.Repeat(1, 80 * 40).ToArray(), null))));

    // A scene of 32x60 sky cells beside the font: the NES's four-screen name tables hold it whole.
    private static readonly Lazy<string> DeepHudFiles = new(() => RuntimeTilemapSetCases.WithFont(
        CollectiblePrograms.Worlds("tile-pieces", 8, 32, 60, ("level.tmj", Enumerable.Repeat(1, 32 * 60).ToArray(), null))));

    public static IReadOnlyList<ConformanceCase> All { get; } =
    [
        // A HUD of one row over 40 rows (#3393): the camera put at the limit walks to it, 23, 12 and 17 rows past the
        // playfield's 17, 28 (the NES's HUD stands above row 29, #3477) and 23. The walk stopped at the screen's bottom instead on the NES, 80, short of the
        // limit Camera.Follow settles on, so runner with a HUD never showed its picture.
        new(
            "The camera under a HUD walks down to the playfield's limit",
            """
            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Hud.Print(Ui, 0, 0, "A");
                i16 observed = Camera.VerticalScrollMax();
                u8 frames = 0;
                i16 left = 0;
                while (frames < 40) { Camera.SetPosition(left, observed); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 y = Camera.Y();
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """,
            ConformanceOutcome.Leaves("observed=184 y=184"),
            ConformanceOutcome.Leaves("observed=96 y=96"),
            ConformanceOutcome.Leaves("observed=136 y=136"))
        {
            Worlds = TallHudFiles,
        },
        // A HUD of two rows over 60 rows (#3393): the NES's camera Y over its 30-row screen would stop at 240, in a byte,
        // and over its 27-row playfield it stops at 264, past one, so the NES keeps it in a word; the camera walks to 256
        // on every target.
        new(
            "The camera under a HUD takes a word Y where the playfield's limit passes a byte",
            """
            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Hud.Print(Ui, 0, 0, "A");
                Hud.Print(Ui, 0, 1, "B");
                u8 frames = 0;
                while (frames < 40) { Camera.SetPosition(0, 256); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 y = Camera.Y();
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """,
            ConformanceOutcome.Leaves("y=256"),
            ConformanceOutcome.Leaves("y=256"),
            ConformanceOutcome.Leaves("y=256"))
        {
            Worlds = DeepHudFiles,
        },
        // Without the HUD, the camera over 30 rows stops at 96, 0 and 48 pixels below the Game Boy's 18, the NES's 30 and
        // the Master System's 24 visible rows; the HUD's two rows take 16 pixels more, and on the NES row 29 below them,
        // which a television may crop, 8 more (#3477).
        new(
            HudPlayfieldCase,
            """
            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Hud.Print(Ui, 0, 1, "A");
                i16 height = Viewport.Height;
                i16 observed = Camera.VerticalScrollMax();
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """,
            ConformanceOutcome.Leaves("height=128 observed=112"),
            ConformanceOutcome.Leaves("height=216 observed=24"),
            ConformanceOutcome.Leaves("height=176 observed=64"))
        {
            Worlds = HudFiles,
        },
        // 40 rows and no Camera.Init: a camera nothing moves covers the rows the background holds from the scene's row,
        // 32 on the Game Boy and 30 on the NES, and the Master System's covers the scene, so the limit is 112, 0 and
        // 128 pixels below their 18, 30 and 24 visible rows.
        new(
            "The vertical scroll limit of a camera nothing moves answers from the band the scene gives it",
            Program(40, string.Empty),
            ConformanceOutcome.Leaves("observed=112"),
            ConformanceOutcome.Leaves("observed=0"),
            ConformanceOutcome.Leaves("observed=128")),
        // A camera that moves down streams the scene's rows, so with no Camera.Init it names the scene's 40 rows on
        // every target, as Camera.Init(1, 0, 40) does.
        new(
            "A camera that moves with no Camera.Init covers the scene and answers its limit from it",
            Program(40, "Camera.SetPosition(0, 1);"),
            ConformanceOutcome.Leaves("observed=176"),
            ConformanceOutcome.Leaves("observed=80"),
            ConformanceOutcome.Leaves("observed=128")),
        // 49 rows, which the camera never streams: with no Camera.Init it covers the 32 and 30 rows the Game Boy's and
        // the NES's backgrounds hold, which a Camera.Init naming all 49 cannot (the case below).
        new(
            "A camera with no Camera.Init that never moves down covers the rows the background holds",
            Program(49, "Camera.SetPosition(1, 0);"),
            ConformanceOutcome.Leaves("observed=112"),
            ConformanceOutcome.Leaves("observed=0"),
            ConformanceOutcome.Leaves("observed=200")),
        new(
            "A camera move in a program with no scene is refused",
            """
            void Main()
            {
                Video.Init();
                Camera.SetPosition(8, 0);
                u8 done = 1;
                while (true) { Video.WaitVBlank(); Camera.Apply(); }
            }
            """,
            ConformanceOutcome.Rejects(
                "The camera moves over a scene, and the program declares none; declare one with Scene.Column and Scene.Map, or load one with Scene.Load.")),
        // A move with no Camera.Init moves the camera the boot set up over the scene (#1717).
        new(
            "A camera move with no Camera.Init moves the camera over the scene",
            OverStrip($"i16 started = {AtEight}; MoveTo(8); i16 moved = {AtEight};"),
            ConformanceOutcome.Leaves("started=0 moved=1")),
        // 56 rows, which the camera streams as it moves down: 304 pixels below the Game Boy's 18 visible rows and 256
        // below the Master System's 24, past the byte the answer is; 208 below the NES's 30, within it. The NES never
        // refuses here, as its four-screen band holds 60 rows at most, which stops its camera at 240 pixels.
        new(
            "A scene too tall for the vertical scroll limit's byte is refused",
            Program(56, "Camera.Init(1, 0, 56); Camera.SetPosition(0, 1);"),
            ConformanceOutcome.Rejects($"Camera.VerticalScrollMax() would be 304px, {TooTall} 49 rows."),
            ConformanceOutcome.Leaves("observed=208"),
            ConformanceOutcome.Rejects($"Camera.VerticalScrollMax() would be 256px, {TooTall} 55 rows.")),
        // A band that starts at row 10 and names 40 rows reaches row 50: the Game Boy's advice subtracts the start row.
        new(
            "A band starting below row 0 too tall for the vertical scroll limit's byte is refused",
            Program(40, "Camera.Init(1, 10, 40); Camera.SetPosition(0, 1);", streamY: 10),
            ConformanceOutcome.Rejects("Camera.VerticalScrollMax() would be 256px, which exceeds its 8-bit result; use a Camera.Init height of at most 39 rows, as its band starts at row 10."),
            ConformanceOutcome.Leaves("observed=160"),
            ConformanceOutcome.Rejects("Target 'sms' scrolls a scene vertically only when it starts at the top row; Scene.Map starts it at row 10.")),
        // 40 rows: 176 pixels below the Game Boy's 18 visible rows, 80 below the NES's 30 and 128 below the Master
        // System's 24, answered from a Camera.Init below the query (#1859).
        new(
            "The vertical scroll limit above Camera.Init answers from it",
            Program(40, string.Empty, afterQuery: "Camera.Init(1, 0, 40); Camera.SetPosition(0, 1);"),
            ConformanceOutcome.Leaves("observed=176"),
            ConformanceOutcome.Leaves("observed=80"),
            ConformanceOutcome.Leaves("observed=128")),
        // A band that starts at row 4 over 40 rows: the camera Y that shows its last row on the screen's last row, where
        // the band ends, is 208 on the Game Boy and 112 on the NES. The Master System refuses a band that starts below
        // the top row.
        new(
            "The vertical scroll limit of a band below row 0 counts from its start row",
            Program(40, "Camera.Init(1, 4, 40); Camera.SetPosition(0, 1);", streamY: 4),
            ConformanceOutcome.Leaves("observed=208"),
            ConformanceOutcome.Leaves("observed=112"),
            ConformanceOutcome.Rejects("Target 'sms' scrolls a scene vertically only when it starts at the top row; Scene.Map starts it at row 4.")),
        new(
            "Camera.Init in a program with no scene is refused",
            """
            void Main()
            {
                Video.Init();
                Camera.Init(1, 0, 18);
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """,
            ConformanceOutcome.Rejects(
                "The camera moves over a scene, and the program declares none; declare one with Scene.Column and Scene.Map, or load one with Scene.Load.")),
        // 49 rows, which a camera that moves only across never streams: on the Game Boy and the NES they must fit the
        // background at once. The Master System's Camera.Init names rows within the world only, and answers for them.
        new(
            "A camera that never moves down names no more rows than the background holds",
            Program(49, "Camera.Init(1, 0, 49); Camera.SetPosition(1, 0);"),
            ConformanceOutcome.Rejects("Target 'gb' Camera.Init(1, 0, 49): the camera stream area must fit within the 32-row background tilemap height."),
            ConformanceOutcome.Rejects("Target 'nes' Camera.Init(1, 0, 49): the camera stream area must fit within the 30-row visible nametable height."),
            ConformanceOutcome.Leaves("observed=200")),
        new(
            "A Camera.Init argument known only at run time is refused",
            Program(18, "u8 rows = 18; rows += 1; Camera.Init(1, 0, rows);"),
            ConformanceOutcome.Rejects("Camera.Init argument 3 is not a compile-time constant integer.")),
        // A move before Camera.Init moves the camera, and Camera.Init puts it back at its start (#1859).
        new(
            "A camera move before Camera.Init moves the camera, and Camera.Init puts it at its start",
            OverStrip($"MoveTo(8); i16 moved = {AtEight}; Camera.Init(32, 0, 4); i16 started = {AtEight};"),
            ConformanceOutcome.Leaves("moved=1 started=0")),
        // A program has one camera band: a later Camera.Init restarts the camera and names the first one's band, and
        // one that names another is refused alike on every target, at that call (#3686).
        new(
            "A later Camera.Init that names another band is refused",
            OverStrip($"Camera.Init(32, 0, 4); MoveTo(8); Camera.Init(32, 0, 3); i16 started = {AtEight};"),
            ConformanceOutcome.Rejects("Camera.Init(32, 0, 3) names another band than the program's first Camera.Init(32, 0, 4)")),
        // A title screen that sets the camera up when play starts, the play branch first in the source.
        new(
            "A loop that sets the camera up when play starts, below the play branch, moves it",
            OverStrip($$"""
                u8 playing = 0;
                u8 turns = 0;
                while (turns < 2)
                {
                    if (playing == 1) { MoveTo(8); }
                    else { Camera.Init(32, 0, 4); playing = 1; }
                    turns += 1;
                }
                i16 moved = {{AtEight}};
                """),
            ConformanceOutcome.Leaves("moved=1")),
    ];

    /// <summary>
    /// A program that reads the camera and never moves it, which leaves <see cref="UnmovedCameraValues"/>: the camera
    /// stays at (0, 0), the start of a scene as wide and as tall as every screen (#3635), whatever RAM held at power-on
    /// (#1717). Each target runs it on a machine whose RAM starts non-zero, as the Game Boy's, the NES's and the Master
    /// System's do.
    /// </summary>
    public static string UnmovedCameraReads { get; } = $$"""
        void Main()
        {
            Video.Init();
            Scene.Column(0, 1, 2, {{Cells(28)}});
            Scene.Map(32, 0, 30);
            i16 x = Camera.X();
            i16 y = Camera.Y();
            u8 done = 1;
            while (true) { Video.WaitVBlank(); }
        }
        """;

    /// <summary>What <see cref="UnmovedCameraReads"/> leaves.</summary>
    public const string UnmovedCameraValues = "x=0 y=0";

    public static TheoryData<string> Names => ConformanceCase.Names(All);

    public static ConformanceCase Named(string name) => All.Single(conformanceCase => conformanceCase.Name == name);
}
