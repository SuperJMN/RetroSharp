namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A setup call, such as Palette.Set or Tilemap.Fill, declares what the program draws when it starts, so it works at
/// the top level of Main or Start, or in a helper called there; anywhere else (an if, a loop, Update or Draw, or a
/// helper called from there) it fails the build with one diagnostic, the same on every target, that names the call,
/// what takes it out of setup and where to write it, in a managed game and in a program with its own loop alike
/// (#2380); for a colors call it points to Screen.Play (#2395). Tilemap.Set runs anywhere. An if whose condition is a
/// compile-time constant, once a helper's arguments are substituted, is no if or loop: its arms stand in its position
/// (#2391). Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class SetupCallPositionTests
{
    private const string InGame = "is setup, which the program draws once when it starts, so it works only at the top level of Main or Start or in a helper called there, not inside an if, a loop, Update or Draw; move it to the top level of Start";

    private const string InMain = "is setup, which the program draws once when it starts, so it works only at the top level of Main or in a helper called there, not inside an if or a loop; move it to the top level of Main";

    // A colors call points to the screen effects, which change the colors while the game runs (#2395).
    private const string Colors = ", or use Screen.Play with Effect.FadeOut, Effect.FadeIn or Effect.Flash to change the colors later, or draw a sprite with effect: Effect.Blink to make it blink";

    internal abstract ITargetUnderTest Target { get; }

    // The program, and the diagnostic, which names the setup call, the function holding it and what takes it out of
    // setup.
    public static TheoryData<string, string> OutOfSetup => new()
    {
        { Game("", "if (frames == 5) { Palette.Set(0, 0); }"), $"'Palette.Set(0, 0)' in function 'Update' {InGame}{Colors}." },
        { Game("for (u8 i = 0; i < 2; i += 1) { Tilemap.Fill(0, i, 2, 1, 1); }", ""), $"'Tilemap.Fill(0, i, 2, 1, 1)' in function 'Start' inside an if or a loop {InGame}, or use Tilemap.Set for cells written later." },
        { Game("Palette.Set(0, 0); if (frames == 0) { Palette.Set(1, 0); }", ""), $"'Palette.Set(1, 0)' in function 'Start' inside an if or a loop {InGame}{Colors}." },
        { Game("if (frames == 0) { Palette.Sprite(0, 0, 1, 2, 3); }", ""), $"'Palette.Sprite(0, 0, 1, 2, 3)' in function 'Start' inside an if or a loop {InGame}{Colors}." },
        { Game("", "if (frames == 5) { Palette.Background(0, 0, 1, 2, 3); }"), $"'Palette.Background(0, 0, 1, 2, 3)' in function 'Update' {InGame}{Colors}." },
        { Game("if (frames == 0) { Shade(); }", ""), $"'Palette.Set(1, 0)' in function 'Shade', called from an if or a loop in 'Start', {InGame}{Colors}." },
        { Game("Shade();", "if (frames == 5) { Shade(); }"), $"'Palette.Set(1, 0)' in function 'Shade', called from 'Update', {InGame}{Colors}." },
        { Game("if (frames == 0) { Tint(2); }", ""), $"'Palette.Set(1, c)' in function 'Tint', called from an if or a loop in 'Start', {InGame}{Colors}." },
        { Game("Tilemap.Fill(0, 3, 2, 1, 1); if (frames == 0) { for (u8 i = 0; i < 2; i += 1) { Tilemap.Fill(i, 0, 2, 1, 1); } }", ""), $"'Tilemap.Fill(i, 0, 2, 1, 1)' in function 'Start' inside an if or a loop {InGame}, or use Tilemap.Set for cells written later." },
        { Game("if (frames == 0) { Palette.Set(1, Pick(frames)); }", ""), $"'Palette.Set(1, Pick(frames))' in function 'Start' inside an if or a loop {InGame}{Colors}." },
        // An if a constant decides is no if, and the arm it excludes is checked as written, where the if stands (#2880,
        // #2391); the message quotes the call the author wrote, counted in source order across both arms.
        { Game("if (Off) { Palette.Set(1, 0); } else { for (u8 i = 0; i < 2; i += 1) { Palette.Set(0, i); } }", ""), $"'Palette.Set(0, i)' in function 'Start' inside an if or a loop {InGame}{Colors}." },
        { Game("if (Off) { for (u8 i = 0; i < 2; i += 1) { Palette.Set(0, 0); } }", ""), $"'Palette.Set(0, 0)' in function 'Start' inside an if or a loop {InGame}{Colors}." },
        { Game("for (u8 i = 0; i < 2; i += 1) { if (Off) { Palette.Set(0, i); } }", ""), $"'Palette.Set(0, i)' in function 'Start' inside an if or a loop {InGame}{Colors}." },
        { Game("if (On) { Shade(); }", "if (On) { Shade(); }"), $"'Palette.Set(1, 0)' in function 'Shade', called from 'Update', {InGame}{Colors}." },
        { OwnLoop("Shade();"), $"'Palette.Set(1, 0)' in function 'Shade', called from an if or a loop in 'Main', {InMain}{Colors}." },
        { OwnLoop("Tilemap.Fill(0, 0, 2, 1, 1);"), $"'Tilemap.Fill(0, 0, 2, 1, 1)' in function 'Main' inside an if or a loop {InMain}, or use Tilemap.Set for cells written later." },
        // The camera's queries call extension points of the library, not Game.Run's services: the loop stays the author's.
        { OwnLoop("i16 x = Camera.X(); Tilemap.Fill(0, 0, 2, 1, 1);"), $"'Tilemap.Fill(0, 0, 2, 1, 1)' in function 'Main' inside an if or a loop {InMain}, or use Tilemap.Set for cells written later." },
    };

    [Theory]
    [MemberData(nameof(OutOfSetup))]
    public void A_setup_call_out_of_setup_position_fails_naming_the_call(string source, string expected)
    {
        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), Portable2DDiagnosticCodes.SdkCallOutsideSetup);

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The setup draws a setup call before the program runs, so an argument known only at run time fails the build at
    /// that argument, at the top level of Start and of Main alike.
    /// </summary>
    [Theory]
    [InlineData("Palette.Set(1, Pos.x);")]
    [InlineData("Tilemap.Fill(0, 0, 2, 1, Pos.x);")]
    public void A_setup_call_with_a_run_time_argument_fails_at_the_argument(string call)
    {
        DiagnosticAssert.ThrowsAt(() => Target.Compile(Game(call, "")), DiagnosticCodes.SdkArgumentNotConstant, "Pos.x");
        DiagnosticAssert.ThrowsAt(() => Target.Compile(OwnSetup(call)), DiagnosticCodes.SdkArgumentNotConstant, "Pos.x");
    }

    [Fact]
    public void Setup_calls_at_the_top_level_of_Start_and_in_a_helper_called_there_compile()
    {
        var rom = Target.Compile(Game("Palette.Set(0, 0); Shade();", ""));

        Assert.NotEmpty(rom);
    }

    /// <summary>
    /// A setup call in the arm of an if that a constant decides, at the top level of Start or of Main, the constant written
    /// as a literal, a named constant or a helper's argument, is drawn as the same call written in the if's place is, and
    /// a constant Tilemap.Set there is setup; the arm the constant excludes never runs, so a setup call there draws
    /// nothing and a write there takes nothing at run time (#2391): each program builds to the same ROM as the second.
    /// </summary>
    [Theory]
    [InlineData("if (true) { Palette.Set(1, 0); }", "Palette.Set(1, 0);")]
    [InlineData("if (On) { Palette.Set(1, 0); Tilemap.Set(2, 3, 1); }", "Palette.Set(1, 0); Tilemap.Set(2, 3, 1);")]
    [InlineData("if (Off) { Palette.Set(1, 0); } else { Tilemap.Fill(0, 3, 2, 1, 1); }", "Tilemap.Fill(0, 3, 2, 1, 1);")]
    [InlineData("Paint(true, 3); Paint(true, 4);", "Tilemap.Fill(0, 3, 2, 1, 1); Tilemap.Fill(0, 4, 2, 1, 1);")]
    [InlineData("Paint(Off, 1);", "Palette.Set(1, 0); Tilemap.Set((i16)Pos.x, 1, 9);")]
    [InlineData("Tone(true);", "Palette.Set(1, 0);")]
    public void A_setup_call_in_the_arm_a_constant_takes_is_drawn_as_written_in_its_place(string written, string drawn)
    {
        Assert.Equal(Target.Compile(Game(drawn, "")), Target.Compile(Game(written, "")));
        Assert.Equal(Target.Compile(OwnSetup(drawn)), Target.Compile(OwnSetup(written)));
    }

    [Fact]
    public void A_missing_strip_image_points_to_the_call_and_notes_the_missing_file()
    {
        const string call = """Scene.Strip("absent.png", 16, 8)""";
        var directory = TestRepository.Path("samples");
        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(OwnSetup(call + ";"), directory), DiagnosticCodes.ResourceFileInvalid, call);
        Assert.Contains("add a PNG", error.Message);
        var at = Assert.Single(error.Diagnostics[0].Notes).Location;
        Assert.True(at.IsWholeFile);
        Assert.Equal(Path.Combine(directory, "absent.png"), at.Document!.Path);
    }

    // The scene sources of the setup, each a program's whole scene: a Scene.Map of declared columns, a statement-form
    // Scene.Load, a Scene.Strip, or the SceneAsset scenes the program declares.
    private const string Columns = "Scene.Column(0, 1, 2); Scene.Map(1, 0, 2);";

    private const string Load = """Scene.Load("shared/tiled-triggers/room-a.tmj");""";

    private const string Strip = """Scene.Strip("world-strip/assets/backgrounds/corridor.png", 16, 8);""";

    private const string Assets = """
        SceneAsset RoomA = Scene.Load("shared/tiled-triggers/room-a.tmj");

        SceneAsset RoomB = Scene.Load("shared/tiled-triggers/room-b.tmj");
        """;

    // A second scene source, after a first or beside declared scenes, the call it fails at, and the scene its diagnostic
    // names as the first.
    public static TheoryData<string, string, string, string, string> SecondScenes => new()
    {
        { "", Columns, "Scene.Map(1, 0, 2);", "Scene.Map(", "'Scene.Map' is a second scene beside 'Scene.Map'" },
        { "", Columns, Load, "Scene.Load(", "'Scene.Load' is a second scene beside 'Scene.Map'" },
        { "", Load, Strip, "Scene.Strip(", "'Scene.Strip' is a second scene beside 'Scene.Load'" },
        { "", Strip, Columns, "Scene.Map(", "'Scene.Map' is a second scene beside 'Scene.Strip'" },
        { "", Strip, Strip, "Scene.Strip(", "'Scene.Strip' is a second scene beside 'Scene.Strip'" },
        { Assets, "", Load, "Scene.Load(", "'Scene.Load' is a second scene beside SceneAsset RoomA" },
        { """SceneAsset RoomA = Scene.Load("shared/tiled-triggers/room-a.tmj");""", "", Columns, "Scene.Map(", "'Scene.Map' is a second scene beside SceneAsset RoomA" },
    };

    /// <summary>
    /// A program shows one scene: the one a Scene.Map, Scene.Load or Scene.Strip statement gives it, or the SceneAsset
    /// scenes it declares, which it activates. A second scene source fails the build at its call, with one diagnostic on
    /// every target (#1833), which names the scene it would replace and what to write instead.
    /// </summary>
    [Theory]
    [MemberData(nameof(SecondScenes))]
    public void A_second_scene_fails_at_its_call_naming_the_first(string declarations, string first, string second, string at, string expected)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            {{declarations}}

            void Main()
            {
                Video.Init();
                {{first}}
                {{second}}
                while (true) { Video.WaitVBlank(); }
            }
            """;

        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source, TestRepository.Path("samples")), DiagnosticCodes.SdkArgumentForm);

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Contains($"Target '{Target.Id}'", error.Message, StringComparison.Ordinal);
        Assert.Contains("Keep one scene statement, or declare each scene as a SceneAsset", error.Message, StringComparison.Ordinal);
        Assert.Equal(source.LastIndexOf(at, StringComparison.Ordinal), error.Diagnostics[0].Location.Start);
    }

    [Fact]
    public void A_vertical_limit_over_a_repeating_scene_points_to_the_query()
    {
        const string source = """
            import RetroSharp.Portable2D;
            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2, 3, 4);
                Scene.Map(1, 0, 4);
                Scene.RepeatVertically();
                i16 limit = Camera.VerticalScrollMax();
            }
            """;

        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source), DiagnosticCodes.SdkOperationTarget, "Camera.VerticalScrollMax()");
        Assert.Contains("no Camera.VerticalScrollMax()", error.Message, StringComparison.Ordinal);
        Assert.Contains("Remove the query", error.Message, StringComparison.Ordinal);
    }

    // A scene of another size than room-a's, so that the size a program reads would depend on the scene.
    private const string Tall = """Scene.Load("tiled-tall/assets/maps/tall.tmj");""";

    /// <summary>
    /// A scene a statement loads beside another scene fails at its call as in a program that reads no scene's size: the
    /// game's analyses, which read the size, take the first statement's scene only where the program declares none (#4946).
    /// </summary>
    [Theory]
    [InlineData("", Load, Tall, "'Scene.Load' is a second scene beside 'Scene.Load'")]
    [InlineData("""SceneAsset RoomA = Scene.Load("shared/tiled-triggers/room-a.tmj");""", "", Tall, "'Scene.Load' is a second scene beside SceneAsset RoomA")]
    public void A_second_scene_beside_a_loaded_one_fails_at_its_call_where_the_program_reads_the_size(string declarations, string first, string second, string expected)
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            {{declarations}}

            void Main()
            {
                Video.Init();
                {{first}}
                {{second}}
                i16 width = Scene.Width();
                while (true) { Video.WaitVBlank(); }
            }
            """;

        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source, TestRepository.Path("samples")), DiagnosticCodes.SdkArgumentForm);

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.Equal(source.LastIndexOf("Scene.Load(", StringComparison.Ordinal), error.Diagnostics[0].Location.Start);
    }

    // The constants and the helpers the setup of Start and Main may use: Paint, a function the static setup expands at
    // each call, and Tone, an inline one. Pos.x is known only at run time. Palette.Set(1, 0) sets a color no target
    // starts with, so the ROM shows whether it was drawn.
    private const string Shared = """
        import RetroSharp.Portable2D;

        const bool On = true;

        const bool Off = false;

        static class Pos { static u8 x; }

        void Paint(bool on, i16 row) { if (on) { Tilemap.Fill(0, row, 2, 1, 1); } else { Palette.Set(1, 0); Tilemap.Set((i16)Pos.x, row, 9); } }

        inline void Tone(bool dark) { if (dark) { Palette.Set(1, 0); } }
        """;

    private static string Game(string start, string update) => $$"""
        {{Shared}}

        struct G : IGame
        {
            u8 frames;

            void Shade() { Palette.Set(1, 0); }

            u8 Pick(u8 f) { return f; }

            void Tint(u8 c) { Palette.Set(1, c); }

            void Start() { {{start}} }

            void Update() { frames += 1; Pos.x = frames; {{update}} }

            void Draw() { }
        }

        void Main() { G g; Game.Run(ref g); }
        """;

    // A program with a frame loop of its own, whose setup runs the setup statement.
    private static string OwnSetup(string setup) => $$"""
        {{Shared}}

        void Main()
        {
            Video.Init();
            {{setup}}
            while (true)
            {
                Video.WaitVBlank();
                Pos.x += 1;
            }
        }
        """;

    // A program with a frame loop of its own, which runs the frame statement.
    private static string OwnLoop(string frame) => $$"""
        import RetroSharp.Portable2D;

        void Shade() { Palette.Set(1, 0); }

        void Main()
        {
            Video.Init();
            while (true)
            {
                Video.WaitVBlank();
                {{frame}}
            }
        }
        """;
}
