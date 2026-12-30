namespace RetroSharp.Cli.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// <c>FontAsset Ui = Font.Asset("font.png", "AB!")</c> declares a font (#3231): a PNG of 8x8 glyphs, left to right and top
/// to bottom, and the string of their characters in the same order. Each target checks the art it would load, its
/// variant included, at the declaration; a font that no call prints loads nothing. <c>Text.Print(Ui, x, y, "AB")</c> in
/// setup loads the glyphs its texts use (#3232). <c>Hud.Print(Ui, x, y, "AB")</c> prints in the HUD (#3236), whose rows,
/// the highest row a call names plus one, are the screen's last. <c>IconAsset Face = Icon.Asset("face.png")</c> declares
/// an 8x8 icon, which text shows as a hole, <c>$"{Face} {lives}"</c>, a glyph of the font that prints it (#3376).
/// </summary>
[LongRunning]
public sealed class FontAssetTests : IDisposable
{
    private const string Declaration = "FontAsset Ui = Font.Asset(\"font.png\", \"AB!\");";

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-font-asset-");

    public void Dispose() => workspace.Delete(recursive: true);

    // A second font names its operands and ends its characters at the last of Latin-1.
    [Fact]
    public void A_font_kept_in_a_field_a_local_and_a_parameter_builds_on_every_target()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            FontAsset Accents = Font.Asset(characters: "ÀÉÿ", path: "font.png");

            struct Screen { FontAsset font; u8 row; }
            void Use(FontAsset font, ref Screen screen) { screen.font = font; }
            void Main()
            {
                Video.Init();
                Screen screen;
                FontAsset chosen = Ui;
                Use(chosen, ref screen);
                Use(Accents, ref screen);
                while (true) { Video.WaitVBlank(); }
            }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal("", stderr);
        Assert.Equal(0, exitCode);
        Assert.Equal(Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok"), stdout);
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_font_no_call_prints_leaves_the_rom_as_it_was(string target)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        const string main = "void Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }";

        Assert.Equal(Rom(target, main), Rom(target, $"{Declaration}\n{main}"));
    }

