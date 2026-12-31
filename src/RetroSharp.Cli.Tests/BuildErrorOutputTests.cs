namespace RetroSharp.Cli.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A failed build prints each error once as <c>path:line:column: error RS1234: message</c>, or <c>path: error RS1234: message</c>
/// when it is about the whole program, the form terminals and editor problem matchers recognise; a warning the program
/// can be placed in reads <c>path:line:column: warning RS1234: message</c>. An error the compiler words as text has no code
/// and no place yet, and reads <c>error: message</c>. <see cref="DiagnosticLocationGuard"/> checks every scenario; the
/// scenarios compare the lines without their codes.
/// </summary>
public sealed class BuildErrorOutputTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-build-errors-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public void Mega_Drive_names_an_unsupported_operation_at_its_source()
    {
        var source = Write("probe.rcs", "import RetroSharp.Portable2D;\nvoid Main()\n{\n    Palette.Set(0, 1);\n}\n");
        var (exitCode, _, stderr) = Run("--target", "md", source);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{source}:4:5: error: Mega Drive does not yet support Palette.Set", stderr);
        Assert.False(File.Exists(Path.ChangeExtension(source, ".gen")));
    }

    [Fact]
    public void Mega_Drive_default_output_preserves_a_neighboring_Markdown_document()
    {
        var source = Write("notes.rcs", "void Main() { }");
        var notes = Write("notes.md", "# Notes");
        var (exitCode, _, stderr) = Run("--target", "md", source);

        Assert.True(exitCode == 0, stderr);
        Assert.Equal("# Notes", File.ReadAllText(notes));
        Assert.True(File.Exists(Path.ChangeExtension(source, ".gen")));
    }

    [Fact]
    public void A_syntax_error_is_printed_once_at_its_position()
    {
        var source = Write("bad.rcs", "void Main() { u8 x = 1 }\n");

        var (exitCode, stdout, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stdout);
        Assert.Equal(Lines($"{source}:1:24: error: missing ';' at '}}'"), stderr);
    }

    // The source is typed as a path relative to the current directory; an error prints the same whole path whether or not it has a position.
    [Fact]
    public void A_compiler_error_is_placed_at_the_name_it_quotes()
    {
        var source = Write("bad.rcs", "void Main()\n{\n    u8 x = missing;\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", Path.GetRelativePath(Directory.GetCurrentDirectory(), source));

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{source}:3:12: error: Use of undeclared variable 'missing' in 'Main'; a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it."), stderr);
    }

    // An error in a resource file prints at the file, then a note line at the declaration of the resource that names it.
    [Fact]
    public void A_resource_error_prints_the_file_and_a_note_at_the_declaration()
    {
        var map = Write("stage.tmj", """{ "type": "map", "orientation": "orthogonal", "infinite": false, "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8, "layers": [] }""");
        var source = Write("game.rcs", "import RetroSharp.Portable2D;\nSceneAsset Stage = Scene.Load(\"stage.tmj\");\nvoid Main() { Video.Init(); }\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        var lines = stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith($"{map}:1:1: error: Tiled map 'stage.tmj'", lines[0], StringComparison.Ordinal);
        Assert.Equal($"{source}:2:1: note: resource 'Stage' declared here", lines[1]);
    }

    // Two variants of a static method left for one target are an error at the second declaration, named as the source
    // spells the method, not at the call that comes before it.
    [Fact]
    public void A_static_method_with_two_variants_for_the_target_is_placed_at_its_declaration()
    {
        var source = Write(
            "bad.rcs",
            "void Main() { Colors.Apply(); }\nstatic class Colors\n{\n    static [target(\"gb\")] void Apply() { }\n    static [target(\"gb\")] void Apply() { }\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:5:5: error: Function 'Colors.Apply' is declared more than once", stderr, StringComparison.Ordinal);
        Assert.Contains("[target(", stderr, StringComparison.Ordinal);
    }

    // A type name declared twice is an error at the declaration that repeats the name, not at a use of the name.
    [Fact]
    public void A_type_name_declared_twice_is_placed_at_its_declaration()
    {
        var source = Write(
            "bad.rcs",
            "void Main() { Foo f; }\nstruct Foo { u8 a; }\nstruct Foo { u8 b; }\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:3:1: error: Cannot declare 'struct Foo': the program already declares 'struct Foo'", stderr, StringComparison.Ordinal);
    }

    // In a physical namespace the sources are renamed apart; the error still names the type as written, at its declaration.
    [Fact]
    public void A_type_name_declared_in_two_physical_sources_is_placed_at_its_declaration()
    {
        Write("one.rcs", "void Main() { }\nstruct Foo { u8 a; }\n");
        var two = Write("two.rcs", "\nenum Foo { A }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "sources": ["one.rcs", "two.rcs"], "namespaceMode": "physical", "rootNamespace": "Game", "sourceRoot": "." }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{two}:2:1: error: Cannot declare 'enum Foo': the program already declares 'struct Foo'", stderr, StringComparison.Ordinal);
    }

    // A NES color is not a Game Boy shade: the error is placed at the call, spelled as written, and says what the
    // argument is on the target that rejects it.
    [Fact]
    public void A_raw_palette_value_out_of_range_names_the_call_the_target_and_what_the_argument_is()
    {
        var source = Write("bad.rcs", "import RetroSharp.Portable2D;\nvoid Main()\n{\n    Video.Init();\n    Palette.Set(0, 0x21);\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{source}:5:5: error: 'Palette.Set' argument 2 must be a shade from 0 to 3 on Game Boy."), stderr);
    }

    private const string ReceiverVariant = "struct Hero { u8 x; }\ntype Player = Hero;\n[target(\"nes\")] void Draw(this Player h) { }\n";
    private const string PureVariant = "struct Hero { u8 x; }\npure [target(\"nes\")] u8 Draw(this Hero h) { return 7; }\n";
    private const string StructVariant = "struct Hero { u8 x; }\n[target(\"nes\")] Hero Draw(this Hero h) { Hero result; result.x = h.x; return result; }\n";
    private const string Box = "struct Hero { u8 x; }\nstruct Box<T> { T item; }\n";
    private const string BoxVariant = Box + "[target(\"nes\")] Box<Hero> Draw(this Hero h) { Box<Hero> result; result.item = h; return result; }\n";
    private const string BoxTemplate = Box + "[target(\"nes\")] Box<T> Draw<T>(this T h) { Box<T> result; result.item = h; return result; }\n";
    private const string Option = "struct Hero { u8 x; }\nstruct None { u8 marker; }\nunion Opt<T>(T, None);\n";
    private const string UnionVariant = Option + "[target(\"nes\")] Opt<Hero> Draw(this Hero h) { Opt<Hero> result; result = h; return result; }\n";
    private const string Case = "void Main() { Hero h; Opt<Hero> value = h; switch (value) { case Hero x { ";
    private const string EndCase = " } case None n { } } }";
    private const string ReadCase = Option + "pure [target(\"nes\")] u8 Draw(this Hero h) { return 7; }\n" + Case;
    private const string WriteCase = Option + "[target(\"nes\")] void Draw(this Hero h) { h.x = 2; }\n" + Case;
    private const string RefCase = Option + "[target(\"nes\")] void Draw(ref Hero item, u8 amount) { item.x = amount; }\n" + Case;

    // Another Draw survives selection, but on a different type, outside this call's candidates.
    private const string GenericVariants = """
        struct Board { u8 x; void Draw() { } }
        interface IEnemy { }
        interface IPlayer { }
        struct Hero : IPlayer { u8 x; }
        [target("sms")] void Draw<T>(T enemy) where T : IEnemy { }
        [target("sms")] void Draw<T>(T player) where T : IPlayer { }
        [target("nes")] void Draw<T>(T hero) where T : IPlayer { }
        """;

    // A function with only other targets' variants has none for the Game Boy: the error names it as written, the caller, the
    // target and what to write, and is placed at the call though the declaration comes first.
    [Theory]
    [InlineData("inline [target(\"nes\")] void ApplyColors() { }\nvoid Main()\n{\n    ApplyColors();\n}\n", "ApplyColors", 4, 5)]
    [InlineData("static class TargetColors\n{\n    static [target(\"nes\")] void Apply() { }\n}\nvoid Main()\n{\n    TargetColors.Apply();\n}\n", "TargetColors.Apply", 7, 5)]
    [InlineData("static class TargetColors\n{\n    static [target(\"nes\")] u8 Get() { return 1; }\n}\nvoid Main()\n{\n    u8 x = TargetColors.Get();\n}\n", "TargetColors.Get", 7, 12)]
    [InlineData(ReceiverVariant + "void Main() { Hero h; Draw(h); }", "Draw", 4, 23)]
    [InlineData(ReceiverVariant + "void Main() { Hero h; h.Draw(); }", "Draw", 4, 23)]
    [InlineData(ReceiverVariant + "void Draw() { }\nvoid Main() { Hero h[2]; h[1].Draw(); }", "Draw", 5, 26)]
    [InlineData("struct Hero { u8 x; }\n[target(\"nes\")] u8 Level(this Hero h) { return h.x; }\nvoid Main() { Hero h; let x = h.Level(); }", "Level", 3, 31)]
    [InlineData(GenericVariants + "\nvoid Main() { Hero h; Draw(h); }", "Draw", 8, 23)]
    [InlineData(GenericVariants + "\nvoid Main() { Hero h; Draw<Hero>(h); }", "Draw", 8, 23)]
    [InlineData(ReceiverVariant + "void Step<T>(T unused) { Hero h; h.Draw(); }\nvoid Main() { Hero h; Step(h); }", "Draw", 4, 34, "Step")]
    [InlineData(PureVariant + "pure u8 Update(Hero h) { return h.Draw(); }\nvoid Main() { Hero h; u8 x = Update(h); }", "Draw", 3, 33, "Update")]
    [InlineData(PureVariant + "pure u8 Update(Hero h) { return Draw(h); }\nvoid Main() { Hero h; u8 x = Update(h); }", "Draw", 3, 33, "Update")]
    [InlineData(PureVariant + "pure u8 Update(Hero h) { return h.Draw(); }\nvoid Main() { Hero h; Update(h); }", "Draw", 3, 33, "Update")]
    [InlineData(PureVariant + "void Update(u8 x) { }\nvoid Main() { Hero h; Update(h.Draw()); }", "Draw", 4, 30)]
    [InlineData(StructVariant + "void Main() { Hero h; Hero a = Draw(h); }", "Draw", 3, 32)]
    [InlineData(StructVariant + "void Main() { Hero h; let a = h.Draw(); }", "Draw", 3, 31)]
    [InlineData(StructVariant + "void Main() { Hero h; Hero a; a = h.Draw(); }", "Draw", 3, 35)]
    [InlineData(StructVariant + "void Main() { Hero h; u8 a = h.Draw().x; }", "Draw", 3, 30)]
    [InlineData(BoxVariant + "void Main() { Hero h; let x = h.Draw(); }", "Draw", 4, 31)]
    [InlineData(BoxVariant + "void Main() { Hero h; Hero x; x = Draw(h).item; }", "Draw", 4, 35)]
    [InlineData(BoxVariant + "void Main() { Hero h; Box<Hero> y; let x = Draw(h); }", "Draw", 4, 44)]
    [InlineData(BoxTemplate + "void Main() { Hero h; let x = h.Draw(); }", "Draw", 4, 31)]
    [InlineData(BoxTemplate + "void Main() { Hero h; let x = Draw<Hero>(h); }", "Draw", 4, 31)]
    [InlineData(BoxTemplate + "void Run<T>(T value) { T x; x = Draw(value).item; }\nvoid Main() { Hero h; Run(h); }", "Draw", 4, 33, "Run")]
    [InlineData(UnionVariant + "void Main() { Hero h; let x = h.Draw(); }", "Draw", 5, 31)]
    [InlineData(UnionVariant + "void Main() { Hero h; Opt<Hero> x = Draw(h); }", "Draw", 5, 37)]
    [InlineData(UnionVariant + "void Main() { Hero h; Opt<Hero> x; x = h.Draw(); }", "Draw", 5, 40)]
    [InlineData(UnionVariant + "struct Board { Opt<Hero> value; }\nvoid Main() { Hero h; Board b; b.value = h.Draw(); }", "Draw", 6, 42)]
    [InlineData(UnionVariant + "void Take(Opt<Hero> a) { }\nvoid Main() { Hero h; Take(Draw(h)); }", "Draw", 6, 28)]
    [InlineData(ReadCase + "u8 res = Draw(x);" + EndCase, "Draw", 5, 84)]
    [InlineData(ReadCase + "u8 res = x.Draw();" + EndCase, "Draw", 5, 84)]
    [InlineData(WriteCase + "Draw(x);" + EndCase, "Draw", 5, 75)]
    [InlineData(WriteCase + "x.Draw();" + EndCase, "Draw", 5, 75)]
    [InlineData(RefCase + "Draw(ref x, 2);" + EndCase, "Draw", 5, 75)]
    [InlineData(RefCase + "Draw(amount: 2, item: ref x);" + EndCase, "Draw", 5, 75)]
    [InlineData("struct Actor { u8 level; [target(\"nes\")] void Draw() { level = 1; } void Update() { Draw(); } }\nvoid Main() { Actor a; a.Update(); }", "Draw", 1, 85, "Update")]
    public void A_call_of_a_function_without_a_variant_for_the_target_is_placed_at_the_call(string text, string name, int line, int column, string caller = "Main")
    {
        var source = Write("bad.rcs", text);

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{source}:{line}:{column}: error: '{name}' has no variant for target 'gb', called in function '{caller}'. Add a [target(\"gb\")] variant of it or remove 'gb' from the project's targets."),
            stderr);
    }

    [Theory]
    [InlineData(ReceiverVariant + "void Main() { Hero h; Draw(h); h.Draw(); }")]
    [InlineData(GenericVariants + "\nvoid Main() { Hero h; Draw(h); Draw<Hero>(h); }")]
    [InlineData(StructVariant + "void Main() { Hero h; Hero a = Draw(h); a = h.Draw(); }")]
    [InlineData(BoxVariant + "void Main() { Hero h; Hero x; x = Draw(h).item; }")]
    [InlineData(BoxTemplate + "void Main() { Hero h; Box<Hero> x = Draw<Hero>(h); x = h.Draw(); }")]
    [InlineData(UnionVariant + "void Main() { Hero h; Opt<Hero> x = Draw(h); }")]
    [InlineData(ReadCase + "u8 a = Draw(x); u8 b = x.Draw();" + EndCase)]
    [InlineData(WriteCase + "Draw(x); x.Draw();" + EndCase)]
    [InlineData(RefCase + "Draw(ref x, 2); Draw(amount: 2, item: ref x);" + EndCase)]
    [InlineData(PureVariant + "pure u8 Update(Hero h) { return h.Draw(); }\nvoid Main() { Hero h; u8 x = Update(h); }")]
    public void A_call_with_a_variant_for_the_target_compiles(string text)
    {
        var source = Write("ok.rcs", text);

        var (exitCode, _, stderr) = Run("--target", "nes", source);

        Assert.True(exitCode == 0, stderr);
    }

    [Fact]
    public void A_type_error_quotes_the_written_call_without_a_variant()
    {
        var source = Write("bad.rcs", """
            struct Hero { u8 x; }
            [target("nes")] u16 Draw(this Hero h, ref Hero item) { return item.x; }
            void Main() { Hero h; Hero a; u8 x = h.Draw(item: ref a); }
            """);

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:3:38: error: Cannot store 'h.Draw(item: ref a)', a value of type u16", stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("this Hero h, u8 x", "Hero h; h.Draw(Next());", 37)]
    [InlineData("this Hero h, u8 a, u8 b", "Hero h; h.Draw(b: Next(), a: Next());", 40)]
    [InlineData("this Hero h", "Hero items[2]; items[Next()].Draw();", 43)]
    [InlineData("ref Hero h", "Hero items[2]; Draw(h: ref items[Next()]);", 55)]
    public void The_argument_of_a_call_without_a_variant_still_writes_in_a_pure_function(string parameters, string body, int column)
    {
        var source = Write("bad.rcs", $$"""
            struct Hero { u8 x; }
            [target("nes")] void Draw({{parameters}}) { }
            static class Board { static u8 frame; }
            u8 Next() { Board.frame += 1; return Board.frame; }
            pure void Update() { {{body}} }
            void Main() { }
            """);

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:5:{column}: error: pure function 'Update' writes outside its own locals", stderr, StringComparison.Ordinal);
    }

    // The NES and Z80 backends (Game Boy is the theory above; Game Gear shares the Master System's) place it at the
    // call. A branch the compiler folds away calls it first, so only the call the code generator meets gives the place.
    [Theory]
    [InlineData("nes", "gb")]
    [InlineData("sms", "gb")]
    public void A_call_without_a_variant_for_the_target_is_placed_at_the_call_on_the_nes_and_the_master_system(string target, string other)
    {
        var source = Write("bad.rcs", $"const u8 Debug = 0;\ninline [target(\"{other}\")] void Other() {{ }}\nvoid Main()\n{{\n    if (Debug == 1) {{ Other(); }}\n    Other();\n}}\n");

        var (exitCode, _, stderr) = Run("--target", target, source);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{source}:6:5: error: 'Other' has no variant for target '{target}', called in function 'Main'. Add a [target(\"{target}\")] variant of it or remove '{target}' from the project's targets."),
            stderr);
    }

    // The frame wait is what shows the page, so a program that never waits for a frame cannot cover its scene.
    [Fact]
    public void Covering_the_scene_in_a_program_that_never_waits_for_a_frame_is_placed_at_the_cover()
    {
        var source = Write("bad.rcs", "import RetroSharp.Portable2D;\nvoid Main()\n{\n    Video.Init();\n    Scene.Cover();\n    while (true) { }\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{source}:5:5: error: Portable2D scene: a frame wait shows the page that covers the scene, and this program never waits for a frame. Run the game with Game.Run, or wait for a frame in its loop."),
            stderr);
    }

    // A library's function without a variant for the target is not the author's to give one: the error says to call it
    // only where the target has it.
    [Fact]
    public void A_call_of_a_library_function_without_a_variant_for_the_target_asks_to_call_it_only_where_the_target_has_it()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "lib"));
        Write(Path.Combine("lib", "lib.rcs"), "inline [target(\"nes\")] void NesOnly() { }\n");
        Write(Path.Combine("lib", "retrosharp-library.json"), """{ "import": "Tests.Lib", "sources": ["lib.rcs"] }""");
        var source = Write("main.rcs", "import Tests.Lib;\nvoid Main()\n{\n    NesOnly();\n}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "libraries": ["Tests.Lib"], "libraryPaths": ["lib"], "sources": ["main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{source}:4:5: error: 'NesOnly' has no variant for target 'gb', called in function 'Main'. Call it only where the target has it or remove 'gb' from the project's targets."),
            stderr);
    }

    // An asset nobody declared is refused at the argument that names it on every target, as any undeclared name is.
    [Theory]
    [InlineData("gb", "Music.Play", 16)]
    [InlineData("nes", "Music.Play", 16)]
    [InlineData("sms", "Music.Play", 16)]
    [InlineData("gb", "Sfx.Play", 14)]
    [InlineData("sms", "Sfx.Play", 14)]
    public void Playing_an_asset_nobody_declared_is_placed_at_the_argument_on_every_target(string target, string call, int column)
    {
        var source = Write("bad.rcs", $"import RetroSharp.Portable2D;\nvoid Main()\n{{\n    {call}(Missing);\n}}\n");

        var (exitCode, _, stderr) = Run("--target", target, source);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{source}:4:{column}: error: Use of undeclared variable 'Missing' in 'Main'; a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it."), stderr);
    }

    // Code that never runs may name a function of another target: an unreachable function, and a branch the
    // compiler folds away, and what follows a return that always runs.
    [Theory]
    [InlineData("void Main() { }\nvoid Dead() { ApplyColors(); }\ninline [target(\"nes\")] void ApplyColors() { }\n")]
    [InlineData(ReceiverVariant + "void Main() { Hero h; if (false) { h.Draw(); } }")]
    [InlineData(PureVariant + "pure u8 Update(Hero h) { return h.Draw(); }\nvoid Main() { }")]
    [InlineData(StructVariant + "void Main() { Hero h; if (false) { let a = h.Draw(); } }")]
    [InlineData(BoxVariant + "void Main() { Hero h; if (false) { let a = h.Draw(); } }")]
    [InlineData(UnionVariant + "void Main() { Hero h; if (false) { Opt<Hero> x = h.Draw(); } }")]
    [InlineData(ReadCase + "if (false) { u8 res = x.Draw(); }" + EndCase)]
    [InlineData(RefCase + "if (false) { Draw(amount: 2, item: ref x); }" + EndCase)]
    [InlineData("import RetroSharp.Portable2D;\nvoid Main() { Video.Init(); if (Viewport.Width == 256) { ApplyColors(); } }\ninline [target(\"nes\")] void ApplyColors() { }\n")]
    [InlineData("import RetroSharp.Portable2D;\nvoid Setup() { if (Viewport.Width == 160) { return; } ApplyColors(); }\nvoid Main() { Video.Init(); Setup(); }\ninline [target(\"nes\")] void ApplyColors() { }\n")]
    public void Dead_code_that_calls_a_function_of_another_target_still_compiles(string text)
    {
        var source = Write("ok.rcs", text);

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.True(exitCode == 0, stderr);
    }

    // A program and the error a call of a function it does not declare gives, at the call: a statement, a value, a
    // typo of a declared function, a static method called without its class and a method of the receiver's class
    // called without its receiver, with the name to write instead, a method of another class, a static field's
    // initializer, which no function calls, and calls in code no target emits, a function nothing calls and a branch
    // a constant removes.
    private static readonly (string Text, string Error)[] UndeclaredCalls =
    [
        ("void Main()\n{\n    Missing();\n}\n", "3:5: error: Function 'Missing' called in function 'Main' is not declared; declare it, or call a function the program declares."),
        (ReceiverVariant + "struct Board { u8 x; }\nvoid Main() { Board b; b.Draw(); }", "5:24: error: Unknown static or receiver method 'b.Draw'."),
        ("void Main()\n{\n    u8 x = Missing();\n}\n", "3:12: error: Function 'Missing' called in function 'Main' is not declared; declare it, or call a function the program declares."),
        ("void Mising() { }\nvoid Main()\n{\n    Missng();\n}\n", "4:5: error: Function 'Missng' called in function 'Main' is not declared; call 'Mising', or declare 'Missng'."),
        ("static class G { static u8 Axis(u8 a) { return a; } }\nvoid Main()\n{\n    u8 x = Axis(1);\n}\n", "4:12: error: Function 'Axis' called in function 'Main' is not declared; call 'G.Axis', or declare 'Axis'."),
        ("struct Hero\n{\n    u8 x;\n    void Bump() { x += 1; }\n    void Step() { Bump(); Bmp(); }\n}\nvoid Main() { }\n", "5:27: error: Function 'Bmp' called in function 'Hero.Step' is not declared; call 'Bump', or declare 'Bmp'."),
        ("struct Hero\n{\n    u8 x;\n    void Bump() { x += 1; }\n}\nvoid Nudge(this Hero h)\n{\n    Bump();\n}\nvoid Main()\n{\n    Hero h;\n    h.Nudge();\n}\n", "8:5: error: Function 'Bump' called in function 'Nudge' is not declared; call 'h.Bump', or declare 'Bump'."),
        ("struct Enemy\n{\n    u8 hp;\n    void Hurt() { hp -= 1; }\n}\nstruct Hero\n{\n    u8 x;\n    void Step() { Hurt(); }\n}\nvoid Main() { }\n", "9:19: error: Function 'Hurt' called in function 'Hero.Step' is a method of 'Enemy'; call it on a receiver of type 'Enemy', or declare 'Hurt'."),
        ("struct G { static u8 v = Missing(); }\nvoid Main() { }\n", "1:26: error: Function 'Missing' is not declared; declare it, or call a function the program declares."),
        ("void Main() { }\nvoid Dead()\n{\n    Missing();\n}\n", "4:5: error: Function 'Missing' called in function 'Dead' is not declared; declare it, or call a function the program declares."),
        ("const u8 Debug = 0;\nvoid Main()\n{\n    if (Debug == 1)\n    {\n        Missing();\n    }\n}\n", "6:9: error: Function 'Missing' called in function 'Main' is not declared; declare it, or call a function the program declares."),
    ];

    public static TheoryData<string, string, string> UndeclaredCallsOnEveryTarget()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var target in SupportedTargets.Ids)
        {
            foreach (var (text, error) in UndeclaredCalls)
            {
                data.Add(target, text, error);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(UndeclaredCallsOnEveryTarget))]
    public void A_call_of_an_undeclared_function_is_an_error_at_the_call_on_every_target(string target, string text, string error)
    {
        var source = Write("bad.rcs", text);

        var (exitCode, _, stderr) = Run("--target", target, source);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{source}:{error}"), stderr);
    }

    // A program and the error a written type that names nothing in scope gives, at the type (#2882): a local, also in a
    // function nothing calls and in a branch a constant removes, a static field no code names, a parameter, a field, a
    // constant, an alias's target, a path through a class, a path whose first name names nothing (reported once, whole),
    // an array, a type argument and a sizeof; and a path that names a value where a type is written.
    private const string UndeclaredType = "error: Type 'Foo' is not declared: no type of that name is in scope here. Declare it as a struct, union or enum, import the namespace that declares it, or write a built-in type such as u8.";

    private static readonly (string Text, string Error)[] UndeclaredTypes =
    [
        ("void Main() { Foo f; while (true) { } }\n", $"1:15: {UndeclaredType}"),
        ("void Unused() { Foo f; } void Main() { while (true) { } }\n", $"1:17: {UndeclaredType}"),
        ("void Main() { if (false) { Foo f; } while (true) { } }\n", $"1:28: {UndeclaredType}"),
        ("struct A { static Foo f; } void Main() { while (true) { } }\n", $"1:19: {UndeclaredType}"),
        ("void Take(Foo value) { u8 scratch = 1; scratch += 2; }\nvoid Main() { Take(1); Take(2); while (true) { } }\n", $"1:11: {UndeclaredType}"),
        ("struct S { Foo f; }\nvoid Main() { while (true) { } }\n", $"1:12: {UndeclaredType}"),
        ("const Foo Limit = 3;\nvoid Main() { while (true) { } }\n", $"1:7: {UndeclaredType}"),
        ("type Slot = Foo;\nvoid Main() { while (true) { } }\n", $"1:13: {UndeclaredType}"),
        ("struct A { }\nvoid Main() { A.Foo f; while (true) { } }\n", "2:15: error: Type 'A.Foo' is not declared: no type of that name is in scope here. Declare it as a struct, union or enum, import the namespace that declares it, or write a built-in type such as u8."),
        ("void Main() { Bar.Foo f; while (true) { } }\n", "1:15: error: Type 'Bar.Foo' is not declared: no type of that name is in scope here. Declare it as a struct, union or enum, import the namespace that declares it, or write a built-in type such as u8."),
        ("void Main() { Foo f[3]; while (true) { } }\n", $"1:15: {UndeclaredType}"),
        ("enum Mode { Slow, Fast }\nvoid Main() { Mode.Fast x; while (true) { } }\n", "2:15: error: 'Mode.Fast' names an enum member, not a type; write a type the program declares or a built-in type such as u8."),
        ("struct A { static u8 f; }\nvoid Main() { A.f x; while (true) { } }\n", "2:15: error: 'A.f' names a static field, not a type; write a type the program declares or a built-in type such as u8."),
        ("struct A { const u8 K = 2; }\nvoid Main() { A.K x; while (true) { } }\n", "2:15: error: 'A.K' names a constant, not a type; write a type the program declares or a built-in type such as u8."),
        ("struct Box<T> { T v; }\nvoid Main() { Box<Foo> b; while (true) { } }\n", "2:19: error: Type argument 'Foo' names no type or constant in scope here; declare it, or import the namespace that declares it."),
        ("void Main() { u8 n = sizeof(Foo); while (true) { } }\n", $"1:29: {UndeclaredType}"),
    ];

    public static TheoryData<string, string, string> UndeclaredTypesOnEveryTarget()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var target in SupportedTargets.Ids)
        {
            foreach (var (text, error) in UndeclaredTypes)
            {
                data.Add(target, text, error);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(UndeclaredTypesOnEveryTarget))]
    public void A_type_that_names_nothing_in_scope_is_an_error_at_the_type_on_every_target(string target, string text, string error)
    {
        var source = Write("bad.rcs", text);

        var (exitCode, _, stderr) = Run("--target", target, source);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{source}:{error}"), stderr);
    }

    // A library's call is judged as the author's (#2881): a static method that calls another of its class without the
    // class's name is an error at the call, in the library's file, on every target the project builds: check prints an
    // error without the targets it names only when every target reports it.
    [Fact]
    public void A_library_call_of_an_undeclared_function_is_an_error_at_the_call_on_every_target()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "lib", "mover", "src"));
        Write(Path.Combine("lib", "mover", "retrosharp-library.json"), """{ "import": "Acme.Mover", "sources": ["src/mover.rcs"] }""");
        var library = Write(Path.Combine("lib", "mover", "src", "mover.rcs"), "static class Mover\n{\n    static i16 at;\n    static inline void Place(i16 x) { at = x; }\n    static inline void Step(i16 x) { Place(x); }\n}\n");
        Write("main.rcs", "void Main() { Mover.Step(3); }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes", "sms"], "sources": ["main.rcs"], "libraryPaths": ["lib"], "libraries": ["Acme.Mover"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{library}:5:38: error: Function 'Place' called in function 'Mover.Step' is not declared; call 'Mover.Place', or declare 'Place'."), stderr);
    }

    // In a project of physical namespaces a declaration is composed under an internal name, which no error shows: a
    // function, the suggestion, the caller, a type or its member are spelled as their author writes them.
    [Theory]
    [InlineData("void PresentFrame() { }\nvoid Draw() { PresentFrme(); }\n", "2:15: error: Function 'PresentFrme' called in function 'Draw' is not declared; call 'PresentFrame', or declare 'PresentFrme'.")]
    [InlineData("inline [target(\"nes\")] void NesOnly() { }\nvoid Draw() { NesOnly(); }\n", "2:15: error: 'NesOnly' has no variant for target 'gb', called in function 'Draw'. Add a [target(\"gb\")] variant of it or remove 'gb' from the project's targets.")]
    [InlineData("void Draw() { }\nvoid Bar() { }\nvoid Bar() { }\n", "3:1: error: Function 'Bar' is declared more than once; callable helpers do not support runtime overload resolution. Rename one, or give each a different [target(\"...\")] so that one remains for each target.")]
    [InlineData("struct Foo { u8 a; }\nvoid Draw() { }\nvoid Bump(this Foo f) { }\nvoid Bump(this Foo f) { }\n", "4:1: error: Receiver method 'Foo.Bump' is declared more than once; callable helpers do not support runtime overload resolution. Rename one, or give each a different [target(\"...\")] so that one remains for each target.")]
    [InlineData("void Draw() { }\nstatic class C\n{\n    static void Bar() { }\n    static void Bar() { }\n}\n", "5:5: error: Static class 'C' already declares 'Bar'; give the static method another name.")]
    [InlineData("void Draw() { }\nstruct Foo { u8 a; u8 a; }\n", "2:20: error: Struct 'Foo' already declares 'a'; give the field another name.")]
    public void In_a_project_of_physical_namespaces_the_error_spells_functions_as_the_author_wrote_them(string draw, string error)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        var file = Write(Path.Combine("src", "frame", "draw.rcs"), draw);
        Write(Path.Combine("src", "main.rcs"), "import RetroSharp.Portable2D;\nusing Game.Frame;\nvoid Main() { Draw(); }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/draw.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{file}:{error}"), stderr);
    }

    // A name two namespaces declare is suggested as the caller can write it: bare from a namespace that declares it, and
    // with its namespace from elsewhere.
    [Theory]
    [InlineData("other/more.rcs", "Pant();", "", "2:15: error: Function 'Pant' called in function 'Draw' is not declared; call 'Paint', or declare 'Pant'.")]
    [InlineData("main.rcs", "", "Pant();", "3:23: error: Function 'Pant' called in function 'Main' is not declared; call 'Game.Frame.Paint', or declare 'Pant'.")]
    public void In_a_project_of_physical_namespaces_a_name_two_namespaces_declare_is_suggested_as_the_caller_writes_it(string file, string inDraw, string inMain, string error)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "other"));
        Write(Path.Combine("src", "frame", "draw.rcs"), "void Paint() { }\n");
        Write(Path.Combine("src", "other", "more.rcs"), $"void Paint() {{ }}\nvoid Draw() {{ {inDraw} }}\n");
        Write(Path.Combine("src", "main.rcs"), $"import RetroSharp.Portable2D;\nusing Game.Other;\nvoid Main() {{ Draw(); {inMain} }}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/draw.rcs", "src/other/more.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{Path.Combine(workspace.FullName, "src", file)}:{error}", stderr, StringComparison.Ordinal);
    }

    // A type composition renames is named in a field error as its author writes it, with its type arguments.
    [Theory]
    [InlineData("Store s; u8 v = s.K;", "'K' in 'Main' is declared by the type 'Store', not by its values: write 'Store.K'.")]
    [InlineData("Box<Item> b; b.zz = 1;", "Use of undeclared field 'zz' in 'Main': 'b' is a 'Box<Item>', which declares no field 'zz'.")]
    public void In_a_project_of_physical_namespaces_a_field_error_spells_the_type_as_the_author_wrote_it(string body, string error)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "shop"));
        Write(Path.Combine("src", "shop", "store.rcs"), "struct Item { u8 x; }\nstruct Box<T> { T v; }\nstruct Store { const u8 K = 3; u8 x; }\n");
        Write(Path.Combine("src", "main.rcs"), $"import RetroSharp.Portable2D;\nusing Game.Shop;\nvoid Main() {{ {body} }}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/shop/store.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"error: {error}", stderr, StringComparison.Ordinal);
    }

    // The root namespace's own function is the caller's own too, and a name that is declared but in a namespace the
    // caller does not see is said to be declared elsewhere, not missing.
    [Theory]
    [InlineData("void Paint() { }\nvoid Main() { Pant(); }\n", "3:15: error: Function 'Pant' called in function 'Main' is not declared; call 'Paint', or declare 'Pant'.")]
    [InlineData("void Main() { u8 Game = 0; Paint(); }\n", "2:28: error: Function 'Paint' called in function 'Main' is declared in Game.Frame and Game.Other. Open only one of them with 'using Game.Frame;' or 'using Game.Other;' at the top of this file.")]
    public void In_a_project_of_physical_namespaces_a_call_from_the_root_namespace_is_placed_in_it(string main, string error)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "other"));
        Write(Path.Combine("src", "frame", "draw.rcs"), "void Paint() { }\n");
        Write(Path.Combine("src", "other", "more.rcs"), "void Paint() { }\n");
        var file = Write(Path.Combine("src", "main.rcs"), "import RetroSharp.Portable2D;\n" + main);
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/draw.rcs", "src/other/more.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{file}:{error}", stderr, StringComparison.Ordinal);
    }

    // Whatever declaration encloses the call places it in the namespace of its file: a method of a class, a static
    // method and a generic struct's method alike suggest the equally near name of their own namespace.
    [Theory]
    [InlineData("struct Hero { u8 x; void Step() { Pant(); } }")]
    [InlineData("static class G { static void Step() { Pant(); } }")]
    [InlineData("struct Box<T> { T v; void Step() { Pant(); } }")]
    [InlineData("struct Hero { u8 x; } void Step(this Hero h) { Pant(); }")]
    public void In_a_project_of_physical_namespaces_a_call_from_any_declaration_is_placed_in_its_namespace(string declaration)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "art"));
        var file = Write(Path.Combine("src", "frame", "a.rcs"), $"void Paint() {{ }}\n{declaration}\n");
        Write(Path.Combine("src", "art", "c.rcs"), "void Paint() { }\n");
        Write(Path.Combine("src", "main.rcs"), "import RetroSharp.Portable2D;\nvoid Main() { }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/a.rcs", "src/art/c.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{file}:2:", stderr, StringComparison.Ordinal);
        Assert.Contains("Function 'Pant' called in function", stderr, StringComparison.Ordinal);
        Assert.Contains("is not declared; call 'Paint', or declare 'Pant'.", stderr, StringComparison.Ordinal);
    }

    // A struct beside a function of its name does not hide the function: the function is still the namespace's own.
    [Theory]
    [InlineData("Paint();", "2:15: error: Function 'Paint' called in function 'Main' is declared in Game.Art and Game.Frame. Open only one of them with 'using Game.Art;' or 'using Game.Frame;' at the top of this file.")]
    [InlineData("Pant();", "2:15: error: Function 'Pant' called in function 'Main' is not declared; call 'Game.Art.Paint', or declare 'Pant'.")]
    public void In_a_project_of_physical_namespaces_a_struct_does_not_hide_a_function_of_its_name(string call, string error)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "art"));
        Write(Path.Combine("src", "frame", "a.rcs"), "struct Paint { u8 x; }\nvoid Paint() { }\n");
        Write(Path.Combine("src", "art", "c.rcs"), "void Paint() { }\n");
        var file = Write(Path.Combine("src", "main.rcs"), $"import RetroSharp.Portable2D;\nvoid Main() {{ {call} }}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/a.rcs", "src/art/c.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{file}:{error}", stderr, StringComparison.Ordinal);
    }

    // In 'X.M' the nearest X wins, as in C#: when it lacks M, the error names the farther type that declares it and how
    // to write it.
    [Theory]
    [InlineData("u8 made = Board.Make();", "3:25: error: Unknown static or receiver method 'Game.Board.Make'. The type 'Board' of namespace 'Game.Level' declares it: write 'Game.Level.Board.Make', or rename the struct 'Board'.")]
    [InlineData("u8 opened = Mode.A;", "3:27: error: Use of undeclared name 'Game.Mode.A' in 'Main': 'Game.Mode' is a type, and it declares no constant, const array, static field or enum member 'A'. The type 'Mode' of namespace 'Game.Level' declares it: write 'Game.Level.Mode.A', or rename the struct 'Mode'.")]
    public void In_a_project_of_physical_namespaces_the_nearest_type_of_a_name_hides_a_farther_one(string statement, string error)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "level"));
        Write(Path.Combine("src", "level", "kinds.rcs"), "static class Board { static u8 Make() => 1; }\nenum Mode { A, B }\n");
        var file = Write(Path.Combine("src", "main.rcs"), $"import RetroSharp.Portable2D;\nstruct Board {{ u8 x; }} struct Mode {{ u8 y; }}\nvoid Main() {{ {statement} }}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/level/kinds.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{file}:{error}", stderr, StringComparison.Ordinal);
    }

    // A local named like a library's class is a value: its member is the local's field, not the class's constant.
    [Fact]
    public void In_a_project_of_physical_namespaces_a_local_named_like_a_library_class_names_its_own_field()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src"));
        Write(Path.Combine("src", "main.rcs"), "struct Box { u8 n; u8 Top; }\nvoid Main() { Box TileSides; TileSides.Top = 3; }\n");
        var project = Write("game.retrosharp.json", $$"""{ "targets": ["gb"], "libraries": ["RetroSharp.Portable2D", "RetroSharp.Kinematics"], "libraryPaths": ["{{TestRepository.Directory("sdk/RetroSharp.Kinematics")}}"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.True(exitCode == 0, stderr);
    }

    // A game's type hides a library's of its name the same way.
    [Fact]
    public void A_game_type_hides_a_library_type_of_its_name_before_a_static_call()
    {
        var source = Write("hidden.rcs", "import RetroSharp.Portable2D;\nstruct Palette { u8 x; }\nvoid Main() { Palette.Background(0, 0, 1, 2, 3); }\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{source}:3:15: error: Unknown static or receiver method 'Palette.Background'. The type 'Palette' of namespace 'RetroSharp.Portable2D' declares it: write 'RetroSharp.Portable2D.Palette.Background', or rename the struct 'Palette'.", stderr, StringComparison.Ordinal);
    }

    // A type named like an owner of the target's constants is rejected also where composition renames it.
    [Fact]
    public void In_a_project_of_physical_namespaces_a_type_named_like_a_target_owner_is_rejected()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "level"));
        var file = Write(Path.Combine("src", "level", "view.rcs"), "struct Viewport { u8 x; }\n");
        Write(Path.Combine("src", "main.rcs"), "import RetroSharp.Portable2D;\nvoid Main() { }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/level/view.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{file}:1:1: error: 'Viewport' is provided by the target; rename the type.", stderr, StringComparison.Ordinal);
    }

    // A namespace's function named like a provided type is no type: a type named like the function's renamed name builds.
    [Fact]
    public void In_a_project_of_physical_namespaces_a_function_named_like_a_provided_type_takes_no_type_name()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "level"));
        Write(Path.Combine("src", "level", "scene.rcs"), "u8 SceneAsset() { return 1; }\n");
        Write(Path.Combine("src", "main.rcs"), "import RetroSharp.Portable2D;\nstruct Level_SceneAsset { u8 x; }\nvoid Main() { Level_SceneAsset v; v.x = 2; }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/level/scene.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.True(exitCode == 0, stderr);
    }

    // A function that returns a type its namespace declares builds: composition renames both.
    [Fact]
    public void In_a_project_of_physical_namespaces_a_function_may_return_an_enum_its_namespace_declares()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        Write(Path.Combine("src", "frame", "draw.rcs"), "enum Dir { L, R }\nDir Pick() { return Dir.R; }\nvoid Draw() { Dir d = Pick(); }\n");
        Write(Path.Combine("src", "main.rcs"), "import RetroSharp.Portable2D;\nusing Game.Frame;\nvoid Main() { Draw(); }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/draw.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.True(exitCode == 0, stderr);
    }

    // Composition renames a namespace's class; a write to its constant still names the constant as its author wrote it.
    [Fact]
    public void In_a_project_of_physical_namespaces_a_write_to_a_class_constant_names_it_as_written()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        Write(Path.Combine("src", "frame", "board.rcs"), "static class Board { const u8 Width = 4; }\n");
        var file = Write(Path.Combine("src", "main.rcs"), "import RetroSharp.Portable2D;\nusing Game.Frame;\nvoid Main() { Board.Width = 9; }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/board.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{file}:3:15: error: Cannot write to constant 'Board.Width' in function 'Main'", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void A_suffixed_literal_that_does_not_fit_is_placed_at_the_store_that_receives_it()
    {
        var source = Write("bad.rcs", "void Main()\n{\n    u8 x = 300i8;\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:3:", stderr, StringComparison.Ordinal);
        Assert.Contains("error: Cannot store 300i8 in u8 'x': integer literal 300i8 does not fit i8", stderr, StringComparison.Ordinal);
    }

    // A local constant named like a static class hides the class in its scope (#2213): the read is no longer the
    // class's constant but a member of a u8, which the frontend refuses at the member access instead of reading its 9.
    [Fact]
    public void A_local_constant_named_like_a_static_class_hides_its_members()
    {
        var source = Write("bad.rcs", "static class Anim { const u8 First = 9; }\nvoid Main()\n{\n    const u8 Anim = 3;\n    u8 v = Anim.First;\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal((1, Lines($"{source}:5:12: error: Use of undeclared field 'First' in 'Main': 'Anim' is a 'u8', which has no fields.")), (exitCode, stderr));
    }

    // The source is typed as a path relative to the current directory; an error prints the same whole path whether or not it has a position.
    [Fact]
    public void A_compiler_error_without_a_position_names_the_file()
    {
        var source = Write("bad.rcs", "void Helper() { }\n");

        var (exitCode, _, stderr) = Run("--target", "gb", Path.GetRelativePath(Directory.GetCurrentDirectory(), source));

        Assert.Equal(1, exitCode);
        Assert.Equal(Lines($"{source}: error: The program has no entry; declare 'void Main()', where it starts."), stderr);
    }

    // The program starts at a Main with no parameters, on every target alike (#3186): one that takes some is an error at
    // it, and a program with none, static fields or not, is an error about the whole program.
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_program_without_an_entry_to_start_at_is_an_error_that_asks_for_Main(string target)
    {
        var parameters = Write("parameters.rcs", "import RetroSharp.Portable2D;\nvoid Main(u8 unused) { Video.Init(); while (true) { Video.WaitVBlank(); } }\n");
        var fields = Write("fields.rcs", "struct A { static u8 n; }\nvoid Run() { A.n = 1; }\n");
        var none = Write("none.rcs", "void Run() { }\n");

        var errors = new[] { parameters, fields, none }.Select(source => Run("--target", target, source)).Select(run => (run.ExitCode, run.Stderr));

        Assert.Equal(
            [
                (1, Lines($"{parameters}:2:1: error: 'Main' is where the program starts, and nothing passes it arguments; declare it as 'void Main()'.")),
                (1, Lines($"{fields}: error: The program has no entry; declare 'void Main()', where it starts.")),
                (1, Lines($"{none}: error: The program has no entry; declare 'void Main()', where it starts.")),
            ],
            errors);
    }

    [Fact]
    public void A_reserved_NES_attribute_is_reported_at_the_attribute_in_build_and_check()
    {
        var source = Write("bad.rcs", "[target(\"nes\")]\n  [__rs_nes_probe]\nvoid Main() { }\n");

        var build = Run("--target", "nes", source);
        var check = Run("check", "--target", "nes", source);

        Assert.Equal(1, build.ExitCode);
        Assert.Equal((build.ExitCode, build.Stderr), (check.ExitCode, check.Stderr));
        Assert.StartsWith($"{source}:2:3: error: ", build.Stderr);
        Assert.Contains("[__rs_nes_probe]", build.Stderr);
        Assert.Contains("remove", build.Stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_diagnostic_prints_its_code_after_the_severity()
    {
        var source = Write("bad.rcs", "void Main() { u8 x = 1 }\n");

        var stderr = new StringWriter();
        CliRunner.Run(["--target", "gb", source], new StringWriter(), stderr);

        Assert.Equal(Lines($"{source}:1:24: error RS1001: missing ';' at '}}'"), stderr.ToString());
    }

    [Fact]
    public void Project_errors_are_placed_in_the_source_file_that_holds_them()
    {
        Write("main.rcs", "void Main()\n{\n    Helper();\n}\n");
        var helper = Write("helper.rcs", "void Helper()\n{\n    u8 y = 1\n}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes"], "sources": ["main.rcs", "helper.rcs"] }""");

        var syntax = Run(project);
        Write("helper.rcs", "void Helper()\n{\n    u8 y = undefinedThing;\n}\n");
        var compiler = Run(project);

        Assert.Equal(1, syntax.ExitCode);
        Assert.Equal(Lines($"{helper}:4:1: error: missing ';' at '}}'"), syntax.Stderr);
        Assert.Equal(1, compiler.ExitCode);
        Assert.Equal(Lines($"{helper}:3:12: error: Use of undeclared variable 'undefinedThing' in 'Helper'; a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it."), compiler.Stderr);
    }

    // A local of a built-in type the target cannot store is placed at its declaration, not at an earlier mention of
    // the type's name in a source listed before it.
    [Fact]
    public void A_local_of_a_type_the_target_cannot_store_is_placed_at_its_declaration()
    {
        Write("tiles.rcs", "void Go() { }\n");
        var main = Write("main.rcs", "void Main()\n{\n    u8 other = 2;\n    void steps;\n    while (true) { }\n}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "sources": ["tiles.rcs", "main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{main}:4:5: error: ", stderr, StringComparison.Ordinal);
        Assert.Contains("cannot store local 'void steps'", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_prints_an_error_every_target_reports_once()
    {
        Write("main.rcs", "void Main()\n{\n    u8 x = missing;\n}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stdout);
        Assert.Equal(Lines($"{source}:3:12: error: Use of undeclared variable 'missing' in 'Main'; a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it."), stderr);
    }

    [Fact]
    public void Check_places_each_constant_operand_error_at_its_operation_once_for_every_target()
    {
        Write("main.rcs", "const u8 Nothing = 0;\nvoid Main()\n{\n    u8 a = 5;\n    u8 q = a / 0;\n    u8 r = a % (Nothing);\n}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes", "sms"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stdout);
        Assert.Equal(
            Lines(
                $"{source}:5:12: error: 'a / 0' divides by the constant zero in function 'Main'.",
                $"{source}:6:12: error: 'a % Nothing' divides by the constant zero in function 'Main'."),
            stderr);
    }

    // An error about one field is placed at that field's value (column 20: `p.inner`); an initializer of another type, at the initializer (column 11); one about a field of a union case's initializer, at its value.
    [Theory]
    [InlineData("struct P { u8 x; }\nstruct Q { u8 x; }\nvoid Main()\n{\n    P p;\n    p = Q { x: 1 };\n}\n", 6, 11, "Cannot store 'Q { ... }', a value of type 'Q', in P 'p'")]
    [InlineData("struct I { u8 a; }\nstruct P { I inner; u8 x; }\nvoid Main()\n{\n    P p;\n    p = P { inner: p.inner };\n}\n", 6, 20, "The initializer in 'p = P { ... }' in function 'Main' gives the aggregate field 'inner'")]
    [InlineData("struct A { u8 v; }\nstruct B { u8 w; }\nunion U(A, B);\nvoid Main()\n{\n    U u;\n    u = A { z: 1 };\n}\n", 7, 16, "The initializer in 'u = A { ... }' in function 'Main' has no field named 'z'")]
    public void An_initializer_error_is_placed_at_the_field_value_or_the_statement(string text, int line, int column, string message)
    {
        var source = Write("main.rcs", text);

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:{line}:{column}: error: {message}", stderr, StringComparison.Ordinal);
    }

    // A wrong call to an author's inline helper is placed at the argument or the call in the caller, not at the helper.
    [Theory]
    [InlineData("b: 1", 14, "Call 'F' has no parameter named 'b'.")]
    [InlineData("", 12, "Expected argument 1 for 'F' because parameter 'a' has no default value.")]
    public void A_wrong_call_to_an_inline_helper_is_placed_at_the_callers_argument_or_call(string arguments, int column, string message)
    {
        var source = Write("main.rcs", $"inline u8 F(u8 a) => a;\nvoid Main()\n{{\n    u8 v = F({arguments});\n}}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:4:{column}: error: {message}", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void A_duplicate_top_level_constant_is_placed_at_its_second_declaration()
    {
        var source = Write("main.rcs", "const u8 K = 1;\nconst u8 K = 2;\nvoid Main() { u8 a = K; }\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{source}:2:1: error: Constant 'K' is already declared.", stderr, StringComparison.Ordinal);
    }

    // Every 2D operation that reads an operand in place, not only a draw, stores an expression there in a local, and
    // reports one it cannot store at the argument the caller wrote (#1358): one that writes, and one inside the single
    // expression of a value helper.
    [Theory]
    [InlineData(
        "bool hit = Camera.AabbOverlaps(px = px + 1, 0, 8, 8, 1);",
        16, 40,
        "'px = px + 1' writes a variable, so it cannot be stored in a local for Camera.AabbOverlaps parameter screenX ahead of the call's other arguments; " +
        "make the write a statement before the call.")]
    [InlineData(
        "if (Blocked(px = px + 1)) { frames = 0; }",
        16, 21,
        "'px = px + 1' writes a variable, so it cannot be stored in a local for Blocked parameter x ahead of the call's other arguments; " +
        "make the write a statement before the call.")]
    [InlineData(
        "if (Wall(px)) { frames = 0; }",
        4, 45,
        "'x * 2' needs a local of its own to reach Scene.TileKindAt parameter x, but it is written in the body of value helper 'Wall', which is one " +
        "expression, and the call 'Wall(px)' makes it 'px * 2'; compute it before the call and pass it to the helper as a parameter.")]
    public void Check_places_an_operand_a_2d_operation_cannot_store_at_the_argument(string statement, int line, int column, string message)
    {
        // Wall's argument is wrong whatever variable a call passes; the error points at the helper's argument.
        Write(
            "main.rcs",
            "import RetroSharp.Portable2D;\n\ninline bool Blocked(i16 x) => Scene.TileKindAt(x, 0) != 0;\n" +
            "inline bool Wall(i16 x) => Scene.TileKindAt(x * 2, 0) != 0;\n\n" +
            "void Main()\n{\n    Video.Init();\n    Scene.Column(0, 0, 4);\n    Scene.Map(1, 11, 2); Camera.Init(1, 11, 2);\n    u8 frames = 0;\n    i16 px = 4;\n    u16 wide = 8;\n" +
            $"    while (true)\n    {{\n        {statement}\n        Video.WaitVBlank();\n    }}\n}}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stdout);
        Assert.Equal(Lines($"{source}:{line}:{column}: error: {message}"), stderr);
    }

    [Fact]
    public void Check_places_a_draw_argument_without_a_local_type_at_the_argument()
    {
        // An expression passed to a byte parameter that hands it to a draw is stored in a local of the type let gives
        // it, as the parameter gives a variable no type (#1523); one that mixes i16 and u16 has none, and the error
        // belongs to the expression the caller wrote (#1317).
        File.Copy(Path.Combine(TestRepository.Root(), "samples/sprite-draw/assets/sprites/hero.aseprite"), Path.Combine(workspace.FullName, "hero.aseprite"));
        Write(
            "main.rcs",
            "import RetroSharp.Portable2D;\n\nSpriteAsset Hero = Sprite.Asset(\"hero.aseprite\");\n\n" +
            "void DrawNarrow(u8 x, i16 y) { Sprite.Draw(Hero, x, y, 0); }\n\n" +
            "void Main()\n{\n    Video.Init();\n    i16 a = 4;\n    u16 b = 8;\n    while (true)\n    {\n        DrawNarrow(a + b, 80);\n        Video.WaitVBlank();\n    }\n}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stdout);
        Assert.Equal(
            Lines(
                $"{source}:14:20: error: 'a + b' in function 'Main' mixes i16 and u16 word values; " +
                "cast one operand to the type of the other, such as (i16)value."),
            stderr);
    }

    [Fact]
    public void Check_places_a_whole_struct_copy_it_cannot_expand_at_the_assignment()
    {
        // A struct with a nested struct field cannot be copied whole yet; the error belongs to the assignment,
        // not to the declarations that name the types first (#1318).
        Write(
            "main.rcs",
            "struct Point { u8 x; u8 y; }\nstruct Line { Point from; u8 width; }\nstruct Drawing { Line lines[2]; }\n\n" +
            "void Main()\n{\n    Drawing drawing;\n    Line line;\n    drawing.lines[1] = line;\n    while (true) { }\n}\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes", "sms"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var (exitCode, stdout, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stdout);
        Assert.Equal(
            Lines(
                $"{source}:9:5: error: 'drawing.lines[1] = line' copies a whole 'Line', whose field 'from' is a nested 'Point'; " +
                "copying a value with a nested struct or array field is not supported yet. Assign its fields one by one."),
            stderr);
    }

    // A large copy in a class method, and one in Main after a small copy that Other spells the same way.
    private const string LargeCopy =
        "struct Big { u16 a; u16 b; u16 c; u16 d; u16 e; u16 f; u16 g; u16 h; }\n" +
        "struct Pair { u8 a; u8 b; }\n" +
        "struct Holder\n{\n    Big items[2];\n    Big cur;\n    void Store(u8 i) { items[i] = cur; }\n}\n\n" +
        "void Other()\n{\n    Pair p;\n    Pair q;\n    q = p;\n}\n\n" +
        "void Main()\n{\n    Big p;\n    Big q;\n    Holder holder;\n    Other();\n    q = p;\n    holder.Store(1);\n    while (true) { }\n}\n";

    private const string StoreWarning =
        "'items[i] = cur' in function 'Store' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.";

    private const string MainWarning =
        "'q = p' in function 'Main' copies 16 bytes of 'Big', one load and store per byte; assign only the fields that change.";

    [Fact]
    public void A_cost_warning_is_placed_at_its_construct_on_every_target_and_the_build_succeeds()
    {
        Write("main.rcs", LargeCopy);
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes", "sms"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var (exitCode, _, stderr) = Run(project);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Enumerable.Repeat(new[] { $"{source}:7:24: warning: {StoreWarning}", $"{source}:23:5: warning: {MainWarning}" }, 3).SelectMany(lines => lines),
            stderr.Split(Environment.NewLine).Where(line => line.Contains("warning:", StringComparison.Ordinal)));
    }

    [Fact]
    public void Check_places_a_cost_warning_once_and_hands_it_to_the_editor_for_every_target()
    {
        Write("main.rcs", LargeCopy);
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes", "sms"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var text = Run("check", project);
        var json = Run("check", "--json", project);

        Assert.Equal(0, text.ExitCode);
        Assert.Equal(Lines("gb: ok", "nes: ok", "sms: ok"), text.Stdout);
        Assert.Equal(Lines($"{source}:7:24: warning: {StoreWarning}", $"{source}:23:5: warning: {MainWarning}"), text.Stderr);
        using var report = System.Text.Json.JsonDocument.Parse(json.Stdout);
        Assert.All(report.RootElement.GetProperty("targets").EnumerateArray(), target =>
        {
            var warnings = target.GetProperty("diagnostics").EnumerateArray().ToArray();
            Assert.Equal([StoreWarning, MainWarning], warnings.Select(warning => warning.GetProperty("message").GetString()));
            Assert.Equal([source, source], warnings.Select(warning => warning.GetProperty("path").GetString()));
            Assert.Equal([6, 22], warnings.Select(warning => warning.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()));
        });
    }

    // The same large copies in a program whose user RAM overflows on every target; each frontend warning still prints
    // once, placed at its construct, beside the target's capacity error.
    private static readonly string LargeCopyOverflowingRam =
        "struct Big { u16 a; u16 b; u16 c; u16 d; u16 e; u16 f; u16 g; u16 h; }\n" +
        "struct Holder\n{\n    Big items[2];\n    Big cur;\n    void Store(u8 i) { items[i] = cur; }\n}\n\n" +
        "void Main()\n{\n    Big p;\n    Big q;\n    Holder holder;\n" +
        string.Concat(Enumerable.Range(0, 18).Select(index => $"    u16 fill{index}[250];\n")) +
        "    q = p;\n    holder.Store(0);\n    holder.Store(1);\n    while (true) { }\n}\n";

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_cost_warning_is_placed_alongside_a_capacity_error_in_build_on_every_target(string target)
    {
        var source = Write("main.rcs", LargeCopyOverflowingRam);

        var (exitCode, _, stderr) = Run("--target", target, source);

        Assert.Equal(1, exitCode);
        var lines = stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line.StartsWith($"{source}: error: ", StringComparison.Ordinal) && line.Contains("is exhausted", StringComparison.Ordinal));
        Assert.Equal(
            [$"{source}:6:24: warning: {StoreWarning}", $"{source}:32:5: warning: {MainWarning}"],
            lines.Where(line => line.Contains("warning:", StringComparison.Ordinal)));
    }

    [Fact]
    public void Check_places_a_cost_warning_once_alongside_a_capacity_error_and_hands_it_to_the_editor_for_every_target()
    {
        Write("main.rcs", LargeCopyOverflowingRam);
        var project = Write("game.retrosharp.json", """{ "targets": ["gb", "nes", "sms", "gg"], "sources": ["main.rcs"] }""");
        var source = Path.Combine(workspace.FullName, "main.rcs");

        var text = Run("check", project);
        var json = Run("check", "--json", project);

        Assert.Equal(1, text.ExitCode);
        Assert.Equal(1, json.ExitCode);
        Assert.Equal("", text.Stdout);
        var lines = text.Stderr.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            [$"{source}:6:24: warning: {StoreWarning}", $"{source}:32:5: warning: {MainWarning}"],
            lines.Where(line => line.Contains("warning:", StringComparison.Ordinal)));
        foreach (var target in new[] { "gb", "nes", "sms", "gg" })
        {
            Assert.Contains(lines, line => line.StartsWith($"{project}: error: [{target}] ", StringComparison.Ordinal) && line.Contains("is exhausted", StringComparison.Ordinal));
        }

        using var report = DiagnosticLocationGuard.ParseReport(json.Stdout);
        Assert.All(report.RootElement.GetProperty("targets").EnumerateArray(), target =>
        {
            Assert.Empty(target.GetProperty("errors").EnumerateArray());
            var diagnostics = target.GetProperty("diagnostics").EnumerateArray().ToArray();
            var warnings = diagnostics.Where(diagnostic => diagnostic.GetProperty("severity").GetInt32() == 2).ToArray();
            Assert.Equal([StoreWarning, MainWarning], warnings.Select(warning => warning.GetProperty("message").GetString()));
            Assert.Equal([source, source], warnings.Select(warning => warning.GetProperty("path").GetString()));
            Assert.Equal([5, 31], warnings.Select(warning => warning.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()));
            var error = Assert.Single(diagnostics, diagnostic => diagnostic.GetProperty("severity").GetInt32() == 1);
            Assert.Equal(RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded, error.GetProperty("code").GetString());
            Assert.Equal(project, error.GetProperty("path").GetString());
            Assert.False(error.TryGetProperty("range", out var range) && range.ValueKind != System.Text.Json.JsonValueKind.Null);
            Assert.Contains("is exhausted", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        });
    }

    // A button the pad lacks warns at each read that causes it, on every target that lacks it.
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_warning_about_a_button_the_pad_lacks_is_placed_at_each_read_of_it(string target)
    {
        var source = Write("main.rcs", SelectReads);

        var (exitCode, _, stderr) = Run("--target", target, source);

        Assert.Equal(0, exitCode);
        var warnings = stderr.Split(Environment.NewLine).Where(line => line.Contains("warning:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.StartsWith($"{source}:7:15: warning: The target's pad has no Select button", warnings[0], StringComparison.Ordinal);
        Assert.StartsWith($"{source}:8:18: warning: The target's pad has no Select button", warnings[1], StringComparison.Ordinal);
    }

    // A pad that has the button reads it without a warning.
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    public void A_read_of_a_button_the_pad_has_gives_no_warning(string target)
    {
        var source = Write("main.rcs", SelectReads);

        var (exitCode, _, stderr) = Run("--target", target, source);

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("warning:", stderr, StringComparison.Ordinal);
    }

    private const string SelectReads =
        "import RetroSharp.Portable2D;\n\nvoid Main()\n{\n    Video.WaitVBlank();\n    Input.Poll();\n    u8 held = Input.IsDown(Button.Select) ? 1 : 0;\n    u8 pressed = Input.WasPressed(Button.Select) ? 1 : 0;\n}\n";

    // A read the author writes inside a function of their own, inline or not, warns at its line there, not at the call.
    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_warning_about_a_read_in_an_authors_function_is_placed_in_that_function(string target)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src", "frame"));
        var draw = Write(
            Path.Combine("src", "frame", "draw.rcs"),
            "import RetroSharp.Portable2D;\n\ninline bool SelectingInline()\n{\n    return Input.IsDown(Button.Select);\n}\n\nbool Selecting()\n{\n    return Input.IsDown(Button.Select);\n}\n\n"
            + "void CountSelect()\n{\n    for (u8 i = 0; i < 2; i += 1)\n    {\n        if (Input.WasPressed(Button.Select)) { Video.WaitVBlank(); }\n    }\n}\n");
        Write(
            Path.Combine("src", "main.rcs"),
            "import RetroSharp.Portable2D;\nusing Game.Frame;\n\nvoid Main()\n{\n    while (true)\n    {\n        Video.WaitVBlank();\n        Input.Poll();\n        if (SelectingInline()) { Video.WaitVBlank(); }\n        if (Selecting()) { Video.WaitVBlank(); }\n        CountSelect();\n    }\n}\n");
        var project = Write("game.retrosharp.json", $$"""{ "targets": ["{{target}}"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/frame/draw.rcs", "src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(0, exitCode);
        var warnings = stderr.Split(Environment.NewLine).Where(line => line.Contains("warning:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, warnings.Length);
        Assert.StartsWith($"{draw}:5:12: warning: The target's pad has no Select button", warnings[0], StringComparison.Ordinal);
        Assert.StartsWith($"{draw}:10:12: warning: The target's pad has no Select button", warnings[1], StringComparison.Ordinal);
        Assert.StartsWith($"{draw}:17:13: warning: The target's pad has no Select button", warnings[2], StringComparison.Ordinal);
    }

    // A sprite draw that can ask for Flash or Glow where the target shows them as a blink warns at the draw, one warning
    // for each draw, with its effect positional or named.
    [Fact]
    public void A_sprite_effect_that_blinks_is_placed_at_each_draw_that_asks_for_it()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "assets"));
        File.Copy(Path.Combine(TestRepository.Root(), "benchmarks/runner/assets/pilot-player.gb.aseprite"), Path.Combine(workspace.FullName, "assets", "pilot-player.gb.aseprite"));
        var source = Write(
            "main.rcs",
            "import RetroSharp.Portable2D;\n\nvoid Main()\n{\n    SpriteAsset hero = Sprite.Asset(\"assets/pilot-player.aseprite\");\n    while (true)\n    {\n"
            + "        Video.WaitVBlank();\n        Sprite.Draw(hero, 24, 64, 0, false, 0);\n        Sprite.Draw(hero, 56, 64, 0, false, 1);\n        Sprite.Draw(hero, 24, 96, 0, false, 0, Effect.Flash);\n        Sprite.Draw(hero, 90, 96, 0, false, 1, effect: Effect.Glow);\n    }\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(0, exitCode);
        var warnings = stderr.Split(Environment.NewLine).Where(line => line.Contains("warning:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.StartsWith($"{source}:11:9: warning: Sprite effects: this sprite draw can ask for Effect.Flash or Effect.Glow, which the", warnings[0], StringComparison.Ordinal);
        Assert.StartsWith($"{source}:12:9: warning: Sprite effects: this sprite draw can ask for Effect.Flash or Effect.Glow, which the", warnings[1], StringComparison.Ordinal);
    }

    // A constant screen effect in a sprite draw fails at the effect argument.
    [Fact]
    public void A_screen_effect_in_a_sprite_draw_fails_at_its_effect()
    {
        var source = Write(
            "main.rcs",
            "import RetroSharp.Portable2D;\n\nvoid Main()\n{\n    SpriteAsset hero = Sprite.Asset(\"assets/pilot-player.aseprite\");\n    while (true)\n    {\n"
            + "        Video.WaitVBlank();\n        Sprite.Draw(hero, 24, 96, 0, effect: Effect.FadeOut);\n    }\n}\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.NotEqual(0, exitCode);
        Assert.StartsWith($"{source}:9:38: error: Sprite.Draw: Effect.FadeOut is a screen effect.", stderr, StringComparison.Ordinal);
    }

    // A warning with no node of its own, here a Tiled map with more colors than the palette holds, sits on the program's entry point.
    [Fact]
    public void A_warning_about_the_whole_program_is_placed_at_main()
    {
        // 40 colors, more than the Master System background palette and the sprite entries the program leaves free.
        TestPng.Write(Path.Combine(workspace.FullName, "tiles.png"), 8 * 40, 8, (x, _) => ((byte)((x / 8) % 4 * 85), (byte)((x / 8) / 4 % 4 * 85), (byte)((x / 8) / 16 * 85)));
        Write(
            "map.tmj",
            "{\"type\":\"map\",\"orientation\":\"orthogonal\",\"infinite\":false,\"width\":40,\"height\":1,\"tilewidth\":8,\"tileheight\":8,"
            + "\"properties\":[{\"name\":\"retrosharpStreamY\",\"type\":\"int\",\"value\":0}],"
            + "\"tilesets\":[{\"firstgid\":1,\"name\":\"tiles\",\"tilewidth\":8,\"tileheight\":8,\"tilecount\":40,\"columns\":40,\"image\":\"tiles.png\",\"imagewidth\":320,\"imageheight\":8}],"
            + "\"layers\":[{\"type\":\"tilelayer\",\"name\":\"scene\",\"width\":40,\"height\":1,\"data\":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,30,31,32,33,34,35,36,37,38,39,40]}]}");
        var source = Write(
            "main.rcs",
            "import RetroSharp.Portable2D;\n\nstruct Tool { u8 v; void Main() { v = 1; } }\n\nvoid Main()\n{\n    Video.Init();\n    Scene.Load(\"map.tmj\");\n    while (true) { Video.WaitVBlank(); }\n}\n");

        var (exitCode, _, stderr) = Run("--target", "sms", source);

        Assert.True(exitCode == 0, stderr);
        // At the program's Main, not at the instance method of the same name.
        var warning = Assert.Single(stderr.Split(Environment.NewLine), line => line.Contains("warning:", StringComparison.Ordinal));
        Assert.True(warning.StartsWith($"{source}:5:1: warning: Tiled map 'map.tmj' uses more colors than the 16", StringComparison.Ordinal), warning);
    }

    // A warning about a resource sits on its declaration, also when it is a local of Main.
    [Fact]
    public void A_resource_warning_is_placed_at_the_declaration_of_a_sprite_local_to_main()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "assets"));
        foreach (var target in new[] { "nes", "gb" })
        {
            File.Copy(Path.Combine(TestRepository.Root(), $"benchmarks/runner/assets/pilot-player.{target}.aseprite"), Path.Combine(workspace.FullName, "assets", $"pilot-player.{target}.aseprite"));
        }

        var source = Write(
            "game.rcs",
            "import RetroSharp.Portable2D;\n\nvoid Main()\n{\n    SpriteAsset hero = Sprite.Asset(\"assets/pilot-player.aseprite\");\n    Video.Init();\n    while (true) { Video.WaitVBlank(); Sprite.Draw(hero, 16, 16, 0); }\n}\n");

        var (_, _, stderr) = Run("check", "--target", "nes", source);

        var warning = Assert.Single(stderr.Split(Environment.NewLine), line => line.Contains("warning:", StringComparison.Ordinal));
        Assert.StartsWith($"{source}:5:5: warning: NES sprite asset 'hero' uses a color overlay", warning, StringComparison.Ordinal);
    }

    // A setup fill that a run-time Tilemap.Set may overwrite is written at run time; its warning sits on the fill the author wrote.
    [Fact]
    public void A_run_time_tilemap_fill_warning_is_placed_at_the_fill_the_author_wrote()
    {
        var source = Write(
            "main.rcs",
            "import RetroSharp.Portable2D;\n\nstruct G : IGame\n{\n    u8 t;\n\n    void Start()\n    {\n        t = 5;\n        u8 a = t;\n        Tilemap.Set((i16)a, (i16)a, 1);\n        Tilemap.Fill(0, 0, 20, 18, 2);\n    }\n\n    void Update() { }\n\n    void Draw() { }\n}\n\nvoid Main() { G g; Game.Run(ref g); }\n");

        var (exitCode, _, stderr) = Run("--target", "gb", source);

        Assert.Equal(0, exitCode);
        var warning = Assert.Single(stderr.Split(Environment.NewLine), line => line.Contains("warning:", StringComparison.Ordinal));
        Assert.StartsWith($"{source}:12:9: warning: 'Tilemap.Fill(0, 0, 20, 18, 2)' in function 'Start' writes 360 cells at run time", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_stops_at_syntax_errors()
    {
        var source = Write("bad.rcs", "void Main() { u8 x = 1 }\n");

        var (exitCode, stdout, stderr) = Run("check", "--target", "gb", source);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stdout);
        Assert.Equal(Lines($"{source}:1:24: error: missing ';' at '}}'"), stderr);
    }

    // A game interface named like the SDK's IGame hides it, in a project of physical namespaces too, where the composed
    // program holds the game's types under other names: Game.Run's constraint then refuses the game at the call, and the
    // error spells the types and Game.Run as the author writes them, the SDK's IGame by its namespace.
    [Fact]
    public void In_a_project_of_physical_namespaces_a_game_interface_named_like_the_SDKs_is_refused_at_game_run()
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src"));
        var file = Write(Path.Combine("src", "main.rcs"),
            "import RetroSharp.Portable2D;\n" +
            "interface IGame { void Start(); void Update(); void Draw(); }\n" +
            "struct MyGame : IGame { void Start() { } void Update() { } void Draw() { } }\n" +
            "void Main() { MyGame game; Game.Run(ref game); }\n");
        var project = Write("game.retrosharp.json", """{ "targets": ["gb"], "rootNamespace": "Probe", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/main.rcs"] }""");

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Contains($"{file}:4:28:", stderr, StringComparison.Ordinal);
        Assert.Contains("Type argument 'MyGame' for 'T' in helper 'Game.Run' does not satisfy the full transitive constraint set: RetroSharp.Portable2D.IGame.", stderr, StringComparison.Ordinal);
    }

    // A game enum named like the SDK's Effect hides it, and a value of it is no value of the SDK's, whose members hold
    // other values (#2421): passed to Sprite.Draw, it is an error at the argument, not at the same text stored in the
    // game's own enum before it, that names each enum as its author writes it, a physical namespace's included, and
    // the SDK's member of the same name.
    [Theory]
    [InlineData("""{ "targets": ["gb"], "sources": ["src/main.rcs"] }""", "Effect")]
    [InlineData("""{ "targets": ["gb"], "rootNamespace": "Game", "sourceRoot": "src", "namespaceMode": "physical", "sources": ["src/main.rcs"] }""", "Game.Effect")]
    public void A_value_of_a_game_enum_passed_where_the_SDK_takes_its_own_is_an_error_at_the_argument(string manifest, string gameEnum)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "src"));
        File.Copy(Path.Combine(TestRepository.Root(), "samples/sprite-draw/assets/sprites/hero.aseprite"), Path.Combine(workspace.FullName, "hero.aseprite"));
        var file = Write(Path.Combine("src", "main.rcs"),
            "import RetroSharp.Portable2D;\n" +
            "enum Effect { Blink, None }\n" +
            "SpriteAsset Hero = Sprite.Asset(\"hero.aseprite\");\n" +
            "struct MyGame : IGame {\n" +
            "    Effect mine;\n" +
            "    void Start() { mine = Effect.Blink; }\n" +
            "    void Update() { }\n" +
            "    void Draw() { Sprite.Draw(Hero, 24, 64, 0, effect: Effect.Blink); }\n" +
            "}\n" +
            "void Main() { MyGame game; Game.Run(ref game); }\n");
        var project = Write("game.retrosharp.json", manifest);

        var (exitCode, _, stderr) = Run("check", project);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            Lines($"{file}:8:56: error: Cannot store '{gameEnum}.Blink' in function 'Draw', a value of enum {gameEnum}, in enum RetroSharp.Portable2D.Effect parameter 'effect' of 'Sprite.Draw': " +
                "one enum does not convert to another, and their members can hold different values. Write RetroSharp.Portable2D.Effect.Blink."),
            stderr);
    }

    // An error the compiler words as text is one error however many lines its message has, printed after the outputs the
    // build wrote before it failed.
    [Fact]
    public void A_text_error_of_several_lines_is_printed_as_one_error_after_the_outputs_written()
    {
        var failure = new TargetBuildResult(Failed: true)
        {
            Outputs = [new WrittenOutput("Game Boy ROM", "game.gb")],
            Errors = ["The plugin rejected the tile.\nIt has 5 colours."],
        };
        var stderr = new StringWriter();

        RetroSharp.Cli.BuildDiagnostics.Write(failure, "main.rcs", stderr);

        Assert.Equal(Lines("Wrote Game Boy ROM: game.gb", "error: The plugin rejected the tile.\nIt has 5 colours."), stderr.ToString());
    }

    // The build report places a compiler storage slot only in the program's own source files: a slot written in a
    // library's file keeps the construct as lowered and has no position.
    [Fact]
    public void A_storage_slot_is_placed_in_the_programs_own_files_and_not_in_a_library_file()
    {
        var own = Write("main.rcs", "void Main() {\n    u8 x = f(a  +\n b);\n}\n");
        var library = Path.Combine(workspace.FullName, "lib", "helper.rcs");
        var ownFile = new RetroSharp.Core.SourceFile(own, File.ReadAllText(own));
        var libraryFile = new RetroSharp.Core.SourceFile(library, "u8 g() { return 1; }\n");
        var place = RetroSharp.Cli.BuildDiagnostics.PlaceStorage(own, [own]);

        var ownSlot = place(new RetroSharp.Sdk.CompilerModel.CompilerStorageSlot("Main", 1, "lowered", "why", 0)
        {
            Span = new RetroSharp.Core.SourceSpan(ownFile, ownFile.Text.IndexOf("a  +", StringComparison.Ordinal), 7),
        });
        var libraryStorage = new RetroSharp.Sdk.CompilerModel.CompilerStorageSlot("Main", 1, "lowered", "why", 0)
        {
            Span = new RetroSharp.Core.SourceSpan(libraryFile, 0, 4),
        };

        Assert.Equal(("a + b", "main.rcs:2:14"), (ownSlot.Construct, ownSlot.Position));
        Assert.Equal(libraryStorage, place(libraryStorage));
    }

    // An error of the project manifest is printed at the place in the manifest that causes it: a JSON syntax error at its
    // position (counted in characters, after a line with multi-byte text), a value of the wrong type at that value, the
    // last of a repeated property (the one the serializer keeps), and a missing one at the object that lacks it.
    [Theory]
    [InlineData("{ \"a\": 1,\n  \"é\": [ ] \"target\": \"gb\" }\n", "2:12: error: Invalid RetroSharp project: the manifest is not valid JSON.")]
    [InlineData("{ \"target\": \"gb\",\n  \"sources\": 5 }\n", "2:14: error: Invalid RetroSharp project: a value in it has the wrong type.")]
    [InlineData("{ \"target\": \"gb\",\n  \"sources\": { \"a\": 1 } }\n", "2:14: error: Invalid RetroSharp project: a value in it has the wrong type.")]
    [InlineData("{ \"target\": \"gb\", \"sources\": [\"main.rcs\"], \"Sources\": [\"gone.rcs\"] }\n", "1:56: error: Source 'gone.rcs' was not found.")]
    [InlineData("\n  {\n  \"target\": \"gb\"\n}\n", "2:3: error: The project must list at least one source file.")]
    [InlineData("{\n  \"sources\": [ \"main.rcs\" ]\n}\n", "1:1: error: No target has been specified.")]
    public void A_manifest_error_is_printed_at_the_place_in_the_manifest_that_causes_it(string manifest, string place)
    {
        Write("main.rcs", "void Main() { }\n");
        var project = Write("game.retrosharp.json", manifest);

        var (exitCode, _, stderr) = Run(project);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{project}:{place}", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Deps_restore_prints_a_manifest_error_at_its_place()
    {
        var project = Write("game.retrosharp.json", "{\n  \"target\": \"gb\",\n  \"sources\": 5\n}\n");
        var stderr = new StringWriter();

        var exitCode = DependencyCommands.Run(["restore", project], new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"{project}:3:14: error: Invalid RetroSharp project: ", DiagnosticLocationGuard.WithoutCodes(stderr.ToString()), StringComparison.Ordinal);
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(workspace.FullName, name);
        File.WriteAllText(path, text);
        return path;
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
