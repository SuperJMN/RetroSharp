namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

// The merge reads each of the author's files once and composes a project in namespaces with the libraries in one
// coinage, which writes the internal names into the trees it read (#2876, #2889): each row is checked by the name the
// merge wrote where a file names a declaration, or by what the program's bind says.
public sealed class PhysicalNamespaceSourceComposerTests
{
    [Fact]
    public void Top_level_constant_references_follow_their_namespaced_declaration()
    {
        var root = Root("constants");
        var limits = Path.Combine(root, "level", "limits.rcs");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root,
            (limits, """
                const i16 Lead = 12;
                const i16 Span = Lead + 1;
                const u8 Steps[] = [1, 2];
                static class Board { const u8 Kinds[] = [3, 4]; static i16 Lead; static i16 Read() => Lead; }
                """),
            (main, """
                using Game.Level;
                struct Window { u8 rows[Span]; }
                inline i16 Shift(i16 Lead) => Lead + Span;
                void Main()
                {
                    i16 first = Lead;
                    u8 step = Steps[1];
                    u8 kind = Board.Kinds[step];
                    if (first > 0)
                    {
                        i16 Lead = 2;
                        i16 inner = Lead;
                        u8 Steps[2];
                        u8 local = Steps[0];
                    }
                    for (i16 Lead = 0; Lead < 2; Lead += 1) { i16 counted = Lead; }
                    i16 second = Shift(Lead);
                    i16 Lead = 5;
                    i16 third = Lead;
                }
                """));