    // The HUD's height is fixed when the game is built: a row that is no constant written at the call, or that is
    // negative, fails at the argument, in a helper too.
    [Fact]
    public void A_hud_row_that_is_no_constant_at_the_call_fails_at_the_row()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Show(i16 row) { Hud.Print(Ui, 0, row, "A"); }
            void Main()
            {
                Video.Init();
                u8 row = 1;
                Hud.Print(Ui, 0, row, "B");
                Hud.Print(Ui, 0, -1, "!");
                Show(2);
            }
            """);

        var (exitCode, _, stderr) = Run("check", project);

        const string notConstant = "Hud.Print's row must be a constant written at the call, such as Hud.Print(Ui, 0, 1, \"LINES\"), since the HUD's height is fixed when the game is built; "
            + "write the row as a number or a constant, with one Hud.Print for each row a value can take.";
        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines(
                $"{Source}:4:39: error: {notConstant}",
                $"{Source}:9:22: error: {notConstant}",
                $"{Source}:10:22: error: Hud.Print's row is -1; the HUD's rows count from 0, its top one, down."),
            stderr);
    }

    [Fact]
    public void Printing_a_byte_array_longer_than_255_names_TextLine_and_the_const_limit()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Main()
            {
                Video.Init();
                u8 big[300];
                Text.Print(Ui, 0, 0, $"{big}");
                while (true) { Video.WaitVBlank(); }
            }
            """, "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains("Constant argument '300' for 'N' in text sink 'TextLine.Value' is 300; a constant parameter takes a value from 1 to 255.", stderr);
        Assert.DoesNotContain("RetroSharp_Portable2D_TextLine", stderr);
    }

    // A generic helper with a const HUD row parameter resolves its row at each reached specialization, sizing the HUD
    // cleanly, rejecting out-of-screen rows, and still rejecting non-constant rows inside generic helpers.
    [Fact]
    public void Generic_const_row_helper_sizes_HUD_and_validates_rows()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var okProject = WriteProject($$"""
            {{Declaration}}
            void ShowRow<const R>(FontAsset font) { Hud.Print(font, 0, R, "AB"); }
            void Main()
            {
                Video.Init();
                ShowRow<1>(Ui);
                while (true) { Video.WaitVBlank(); }
            }
            """, "gb");

        var (okCode, _, okErr) = Run("check", okProject);
        Assert.Equal(0, okCode);
        Assert.Equal(string.Empty, okErr);

        var tallProject = WriteProject($$"""
            {{Declaration}}
            void ShowRow<const R>(FontAsset font) { Hud.Print(font, 0, R, "AB"); }
            void Main()
            {
                Video.Init();
                ShowRow<17>(Ui);
            }
            """, "gb");

        var (tallCode, _, tallErr) = Run("check", tallProject);
        Assert.Equal(1, tallCode);
        Assert.Contains("'Hud.Print' at row 17 makes a HUD of 18 rows", tallErr, StringComparison.Ordinal);

        var dynProject = WriteProject($$"""
            {{Declaration}}
            void ShowDyn<const R>(FontAsset font, i16 row) { Hud.Print(font, 0, row, "AB"); }
            void Main()
            {
                Video.Init();
                ShowDyn<1>(Ui, 1);
            }
            """, "gb");

        var (dynCode, _, dynErr) = Run("check", dynProject);
        Assert.Equal(1, dynCode);
        Assert.Contains("Hud.Print's row must be a constant written at the call", dynErr, StringComparison.Ordinal);

        // An uncalled generic author function still counts both a non-generic helper it calls and a direct constant-row print.
        var uncalledCalleeProject = WriteProject($$"""
            {{Declaration}}
            void Shown() { Hud.Print(Ui, 0, 17, "A"); }
            void Unused<const R>() { Shown(); }
            void Main() { Video.Init(); }
            """, "gb");

        var (calleeCode, _, calleeErr) = Run("check", uncalledCalleeProject);
        Assert.Equal(1, calleeCode);
        Assert.Contains("'Hud.Print' at row 17 makes a HUD of 18 rows", calleeErr, StringComparison.Ordinal);

        var uncalledDirectProject = WriteProject($$"""
            {{Declaration}}
            void Unused<const R>() { Hud.Print(Ui, 0, 17, "A"); }
            void Main() { Video.Init(); }
            """, "gb");

        var (directCode, _, directErr) = Run("check", uncalledDirectProject);
        Assert.Equal(1, directCode);
        Assert.Contains("'Hud.Print' at row 17 makes a HUD of 18 rows", directErr, StringComparison.Ordinal);

        // A helper called only from a constant-dead arm of a called generic helper does not size the HUD,
        // leaving the Game Boy playfield at 16 rows (a 2-row HUD from R = 1).
        var genericDeadArmProject = WriteProject($$"""
            {{Declaration}}
            void Tall() { Hud.Print(Ui, 0, 17, "A"); }
            void Status<const R>() { if (Hud.UsesSprites) { Tall(); } else { Hud.Print(Ui, 0, R, "AB"); } }
            void Main()
            {
                Video.Init();
                Status<1>();
                u8 rows[16];
                rows[Viewport.Height / 8 - 1] = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """, "gb");

        var (deadArmCode, _, deadArmErr) = Run("check", genericDeadArmProject);
        Assert.Equal(0, deadArmCode);
        Assert.Equal(string.Empty, deadArmErr);
    }

    // On the NES the split shows the HUD from name-table cells the scenes leave: the right name tables under a camera that
    // never moves horizontally over scenes at most 32 columns wide without a background layer, else rows from the start of
    // a block of 4; a scene 40 columns wide, with a background layer, and 60 rows tall, all the name tables hold, leaves
    // neither, so the build fails at the Hud.Print of the HUD's last row, naming both forms and the cells the scenes take.
    [Fact]
    public void A_nes_hud_under_a_camera_that_scrolls_a_scene_that_leaves_no_rows_fails_at_its_print()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var scene = TestRepository.File("samples/tiled-vertical-scroll/assets/maps/vertical-scroll.tmj");
        var project = WriteProject($$"""
            {{Declaration}}
            void Main()
            {
                Video.Init();
                Scene.Load("{{scene}}");
                Hud.Print(Ui, 1, 0, "AB");
                u8 y = 0;
                while (true) { Video.WaitVBlank(); y += 1; Camera.SetPosition(0, y); }
            }
            """, "nes");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines(
                $"{Source}:8:5: error: 'Hud.Print' at row 0 ends the HUD, which the NES shows under a camera that scrolls the map from name-table cells its scenes leave: the right name tables when the scenes take only the first 32 columns, as they do under a camera that never moves horizontally when none is wider and none has a background layer, or else rows from the start of a block of 4; its scenes take rows 0 to 59 and columns 0 to 63 of the 60 rows and 64 columns the name tables hold, which leaves too few. Make the scenes at most 58 rows tall, keep the camera's X at 0 over scenes at most 32 columns wide without a background layer, print in fewer HUD rows, or write the text with Text.Print."),
            stderr);
    }

    // A HUD leaves the screen at least one row of its own: 18 rows fill the Game Boy's and the Game Gear's screens, and
    // Viewport.Height stays the screen's there, whose last row is inside 18 elements, so the HUD's error is the one. The
    // Master System (24 rows) and the NES (29 usable rows above row 29 overscan) both hold an 18-row HUD.
    [Fact]
    public void A_hud_taller_than_a_target_holds_fails_at_a_print()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Main() { Video.Init(); Hud.Print(Ui, 0, 0, "A"); Hud.Print(Ui, 0, 17, "B"); u8 rows[18]; rows[Viewport.Height / 8 - 1] = 1; }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        const string fewer = "print in fewer HUD rows, or write the text with Text.Print.";
        Assert.Equal(1, exitCode);
        Assert.Equal(Lines("nes: ok", "sms: ok"), stdout);
        Assert.Equal(
            Lines(
                $"{Source}:4:55: error: [gb] 'Hud.Print' at row 17 makes a HUD of 18 rows, and the Game Boy screen has 18 rows; {fewer}",
                $"{Source}:4:55: error: [gg] 'Hud.Print' at row 17 makes a HUD of 18 rows, and the Game Gear screen has 18 rows; {fewer}"),
            stderr);
    }

    // On the NES the HUD stands above row 29, which a television may crop (#3477), so a HUD of 29 rows leaves the
    // playfield none, though the screen has 30.
    [Fact]
    public void A_nes_hud_that_reaches_the_cropped_row_fails_at_a_print()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Main() { Video.Init(); Hud.Print(Ui, 0, 0, "A"); Hud.Print(Ui, 0, 28, "B"); }
            """, "nes");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines(
                $"{Source}:4:55: error: 'Hud.Print' at row 28 makes a HUD of 29 rows, and the NES screen has 30 rows, 29 of which a television always shows; "
                + "print in fewer HUD rows, or write the text with Text.Print."),
            stderr);
    }

    // Viewport.Height is the playfield's height, which the HUD's rows decide (#3237, #3370), so a row read from it may
    // name other rows once the HUD takes its own: 144 / 64 is row 2 of a HUD of 3 rows on the Game Boy, whose playfield
    // of 120 pixels gives row 1, whose playfield of 128 gives row 2 again. On the NES the row is 3 either way (240 / 64,
    // 200 / 64, row 29 left out of the HUD, #3477), and on the Master System a playfield of 168 pixels gives row 2 of the HUD of 3 rows that leaves it: both
    // build.
    [Fact]
    public void A_hud_row_the_huds_rows_change_through_the_viewport_fails_at_the_print()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Main() { Video.Init(); Hud.Print(Ui, 0, 0, "A"); Hud.Print(Ui, 0, Viewport.Height / 64, "B"); }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines("nes: ok", "sms: ok"), stdout);
        Assert.Equal(
            Lines(
                $"{Source}:4:55: error: [gb, gg] The program's analyses never settle Viewport.Height: they give it 120, then 128, then 120, run by run, "
                + "and Viewport.Height and Hud.Rows changed between the last two runs; decide it here from values that do not change with Viewport.Height and Hud.Rows."),
            stderr);
    }

    [Fact]
    public void A_custom_print_part_supplies_its_default_text()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var (exitCode, stderr) = Build("gb", $$"""
            {{Declaration}}
            [resource("RetroSharp.Portable2D.TextCells")] void Prefix(string text = "B") {}
            void Show(i16 font, i16 x, i16 y, [text_sink_args("font", "x", "y")] TextLine text)
            {
                Prefix();
                Text.Print(font, x, y, text);
            }
            void Main() { Video.Init(); Show(Ui, 1, 2, "A"); }
            """);

        Assert.True(exitCode == 0, stderr);
    }

    // Neither overload accepts 18 rows. With a one-row HUD the receiver accepts 17, even when
    // the other candidate would have needed another argument.
    [Theory]
    [InlineData("u8 rows[20]")]
    [InlineData("u8 rows[20], u8 extra")]
    public void An_overload_over_the_viewport_is_judged_over_the_playfield(string parameters)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var (exitCode, stderr) = Build("gb", $$"""
            {{Declaration}}
            struct Mark { u8 dummy; }
            void Check(this Mark m, u8 rows[17]) { }
            void Check(Mark m, {{parameters}}) { }
            void Main()
            {
                Video.Init();
                u8 rows[Viewport.Height / 8];
                Mark m;
                Check(m, rows);
                Hud.Print(Ui, 1, 0, "A");
            }
            """);

        Assert.True(exitCode == 0, stderr);
    }

    // The language judges an index over Viewport.Height with the playfield's height, the one the program runs with
    // (#3237): under a HUD of two rows the last playfield row of the Game Boy and the Game Gear is 15, inside 16 elements,
    // and the NES's, above the HUD and row 29 (#3477), and the Master System's, 26 and 21, are outside them.
    [Fact]
    public void An_index_over_the_viewport_is_judged_over_the_playfield()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Main() { Video.Init(); Hud.Print(Ui, 0, 1, "A"); u8 rows[16]; rows[Viewport.Height / 8 - 1] = 1; }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines("gb: ok", "gg: ok"), stdout);
        Assert.Equal(
            Lines(
                $"{Source}:4:73: error: [nes] Index 26 is outside array 'rows', whose 16 elements are 0..15.",
                $"{Source}:4:73: error: [sms] Index 21 is outside array 'rows', whose 16 elements are 0..15."),
            stderr);
    }

    // The analyzers run over a bind that may hold errors, to find the HUD (#3237), and the bind's errors still come first:
    // a call of no function stops the build alone, before the error of a HUD row that is not a constant, of a HUD with no
    // room on the screen, or of a HUD row read from Viewport.Height (3 rows over the Game Boy's screen, 2 over its playfield).
    [Theory]
    [InlineData("i16 row = 1; Hud.Print(Ui, 0, row, \"A\");")]
    [InlineData("Hud.Print(Ui, 0, 40, \"L\");")]
    [InlineData("Hud.Print(Ui, 0, Viewport.Height / 64, \"B\");")]
    public void A_bind_error_comes_before_a_hud_error(string print)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Main() { Video.Init(); Nope(); {{print}} }
            """, "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{Source}:4:29: error: Function 'Nope' called in function 'Main' is not declared; declare it, or call a function the program declares."),
            stderr);
    }

    // So is an index in a program the analyzers add a document to, a managed game's whose music the SDK services, which
    // is bound again with it.
    [Fact]
    public void An_index_over_the_viewport_is_judged_over_the_playfield_in_a_program_with_analyzer_documents()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            struct Still : IGame
            {
                void Start() { Hud.Print(Ui, 0, 1, "A"); Music.Stop(); }
                void Update() { u8 rows[16]; rows[Viewport.Height / 8 - 1] = 1; }
                void Draw() { }
            }

            void Main() { Still game; Game.Run(ref game); }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines("gb: ok", "gg: ok"), stdout);
        Assert.Equal(
            Lines(
                $"{Source}:7:39: error: [nes] Index 26 is outside array 'rows', whose 16 elements are 0..15.",
                $"{Source}:7:39: error: [sms] Index 21 is outside array 'rows', whose 16 elements are 0..15."),
            stderr);
    }

    // A Hud.Print in a helper nothing calls still makes the HUD, whose rows show blank, and the program builds with one in
    // an arm a constant leaves out too.
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_hud_whose_prints_never_run_builds(string target)
    {
        WriteFont("font.png", columns: 3, rows: 1);

        var (exitCode, stderr) = Build(target, $$"""
            {{Declaration}}
            const bool Shown = false;
            void Unused() { Hud.Print(Ui, 0, 1, "A"); }
            void Main() { Video.Init(); if (Shown) { Hud.Print(Ui, 0, 0, "B"); } while (true) { Video.WaitVBlank(); } }
            """);

        Assert.True(exitCode == 0, stderr);
    }

    // A row a constant names counts as one written at the call, and a HUD print's screen row is a constant, so the build
    // warns at no print of a row that is not; the report says which screen rows the HUD takes and how, the Game Boy's
    // window (#1225) or the background's last rows, above the NES's row 29, which a television may crop (#3477), and its
    // compiler storage the HUD's rows kept whole, and the NES's row 29 below them, two bytes a cell after the bytes of the
    // walk's state.
    [Theory]
    [InlineData("gb", "the window, at screen rows 16 to 17", WindowHud, 20, 2, 10)]
    [InlineData("nes", "background rows 27 to 28", BackgroundHud, 32, 3, 2)]
    [InlineData("sms", "background rows 22 to 23", BackgroundHud, 32, 2, 10)]
    [InlineData("gg", "background rows 16 to 17", BackgroundHud, 20, 2, 10)]
    public void A_hud_takes_the_screens_last_rows_as_the_build_report_says(string target, string shown, string why, int columns, int keptRows, int stateBytes)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");

        var (exitCode, stderr) = Build(target, $$"""
            {{Declaration}}
            const i16 Bottom = 1;
            void Main() { Video.Init(); Hud.Print(Ui, 2, 0, "AB"); Hud.Print(Ui, 0, Bottom, "!"); }
            """, "--build-report-out", report);

        Assert.True(exitCode == 0 && !stderr.Contains("warning", StringComparison.Ordinal), stderr);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        var hud = document.RootElement.GetProperty("hud");
        Assert.Equal(
            (2, shown, why),
            (hud.GetProperty("rows").GetInt32(), hud.GetProperty("shown").GetString(), hud.GetProperty("why").GetString()));
        Assert.Equal(
            [(stateBytes + (2 * keptRows * columns), $"the {keptRows * columns} cells the run-time Text.Print calls write, from the first to the last of each row, and the HUD's rows whole{(keptRows == 2 ? "" : " and below them the bottom overscan a television may crop")}, kept until the frame boundary writes them")],
            KeptCells(document).Select(slot => (slot.GetProperty("bytes").GetInt32(), slot.GetProperty("reason").GetString())));
    }

    // On the Master System and the Game Gear the HUD under a camera that scrolls the map is sprites, 8 to a line (#3241), so
    // a HUD row that may show more glyphs warns there, at its first print (#3375): row 0 has 8 and does not warn; row 1 has
    // the 5 glyphs of "AB AB!", not its blank, and the 3 digits a u8 may show and a "!", not the blank between them, 9, and
    // warns. The Game Boy's window and the NES's split show a full row, and a still camera leaves the HUD background rows
    // on every target: no warning there. The warning says how the camera moves.
    [Theory]
    [InlineData(Down, "vertically")]
    [InlineData(Across, "horizontally")]
    [InlineData(Still, null)]
    public void A_hud_row_of_more_glyphs_than_a_line_of_sprites_warns_where_the_hud_is_sprites(string camera, string? moves)
    {
        WriteFont("font.png", columns: 13, rows: 1);
        var project = WriteProject(HudProgram(camera, "FontAsset Ui = Font.Asset(\"font.png\", \"0123456789AB!\");", """
            u8 lives = 3;
            Hud.Print(Ui, 1, 0, "ABABABAB");
            Hud.Print(Ui, 1, 1, "AB AB!");
            Hud.Print(Ui, 8, 1, $"{lives} !");
            """));

        var (exitCode, stdout, stderr) = Run("check", project);

        var words = $"the background cannot stay still while the camera moves {moves}, so this HUD is drawn with sprites, 8 to a line. "
            + "The HUD's row 1 has 9. Use an icon and a number, or write another row under `if (Hud.UsesSprites)`.";
        Assert.Equal(
            moves is not null
                ? Lines($"{Source}:10:5: warning: [sms] On the Master System {words}", $"{Source}:10:5: warning: [gg] On the Game Gear {words}")
                : "",
            stderr);
        Assert.Equal((0, Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok")), (exitCode, stdout));
    }

    // A HUD number whose value range is proved counts at that range's width rather than its type's widest form (#4036):
    // three constrained numbers with three icons and one item letter take 8 glyphs on row 0 and do not warn on sms or gg,
    // whereas one more glyph warns with 9.
    [Fact]
    public void A_hud_row_counts_numbers_by_their_proven_range()
    {
        WriteFont("font.png", columns: 13, rows: 1);
        WriteFont("icon.png", columns: 1, rows: 1);
        var project = WriteProject(HudProgram(Down, """
            FontAsset Ui = Font.Asset("font.png", "0123456789AB!");
            IconAsset Heart = Icon.Asset("icon.png");
            """, """
            u8 hp = 3;
            u8 gems = 12;
            u8 keys = 1;
            Hud.Print(Ui, 1, 0, $"{Heart}{hp % 10} {Heart}{gems % 100:D2}");
            Hud.Print(Ui, 8, 0, $"{Heart}{keys % 10} A");
            Hud.Print(Ui, 1, 1, "ABABABAB");
            if (hp < 10)
            {
                Hud.Print(Ui, 10, 1, $"{hp}");
            }
            """));

        var (exitCode, stdout, stderr) = Run("check", project);

        var words = "the background cannot stay still while the camera moves vertically, so this HUD is drawn with sprites, 8 to a line. "
            + "The HUD's row 1 has 9. Use an icon and a number, or write another row under `if (Hud.UsesSprites)`.";
        Assert.Equal(
            Lines($"{Source}:14:5: warning: [sms] On the Master System {words}", $"{Source}:14:5: warning: [gg] On the Game Gear {words}"),
            stderr);
        Assert.Equal((0, Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok")), (exitCode, stdout));
    }

    // On the Master System a camera that scrolls the map blanks the screen's leftmost column, the HUD's sprites included, so
    // a HUD print with a glyph in column 0 warns there, at the print (#3713): "AB" from column 0 does; " A", whose column 0
    // is a blank, does not. The Game Gear's window hides no column, and a still camera leaves the HUD background rows,
    // which the Master System shows whole: no warning there.
    [Theory]
    [InlineData(Down)]
    [InlineData(Across)]
    [InlineData(Still)]
    public void A_hud_glyph_in_a_column_a_scrolling_camera_hides_warns(string camera)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject(HudProgram(camera, Declaration, """
            Hud.Print(Ui, 0, 0, "AB");
            Hud.Print(Ui, 0, 1, " A");
            """));

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(
            camera != Still
                ? Lines($"{Source}:8:5: warning: [sms] On the Master System a camera that scrolls the map blanks the screen's leftmost 8 pixels, "
                    + "the HUD's sprites included, so what this print shows left of column 1 does not show; print from column 1.")
                : "",
            stderr);
        Assert.Equal((0, Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok")), (exitCode, stdout));
    }

    // A HUD written in two rows under Hud.UsesSprites and in one elsewhere has the rows of the arm the constant keeps (#3375):
    // the arm it leaves out takes no HUD row, and the build report says so.
    [Theory]
    [InlineData("gb", Inline, 1)]
    [InlineData("nes", Inline, 1)]
    [InlineData("sms", Inline, 2)]
    [InlineData("gg", Inline, 2)]
    [InlineData("gb", Helpers, 1)]
    [InlineData("sms", Helpers, 2)]
    [InlineData("gb", Shared, 1)]
    public void A_hud_has_the_rows_of_the_arm_hud_uses_sprites_keeps(string target, string arms, int rows)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");
        var program = HudProgram(Down, Declaration, arms);
        if (arms != Inline)
        {
            program = """
                void Compact() { Hud.Print(Ui, 0, 0, "AB"); Hud.Print(Ui, 0, 1, "AB"); }
                void Full() { Hud.Print(Ui, 0, 0, "AB AB"); }
                """ + "\n" + program;
        }

        var (exitCode, stderr) = Build(target, program, "--build-report-out", report);

        Assert.True(exitCode == 0, stderr);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal(rows, document.RootElement.GetProperty("hud").GetProperty("rows").GetInt32());
    }

    // The forms of a HUD written one way under Hud.UsesSprites and another elsewhere: in the arms, in helpers each arm calls,
    // or in helpers of which one both arms call, which then counts on every target.
    private const string Inline = "if (Hud.UsesSprites) { Hud.Print(Ui, 0, 0, \"AB\"); Hud.Print(Ui, 0, 1, \"AB\"); } else { Hud.Print(Ui, 0, 0, \"AB AB\"); }";
    private const string Helpers = "if (Hud.UsesSprites) { Compact(); } else { Full(); }";
    private const string Shared = "if (Hud.UsesSprites) { Compact(); Full(); } else { Full(); }";

    // A HUD print at a column that is not a constant may leave a glyph in any cell of its row, as the HUD's kept cells hold
    // what each print last wrote: a row of 32 on the Master System.
    [Fact]
    public void A_hud_print_at_a_column_that_is_not_a_constant_counts_every_cell_of_its_row()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject(HudProgram(Down, Declaration, """
            i16 column = 2;
            Hud.Print(Ui, column, 0, "A B");
            """), "sms");

        var (_, _, stderr) = Run("check", project);

        Assert.Contains(
            $"{Source}:9:5: warning: On the Master System the background cannot stay still while the camera moves vertically, so this HUD is drawn with sprites, 8 to a line. The HUD's row 0 has 32.",
            stderr,
            StringComparison.Ordinal);
    }

    // Hud.UsesSprites is a compile-time constant (#3375), true where the HUD is drawn with sprites, the Master System and the
    // Game Gear under a camera that scrolls the map, with a HUD or none, and false elsewhere: the arm it leaves out emits
    // no code, so the program builds the ROM of the arm it keeps alone.
    [Theory]
    [InlineData("gb", Down, true, false)]
    [InlineData("nes", Down, true, false)]
    [InlineData("sms", Down, true, true)]
    [InlineData("gg", Down, true, true)]
    [InlineData("sms", Still, true, false)]
    [InlineData("gg", Still, true, false)]
    [InlineData("sms", Down, false, true)]
    public void Hud_uses_sprites_keeps_one_arm_and_the_other_emits_no_code(string target, string camera, bool hud, bool sprites)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var icon = hud ? "Hud.Print(Ui, 0, 0, \"A\");" : "Video.WaitVBlank();";
        var words = hud ? "Hud.Print(Ui, 0, 0, \"AB!\");" : "Video.WaitVBlank(); Video.WaitVBlank();";

        var both = Rom(target, HudProgram(camera, Declaration, $"if (Hud.UsesSprites) {{ {icon} }} else {{ {words} }}"));

        Assert.Equal(Rom(target, HudProgram(camera, Declaration, sprites ? icon : words)), both);
    }

    // A camera that scrolls the map makes Hud.UsesSprites true where the HUD is sprites under it, so one that scrolls only
    // where it is false never settles there: the build fails at that camera's call.
    [Fact]
    public void A_camera_that_scrolls_only_while_the_hud_is_no_sprites_fails_at_the_camera()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            void Main()
            {
                Video.Init();
                Scene.Load("{{TestRepository.File("samples/scrolling-hud/assets/maps/scrolling-hud.tmj")}}");
                Hud.Print(Ui, 0, 0, "A");
                u8 y = 0;
                while (true) { Video.WaitVBlank(); y += 1; if (!Hud.UsesSprites) { Camera.SetPosition(0, y); } Camera.Apply(); }
            }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines("gb: ok", "nes: ok"), stdout);
        Assert.Equal(
            Lines(
                $"{Source}:10:72: error: [sms, gg] Hud.UsesSprites never settles: a camera that scrolls the map makes it true, and this camera scrolls it only where "
                + "Hud.UsesSprites is false; move the camera out of the code Hud.UsesSprites decides."),
            stderr);
    }

    // A game may leave its HUD out where it would be sprites: it builds on every target, with no HUD there.
    [Fact]
    public void A_hud_only_where_it_is_no_sprites_builds_on_every_target()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject(HudProgram(Down, Declaration, "if (!Hud.UsesSprites) { Hud.Print(Ui, 0, 0, \"AB\"); }"));

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal((0, Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok"), ""), (exitCode, stdout, stderr));
    }

    // A Text.Print writes the background, which a camera that scrolls the map carries away from the screen cell it names,
    // on every target (#4014): a print in the playfield, at run time or drawn with the setup, at a constant row or a
    // computed one, warns there, at the print, saying where it shows and what to write instead; a print in the HUD's
    // rows, a Hud.Print and any print under a still camera do not, nor any print of a program that covers the scene,
    // whose prints may be the cover's. The constant print comes before the print at a computed row, which may write its
    // row and would make it a run-time print too.
    [Theory]
    [InlineData(Both, "horizontally and vertically", "columns and rows")]
    [InlineData(Across, "horizontally", "columns")]
    [InlineData(Still, null, null)]
    [InlineData(Covered, null, null)]
    public void A_print_in_the_playfield_of_a_scrolling_camera_warns_on_every_target(string camera, string? moves, string? edges)
    {
        WriteFont("font.png", columns: 13, rows: 1);
        var project = WriteProject(HudProgram(camera, "FontAsset Ui = Font.Asset(\"font.png\", \"0123456789AB!\");", """
            u8 lives = 3;
            Text.Print(Ui, 0, 1, "AB");
            Text.Print(Ui, 0, Viewport.Height / 8 - 2, $"A{lives}");
            Hud.Print(Ui, 1, 0, "AB");
            Text.Print(Ui, 4, Viewport.Height / 8, $"{lives}");
            Text.Print(Ui, 0, lives, "A");
            """));

        var (exitCode, stdout, stderr) = Run("check", project);

        var words = $"warning: 'Text.Print' writes the background, which this camera scrolls {moves}, so the text does not stay at the screen cell "
            + $"it names: it moves with the scene, may show cut, off the screen or not at all, and the camera's next {edges} write over it. "
            + "Show text over a scrolling scene in a box, Scene.Cover(rows), in the HUD, Hud.Print, or with sprites.";
        // The print at the computed row also costs its kept cells (RS2000), which differ by target.
        Assert.Equal(
            moves is not null ? Lines($"{Source}:9:5: {words}", $"{Source}:10:5: {words}", $"{Source}:13:5: {words}") : "",
            Lines([.. stderr.Split(Environment.NewLine).Where(line => line.Contains(" writes the background, ", StringComparison.Ordinal))]));
        Assert.Equal((0, Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok")), (exitCode, stdout));
    }

    // The camera of HudProgram's loop: down the scene, across it or both, a pixel a frame, still at its origin, or both
    // with a cover the program may show.
    private const string Both = "Camera.SetPosition(y, y); ";
    private const string Covered = "Camera.SetPosition(y, y); if (y == 255) { Scene.Cover(); } ";
    private const string Down = "Camera.SetPosition(0, y); ";
    private const string Across = "Camera.SetPosition(y, 0); ";
    private const string Still = "";

    // A program of a font's declaration over samples/scrolling-hud's scene that runs statements in setup, before a loop
    // that moves the camera as camera says.
    private static string HudProgram(string camera, string font, string statements) =>
        $$"""
        {{font}}
        void Main()
        {
            Video.Init();
            Scene.Load("{{TestRepository.File("samples/scrolling-hud/assets/maps/scrolling-hud.tmj")}}");
        {{string.Join("\n", statements.Split('\n').Select(line => "    " + line))}}
            u8 y = 0;
            while (true) { Video.WaitVBlank(); y += 1; {{camera}}Camera.Apply(); }
        }
        """;

    private const string WindowHud = "the window stays still over the background whether or not the camera scrolls it, with no interrupt";

    private const string BackgroundHud = "the camera does not scroll the map, so the screen's last background rows stay still";

    public static TheoryData<string, int, int, string> Errors => new()
    {
        { "AB!", 4, 1, "Font 'Ui' lists 3 characters, but 'font.png' holds 4 glyphs of 8x8; write one character for each glyph, left to right and top to bottom." },
        { "ABCD", 3, 1, "Font 'Ui' lists 4 characters, but 'font.png' holds 3 glyphs of 8x8; write one character for each glyph, left to right and top to bottom." },
        { "ABA", 3, 1, "Font 'Ui' lists 'A' twice; write each character once." },
        { "AΩ!", 3, 1, "Font 'Ui' lists 'Ω' (U+03A9), which is outside Latin-1 (U+0000 to U+00FF); write a Latin-1 character in its place." },
        { "", 3, 1, "Font 'Ui' lists no characters; write the character of each glyph, left to right and top to bottom." },
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void A_font_whose_characters_do_not_match_its_glyphs_fails_at_the_declaration(string characters, int columns, int rows, string expected)
    {
        WriteFont("font.png", columns, rows);
        var project = WriteProject($"FontAsset Ui = Font.Asset(\"font.png\", \"{characters}\");\nvoid Main() {{ Video.Init(); }}");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{Source}:3:16: error: {expected}"), stderr);
    }

    // The variant named is the one the target looks for first; a platform suffix the path already has is replaced.
    [Theory]
    [InlineData("font.png", "gb", "font.gb.png")]
    [InlineData("assets/font.gb.png", "nes", "assets/font.nes.png")]
    public void A_font_whose_image_is_missing_fails_at_the_declaration(string path, string target, string variant)
    {
        var project = WriteProject($"FontAsset Ui = Font.Asset(\"{path}\", \"AB!\");\nvoid Main() {{ Video.Init(); }}", target);

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{Source}:3:16: error: Font 'Ui' image '{path}' does not exist; add a PNG of 8x8 glyphs there, or its variant for this target, '{variant}'."),
            stderr);
    }

    [Fact]
    public void A_font_image_that_is_no_grid_of_8x8_glyphs_fails_at_the_declaration()
    {
        TestPng.Write(Path.Combine(workspace.FullName, "font.png"), 20, 8, (_, _) => ((byte)0, (byte)0, (byte)0));
        var project = WriteProject($"{Declaration}\nvoid Main() {{ Video.Init(); }}", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{Source}:3:16: error: Font 'Ui' image 'font.png' is 20x8 pixels; a font is a grid of 8x8 glyphs, so make its width and height multiples of 8."),
            stderr);
    }

    [Fact]
    public void A_font_image_that_is_no_png_file_fails_at_the_declaration()
    {
        var project = WriteProject("FontAsset Ui = Font.Asset(\"font.bmp\", \"AB!\");\nvoid Main() { Video.Init(); }", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{Source}:3:16: error: Font 'Ui' image 'font.bmp' must be a .png file."), stderr);
    }

    [Fact]
    public void A_font_image_whose_content_is_no_png_fails_at_the_declaration()
    {
        // A PNG's signature with no header after it.
        File.WriteAllBytes(Path.Combine(workspace.FullName, "font.png"), [137, 80, 78, 71]);
        var project = WriteProject($"{Declaration}\nvoid Main() {{ Video.Init(); }}", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{Source}:3:16: error: Font 'Ui' image 'font.png' is not a valid PNG."), stderr);
    }

    [Fact]
    public void An_empty_font_path_fails_at_it()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject("FontAsset Ui = Font.Asset(\"\", \"AB!\");\nvoid Main() { Video.Init(); }", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{Source}:3:27: error: Font 'Ui' path must not be empty."), stderr);
    }

    // Each target counts the glyphs of the art it would load: here the Game Boy's variant has one glyph too many. The
    // message names the variant as the declaration names its directory.
    [Fact]
    public void A_target_variant_is_checked_on_its_own_target()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "assets"));
        WriteFont(Path.Combine("assets", "font.png"), columns: 3, rows: 1);
        WriteFont(Path.Combine("assets", "font.gb.png"), columns: 2, rows: 2);
        var project = WriteProject("FontAsset Ui = Font.Asset(\"assets/font.png\", \"AB!\");\nvoid Main() { Video.Init(); }", "gb", "nes");

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines("nes: ok"), stdout);
        Assert.Equal(
            Lines($"{Source}:3:16: error: [gb] Font 'Ui' lists 3 characters, but 'assets/font.gb.png' holds 4 glyphs of 8x8; write one character for each glyph, left to right and top to bottom."),
            stderr);
    }

    // Text.Print in setup (#3232). The text is checked against the font at the literal, wherever the call that reaches it is.
    public static TheoryData<string, int, int> MissingCharacterPrograms => new()
    {
        { "void Main() { Video.Init(); Text.Print(Ui, 1, 1, \"AC!\"); }", 4, 50 },
        { "void Label(string text) { Text.Print(Ui, 1, 1, text); }\nvoid Main() { Video.Init(); Label(\"AC!\"); }", 5, 35 },
    };

    [Theory]
    [MemberData(nameof(MissingCharacterPrograms))]
    public void A_printed_character_the_font_lacks_fails_at_the_text(string program, int line, int column)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($"{Declaration}\n{program}");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{Source}:{line}:{column}: error: Text 'AC!' uses 'C', which font 'Ui' lacks; add its glyph to the font's image and the character to its characters, or write another character."),
            stderr);
    }

    // A number shows the digits of its radix, and '-' when it is signed: a font that lacks one fails at the number's
    // hole, wherever the value is (#3235).
    [Theory]
    [InlineData("AB!", "u8 lives = 3; Text.Print(Ui, 1, 1, $\"A{lives}\");", 68, "0123456789", '0')]
    [InlineData("0123456789", "i8 lives = 3; Text.Print(Ui, 1, 1, $\"{lives}\");", 67, "0123456789-", '-')]
    [InlineData("0123456789", "u16 score = 3; Text.Print(Ui, 1, 1, $\"{score:X4}\");", 68, "0123456789ABCDEF", 'A')]
    public void A_printed_number_whose_characters_the_font_lacks_fails_at_the_hole(string characters, string statements, int column, string shown, char lacked)
    {
        WriteFont("font.png", columns: characters.Length, rows: 1);
        var project = WriteProject($"FontAsset Ui = Font.Asset(\"font.png\", \"{characters}\");\nvoid Main() {{ Video.Init(); {statements} }}");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{Source}:4:{column}: error: This number shows the characters '{shown}', and font 'Ui' lacks '{lacked}'; add its glyph to the font's image and the character to its characters."),
            stderr);
    }

    // The screen is 20 cells wide on Game Boy and Game Gear, 32 on NES and Master System; 18 rows on Game Boy and Game
    // Gear, 30 on NES and 24 on Master System. A run-time print longer than a frame's writes whose cells the screen
    // shows fewer of, or none, warns only that they do not show (#3264).
    [Theory]
    [InlineData("gb", "Text.Print(Ui, 18, 2, \"AB!A\");", "'Text.Print' writes 4 cells from column 18 of row 2, past the Game Boy screen's 20 columns and 18 rows, so 2 of them do not show; move the text or shorten it.")]
    [InlineData("gg", "Text.Print(Ui, 0, 18, \"A\");", "'Text.Print' writes 1 cell from column 0 of row 18, past the Game Gear screen's 20 columns and 18 rows, so 1 of them does not show; move the text or shorten it.")]
    [InlineData("nes", "Text.Print(Ui, 31, 0, \"AB\");", "'Text.Print' writes 2 cells from column 31 of row 0, past the NES screen's 32 columns and 30 rows, so 1 of them does not show; move the text or shorten it.")]
    [InlineData("gb", "while (true) { Text.Print(Ui, 20, 2, \"AB\"); Video.WaitVBlank(); }", "'Text.Print' writes 2 cells from column 20 of row 2, past the Game Boy screen's 20 columns and 18 rows, so 2 of them do not show; move the text or shorten it.", 44)]
    [InlineData("nes", "while (true) { Text.Print(Ui, 32, 2, \"AB\"); Video.WaitVBlank(); }", "'Text.Print' writes 2 cells from column 32 of row 2, past the NES screen's 32 columns and 30 rows, so 2 of them do not show; move the text or shorten it.", 44)]
    [InlineData("gb", "while (true) { Text.Print(Ui, 0, 18, \"AB!AB!AB!AB!AB!AB!\"); Video.WaitVBlank(); }", "'Text.Print' writes 18 cells from column 0 of row 18, past the Game Boy screen's 20 columns and 18 rows, so 18 of them do not show; move the text or shorten it.", 44)]
    [InlineData("gb", "while (true) { Text.Print(Ui, 18, 2, \"AB!AB!AB!AB!AB!AB!\"); Video.WaitVBlank(); }", "'Text.Print' writes 18 cells from column 18 of row 2, past the Game Boy screen's 20 columns and 18 rows, so 16 of them do not show; move the text or shorten it.", 44)]
    [InlineData("md", "Hud.Print(Ui, 31, 0, \"AB\");", "'Hud.Print' writes 2 cells from column 31 of row 27, past the Mega Drive screen's 32 columns and 28 rows, so 1 of them does not show; move the text or shorten it.")]
    public void A_print_that_passes_the_screen_edge_warns(string target, string print, string warning, int column = 29)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($"{Declaration}\nvoid Main() {{ Video.Init(); {print} }}", target);

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(0, exitCode);
        Assert.Equal(Lines($"{Source}:4:{column}: warning: {warning}"), stderr);
    }

    // A print that fits the screen, a fill of setup after a print at run time to other cells, which the fill draws with
    // the screen (#3233), and run-time prints that keep the 256 cells the NES keeps at most (#3263), 8 rows of 32, build
    // without a warning.
    [Theory]
    [InlineData("gb", "Text.Print(Ui, 16, 17, \"AB!A\");")]
    [InlineData("gb", "u8 x = 1; if (x == 1) { Text.Print(Ui, 1, 1, \"AB\"); } Tilemap.Fill(0, 10, 20, 8, 1);")]
    [InlineData("nes", "while (true) { Text.Print(Ui, 0, 0, \"A\"); Text.Print(Ui, 31, 0, \"A\"); Text.Print(Ui, 0, 1, \"A\"); Text.Print(Ui, 31, 1, \"A\"); Text.Print(Ui, 0, 2, \"A\"); Text.Print(Ui, 31, 2, \"A\"); Text.Print(Ui, 0, 3, \"A\"); Text.Print(Ui, 31, 3, \"A\"); Text.Print(Ui, 0, 4, \"A\"); Text.Print(Ui, 31, 4, \"A\"); Text.Print(Ui, 0, 5, \"A\"); Text.Print(Ui, 31, 5, \"A\"); Text.Print(Ui, 0, 6, \"A\"); Text.Print(Ui, 31, 6, \"A\"); Text.Print(Ui, 0, 7, \"A\"); Text.Print(Ui, 31, 7, \"A\"); Video.WaitVBlank(); }")]
    [InlineData("md", "i16 x = 1; Hud.Print(Ui, x, 0, \"AB\");")]
    public void A_print_that_fits_the_screen_builds_without_a_warning(string target, string statements)
    {
        WriteFont("font.png", columns: 3, rows: 1);

        var (exitCode, stderr) = Build(target, $"{Declaration}\nvoid Main() {{ Video.Init(); {statements} }}");

        Assert.True(exitCode == 0, stderr);
        Assert.DoesNotContain(": warning: ", stderr, StringComparison.Ordinal);
    }

    // A print at run time of more cells than one vertical blank writes warns, naming the frames its text takes, once and
    // at the print though the font it prints with is chosen at run time, and one of as many does not; the cells the
    // program's run-time prints keep, those of both prints, are compiler storage, at the first print (#3233): two bytes
    // a cell and the bytes that say which changed and where the next walk starts (#3263, #3269, #4730).
    [Theory]
    [InlineData("gb", "Game Boy", 19, 2, 18, 10)]
    [InlineData("nes", "NES", 9, 2, 8, 2)]
    [InlineData("sms", "Master System", 31, 2, 18, 10)]
    [InlineData("gg", "Game Gear", 19, 2, 18, 10)]
    public void A_print_at_run_time_past_a_frame_warns_and_keeps_its_cells_in_compiler_storage(string target, string machine, int cells, int frames, int perFrame, int stateBytes)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");
        var line = string.Concat(Enumerable.Repeat("AB!", 11))[..cells];
        var whole = string.Concat(Enumerable.Repeat("AB!", 11))[..perFrame];
        var program = $"{Declaration}\nvoid Main() {{ Video.Init(); FontAsset font = Ui; while (true) {{ Text.Print(font, 0, 1, \"{line}\"); Text.Print(Ui, 0, 2, \"{whole}\"); font = Back; Video.WaitVBlank(); }} }}\nFontAsset Back = Font.Asset(\"font.png\", \"!BA\");";

        var (exitCode, stderr) = Build(target, program, "--build-report-out", report);

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(
            [$"{Source}:4:65: warning: 'Text.Print' writes {cells} cells at run time, and the {machine} writes {perFrame} a frame, so its text shows over {frames} frames; print at most {perFrame} cells in a frame, counting every print of that frame, to show them in it."],
            stderr.Split(Environment.NewLine).Where(line => line.Contains(": warning: ")));
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal(
            [(stateBytes + (2 * (cells + perFrame)), $"the {cells + perFrame} cells the run-time Text.Print calls write, from the first to the last of each row, kept until the frame boundary writes them", "main.rcs:4:65")],
            KeptCells(document).Select(slot => (
                slot.GetProperty("bytes").GetInt32(),
                slot.GetProperty("reason").GetString(),
                slot.GetProperty("position").GetString())));
    }

    // A print at a row or a column that is not a constant may write any cell of its row's columns in every row, or of its
    // row, or of the screen, which the build keeps for it and the build report shows: it warns, naming those cells and
    // their bytes, two a cell, and the cheaper form (#3264).
    [Theory]
    [InlineData("gb", "u8 y = 1; while (true) { Text.Print(Ui, 2, y, \"AB!\"); Video.WaitVBlank(); }", 54, "a row that is not a constant", "a constant row", 54, 2)]
    [InlineData("nes", "i16 x = 1; while (true) { Text.Print(Ui, x, 3, \"AB!\"); Video.WaitVBlank(); }", 55, "a column that is not a constant", "a constant column", 32, 0)]
    [InlineData("sms", "u8 x = 1; u8 y = 1; if (y == 1) { Text.Print(Ui, x, y + 1, \"AB!\"); }", 63, "a column and a row that are not constants", "a constant column and row", 768, 4)]
    public void A_print_at_a_position_that_is_not_a_constant_warns_with_the_cells_it_keeps(string target, string statement, int column, string position, string cheaper, int cells, int argumentBudget)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");

        var (exitCode, stderr) = Build(target, $"{Declaration}\nvoid Main() {{ Video.Init(); {statement} }}", "--build-report-out", report);

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(
            [$"{Source}:4:{column}: warning: 'Text.Print' at {position} may write {cells} cells of the screen, which the build keeps for it in {cells * 2} bytes of RAM and whose changed flags each frame boundary after a print scans; {cheaper} keeps only the 3 cells it writes."],
            stderr.Split(Environment.NewLine).Where(line => line.Contains(": warning: ")));
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        var storage = KeptCells(document).ToArray();
        var arguments = storage.Where(slot => slot.GetProperty("construct").GetString() == "expression value");
        Assert.InRange(arguments.Sum(slot => slot.GetProperty("bytes").GetInt32()), 0, argumentBudget);
        var screen = Assert.Single(storage, slot => slot.GetProperty("construct").GetString() != "expression value");
        Assert.StartsWith($"the {cells} cells ", screen.GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    // The compiler storage slots of the build report but the text sink's one instance, which every program that prints
    // keeps for its numbers.
    private static IEnumerable<System.Text.Json.JsonElement> KeptCells(System.Text.Json.JsonDocument report) =>
        report.RootElement.GetProperty("compilerStorage").EnumerateArray()
            .Where(slot => !slot.GetProperty("reason").GetString()!.StartsWith("the one instance of the text sink", StringComparison.Ordinal));

    // A print at a row or a column that is not a constant that no value of it brings onto the target's screen, as a HUD
    // laid out for 32 columns is on the Game Boy, builds, writes nothing and keeps no cell: it warns that none of its
    // cells show, as one at a constant position does (#3264).
    [Theory]
    [InlineData("gb", "u8 y = 1; while (true) { Text.Print(Ui, 24, y, \"AB\"); Video.WaitVBlank(); }", 54, "'Text.Print' writes 2 cells from column 24 of a row that is not a constant, past the Game Boy screen's 20 columns and 18 rows, so 2 of them do not show; move the text or shorten it.")]
    [InlineData("nes", "i16 x = 1; while (true) { Text.Print(Ui, x, 40, \"AB\"); x += 1; Video.WaitVBlank(); }", 55, "'Text.Print' writes 2 cells from a column that is not a constant of row 40, past the NES screen's 32 columns and 30 rows, so 2 of them do not show; move the text or shorten it.")]
    public void A_print_at_a_position_that_is_not_a_constant_and_never_on_the_screen_builds_and_warns_that_it_does_not_show(string target, string statement, int column, string warning)
    {
        WriteFont("font.png", columns: 3, rows: 1);

        var (exitCode, stderr) = Build(target, $"{Declaration}\nvoid Main() {{ Video.Init(); {statement} }}");

        Assert.True(exitCode == 0, stderr);
        Assert.Equal([$"{Source}:4:{column}: warning: {warning}"], stderr.Split(Environment.NewLine).Where(line => line.Contains(": warning: ")));
    }

    // A number none of whose cells the screen shows, alone in its program, as in a HUD laid out for 32 columns on the
    // Game Boy, builds, writes nothing and keeps no cell, and warns as text there does (#3235).
    [Theory]
    [InlineData("gb", 24, "Game Boy", "20 columns and 18 rows")]
    [InlineData("gg", 24, "Game Gear", "20 columns and 18 rows")]
    [InlineData("nes", 40, "NES", "32 columns and 30 rows")]
    [InlineData("sms", 40, "Master System", "32 columns and 24 rows")]
    public void A_number_never_on_the_screen_builds_and_warns_that_it_does_not_show(string target, int column, string machine, string screen)
    {
        WriteFont("font.png", columns: 10, rows: 1);

        var (exitCode, stderr) = Build(
            target,
            $"FontAsset Ui = Font.Asset(\"font.png\", \"0123456789\");\nvoid Main() {{ Video.Init(); u8 n = 1; while (true) {{ Text.Print(Ui, {column}, 1, $\"{{n}}\"); n += 1; Video.WaitVBlank(); }} }}");

        Assert.True(exitCode == 0, stderr);
        Assert.Equal(
            [$"'Text.Print' writes 3 cells from column {column} of row 1, past the {machine} screen's {screen}, so 3 of them do not show; move the text or shorten it."],
            stderr.Split(Environment.NewLine).Where(line => line.Contains(": warning: ")).Select(line => line[(line.IndexOf(": warning: ", StringComparison.Ordinal) + 11)..]));
    }

    // A print whose column or row is not a constant places its characters at run time, counting them in a byte
    // (#3264): one of 256 fails at its text.
    [Fact]
    public void A_print_at_a_position_that_is_not_a_constant_of_more_than_255_characters_fails_at_the_text()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var text = string.Concat(Enumerable.Repeat("AB!", 86))[..256];
        var project = WriteProject($"{Declaration}\nvoid Main() {{ Video.Init(); u8 x = 1; Text.Print(Ui, x, 1, \"{text}\"); }}", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{Source}:4:60: error: 'Text.Print' at a column or row that is not a constant takes at most 255 characters, which the run-time placement counts in a byte, and this text has 256; print it in parts of at most 255."), stderr);
    }

    // Only the glyphs the program prints load: 'B' is in no text, and a space the font lacks needs none. A named constant
    // string prints as its literal. An icon a print shows loads with its font's glyphs, after them, the first declared
    // right after the characters (#3376); one no print shows loads nothing.
    [Theory]
    [InlineData("gb", 64)]
    [InlineData("nes", 64)]
    [InlineData("sms", 128)]
    [InlineData("gg", 128)]
    public void The_build_report_lists_the_loaded_glyphs_and_their_bytes(string target, int bytes)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        WriteFont("face.png", columns: 1, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");

        var (exitCode, stderr) = Build(
            target,
            $"{Declaration}\nIconAsset Face = Icon.Asset(\"face.png\");\nIconAsset Unused = Icon.Asset(\"face.png\");\nIconAsset Star = Icon.Asset(\"face.png\");\n"
            + $"const string Second = \"!A\";\nvoid Main() {{ Video.Init(); Text.Print(Ui, 1, 1, $\"{{Star}}A! {{Face}}\"); Text.Print(Ui, 1, 2, Second); }}",
            "--build-report-out",
            report);

        Assert.True(exitCode == 0, stderr);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        var font = Assert.Single(document.RootElement.GetProperty("fonts").EnumerateArray());
        Assert.Equal(("Ui", "A!", bytes, 6), (font.GetProperty("name").GetString(), font.GetProperty("glyphs").GetString(), font.GetProperty("bytes").GetInt32(), font.GetProperty("firstTile").GetInt32()));
        Assert.Equal(["Face", "Star"], font.GetProperty("icons").EnumerateArray().Select(icon => icon.GetString()));
    }

    // A printed glyph's colors take the background palette's entries the program leaves (#3253), the most used first:
    // three beside the NES's backdrop, which five colors overflow by two; one once Palette.Set fixes entry 1 to $0D, a
    // black the font's black shares, and entry 2 to a purple it lacks; none once a declared palette fixes them all;
    // fifteen on the Master System; thirteen once Palette.Set fixes entry 4 to pink (%00BBGGRR 0x27), which the font's
    // pink shares, and entry 5 to a gray it lacks, on the Master System and the Game Gear; no other color of the font is
    // the pink or the gray with one channel at 0 or 255, so a misread channel shows. The glyph's colors spread evenly over
    // its pixels but its last, one pixel, the least used.
    [Theory]
    [InlineData("nes", "", "", "000000 FF0000 00FF00 0000FF FFFF00", "2 colors the NES background palette has no room for, #0000FF and #FFFF00, which show as the nearest colors")]
    [InlineData("nes", "", "Palette.Set(1, 0x0D); Palette.Set(2, 0x14);", "000000 FF0000 0000FF", "1 color the NES background palette has no room for, #0000FF, which shows as the nearest color")]
    [InlineData("nes", "BackgroundPalette Grays = Palette.Background(0, 0, 1, 2, 3);", "", "000000 FF0000", "1 color the NES background palette has no room for, #FF0000, which shows as the nearest color")]
    [InlineData("sms", "", "", "000055 0055AA 00AA00 00FF55 5500AA 555500 5555FF 55AA55 55FFAA AA0000 AA5555 AAAAAA AAFF00 FF0055 FF55AA FFFFAA", "1 color the Master System background palette has no room for, #FFFFAA, which shows as the nearest color")]
    [InlineData("sms", "", "Palette.Set(4, 0x27); Palette.Set(5, 0x15);", "FF55AA 000055 00AA00 00FF55 5500AA 00FFAA AA00FF 55AA55 55FFAA AA0000 AA5555 AAAAAA AAFF00 FF0055 FFFFAA", "1 color the Master System background palette has no room for, #FFFFAA, which shows as the nearest color")]
    [InlineData("gg", "", "Palette.Set(4, 0x27); Palette.Set(5, 0x15);", "FF55AA 000055 00AA00 00FF55 5500AA 00FFAA AA00FF 55AA55 55FFAA AA0000 AA5555 AAAAAA AAFF00 FF0055 FFFFAA", "1 color the Game Gear background palette has no room for, #FFFFAA, which shows as the nearest color")]
    public void A_font_whose_colors_the_background_palette_cannot_hold_warns_at_the_declaration(string target, string declarations, string setup, string colors, string lost)
    {
        var rgb = colors.Split(' ').Select(color => Convert.ToUInt32(color, 16)).Select(color => ((byte)(color >> 16), (byte)(color >> 8), (byte)color)).ToArray();
        TestPng.Write(Path.Combine(workspace.FullName, "font.png"), 24, 8, (x, y) =>
            x >= 8 ? null : ((byte R, byte G, byte B)?)rgb[(y * 8) + x == 63 ? rgb.Length - 1 : ((y * 8) + x) % (rgb.Length - 1)]);
        var project = WriteProject($"{Declaration}\n{declarations}\nvoid Main() {{ Video.Init(); {setup} Text.Print(Ui, 1, 1, \"A\"); }}", target);

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Lines($"{Source}:3:1: warning: Font 'Ui' has {lost} it holds; draw the font in fewer colors or in colors the palette already holds, or supply a .{target}.png variant of it."),
            stderr);
    }

    // An icon's colors take the palette's entries with the font's (#3376): a black font and an icon of five colors on the
    // NES overflow its three entries by the icon's two least used, which the warning blames on the icon, at its
    // declaration, and not on the font; once, though a second font prints the icon too.
    [Fact]
    public void An_icon_whose_colors_the_background_palette_cannot_hold_warns_at_the_icon()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        (byte, byte, byte)[] rgb = [(0, 0, 0), (0xFF, 0, 0), (0, 0xFF, 0), (0, 0, 0xFF), (0xFF, 0xFF, 0)];
        TestPng.Write(Path.Combine(workspace.FullName, "sun.png"), 8, 8, (x, y) =>
            ((byte R, byte G, byte B)?)rgb[(y * 8) + x == 63 ? rgb.Length - 1 : ((y * 8) + x) % (rgb.Length - 1)]);
        var project = WriteProject(
            $"{Declaration}\nIconAsset Sun = Icon.Asset(\"sun.png\");\nFontAsset Small = Font.Asset(\"font.png\", \"XYZ\");\n"
            + $"void Main() {{ Video.Init(); Text.Print(Ui, 1, 1, $\"{{Sun}}A\"); Text.Print(Small, 1, 3, $\"{{Sun}}X\"); }}",
            "nes");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Lines($"{Source}:4:1: warning: Icon 'Sun' has 2 colors the NES background palette has no room for, #0000FF and #FFFF00, which show as the nearest colors it holds; draw the icon in fewer colors or in colors the palette already holds, or supply a .nes.png variant of it."),
            stderr);
        // The report an editor reads lists it once too.
        var json = new StringWriter();
        CliRunner.Run(["check", "--json", project], json, new StringWriter());
        using var report = DiagnosticLocationGuard.ParseReport(json.ToString());
        Assert.Single(DiagnosticLocationGuard.Diagnostics(report.RootElement));
    }

    // An icon or u8[N] array is a hole of text that Text.Print and Hud.Print take as their sink's Value: any other asset
    // is no hole, and neither takes a width or format.
    [Theory]
    [InlineData("{Ui}", 52, "'Ui' is a value of type 'FontAsset', which interpolated text does not show: a hole takes a u8, i8, u16, i16, a string, an IconAsset or a u8[N].")]
    [InlineData("{Face:D2}", 52, "'Face' is an IconAsset, which takes no width or format: write it as it should show.")]
    public void A_hole_a_print_does_not_take_names_what_it_takes(string hole, int column, string expected)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        WriteFont("face.png", columns: 1, rows: 1);
        var project = WriteProject($"{Declaration}\nIconAsset Face = Icon.Asset(\"face.png\");\nvoid Main() {{ Video.Init(); Hud.Print(Ui, 1, 0, $\"A{hole}\"); }}", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{Source}:5:{column}: error: {expected}"), stderr);
    }

    // A print with no glyph, of spaces the font lacks or of no character, builds.
    [Theory]
    [InlineData("gb", "   ")]
    [InlineData("nes", "")]
    [InlineData("sms", "   ")]
    public void A_print_of_no_glyph_builds(string target, string text)
    {
        WriteFont("font.png", columns: 3, rows: 1);

        var (exitCode, stderr) = Build(target, $"{Declaration}\nvoid Main() {{ Video.Init(); Text.Print(Ui, 1, 1, \"{text}\"); }}");

        Assert.True(exitCode == 0, stderr);
    }

    // A font declared and never printed loads nothing, and the report lists no font.
    [Fact]
    public void A_font_no_call_prints_is_not_in_the_build_report()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");

        var (exitCode, stderr) = Build("gb", $"{Declaration}\nvoid Main() {{ Video.Init(); }}", "--build-report-out", report);

        Assert.True(exitCode == 0, stderr);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        Assert.False(document.RootElement.TryGetProperty("fonts", out _));
    }

    [Theory]
    [InlineData("Text.Print(3, 1, 1, \"AB\");", 40)]
    [InlineData("u8 f = 3; Text.Print(f, 1, 1, \"AB\");", 50)]
    public void A_print_whose_font_is_no_declared_font_fails_at_the_argument(string print, int column)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        var project = WriteProject($"{Declaration}\nvoid Main() {{ Video.Init(); {print} }}", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{Source}:4:{column}: error: 'Text.Print' argument 1 must be the name of a declared font, such as Ui of FontAsset Ui = Font.Asset(...)."),
            stderr);
    }

    // An icon is one 8x8 picture (#3376): an image of another size fails at its declaration.
    [Fact]
    public void An_icon_image_that_is_no_8x8_picture_fails_at_the_declaration()
    {
        WriteFont("face.png", columns: 2, rows: 1);
        var project = WriteProject("IconAsset Face = Icon.Asset(\"face.png\");\nvoid Main() { Video.Init(); }", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{Source}:3:18: error: Icon 'Face' image 'face.png' is 16x8 pixels; an icon takes one cell of text, so draw it in 8x8 pixels."),
            stderr);
    }

    // An icon's image is checked as a font's, and the error names what it holds.
    [Theory]
    [InlineData("\"face.bmp\"", 18, "Icon 'Face' image 'face.bmp' must be a .png file.")]
    [InlineData("\"face.png\"", 18, "Icon 'Face' image 'face.png' does not exist; add a PNG of one 8x8 picture there, or its variant for this target, 'face.gb.png'.")]
    [InlineData("\"\"", 29, "Icon 'Face' path must not be empty.")]
    public void An_icon_image_that_cannot_load_fails_at_the_declaration(string path, int column, string expected)
    {
        var project = WriteProject($"IconAsset Face = Icon.Asset({path});\nvoid Main() {{ Video.Init(); }}", "gb");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{Source}:3:{column}: error: {expected}"), stderr);
    }

    // An icon a local holds, or a parameter, is a hole of text as a declared one is; CrossTargetAssetSelectorTests shows
    // which one prints.
    [Fact]
    public void An_icon_kept_in_a_local_and_a_parameter_builds_on_every_target()
    {
        WriteFont("font.png", columns: 3, rows: 1);
        WriteFont("face.png", columns: 1, rows: 1);
        var project = WriteProject($$"""
            {{Declaration}}
            IconAsset Happy = Icon.Asset("face.png");
            IconAsset Sad = Icon.Asset(path: "face.png");

            void Show(IconAsset face) { Hud.Print(Ui, 0, 0, $"{face}A"); }
            void Main()
            {
                Video.Init();
                IconAsset face = Happy;
                while (true)
                {
                    Video.WaitVBlank();
                    face = Sad;
                    Hud.Print(Ui, 0, 1, $"B{face}");
                    Show(face);
                }
            }
            """);

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal("", stderr);
        Assert.Equal(0, exitCode);
        Assert.Equal(Lines("gb: ok", "nes: ok", "sms: ok", "gg: ok"), stdout);
    }

    // A sprite of 16 frames of 16x16 takes 64 tiles from tile 6, and the glyphs follow from tile 70 up to the 256 tiles
    // a background cell numbers: 186 printed glyphs fill them, and 187 pass them, whose error is at the font's first print.
    [Theory]
    [InlineData("gb", "Game Boy")]
    [InlineData("nes", "NES")]
    [InlineData("sms", "Master System")]
    public void Glyphs_fill_the_background_tiles_and_one_more_fails_at_the_print(string target, string machine)
    {
        var characters = string.Concat(Enumerable.Range(0x21, 0x5E).Concat(Enumerable.Range(0xA1, 0x5F)).Select(code => (char)code).Where(character => character is not ('"' or '\\')));
        WriteFont("font.png", columns: characters.Length, rows: 1);
        TestSprite.Write(Path.Combine(workspace.FullName, "big.aseprite"), 16, 16, 16, (x, y) =>
            (x % 8) + (8 * (y % 8)) <= (x / 8) + (32 * (y / 8)) ? ((byte R, byte G, byte B)?)((byte)0, (byte)0, (byte)0) : null);
        string Program(string printed) =>
            $"SpriteAsset Big = Sprite.Asset(\"big.aseprite\");\nFontAsset Ui = Font.Asset(\"font.png\", \"{characters}\");\nvoid Main() {{ Video.Init(); Text.Print(Ui, 0, 0, \"{printed}\"); Tilemap.Set(0, 1, 6); }}";

        var (fills, _, filled) = Run("check", WriteProject(Program(characters[1..]), target));
        var (passes, _, passed) = Run("check", WriteProject(Program(characters), target));

        Assert.True(fills == 0, filled);
        Assert.Equal(1, passes);
        Assert.Equal(
            [$"{Source}:5:29: error: Font 'Ui' loads 187 glyphs from background tile 70, past the 256 background tiles the {machine} numbers; print fewer different characters, or use fewer sprite tiles."],
            passed.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Where(line => line.Contains(": error: ", StringComparison.Ordinal)));
    }

    // A font a dynamic u8[N] print loads every ASCII glyph of, with a constant print of its other characters, passes the
    // background tiles as above: the advice trims the font for the buffer and asks for fewer constant characters (#4244).
    [Fact]
    public void A_dynamic_text_font_past_the_background_tiles_advises_trimming_it()
    {
        var characters = string.Concat(Enumerable.Range(0x21, 0x5E).Concat(Enumerable.Range(0xA1, 0x5F)).Select(code => (char)code).Where(character => character is not ('"' or '\\')));
        WriteFont("font.png", columns: characters.Length, rows: 1);
        TestSprite.Write(Path.Combine(workspace.FullName, "big.aseprite"), 16, 16, 16, (x, y) =>
            (x % 8) + (8 * (y % 8)) <= (x / 8) + (32 * (y / 8)) ? ((byte R, byte G, byte B)?)((byte)0, (byte)0, (byte)0) : null);
        var accented = string.Concat(characters.Where(character => character > '\x7F'));
        var program = $"SpriteAsset Big = Sprite.Asset(\"big.aseprite\");\nFontAsset Ui = Font.Asset(\"font.png\", \"{characters}\");\n"
            + $"void Main() {{ Video.Init(); u8 buffer[4]; buffer[0] = 65; Text.Print(Ui, 0, 0, $\"{{buffer}}\"); Text.Print(Ui, 0, 1, \"{accented}\"); Tilemap.Set(0, 2, 6); }}";

        var (passes, _, passed) = Run("check", WriteProject(program, "gb"));

        Assert.Equal(1, passes);
        Assert.Contains(
            "error: Font 'Ui' loads 187 glyphs from background tile 70, past the 256 background tiles the Game Boy numbers; print fewer different characters, trim font 'Ui' to the characters its dynamic text prints need, or use fewer sprite tiles.",
            passed,
            StringComparison.Ordinal);
    }

    // A FontAsset parameter or local passes its font to a setup print (#3243): each print loads its glyphs from the font
    // its caller or the local names, and nothing else, in a program of two fonts; a local declared without one holds the
    // first font. A program without Hud.Print has no HUD, so its report has no hud entry (#3236).
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_font_parameter_or_local_prints_in_setup_with_the_font_it_names(string target)
    {
        WriteFont("font.png", columns: 3, rows: 1);
        WriteFont("big.png", columns: 3, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");

        var (exitCode, stderr) = Build(target, $$"""
            {{Declaration}}
            FontAsset Big = Font.Asset("big.png", "AB!");
            void Title(FontAsset font, string text) { Text.Print(font, 2, 2, text); }
            void Main()
            {
                Video.Init();
                Title(Ui, "A");
                Title(Big, "B");
                FontAsset chosen = Big;
                Text.Print(chosen, 1, 1, "!");
                FontAsset first;
                Text.Print(first, 3, 3, "B");
                { FontAsset other = Big; Text.Print(other, 4, 4, "A"); }
                for (u8 i = 0; i < 1; i += 1) { FontAsset other = Ui; other = Big; }
            }
            """, "--build-report-out", report);

        Assert.True(exitCode == 0, stderr);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal(
            [("Ui", "AB"), ("Big", "AB!")],
            document.RootElement.GetProperty("fonts").EnumerateArray().Select(font => (font.GetProperty("name").GetString(), font.GetProperty("glyphs").GetString())));
        Assert.False(document.RootElement.TryGetProperty("hud", out _));
    }

    // Printing a u8[N] array via Text.Print / Hud.Print loads all declared ASCII glyphs of the font, reserves only
    // the N kept cells on that row, with no whole-screen kept-cell warning (#4211, #4223).
    [Theory]
    [InlineData("gb", 10)]
    [InlineData("nes", 2)]
    [InlineData("sms", 10)]
    [InlineData("gg", 10)]
    public void Byte_array_interpolation_loads_font_ascii_glyphs_and_reserves_exact_cells(string target, int stateBytes)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?";
        WriteFont("font.png", columns: alphabet.Length, rows: 1);
        var report = Path.Combine(workspace.FullName, "report.json");

        var (exitCode, stderr) = Build(target, $$"""
            FontAsset Ui = Font.Asset("font.png", "{{alphabet}}");
            void Main()
            {
                Video.Init();
                u8 row0[6];
                u8 cursor[2];
                cursor[0] = 62;
                cursor[1] = 32;
                row0[0] = 65;
                row0[1] = 66;
                Text.Print(Ui, 1, 2, $"{cursor}{row0}");
            }
            """, "--build-report-out", report);

        Assert.True(exitCode == 0, stderr);
        Assert.DoesNotContain("cells of the screen, which the build keeps", stderr, StringComparison.Ordinal);
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal(
            [("Ui", alphabet)],
            document.RootElement.GetProperty("fonts").EnumerateArray().Select(font => (font.GetProperty("name").GetString(), font.GetProperty("glyphs").GetString())));
        Assert.Contains(
            document.RootElement.GetProperty("compilerStorage").EnumerateArray(),
            entry => entry.GetProperty("bytes").GetInt32() == stateBytes + (2 * 8)
                && entry.GetProperty("reason").GetString() == "the 8 cells the run-time Text.Print calls write, from the first to the last of each row, kept until the frame boundary writes them");
    }

    // Under a scrolling camera on Master System / Game Gear (Hud.UsesSprites), each cell of a u8[N] in Hud.Print
    // counts toward the HUD row's 8 sprites a scanline (#4211); the glyphs its font loads, which fit beside the scene and
    // in the sprite pattern table, cost no warning (#4244). Without scenes or sprite HUD, icons and u8[N] combine
    // in the same Hud.Print, and a font without ASCII glyphs builds cleanly.
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Byte_array_in_sprite_hud_warns_on_row_flicker_only(string target)
    {
        WriteFont("font.png", columns: 7, rows: 1);

        var (exitCode, stderr) = Build(target, HudProgram(Across, """
            FontAsset Ui = Font.Asset("font.png", "ABCDEF>");
            """, """
            u8 bark[8];
            bark[0] = 65;
            Hud.Print(Ui, 1, 0, $"> {bark}");
            """));

        Assert.True(exitCode == 0, stderr);
        Assert.DoesNotContain("RS2000", stderr, StringComparison.Ordinal);
        Assert.Contains("The HUD's row 0 has 9.", stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Byte_array_in_scene_it_fits_beside_builds_without_a_warning(string target)
    {
        WriteFont("font.png", columns: 7, rows: 1);

        var (exitCode, stderr) = Build(target, HudProgram("", """
            FontAsset Ui = Font.Asset("font.png", "ABCDEF>");
            """, """
            u8 buf[4];
            buf[0] = 65;
            Hud.Print(Ui, 1, 0, $"{buf}");
            Hud.Print(Ui, 1, 1, $"{buf}");
            """));

        Assert.True(exitCode == 0, stderr);
        Assert.DoesNotContain("warning", stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Byte_array_combines_with_icons_in_hud_and_a_font_without_ascii_glyphs_builds(string target)
    {
        WriteFont("small.png", columns: 4, rows: 1);
        WriteFont("accent.png", columns: 3, rows: 1);
        WriteFont("face.png", columns: 1, rows: 1);

        var (exitCode, stderr) = Build(target, """
            FontAsset Small = Font.Asset("small.png", "ABCD");
            FontAsset Accents = Font.Asset("accent.png", "ÀÉÿ");
            IconAsset Face = Icon.Asset("face.png");
            void Main()
            {
                Video.Init();
                u8 buf[4];
                buf[0] = 65;
                Hud.Print(Small, 0, 0, $"{Face}{buf}");
                Hud.Print(Small, 0, 1, $"{buf}");
                Text.Print(Accents, 1, 2, $"{buf}");
            }
            """);

        Assert.True(exitCode == 0, stderr);
    }

    private (int ExitCode, string Stderr) Build(string target, string program, params string[] options)
    {
        File.WriteAllText(Source, $"import RetroSharp.Portable2D;\n\n{program}\n");
        var (exitCode, _, stderr) = Run(["--target", target, "--out", Path.Combine(workspace.FullName, $"game.{target}"), .. options, Source]);
        return (exitCode, stderr);
    }

    private string Source => Path.Combine(workspace.FullName, "main.rcs");

    private void WriteFont(string name, int columns, int rows) =>
        TestPng.Write(Path.Combine(workspace.FullName, name), columns * 8, rows * 8, (x, y) => (x + y) % 3 == 0 ? ((byte R, byte G, byte B)?)((byte)0, (byte)0, (byte)0) : null);

    private string WriteProject(string program, params string[] targets)
    {
        File.WriteAllText(Source, $"import RetroSharp.Portable2D;\n\n{program}\n");
        var project = Path.Combine(workspace.FullName, "game.retrosharp.json");
        var targetList = string.Join(", ", (targets.Length == 0 ? ["gb", "nes", "sms", "gg"] : targets).Select(target => $"\"{target}\""));
        File.WriteAllText(project, $$"""{ "targets": [{{targetList}}], "sources": ["main.rcs"] }""");
        return project;
    }

    private byte[] Rom(string target, string program)
    {
        File.WriteAllText(Source, $"import RetroSharp.Portable2D;\n\n{program}\n");
        var output = Path.Combine(workspace.FullName, $"game.{target}");
        var (exitCode, _, stderr) = Run("--target", target, "--out", output, Source);
        Assert.True(exitCode == 0, stderr);
        return File.ReadAllBytes(output);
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
