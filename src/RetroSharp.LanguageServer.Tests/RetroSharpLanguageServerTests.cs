using System.Text.Json.Nodes;
using Xunit;

namespace RetroSharp.LanguageServer.Tests;

public sealed class RetroSharpLanguageServerTests : IDisposable
{
    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-lsp-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public async Task A_syntax_error_is_published_at_once_and_the_program_is_not_compiled()
    {
        var host = new FakeHost(new CheckReport([], null));
        await using var session = await Session.StartAsync(host);
        var path = Write("main.rcs", "void Main() { u8 x = 1 }");

        await session.OpenAsync(path);
        var diagnostics = await session.NextDiagnosticsAsync();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(0, diagnostic!["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Contains("missing ';'", diagnostic["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(0, host.Checks);
    }

    // The compiler words some errors as text and gives them no place; the protocol needs a range, so they go to the start of
    // the program's file and say so, never to a position guessed from the names the message quotes.
    [Fact]
    public async Task A_program_that_parses_is_compiled_and_an_error_without_a_place_goes_to_the_start_of_the_program_file()
    {
        var host = new FakeHost(new CheckReport([new TargetCheck("gb", ["Use of undeclared variable 'foo'."])], "Could not start."));
        await using var session = await Session.StartAsync(host);
        var path = Write("main.rcs", "void Main()\n{\n    u8 x = foo;\n}\n");

        await session.OpenAsync(path);
        var diagnostics = await session.NextDiagnosticsAsync();

        Assert.Equal(
            ["Could not start." + DiagnosticPlacement.NoPosition, "Use of undeclared variable 'foo'." + DiagnosticPlacement.NoPosition],
            diagnostics.Select(diagnostic => diagnostic!["message"]!.GetValue<string>()));
        Assert.All(diagnostics, diagnostic => Assert.Equal((0, 0), (diagnostic!["range"]!["start"]!["line"]!.GetValue<int>(), diagnostic["range"]!["start"]!["character"]!.GetValue<int>())));
        Assert.Equal(["gb", "nes"], host.LastDefaultTargets);
    }

    [Fact]
    public void A_message_from_only_some_targets_names_them_and_a_shared_one_appears_once()
    {
        var place = new CheckDiagnostic("RS2005", DiagnosticSeverity.Warning, "Sprite 'Hero' uses 9 sprites per scanline.", "/game/player.rcs", new TextRange(new TextPosition(2, 4), new TextPosition(2, 9)));
        var report = new CheckReport(
            [new TargetCheck("gb", ["Shared."]), new TargetCheck("nes", ["Shared."]) { Diagnostics = [place] }, new TargetCheck("sms", ["Shared."]) { Diagnostics = [place] }],
            null);

        var placed = DiagnosticPlacement.Place(report, new WorkspaceLayout("/game/main.rcs", WorkspaceLayoutKind.StandaloneSource, [], []));

        Assert.Equal(
            [("/game/main.rcs", "Shared." + DiagnosticPlacement.NoPosition), ("/game/player.rcs", "[nes, sms] Sprite 'Hero' uses 9 sprites per scanline.")],
            placed.Select(diagnostic => (diagnostic.Path, diagnostic.Message)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_diagnostic_that_knows_its_place_is_published_at_its_exact_range(bool beforeAnyTarget)
    {
        var path = Write("main.rcs", "void Main()\n{\n    u8 x = 1;\n}\n");
        var diagnostic = new CheckDiagnostic("RS1009", DiagnosticSeverity.Error, "Cannot declare 'struct Foo'.", path,
            new TextRange(new TextPosition(2, 7), new TextPosition(2, 9)));
        var host = new FakeHost(beforeAnyTarget
            ? new CheckReport([], null) { Diagnostics = [diagnostic] }
            : new CheckReport([new TargetCheck("gb", []) { Diagnostics = [diagnostic] }], null));
        await using var session = await Session.StartAsync(host);

        await session.OpenAsync(path);
        var published = Assert.Single(await session.NextDiagnosticsAsync());

        Assert.Equal("Cannot declare 'struct Foo'.", published!["message"]!.GetValue<string>());
        Assert.Equal((2, 7, 2, 9), (
            published["range"]!["start"]!["line"]!.GetValue<int>(), published["range"]!["start"]!["character"]!.GetValue<int>(),
            published["range"]!["end"]!["line"]!.GetValue<int>(), published["range"]!["end"]!["character"]!.GetValue<int>()));
    }

    [Fact]
    public async Task A_resource_error_is_published_in_the_resource_file_with_its_declaration_as_related_information()
    {
        var main = Write("main.rcs", "WorldAsset Level = World.Asset(\"map.tmj\");\nvoid Main()\n{\n}\n");
        var map = Write("map.tmj", "{\n  \"layers\": 1\n}\n");
        var diagnostic = new CheckDiagnostic("RS3301", DiagnosticSeverity.Error, "Tiled map 'map.tmj' has no layers.", map,
            new TextRange(new TextPosition(1, 2), new TextPosition(1, 14)))
        {
            Notes = [new CheckNote(main, new TextRange(new TextPosition(0, 0), new TextPosition(0, 44)), "resource 'Level' declared here")],
        };
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([new TargetCheck("gb", []) { Diagnostics = [diagnostic] }], null)));

        await session.OpenAsync(main);
        var published = await session.NextDiagnosticsAsync();

        var related = Assert.Single(published[0]!["relatedInformation"]!.AsArray());
        Assert.Equal("resource 'Level' declared here", related!["message"]!.GetValue<string>());
        Assert.EndsWith("main.rcs", related["location"]!["uri"]!.GetValue<string>());
        Assert.Equal((0, 44), (related["location"]!["range"]!["end"]!["line"]!.GetValue<int>() , related["location"]!["range"]!["end"]!["character"]!.GetValue<int>()));
    }

    [Fact]
    public async Task A_diagnostic_with_a_path_and_no_range_is_published_at_the_start_of_the_file_not_anchored_by_text()
    {
        var path = Write("main.rcs", "void Helper() { }\nvoid Main()\n{\n}\n");
        var diagnostic = new CheckDiagnostic("RS1010", DiagnosticSeverity.Error, "The program has no 'Main'.", path);
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([new TargetCheck("gb", []) { Diagnostics = [diagnostic] }], null)));

        await session.OpenAsync(path);
        var published = Assert.Single(await session.NextDiagnosticsAsync());

        Assert.Equal((0, 0, 0, 0), (
            published!["range"]!["start"]!["line"]!.GetValue<int>(), published["range"]!["start"]!["character"]!.GetValue<int>(),
            published["range"]!["end"]!["line"]!.GetValue<int>(), published["range"]!["end"]!["character"]!.GetValue<int>()));
    }

    [Fact]
    public void A_diagnostic_in_a_virtual_document_has_no_place_and_one_in_an_author_file_keeps_its_range()
    {
        var virtualSpan = new RetroSharp.Core.SourceSpan(new RetroSharp.Core.SourceFile("<generated assets>", "abc") { IsVirtual = true }, 0, 1);
        var fileSpan = new RetroSharp.Core.SourceSpan(new RetroSharp.Core.SourceFile("main.rcs", "abc"), 1, 1);

        var virtualDiagnostic = CheckDiagnostic.From(RetroSharp.Core.Diagnostics.Error(virtualSpan, "RS1009", "Cannot.").Diagnostics[0]);
        var fileNote = CheckNote.From(new RetroSharp.Core.DiagnosticNote(fileSpan, "here"));

        Assert.Null(virtualDiagnostic.Path);
        Assert.Null(virtualDiagnostic.Range);
        Assert.Equal(new CheckNote("main.rcs", new TextRange(new TextPosition(0, 1), new TextPosition(0, 2)), "here"), fileNote);
        Assert.Null(CheckNote.From(new RetroSharp.Core.DiagnosticNote(virtualSpan, "here")));
    }

    [Fact]
    public async Task A_syntax_error_fixed_in_an_unsaved_buffer_is_cleared_without_compiling()
    {
        var host = new FakeHost(new CheckReport([], null));
        await using var session = await Session.StartAsync(host);
        var path = Write("main.rcs", "void Main() { u8 x = 1 }");
        await session.OpenAsync(path);
        Assert.Single(await session.NextDiagnosticsAsync());

        await session.ChangeAsync(path, "void Main() { u8 x = 1; }");

        Assert.Empty(await session.NextDiagnosticsAsync());
        Assert.Equal(0, host.Checks);
    }

    [Fact]
    public async Task A_notification_that_fails_is_logged_and_the_server_keeps_answering()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", "const u8 Width = 20;\nvoid Main() { u8 w = Width; }\n");

        await session.NotifyAsync("textDocument/didOpen", new JsonObject { ["textDocument"] = new JsonObject() });
        var log = await session.NextAsync("window/logMessage");
        var definition = await session.RequestAsync("textDocument/definition", path, new JsonObject { ["line"] = 1, ["character"] = 21 });

        Assert.Contains("textDocument/didOpen", log["params"]!["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(0, definition!.AsArray().Single()!["range"]!["start"]!["line"]!.GetValue<int>());
    }

    [Fact]
    public async Task Definition_hover_and_references_answer_from_the_parsed_sources()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", "/// Tiles per row.\nconst u8 Width = 20;\nvoid Main()\n{\n    u8 w = Width;\n}\n");
        await session.OpenAsync(path);
        var position = new JsonObject { ["line"] = 4, ["character"] = 12 };

        var definition = await session.RequestAsync("textDocument/definition", path, position);
        var hover = await session.RequestAsync("textDocument/hover", path, position);
        var references = await session.RequestAsync("textDocument/references", path, position);

        Assert.Equal(1, definition!.AsArray().Single()!["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Contains("const u8 Width = 20", hover!["contents"]!["value"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Tiles per row.", hover["contents"]!["value"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal([1, 4], references!.AsArray().Select(reference => reference!["range"]!["start"]!["line"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Navigation_and_signature_help_identify_the_overload_chosen_by_argument_type()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", """
            struct Hero { u8 x; }
            void Draw<T>(T value, u8 x) { }
            void Draw<T>(T value, i16 x) { }
            void Main()
            {
                Hero h;
                u8 near = 0;
                i16 far = 300;
                Draw(h, near);
                Draw(h, far);
            }
            """);
        await session.OpenAsync(path);

        Assert.Equal([(path, 2, 5)], await LocationsAsync(session, "textDocument/definition", path, 9, 4));
        Assert.Equal([(path, 2, 5), (path, 9, 4)], await LocationsAsync(session, "textDocument/references", path, 2, 5));
        var hover = await session.RequestAsync("textDocument/hover", path, new JsonObject { ["line"] = 9, ["character"] = 4 });
        Assert.Contains("i16 x", hover!["contents"]!["value"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("u8 x", hover["contents"]!["value"]!.GetValue<string>(), StringComparison.Ordinal);
        var help = await session.RequestAsync("textDocument/signatureHelp", path, new JsonObject { ["line"] = 9, ["character"] = 13 });
        Assert.Equal(2, help!["signatures"]!.AsArray().Count);
        Assert.Contains("i16 x", help["signatures"]![help["activeSignature"]!.GetValue<int>()]!["label"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    // A type that does not write a member an interface gives a body for runs that body: a call through a value, and a
    // call a method of the type writes without one, go to it.
    [Fact]
    public async Task Definition_of_a_member_a_type_takes_from_an_interface_body_is_the_body()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", "interface ICounter\n{\n    pure u8 Read();\n    pure u8 Twice() => Read() + Read();\n}\nstruct Hero : ICounter\n{\n    u8 value;\n    pure u8 Read() => value;\n    pure u8 Quad() => Twice() + Twice();\n}\nvoid Main()\n{\n    Hero hero;\n    u8 two = hero.Twice();\n}\n");
        await session.OpenAsync(path);

        var throughValue = await session.RequestAsync("textDocument/definition", path, new JsonObject { ["line"] = 14, ["character"] = 20 });
        var inMethod = await session.RequestAsync("textDocument/definition", path, new JsonObject { ["line"] = 9, ["character"] = 24 });
        var inBody = await session.RequestAsync("textDocument/definition", path, new JsonObject { ["line"] = 3, ["character"] = 24 });

        Assert.Equal(3, throughValue!.AsArray().Single()!["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Equal(3, inMethod!.AsArray().Single()!["range"]!["start"]!["line"]!.GetValue<int>());
        Assert.Equal(2, inBody!.AsArray().Single()!["range"]!["start"]!["line"]!.GetValue<int>());
    }

    [Fact]
    public async Task Completion_and_signature_help_answer_from_the_unsaved_buffer()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", "struct Point { i16 x; i16 y; }\n// Moves a point.\nvoid Move(this Point point, i16 dx, i16 dy) { }\nvoid Main() { }\n");
        await session.OpenAsync(path);
        await session.ChangeAsync(path, "struct Point { i16 x; i16 y; }\n// Moves a point.\nvoid Move(this Point point, i16 dx, i16 dy) { }\nvoid Main()\n{\n    Point p;\n    p.Move(1, \n}\n");

        var completion = await session.RequestAsync("textDocument/completion", path, new JsonObject { ["line"] = 6, ["character"] = 6 });
        var help = await session.RequestAsync("textDocument/signatureHelp", path, new JsonObject { ["line"] = 6, ["character"] = 14 });

        var items = completion!.AsArray().Select(item => item!.AsObject()).ToArray();
        Assert.Equal(["x", "y", "Move"], items.Select(item => item["label"]!.GetValue<string>()));
        Assert.Equal([5, 5, 3], items.Select(item => item["kind"]!.GetValue<int>()));
        Assert.Equal("Moves a point.", items[2]["documentation"]!["value"]!.GetValue<string>());
        var signature = help!["signatures"]!.AsArray().Single()!;
        var label = signature["label"]!.GetValue<string>();
        Assert.Equal("void Move(this Point point, i16 dx, i16 dy)", label);
        Assert.Equal(["i16 dx", "i16 dy"], signature["parameters"]!.AsArray().Select(parameter =>
            label[parameter!["label"]![0]!.GetValue<int>()..parameter["label"]![1]!.GetValue<int>()]));
        Assert.Equal(1, signature["activeParameter"]!.GetValue<int>());
    }

    [Fact]
    public async Task The_server_names_its_version_and_the_features_it_provides()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)), version: "1.2.3");

        Assert.Equal(("retrosharp", "1.2.3"), (session.ServerInfo["name"]!.GetValue<string>(), session.ServerInfo["version"]!.GetValue<string>()));
        Assert.All(["completionProvider", "signatureHelpProvider", "semanticTokensProvider"], capability => Assert.NotNull(session.Capabilities[capability]));
    }

    [Fact]
    public async Task Semantic_tokens_classify_every_resolved_name_of_the_document_or_of_a_range()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", "struct Point { i16 x; }\nconst u8 Speed = 2;\nvoid Main(u8 dx)\n{\n    Point p;\n    p.x = Speed + dx + unknown;\n}\n");
        await session.OpenAsync(path);
        var document = new JsonObject { ["uri"] = new Uri(path).AbsoluteUri };

        var full = await session.RequestAsync("textDocument/semanticTokens/full", new JsonObject { ["textDocument"] = document.DeepClone() });
        var range = await session.RequestAsync("textDocument/semanticTokens/range", new JsonObject
        {
            ["textDocument"] = document.DeepClone(),
            ["range"] = new JsonObject
            {
                ["start"] = new JsonObject { ["line"] = 5, ["character"] = 0 },
                ["end"] = new JsonObject { ["line"] = 6, ["character"] = 0 },
            },
        });

        Assert.Equal(
            [
                (0, 7, 5, "struct", "declaration"), (0, 19, 1, "property", "declaration"),
                (1, 9, 5, "variable", "declaration readonly"),
                (2, 5, 4, "function", "declaration"), (2, 13, 2, "parameter", "declaration"),
                (4, 4, 5, "struct", ""), (4, 10, 1, "variable", "declaration"),
                (5, 4, 1, "variable", ""), (5, 6, 1, "property", ""), (5, 10, 5, "variable", "readonly"), (5, 18, 2, "parameter", ""),
            ],
            Decode(full!, session.Capabilities));
        Assert.Equal(
            [(5, 4, 1, "variable", ""), (5, 6, 1, "property", ""), (5, 10, 5, "variable", "readonly"), (5, 18, 2, "parameter", "")],
            Decode(range!, session.Capabilities));
    }

    // Navigation reads the compiler's bind: a name goes to what the language's scoping makes it name, never to another
    // declaration of the same name.
    [Fact]
    public async Task A_local_hides_a_top_level_variable_of_the_same_name_also_from_the_column_after_it()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", "u8 count;\nvoid Main()\n{\n    u8 count = 1;\n    count = 2;\n}\n");
        await session.OpenAsync(path);

        Assert.Equal([(path, 3, 7)], await LocationsAsync(session, "textDocument/definition", path, 4, 4));
        Assert.Equal([(path, 3, 7)], await LocationsAsync(session, "textDocument/definition", path, 4, 9));
    }

    [Fact]
    public async Task A_call_on_a_value_names_the_method_of_its_class_and_not_the_one_of_another_class()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var path = Write("main.rcs", """
            struct Walker { u8 x; void Move() { x = 1; } }
            struct Runner { u8 x; void Move() { x = 2; } }
            void Main()
            {
                Walker w;
                Runner r;
                w.Move();
                r.Move();
                w.Move();
            }
            """);
        await session.OpenAsync(path);

        Assert.Equal([(path, 0, 27)], await LocationsAsync(session, "textDocument/definition", path, 6, 6));
        Assert.Equal([(path, 0, 27), (path, 6, 6), (path, 8, 6)], await LocationsAsync(session, "textDocument/references", path, 6, 6));
    }

    [Fact]
    public async Task A_dot_call_on_a_static_class_goes_to_its_member_in_a_library_file()
    {
        var library = Write("runtime.rcs", "static class Video\n{\n    static inline void Init() { }\n}\n\nstatic class Audio\n{\n    static inline void Init() { }\n}\n");
        var main = Write("main.rcs", "void Main() { Video.Init(); }");
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)) { Libraries = [library] });
        await session.OpenAsync(main);

        Assert.Equal([(library, 2, 23)], await LocationsAsync(session, "textDocument/definition", main, 0, 20));
    }

    [Fact]
    public async Task References_include_every_use_across_files_but_not_a_same_named_local_and_count_utf16_code_units()
    {
        var level = Write("level.rcs", "static class Level { const i16 Width = 64; }");
        var main = Write("main.rcs", "void Main()\n{\n    i16 a = Level.Width;\n    i16 Width = Level.Width + 1;\n    Draw(\"🎮\", Level.Width);\n    a = Width;\n}\n");
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)) { Sources = [level, main] });
        await session.OpenAsync(main);

        Assert.Equal(
            [(level, 0, 31), (main, 2, 18), (main, 3, 22), (main, 4, 21)],
            await LocationsAsync(session, "textDocument/references", level, 0, 31));
    }

    [Fact]
    public async Task Semantic_tokens_classify_names_by_the_declaration_the_bind_names_and_leave_out_the_others()
    {
        await using var session = await Session.StartAsync(new FakeHost(new CheckReport([], null)));
        var lines = new[]
        {
            "import RetroSharp.Portable2D;",
            "enum Dir { Left }",
            "static class Level { static u8 Clamp(u8 value) => value; }",
            "struct Hero { u8 x; void Move() { x = Level.Clamp(x); } }",
            "void Main()",
            "{",
            "    Dir d = Dir.Left;",
            "    Video.Init();",
            "}",
        };
        var path = Write("main.rcs", string.Join('\n', lines));
        await session.OpenAsync(path);

        var tokens = await session.RequestAsync("textDocument/semanticTokens/full", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = new Uri(path).AbsoluteUri } });

        Assert.Equal(
            [
                (1, "Dir", "enum", "declaration"), (1, "Left", "enumMember", "declaration static"),
                (2, "Level", "class", "declaration"), (2, "Clamp", "method", "declaration static"),
                (2, "value", "parameter", "declaration"), (2, "value", "parameter", ""),
                (3, "Hero", "struct", "declaration"), (3, "x", "property", "declaration"), (3, "Move", "method", "declaration"),
                (3, "x", "property", ""), (3, "Level", "class", ""), (3, "Clamp", "method", "static"), (3, "x", "property", ""),
                (4, "Main", "function", "declaration"),
                (6, "Dir", "enum", ""), (6, "d", "variable", "declaration"), (6, "Dir", "enum", ""), (6, "Left", "enumMember", "static"),
            ],
            Decode(tokens!, session.Capabilities).Select(token => (token.Line, lines[token.Line].Substring(token.Column, token.Length), token.Type, token.Modifiers)));
    }

    /// <summary>The file, line and column of each location a navigation request answers.</summary>
    private static async Task<IEnumerable<(string Path, int Line, int Column)>> LocationsAsync(Session session, string method, string path, int line, int character) =>
        (await session.RequestAsync(method, path, new JsonObject { ["line"] = line, ["character"] = character }))!.AsArray()
            .Select(location => (
                new Uri(location!["uri"]!.GetValue<string>()).LocalPath,
                location["range"]!["start"]!["line"]!.GetValue<int>(),
                location["range"]!["start"]!["character"]!.GetValue<int>()))
            .ToArray();

    /// <summary>Semantic tokens as absolute positions with the names of their type and modifiers.</summary>
    private static IEnumerable<(int Line, int Column, int Length, string Type, string Modifiers)> Decode(JsonNode tokens, JsonObject capabilities)
    {
        var legend = capabilities["semanticTokensProvider"]!["legend"]!;
        var types = legend["tokenTypes"]!.AsArray().Select(type => type!.GetValue<string>()).ToArray();
        var modifiers = legend["tokenModifiers"]!.AsArray().Select(modifier => modifier!.GetValue<string>()).ToArray();
        var data = tokens["data"]!.AsArray().Select(value => value!.GetValue<int>()).ToArray();
        var (line, column) = (0, 0);
        for (var index = 0; index < data.Length; index += 5)
        {
            column = data[index] == 0 ? column + data[index + 1] : data[index + 1];
            line += data[index];
            var bits = data[index + 4];
            yield return (line, column, data[index + 2], types[data[index + 3]],
                string.Join(' ', modifiers.Where((_, bit) => (bits & (1 << bit)) != 0)));
        }
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(workspace.FullName, name);
        File.WriteAllText(path, text);
        return path;
    }
}