        // A const array is a constant too; a static field that shares the constant's name is the one its class's code names.
        AssertWritten(program, limits,
            ("const i16 |Span", "Game_Level_Span"), ("Span = |Lead", "Game_Level_Lead"), ("const u8 |Steps", "Game_Level_Steps"), ("Read() => |Lead", "Lead"));
        // A parameter that shares the constant's name keeps its own binding, and locals shadow the constant only inside
        // their block and after their declaration.
        AssertWritten(program, main,
            ("rows[|Span]", "Game_Level_Span"),
            ("i16 |Shift", "Game_Shift"),
            ("=> |Lead + Span", "Lead"),
            ("Lead + |Span", "Game_Level_Span"),
            ("first = |Lead", "Game_Level_Lead"),
            ("step = |Steps", "Game_Level_Steps"),
            ("kind = |Board", "Game_Level_Board"),
            ("inner = |Lead", "Lead"),
            ("local = |Steps", "Steps"),
            ("counted = |Lead", "Lead"),
            ("second = |Shift", "Game_Shift"),
            ("Shift(|Lead)", "Game_Level_Lead"),
            ("third = |Lead", "Lead"));
    }

    // In 'X.M' the nearest name X is what X names, as in C#: a namespace's type past a farther one, and a value past a
    // type of its name, also before a member the type declares (#2647); a value of the type X itself reads the type's
    // members through X ('Color Color'), which the SDK's types show in ValuesNamedAfterSdkTypesTests.
    [Fact]
    public void A_dotted_path_names_what_its_nearest_first_name_names()
    {
        var root = Root("type-members");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root,
            (Path.Combine(root, "level", "kinds.rcs"), """
                enum Shade { Dark, Light }
                enum Mode { A, B }
                static class Board { const u8 Width = 4; const u8 Cells[] = [1, 2]; static u8 score; static u8 count; static Counter counter; static Counter counters[2]; static u8 Make() => 1; }
                struct Counter { u8 count; void Inc() { count++; } }
                """),
            (main, """
                using Game.Level;
                enum Mode { C }
                void Main()
                {
                    Shade dark = Shade.Dark;
                    Shade light = Level.Shade.Light;
                    Mode own = Mode.C;
                    u8 opened = Mode.A;
                    u8 width = Board.Width;
                    u8 cell = Board.Cells[1];
                    u8 made = Board.Make();
                    Board.score = 5;
                    Board.counter.Inc();
                    Board.counters[1].Inc();
                    u8 slots = countof(Board.counters);
                    Counter Shade;
                    Shade.count = 1;
                    Counter Board;
                    Board.count = 2;
                    Board.Make = 3;
                    u8 owned = Board.Count();
                }
                """));

        AssertWritten(program, main,
            ("dark = |Shade", "Game_Level_Shade"),
            ("light = |Level.Shade", "Game_Level_Shade"),
            // The game's own Mode hides the opened one, also before a member only the opened one declares, as in C#.
            ("own = |Mode", "Game_Mode"),
            ("opened = |Mode", "Game_Mode"),
            ("width = |Board", "Game_Level_Board"),
            ("cell = |Board", "Game_Level_Board"),
            ("made = |Board", "Game_Level_Board"),
            ("|Board.score", "Game_Level_Board"),
            // A static field's path goes on to a call, an element's call or a count as it goes on to a member.
            ("|Board.counter.", "Game_Level_Board"),
            ("|Board.counters[1]", "Game_Level_Board"),
            ("countof(|Board", "Game_Level_Board"),
            // A value hides the type of its name, also before a member both declare, and a static method is reached only
            // by a call.
            ("|Shade.count", "Shade"),
            ("|Board.count = 2", "Board"),
            ("|Board.Make = 3", "Board"),
            ("owned = |Board", "Board"));
    }

    // A type name repeated in one namespace is rejected with both declarations as their authors wrote them.
    [Fact]
    public void A_type_name_repeated_in_a_namespace_names_both_declarations_as_written()
    {
        var root = Root("repeated-type");

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Game(root,
            (Path.Combine(root, "main.rcs"), "static class Board { }\nstruct Board { u8 a; }\nvoid Main() { }\n")));

        Assert.Equal(
            "Cannot declare 'struct Board': the program already declares 'static class Board'; choose another name.",
            thrown.Diagnostics.Single().Message);
    }

    // A name with '_' can spell another folder's path, so two declarations of two namespaces would be compiled under
    // one name: the later one is rejected where it is written, both named as written, also when the language would
    // otherwise take the two for target variants of one function and mix them.
    [Theory]
    [InlineData(
        "struct Actors_Door { u8 a; }\nvoid Main() { }\n",
        "struct Door { u16 b; }\n",
        "Cannot declare 'struct Door' in namespace 'Game.Actors': 'struct Actors_Door' in namespace 'Game' compiles to the same name, since a declaration in a namespace compiles to the namespace's names and its own joined by '_'; rename one of them.")]
    [InlineData(
        "[target(\"gb\")] u8 Actors_f() { return 1; }\nvoid Main() { }\n",
        "[target(\"nes\")] u8 f() { return 2; }\n",
        "Cannot declare function 'f' in namespace 'Game.Actors': function 'Actors_f' in namespace 'Game' compiles to the same name, since a declaration in a namespace compiles to the namespace's names and its own joined by '_'; rename one of them.")]
    public void Two_declarations_compiled_under_one_name_are_rejected_at_the_later_one(string main, string actors, string message)
    {
        var root = Root("colliding-names");
        var door = Path.Combine(root, "actors", "door.rcs");

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Game(root, (Path.Combine(root, "main.rcs"), main), (door, actors)));

        var diagnostic = thrown.Diagnostics.Single();
        Assert.Equal((DiagnosticCodes.CompiledNameCollision, message), (diagnostic.Code, diagnostic.Message));
        Assert.Equal((door, 0), (diagnostic.Location.Document!.Path, diagnostic.Location.Start));
    }

    // A namespace with no letter or digit is '_', so a declaration in it compiles to '__' and its name: one that would begin
    // with the prefix the compiler and the SDK reserve is rejected at it, in the author's words (#3218).
    [Fact]
    public void A_declaration_a_namespace_compiles_to_a_reserved_name_is_rejected_at_it()
    {
        var root = Root("reserved-names");
        var main = Path.Combine(root, "main.rcs");
        const string source = "void rs_zero(u8 value) { }\nvoid Main() { rs_zero(1); }\n";

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Game(root, "_", Registry(), (main, source)));

        var diagnostic = thrown.Diagnostics.Single();
        Assert.Equal(
            (DiagnosticCodes.ReservedName, "Cannot declare function 'rs_zero' in namespace '_': its namespace makes the name it compiles to begin with '__rs_', which only the compiler and the SDK may declare; give the namespace a name that begins with a letter."),
            (diagnostic.Code, diagnostic.Message));
        Assert.Equal((main, 0), (diagnostic.Location.Document!.Path, diagnostic.Location.Start));
    }

    // An author's name is not renamed, so one that spells a physical library's coined name is rejected in the author's file.
    [Fact]
    public void An_authored_declaration_spelled_like_a_library_coined_name_is_rejected_in_the_authored_file()
    {
        var root = LibraryRoot("colliding-names");
        var main = Path.Combine(root, "..", "main.rcs");
        const string authored = "import Lib.Physical;\nu8 Lib_Physical_Api() { return 2; }\nu8 Main() { return Api(); }\n";
        var registry = new SdkLibraryRegistry([Physical("Lib.Physical", root, ("api.rcs", "u8 Api() { return 1; }\n"))]);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Merge(Plain(main, authored), registry));

        var diagnostic = thrown.Diagnostics.Single();
        Assert.Equal(
            (DiagnosticCodes.CompiledNameCollision, "Cannot declare function 'Lib_Physical_Api': function 'Api' in namespace 'Lib.Physical' compiles to the same name, since a declaration in a namespace compiles to the namespace's names and its own joined by '_'; rename one of them."),
            (diagnostic.Code, diagnostic.Message));
        Assert.Equal((Path.GetFullPath(main), authored.IndexOf("u8 Lib_Physical_Api", StringComparison.Ordinal)), (diagnostic.Location.Document!.Path, diagnostic.Location.Start));
    }

    // What the language keeps apart composes: the entry point keeps its name in every folder, the target variants of
    // one function share one, and a type and a function of one compiled name are of two kinds.
    [Fact]
    public void Declarations_the_language_keeps_apart_compose_under_their_names()
    {
        var root = Root("apart-names");

        var program = Game(root,
            (Path.Combine(root, "gb", "main.rcs"), "[target(\"gb\")] void Main() { }\n"),
            (Path.Combine(root, "nes", "main.rcs"), "[target(\"nes\")] void Main() { }\n"),
            (Path.Combine(root, "actors", "gb.rcs"), "[target(\"gb\")] u8 Door() { return 1; }\n"),
            (Path.Combine(root, "actors", "nes.rcs"), "[target(\"nes\")] u8 Door() { return 2; }\n"),
            (Path.Combine(root, "types.rcs"), "struct Actors_Door { u8 a; }\n"));

        Assert.Equal(["Main", "Main", "Game_Actors_Door", "Game_Actors_Door"], program.Functions.Select(function => function.Name));
        Assert.Equal("Game_Actors_Door", Assert.Single(program.Aggregates).Name);
    }

    // A static call names the nearest type of its name, as in C#, also when only a farther one declares the method.
    [Fact]
    public void A_static_call_names_the_nearest_type_of_its_name()
    {
        var root = Root("static-call");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root,
            (Path.Combine(root, "level", "video.rcs"), "static class Video { static u8 Init() => 1; }\n"),
            (main, "using Game.Level;\nstruct Video { u8 x; }\nvoid Main() { u8 ready = Video.Init(); }\n"));

        AssertWritten(program, main, ("ready = |Video", "Game_Video"));
    }

    // A name is found in the nearest scope that declares it: the file's own namespace, its globals, the namespaces it
    // opens; a type hides a namespace of its name, a path may spell a folder as written, and a name two opened
    // namespaces declare is left as written for the language to report.
    [Theory]
    [InlineData("", "Shade Shade = Shade.Dark; Shade = Shade.Light;", "Shade = |Shade.Light", "Game_Level_Shade")]
    [InlineData("const u8 Width = 9;", "u8 w = Width;", "w = |Width", "Game_Width")]
    [InlineData("u8 Width;", "u8 w = Width;", "w = |Width", "Width")]
    [InlineData("", "u8 w = level.Paint();", "w = |level", "Game_Level_Paint")]
    [InlineData("struct Level { u8 y; }", "u8 w = Level.Paint();", "w = |Level", "Game_Level")]
    [InlineData("", "u8 w = Paint();", "w = |Paint", "Paint")]
    public void A_name_is_found_in_the_nearest_scope_that_declares_it(string declarations, string statement, string marker, string expected)
    {
        var root = Root("nearest-scope");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root,
            (Path.Combine(root, "level", "kinds.rcs"), "enum Shade { Dark, Light }\nconst u8 Width = 4;\nu8 Paint() => 1;\n"),
            (Path.Combine(root, "art", "c.rcs"), "u8 Paint() => 2;\n"),
            (main, $"using Game.Level;\nusing Game.Art;\n{declarations}\nvoid Main() {{ {statement} }}\n"));

        AssertWritten(program, main, (marker, expected));
    }

    // As in C#, a bare name sees the file's own namespace and each one around it, nearest first and before the ones the
    // file opens, but not a namespace inside another or beside it that the file does not open.
    [Theory]
    [InlineData("main.rcs", "Door d; d.x = 1;", "|Door d", "Door")]
    [InlineData("main.rcs", "u8 w = Limit;", "w = |Limit", "Limit")]
    [InlineData("main.rcs", "u8 w = Knock();", "w = |Knock", "Knock")]
    [InlineData("rooms/site.rcs", "u8 w = Depth;", "w = |Depth", "Depth")]
    [InlineData("rooms/inner/site.rcs", "u8 w = Limit;", "w = |Limit", "Game_Rooms_Limit")]
    [InlineData("rooms/inner/site.rcs", "u8 w = Tone;", "w = |Tone", "Game_Rooms_Tone")]
    [InlineData("rooms/site.rcs", "u8 w = Echo;", "w = |Echo", "Game_Echo")]
    [InlineData("rooms/site.rcs", "u8 w = Bell;", "w = |Bell", "Game_Hall_Bell")]
    public void A_name_sees_the_namespaces_around_its_file_not_those_inside_or_beside_it(string site, string statement, string marker, string expected)
    {
        var root = Root("enclosing-scope");
        var file = Path.Combine(root, site);
        var program = Game(root,
            (Path.Combine(root, "rooms", "r.rcs"), "struct Door { u8 x; }\nconst u8 Limit = 3;\nu8 Knock() => 1;\nconst u8 Tone = 7;\n"),
            (Path.Combine(root, "hall", "h.rcs"), "const u8 Bell = 2;\nconst u8 Echo = 4;\n"),
            (Path.Combine(root, "level", "l.rcs"), "const u8 Depth = 8;\n"),
            (Path.Combine(root, "top.rcs"), "const u8 Echo = 6;\nconst u8 Tone = 9;\n"),
            (file, $"using Game.Hall;\nvoid Main() {{ {statement} }}\n"));

        AssertWritten(program, file, (marker, expected));
    }

    // A path names a namespace inside the file's own namespace, then inside each one around it, before one the file opens.
    [Fact]
    public void A_path_names_the_nearest_namespace_of_its_name()
    {
        var root = Root("nearest-namespace");
        var probe = Path.Combine(root, "level", "l.rcs");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root,
            (Path.Combine(root, "art", "a.rcs"), "const u8 Width = 1;\n"),
            (Path.Combine(root, "shapes", "s.rcs"), "const u8 Size = 3;\n"),
            (Path.Combine(root, "level", "art", "b.rcs"), "const u8 Width = 2;\n"),
            (probe, "u8 Probe() => Shapes.Size;\n"),
            (main, "using Game.Level;\nvoid Main() { u8 w = Art.Width; }\n"));

        AssertWritten(program, main, ("w = |Art", "Game_Art_Width"));
        AssertWritten(program, probe, ("u8 |Probe", "Game_Level_Probe"), ("=> |Shapes", "Game_Shapes_Size"));
    }

    [Fact]
    public void Target_variants_of_a_function_resolve_to_their_one_namespaced_name()
    {
        var root = Root("target-variants");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root,
            (Path.Combine(root, "level", "art.rcs"), """
                inline pure [target("gb")] u8 Wall() => 6;
                inline pure [target("nes")] u8 Wall() => 1;
                static class Meter
                {
                    static inline pure [target("gb")] u8 Tile() => 8;
                    static inline pure [target("nes")] u8 Tile() => 3;
                }
                """),
            (main, """
                using Game.Level;
                inline pure [target("gb")] u8 MeterTile() => 8;
                inline pure [target("nes")] u8 MeterTile() => 3;
                void Main()
                {
                    u8 tile = MeterTile();
                    u8 wall = Level.Wall();
                    u8 meter = Meter.Tile();
                    u8 qualifiedMeter = Level.Meter.Tile();
                }
                """));

        // Unqualified, namespace-qualified and static-method calls each reach the variants' one name.
        AssertWritten(program, main,
            ("u8 |MeterTile() => 8", "Game_MeterTile"),
            ("u8 |MeterTile() => 3", "Game_MeterTile"),
            ("tile = |MeterTile", "Game_MeterTile"),
            ("wall = |Level", "Game_Level_Wall"),
            ("meter = |Meter", "Game_Level_Meter"),
            ("qualifiedMeter = Level.|Meter", "Game_Level_Meter"));
    }

    // A class's methods are the innermost scope of its methods' bodies, so a function of the same name in a namespace
    // around the class's, or in the class's own, does not take a bare call of a sibling method there; a parameter
    // default is outside the body and calls the function.
    [Theory]
    [InlineData("c.rcs", "Game_Twice")]
    [InlineData("frame/b.rcs", "Game_Frame_Twice")]
    public void A_method_calls_its_sibling_method_before_a_function_of_the_same_name(string functionFile, string function)
    {
        var root = Root("sibling-methods");
        var hero = Path.Combine(root, "frame", "a.rcs");
        var other = Path.Combine(root, functionFile);
        var program = Game(root,
            (hero, "struct Hero { u8 Twice(u8 v) { return v + v; } u8 F() { return Twice(3); } u8 H(u8 k = Twice(1)) { return k; } }\n"),
            (other, "u8 Twice(u8 v) { return v + 1; }\nu8 Other() { return Twice(2); }\n"));

        AssertWritten(program, hero, ("return |Twice(3)", "Twice"), ("k = |Twice(1)", function));
        AssertWritten(program, other, ("return |Twice(2)", function));
    }

    // A receiver function written for a class is its member (#3068): a bare call in the class's method calls it on the
    // receiver, by the member name its author wrote; a call outside passes the receiver and names the function.
    [Fact]
    public void A_bare_call_of_a_receiver_function_in_its_class_keeps_its_authors_member_name()
    {
        var root = Root("receiver-members");
        var hero = Path.Combine(root, "a.rcs");
        var other = Path.Combine(root, "c.rcs");
        var program = Game(root,
            (hero, "struct Hero { u8 v; u8 F() { return Twice(); } }\n"),
            (other, "u8 Twice(this Hero hero) { return hero.v + hero.v; }\nu8 Other(Hero hero) { return Twice(hero); }\n"));

        AssertWritten(program, hero, ("return |Twice()", "Twice"));
        AssertWritten(program, other, ("return |Twice(hero)", "Game_Twice"));
    }

    // Each file of the merge is its own tree (#2712): a plain library's text has a document of its own, a physical
    // library's file is itself, and the author's source is the file the merge received; the program lists them in the
    // order a single text of them all did, physical libraries first, then plain ones in import order, then the author's.
    [Fact]
    public void The_library_merge_places_each_declaration_in_its_own_file_in_composition_order()
    {
        var root = LibraryRoot("origins");
        var file = Path.Combine(root, "api.rcs");
        var main = Path.Combine(root, "..", "main.rcs");
        const string apiSource = "// \U0001F600\nimport Lib.Plain;\nu8 Api() { return 1; }\n";
        const string plainSource = "u8 PlainValue() { return 2; }\n";
        const string otherPlainSource = "import Lib.Plain;\nu8 OtherValue() { return 3; }\n";
        var registry = new SdkLibraryRegistry(
        [
            new SdkLibrary("Lib.Plain", _ => plainSource),
            new SdkLibrary("Lib.OtherPlain", _ => otherPlainSource),
            Physical("Lib.Physical", root, ("api.rcs", apiSource)),
        ]);
        const string authored = "import Lib.Plain;\nimport Lib.OtherPlain;\nimport Lib.Physical;\nu8 Main() { return PlainValue() + OtherValue() + Api(); }\n";

        var merged = Merge(Plain(main, authored), registry);

        Assert.Equal(
        [
            ("Lib_Physical_Api", file, apiSource.IndexOf("u8 Api", StringComparison.Ordinal)),
            ("PlainValue", "<sdk library Lib.Plain>", 0),
            ("OtherValue", "<sdk library Lib.OtherPlain>", otherPlainSource.IndexOf("u8 OtherValue", StringComparison.Ordinal)),
            ("Main", Path.GetFullPath(main), authored.IndexOf("u8 Main", StringComparison.Ordinal)),
        ],
            merged.Program.Functions.Select(function => (function.Name, function.Span.Document!.Path, function.Span.Start)));
    }

    // A syntax error in a physical library's file is placed in that file as written.
    [Fact]
    public void A_syntax_error_in_a_physical_library_file_is_placed_where_its_author_wrote_it()
    {
        var root = LibraryRoot("syntax");
        var file = Path.Combine(root, "api.rcs");
        const string apiSource = "import Lib.Plain;\nu8 Api() { u8 x = ; return 1; }\n";
        var registry = new SdkLibraryRegistry(
        [
            new SdkLibrary("Lib.Plain", _ => "u8 PlainValue() { return 2; }\n"),
            Physical("Lib.Physical", root, ("api.rcs", apiSource)),
        ]);

        var thrown = Assert.Throws<CompilerDiagnosticException>(() =>
            Merge(Plain(Path.Combine(root, "main.rcs"), "import Lib.Physical;\nu8 Main() { return Api(); }\n"), registry));

        var location = thrown.Diagnostics.Single().Location;
        Assert.Equal((DiagnosticCodes.SyntaxError, file, apiSource), (thrown.Diagnostics.Single().Code, location.Document!.Path, location.Document.Text));
        Assert.Equal(apiSource.IndexOf("; return", StringComparison.Ordinal), location.Start);
    }

    // Without a physical library nothing is composed: each file is read as written, a library after those it imports.
    [Fact]
    public void The_library_merge_of_plain_libraries_places_each_after_the_libraries_it_imports()
    {
        const string plainSource = "import Lib.Base;\nu8 PlainValue() { return 2; }\n";
        var registry = new SdkLibraryRegistry(
        [
            new SdkLibrary("Lib.Base", _ => "u8 BaseValue() { return 1; }\n"),
            new SdkLibrary("Lib.Plain", _ => plainSource),
        ]);
        var main = Path.Combine(Path.GetTempPath(), "retrosharp-merge-plain", "main.rcs");
        const string authored = "import Lib.Plain;\nu8 Main() { return PlainValue(); }\n";

        var merged = Merge(Plain(main, authored), registry);

        Assert.Equal(
        [
            ("BaseValue", "<sdk library Lib.Base>", 0),
            ("PlainValue", "<sdk library Lib.Plain>", plainSource.IndexOf("u8 PlainValue", StringComparison.Ordinal)),
            ("Main", main, authored.IndexOf("u8 Main", StringComparison.Ordinal)),
        ],
            merged.Program.Functions.Select(function => (function.Name, function.Span.Document!.Path, function.Span.Start)));
        Assert.Empty(merged.Definitions);
    }

    // A consumer's using opens the namespace it names for its bare names, past another namespace's of the same name.
    [Fact]
    public void A_consumer_using_reaches_its_namespace_past_another_of_the_same_name()
    {
        var merged = MergeWithLibrary("using", [("a/x.rcs", "const u8 X = 1;\n"), ("b/x.rcs", "const u8 X = 2;\n")],
            "import Lib;\nusing Lib.A;\nu8 Main() { return X; }\n");

        Assert.Equal("Lib_A_X", ((IdentifierSyntax)Returned(merged, "Main")).Identifier);
    }

    // A consumer's path may start inside a root, as inside a namespace a using opens.
    [Fact]
    public void A_consumer_path_starts_inside_a_root_namespace()
    {
        var merged = MergeWithLibrary("root-path", [("a/x.rcs", "const u8 X = 1;\n")], "import Lib;\nu8 Main() { return A.X; }\n");

        Assert.Equal("Lib_A_X", ((IdentifierSyntax)Returned(merged, "Main")).Identifier);
    }

    [Theory]
    [InlineData("")]
    [InlineData("u8 Lib = 1; ")]
    public void A_plain_file_needs_its_own_using_for_a_call_in_a_library_namespace(string local)
    {
        var root = LibraryRoot("using-files");
        var draw = Path.Combine(root, "draw.rcs");
        var source = $"// Drawing\nvoid Draw() {{ {local}Paint(); }}";
        ProgramSyntax Program(string text) => MergeWithLibrary("using-files", [("art/paint.rcs", "void Paint() { }")],
            SdkProjectSources.Plain(
            [
                new PhysicalNamespaceSourceFile(Path.Combine(root, "main.rcs"), "import Lib;\nusing Lib.Art;\nvoid Main() { Paint(); Draw(); }"),
                new PhysicalNamespaceSourceFile(draw, text),
            ])).Program;

        var error = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(Program(source)));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.UndeclaredCall, diagnostic.Code);
        Assert.Equal((draw, source.IndexOf("Paint", StringComparison.Ordinal)), (diagnostic.Location.Document!.Path, diagnostic.Location.Start));
        Assert.Contains("using Lib.Art;", diagnostic.Message, StringComparison.Ordinal);
        LowerWhole(Program("using Lib.Art;\n" + source));
    }

    [Fact]
    public void Plain_files_share_declarations_and_library_imports_but_open_namespaces_independently()
    {
        var root = LibraryRoot("independent");

        var merged = MergeWithLibrary("independent", [("a/point.rcs", "struct Point { u8 x; }"), ("b/point.rcs", "struct Point { u8 y; }")],
            SdkProjectSources.Plain(
            [
                new PhysicalNamespaceSourceFile(Path.Combine(root, "main.rcs"), "import Lib;\nusing Lib.A;\nvoid Main() { Point p; p.x = Read(); }"),
                new PhysicalNamespaceSourceFile(Path.Combine(root, "read.rcs"), "using Lib.B;\nu8 Read() { Point p; p.y = 2; return p.y; }"),
            ]));

        LowerWhole(merged.Program);
    }

    // A local whose value a path through namespaces gives keeps the type its author wrote: a field its type lacks is
    // reported as one, by the type.
    [Fact]
    public void A_local_whose_value_is_a_path_through_namespaces_keeps_its_written_type()
    {
        var merged = MergeWithLibrary("local-path", [("a/box.rcs", "struct Box { u8 v; }\nBox Make() { Box b; b.v = 1; return b; }\n")],
            "import Lib;\nu8 Main() { Lib.A.Box b = Lib.A.Make(); return b.w; }\n");

        var error = Assert.Throws<CompilerDiagnosticException>(() => LowerWhole(merged.Program));

        Assert.Equal("Use of undeclared field 'w' in 'Main': 'b' is a 'Box', which declares no field 'w'.", error.Diagnostics[0].Message);
    }

    // A type pattern names a case of a library's union, in the library and in a consumer.
    [Fact]
    public void A_type_pattern_names_a_case_of_a_library_union()
    {
        var merged = MergeWithLibrary("pattern", [("shapes.rcs",
                "struct Circle { u8 r; }\nstruct Square { u8 s; }\nunion Shape(Circle, Square);\n"
                + "inline u8 Size(Shape shape) { u8 n = 0; switch (shape) { case Circle c { n = c.r; } case Square q { n = q.s; } } return n; }\n")],
            "import Lib;\nu8 seen = 0;\nvoid Main() { Circle c; c.r = 3; Shape shape = c; seen = Size(shape); switch (shape) { case Square q { seen = q.s; } case Circle k { seen = k.r; } } }\n");

        PrepareWhole(merged.Program);
    }

    // A path through namespaces names a library's type and a generic function with its type arguments.
    [Fact]
    public void A_consumer_path_through_namespaces_names_the_library_type_and_function()
    {
        var merged = MergeWithLibrary("paths", [("a/box.rcs", "struct Box { u8 v; }\nu8 Pick<T>(T v) { return 1; }\n")],
            "import Lib;\nu8 Main() { Lib.A.Box b; b.v = 2; return Lib.A.Pick<Lib.A.Box>(b); }\n");

        PrepareWhole(merged.Program);
    }

    // A library's generic struct constrained by its own interface is specialized for a consumer's class: the program lowers.
    [Fact]
    public void A_library_generic_class_constrained_by_its_own_interface_specializes_for_a_consumer()
    {
        var merged = MergeWithLibrary("generic", [("box.rcs", "interface IThing { u8 Value(); }\nstruct Box<T> where T : IThing { T item; u8 Read() { return item.Value(); } }\n")],
            "import Lib;\nstruct Coin : IThing { u8 v; u8 Value() { return v; } }\nu8 Main() { Box<Coin> box; return box.Read(); }\n");

        LowerWhole(merged.Program);
    }

    // A game's let local whose value is of one of its coined types, and an alias to one, are read through a member.
    [Fact]
    public void A_let_local_and_an_alias_of_a_game_type_are_read_through_a_member()
    {
        var root = Root("let-alias");

        LowerWhole(Game(root,
            (Path.Combine(root, "level", "box.rcs"), "struct Box { u8 v; }\nBox Make() { Box b; b.v = 1; return b; }\ntype Crate = Box;\n"),
            (Path.Combine(root, "main.rcs"), "using Game.Level;\nu8 Main() { let b = Make(); Crate c = b; return b.v + c.v; }\n")));
    }

    // An interface member's body returns the type its member names, a game's alias here, so the copy each type takes
    // satisfies the requirement the member answers.
    [Fact]
    public void An_interface_body_returns_the_game_type_its_member_names()
    {
        var root = Root("body-alias");

        PrepareWhole(Game(root,
            (Path.Combine(root, "level", "pixel.rcs"), "type Pixel = i16;\ninterface IActor { pure i16 X(); }\n"),
            (Path.Combine(root, "main.rcs"), "using Game.Level;\ninterface IEnemy : IActor { pure Pixel X() => 2; }\nstruct Crawler : IEnemy { u8 x; }\nvoid Main() { Crawler crawler; i16 x = crawler.X(); }\n")));
    }

    // A path after 'global::' starts at the global namespace, from any file, as C#'s: a file whose own namespace declares a
    // class 'Game' still names the namespace 'Game' through it, in a type and in a value, a call or a target (#2966).
    [Fact]
    public void A_path_after_global_starts_at_the_global_namespace()
    {
        var root = Root("global");
        var clash = Path.Combine(root, "lib", "clash.rcs");
        var program = Game(root,
            (Path.Combine(root, "main.rcs"), """
                struct Player { u8 x; }
                enum Kind { One, Two }
                static class Shared { static u8 count; static u8 items[2]; static u8 Read() => count; }
                const u8 Table[] = [1, 2];
                u8 Twice(u8 v) => v + v;
                void Main() { }
                """),
            (Path.Combine(root, "game", "inner.rcs"), "struct Player { u8 y; }"),
            (clash, """
                static class Game { const u8 K = 1; }
                u8 Probe(ref global::Game.Player player)
                {
                    global::Game.Player copy = player;
                    global::Game.Shared.count = Game.K;
                    global::Game.Shared.items[0] = global::Game.Table[1] + countof(global::Game.Table);
                    return global::Game.Kind.Two + global::Game.Shared.Read() + global::Game.Twice(copy.x);
                }
                """));

        AssertWritten(program, clash,
            ("u8 |Probe", "Game_Lib_Probe"),
            ("ref |global::Game.Player", "Game_Player"),
            ("|global::Game.Player copy", "Game_Player"),
            ("|global::Game.Shared.count", "Game_Shared"),
            ("count = |Game.K", "Game_Lib_Game"),
            ("global::Game.|Shared.items", "Game_Shared"),
            ("= global::Game.|Table[1]", "Game_Table"),
            ("countof(global::Game.|Table", "Game_Table"),
            ("return |global::Game.Kind", "Game_Kind"),
            ("Two + global::Game.|Shared", "Game_Shared"),
            ("Read() + |global::Game.Twice", "Game_Twice"));
    }

    // A call after global:: names the top-level function past one of its name in the caller's namespace.
    [Fact]
    public void A_call_after_global_names_the_top_level_function_past_a_nearer_one()
    {
        var merged = MergeWithLibrary("global-call", [("twice.rcs", "u8 Twice(u8 v) => v;\nu8 Probe() { return global::Twice(1) + Twice(2); }\n")],
            "import Lib;\nu8 Twice(u8 v) => v + v;\nvoid Main() { }\n");

        var sum = (BinaryExpressionSyntax)Returned(merged, "Lib_Probe");
        Assert.Equal(("Twice", "Lib_Twice"), (((FunctionCall)sum.Left).Name, ((FunctionCall)sum.Right).Name));
    }

    // A path after global:: through a namespace is written whole as what it names, so a parameter named as its root does
    // not hide it.
    [Fact]
    public void A_namespace_path_after_global_is_not_hidden_by_a_parameter_of_its_root_name()
    {
        var merged = MergeWithLibrary("global-root", [("a/x.rcs", "const u8 X = 1;\n")], "import Lib;\nu8 Read(u8 Lib) { return global::Lib.A.X; }\nvoid Main() { }\n");

        Assert.Empty(LanguageFrontend.Bind(merged.Program, new WholeProgram([])).Errors);
        Assert.Equal("Lib_A_X", ((IdentifierSyntax)Returned(merged, "Read")).Identifier);
    }

    // The game's files and the libraries' are one coinage, and a file finds names on its own side (#2889): a game file
    // looks in its namespaces, the game's globals, its usings, paths into the game's namespaces, the namespaceless
    // declarations, the roots and the top level; a library's file looks only at the libraries' declarations.

    // (a) A game file's simple name that a plain library and a library root both declare is the plain library's.
    [Fact]
    public void A_game_name_a_plain_library_and_a_root_declare_is_the_plain_librarys()
    {
        var root = Root("plain-before-root");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root, Registry(
                Physical("Lib", LibraryRoot("plain-before-root"), ("x.rcs", "const u8 X = 2;\n")),
                new SdkLibrary("Plain", _ => "const u8 X = 1;\n")),
            (main, "import Lib;\nimport Plain;\nu8 Main() { return X; }\n"));

        AssertWritten(program, main, ("return |X", "X"));
    }

    // (b) A library's file never sees a game global, and a game global named from another game namespace is the global
    // past a root's declaration of its name.
    [Fact]
    public void A_library_file_reads_a_roots_name_past_a_game_global_and_a_game_file_reads_the_global()
    {
        var root = Root("global-side");
        var reader = Path.Combine(LibraryRoot("global-side-reader"), "r.rcs");
        var enemy = Path.Combine(root, "enemy", "e.rcs");
        var program = Game(root, Registry(
                Physical("Lib", LibraryRoot("global-side"), ("x.rcs", "const u8 Count = 2;\n")),
                Physical("Reader", LibraryRoot("global-side-reader"), ("r.rcs", "import Lib;\nu8 Read() { return Count; }\n"))),
            (Path.Combine(root, "main.rcs"), "import Reader;\nvoid Main() { }\n"),
            (Path.Combine(root, "level", "l.rcs"), "u8 Count;\n"),
            (enemy, "u8 Look() { return Count; }\n"));

        AssertWritten(program, reader, ("return |Count", "Lib_Count"));
        AssertWritten(program, enemy, ("return |Count", "Count"));
    }

    // (c) A game path whose first name is a game namespace that lacks the member does not go on to a library's namespace
    // of that name.
    [Fact]
    public void A_game_path_into_a_game_namespace_without_the_member_is_not_a_librarys()
    {
        var root = Root("game-path-unresolved");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root, Registry(Physical("Lib", LibraryRoot("game-path-unresolved"), ("physics/b.rcs", "const u8 Body = 3;\n"))),
            (Path.Combine(root, "physics", "p.rcs"), "const u8 Mass = 1;\n"),
            (main, "import Lib;\nu8 Main() { return Physics.Body; }\n"));

        AssertWritten(program, main, ("return |Physics", "Physics"));
    }

    // A game folder or a game namespace path is the game's, past a Portable2D type of the path's first name (probes
    // 'hudpath' and 'gamepath'), as a type of the game's own namespace is past Portable2D's type of its name (#2890); a
    // game namespace that declares no next name of a path starts none, so the path reaches Portable2D's type.
    [Theory]
    [InlineData("hud/rows.rcs", "const u8 Rows = 2;\n", "u8 Main() { return Hud.Rows; }\n", "main.rcs", "return |Hud", "Game_Hud_Rows")]
    [InlineData("level/depth.rcs", "const u8 Depth = 2;\n", "u8 Main() { return Game.Level.Depth; }\n", "main.rcs", "return |Game", "Game_Level_Depth")]
    [InlineData("level/depth.rcs", "const u8 Depth = 2;\n", "void Main() { Game.Run(); }\n", "main.rcs", "|Game.Run", "RetroSharp_Portable2D_Game")]
    [InlineData("camera/c.rcs", "const u8 Zoom = 1;\n", "void Main() { Camera.Follow(); }\n", "main.rcs", "|Camera.Follow", "RetroSharp_Portable2D_Camera")]
    [InlineData("level/hold.rcs", "u8 Hold() { Hud h; return 0; }\n", "struct Hud { u8 rows; }\nvoid Main() { }\n", "level/hold.rcs", "|Hud h", "Game_Hud")]
    [InlineData("player.rcs", "struct Player { u8 x; }\n", "void Main() { global::Game.Player p; }\n", "main.rcs", "|global", "Game_Player")]
    public void A_game_name_is_the_games_past_a_portable2d_declaration(string path, string source, string main, string at, string marker, string expected)
    {
        var root = Root("portable2d-side");
        var program = Game(root, Portable2D(),
            (Path.Combine(root, "main.rcs"), "import RetroSharp.Portable2D;\n" + main),
            (Path.Combine(root, path), source));

        AssertWritten(program, Path.Combine(root, at), (marker, expected));
    }

    // A using of a game namespace opens the game's declaration past a plain library's of its name (probe 'usingplain').
    [Fact]
    public void A_using_of_a_game_namespace_is_the_games_past_a_plain_librarys_name()
    {
        var root = Root("using-plain");
        var main = Path.Combine(root, "main.rcs");
        var program = Game(root, Registry(new SdkLibrary("Plain", _ => "struct Door { u8 a; }\n")),
            (Path.Combine(root, "actors", "door.rcs"), "struct Door { u8 b; }\n"),
            (main, "import Plain;\nusing Game.Actors;\nvoid Main() { Door d; }\n"));

        AssertWritten(program, main, ("|Door d", "Game_Actors_Door"));
    }

    // A library rooted inside the game's root namespace reads its own root's names, past the game's of that name; the
    // game's folder of the library's name reads the game's root (probe 'nested'); and two nested libraries see each
    // other as namespaces around their files.
    [Fact]
    public void A_game_and_a_library_rooted_inside_its_namespace_each_read_their_own_names()
    {
        var root = Root("nested");
        var main = Path.Combine(root, "main.rcs");
        var timing = Path.Combine(root, "timing", "t.rcs");
        var clock = Path.Combine(LibraryRoot("nested-timing"), "clock", "c.rcs");
        var program = Game(root, "Acme", Registry(
                Physical("Acme.Timing", LibraryRoot("nested-timing"), ("d.rcs", "const u8 Depth = 1;\nu8 Tick() => Rate;\n"), ("clock/c.rcs", "u8 Read() { return Depth; }\n")),
                Physical("Acme", LibraryRoot("nested-acme"), ("r.rcs", "const u8 Rate = 1;\n"))),
            (main, "import Acme.Timing;\nimport Acme;\nconst u8 Depth = 4;\nu8 Main() { return Timing.ReadDepth(); }\n"),
            (timing, "u8 ReadDepth() { return Depth; }\n"));

        AssertWritten(program, main, ("return |Timing", "Acme_Timing_ReadDepth"));
        AssertWritten(program, clock, ("return |Depth", "Acme_Timing_Depth"));
        AssertWritten(program, Path.Combine(LibraryRoot("nested-timing"), "d.rcs"), ("=> |Rate", "Acme_Rate"));
        LowerWhole(program);
    }

    // A library's file sees none of the game's declarations, also those of a namespace around its own: a game rooted at
    // 'Acme' adds nothing to a library rooted at 'Acme.Timing', as a C# library does not see its consumer.
    [Fact]
    public void A_library_file_does_not_see_the_games_declarations_around_its_namespace()
    {
        var root = Root("library-side");
        var clock = Path.Combine(LibraryRoot("library-side"), "c.rcs");
        var program = Game(root, "Acme", Registry(Physical("Acme.Timing", LibraryRoot("library-side"), ("c.rcs", "u8 Extra() => Bonus;\n"))),
            (Path.Combine(root, "main.rcs"), "import Acme.Timing;\nconst u8 Bonus = 3;\nvoid Main() { }\n"));

        AssertWritten(program, clock, ("=> |Bonus", "Bonus"));
    }

    // A namespaceless type named as the game's root namespace would hide it after 'global::': it is rejected where it is
    // declared, naming the namespace.
    [Fact]
    public void A_plain_library_type_named_as_the_games_namespace_is_rejected()
    {
        var root = Root("hides-namespace");

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Game(root, Registry(new SdkLibrary("Plain", _ => "static class Game { }\n")),
            (Path.Combine(root, "main.rcs"), "import Plain;\nvoid Main() { }\n")));

        var diagnostic = thrown.Diagnostics.Single();
        Assert.Equal(DiagnosticCodes.DeclarationHidesNamespace, diagnostic.Code);
        Assert.Contains("'Game'", diagnostic.Message, StringComparison.Ordinal);
    }

    // The game's declarations and the libraries' are coined together: a plain library's name that spells a game type's
    // internal name is rejected at the game's declaration.
    [Fact]
    public void A_plain_library_name_that_spells_a_game_types_internal_name_is_rejected_at_the_games()
    {
        var root = Root("plain-collision");
        var file = Path.Combine(root, "main.rcs");

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Game(root, Registry(new SdkLibrary("Plain", _ => "struct Game_Hud { u8 b; }\n")),
            (file, "import Plain;\nstruct Hud { u8 a; }\nvoid Main() { }\n")));

        var diagnostic = thrown.Diagnostics.Single();
        Assert.Equal((DiagnosticCodes.CompiledNameCollision, file), (diagnostic.Code, diagnostic.Location.Document!.Path));
    }

    // A game rooted in Portable2D's namespace shares it: one of Portable2D's type names is a repeated type at the game's
    // declaration, and names of the game's own compose.
    [Fact]
    public void A_game_rooted_in_a_librarys_namespace_shares_its_names()
    {
        var root = Root("library-namespace");
        var file = Path.Combine(root, "main.rcs");

        var thrown = Assert.Throws<CompilerDiagnosticException>(() => Game(root, "RetroSharp.Portable2D", Portable2D(),
            (file, "import RetroSharp.Portable2D;\nstruct Hud { u8 a; }\nvoid Main() { }\n")));
        Game(root, "RetroSharp.Portable2D", Portable2D(), (file, "import RetroSharp.Portable2D;\nstruct Board { u8 a; }\nvoid Main() { }\n"));

        var diagnostic = thrown.Diagnostics.Single();
        Assert.Equal((DiagnosticCodes.DuplicateTypeDeclaration, file), (diagnostic.Code, diagnostic.Location.Document!.Path));
    }

    // The program the merge builds from a game rooted at 'Game' (or another root namespace), its files in their folders'
    // namespaces, with the libraries a registry holds.
    private static ProgramSyntax Game(string root, params (string Path, string Source)[] files) => Game(root, "Game", Registry(), files);

    private static ProgramSyntax Game(string root, SdkLibraryRegistry registry, params (string Path, string Source)[] files) => Game(root, "Game", registry, files);

    private static ProgramSyntax Game(string root, string rootNamespace, SdkLibraryRegistry registry, params (string Path, string Source)[] files) =>
        Merge(SdkProjectSources.InNamespaces(files.Select(file => new PhysicalNamespaceSourceFile(file.Path, file.Source)).ToArray(), rootNamespace, root), registry).Program;

    private static SdkProjectSources Plain(string path, string source) => SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(path, source)]);

    private static SdkLibraryMergeResult Merge(SdkProjectSources project, SdkLibraryRegistry registry) =>
        SdkLibrarySource.Merge(NesTarget.Intrinsics, project, registry);

    private static SdkLibraryRegistry Registry(params SdkLibrary[] libraries) => new(libraries);

    private static SdkLibraryRegistry Portable2D() =>
        SdkLibraryRegistry.FromDirectories([Path.Combine(TestRepository.Root(), "sdk/RetroSharp.Portable2D")]);

    // A library whose files are in the namespaces their folders under root give, inside the import path's.
    private static SdkLibrary Physical(string importPath, string root, params (string Path, string Source)[] files) =>
        new(importPath, _ => SdkLibrarySourceSet.Of(new PhysicalNamespaceSourceGroup(
            files.Select(file => new PhysicalNamespaceSourceFile(Path.Combine(root, file.Path), file.Source)).ToArray(), importPath, root)));

    private static SdkLibraryMergeResult MergeWithLibrary(string name, IReadOnlyList<(string Path, string Source)> files, string consumer) =>
        MergeWithLibrary(name, files, Plain(Path.Combine(LibraryRoot(name), "..", "main.rcs"), consumer));

    private static SdkLibraryMergeResult MergeWithLibrary(string name, IReadOnlyList<(string Path, string Source)> files, SdkProjectSources consumer) =>
        Merge(consumer, Registry(Physical("Lib", LibraryRoot(name), [.. files])));

    private static string Root(string name) => Path.Combine(Path.GetTempPath(), $"retrosharp-physical-{name}", "src");

    private static string LibraryRoot(string name) => Path.Combine(Path.GetTempPath(), $"retrosharp-merge-{name}", "src");

    private static ExpressionSyntax Returned(SdkLibraryMergeResult merged, string function) =>
        merged.Program.Functions.Single(declaration => declaration.Name == function).Block.Statements
            .OfType<ReturnSyntax>().Single().Expression.GetValueOrThrow();

    private static ProgramSyntax LowerWhole(ProgramSyntax program) =>
        LanguageFrontend.LowerAggregates(LanguageFrontend.Bind(program, new WholeProgram([])));

    private static AuthoredProgramPreparation PrepareWhole(ProgramSyntax program)
    {
        var binding = LanguageFrontend.Bind(program, new WholeProgram([]));
        return LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding);
    }

    // The name the merge wrote where the file at path writes each marker's '|': that of the innermost node there that
    // names something.
    private static void AssertWritten(ProgramSyntax program, string path, params (string Marker, string Name)[] expected)
    {
        var document = program.Namespaces.Select(file => file.Document).First(document => Path.GetFullPath(document.Path) == Path.GetFullPath(path));
        Assert.Equal(expected.Select(row => row.Name), expected.Select(row => Written(program, document, row.Marker)));
    }

    private static string? Written(ProgramSyntax program, SourceFile document, string marker)
    {
        var start = document.Text.IndexOf(marker.Replace("|", ""), StringComparison.Ordinal);
        Assert.True(start >= 0, $"'{marker}' is not in {document.Path}.");
        return program.NodesAt(document, start + marker.IndexOf('|')).Reverse().Select(NameOf).FirstOrDefault(name => name is not null);
    }

    private static string? NameOf(Syntax node) => node switch
    {
        IdentifierSyntax identifier => identifier.Identifier,
        IdentifierLValue target => target.Identifier,
        FunctionCall call => call.Name,
        TypeSyntax type => type.Name,
        FunctionSyntax function => function.Name,
        StructSyntax structure => structure.Name,
        AggregateSyntax type => type.Name,
        EnumSyntax enumeration => enumeration.Name,
        ConstDeclarationSyntax constant => constant.Name,
        DeclarationSyntax variable => variable.Name,
        _ => null,
    };
}
