extern alias targetGameBoy;
extern alias targetNes;

namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using GbCompiler = ExplicitPortable2DTestHost.GameBoy;
using NesCompiler = ExplicitPortable2DTestHost.Nes;

[LongRunning]
public sealed class CrossTargetFrontendPreparationTests
{
    [Fact]
    public void Nes_and_cross_target_game_boy_hosts_require_their_explicit_portable2d_registry()
    {
        const string source = "void Main() { Video.WaitVBlank(); }";

        Assert.NotEmpty(NesCompiler.CompileSource(source));
        Assert.NotEmpty(GbCompiler.CompileSource(source));
        Assert.NotEmpty(NesRomCompiler.CompileSource(source));
        Assert.NotEmpty(GameBoyRomCompiler.CompileSource(source));

        var nes = DiagnosticAssert.Throws(() =>
            NesCompiler.CompileSource(source, sdkLibraryRegistry: SdkLibraryRegistry.Default),
            DiagnosticCodes.UndeclaredVariable, source, "Video");
        var gameBoy = DiagnosticAssert.Throws(() =>
            GbCompiler.CompileSource(source, sdkLibraryRegistry: SdkLibraryRegistry.Default),
            DiagnosticCodes.UndeclaredVariable, source, "Video");

        Assert.Equal("Use of undeclared name 'Video' in 'Main'; no variable, type or namespace of that name is in scope: a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it. Pass it as a parameter, declare it or import the namespace that declares it.", nes.Message);
        Assert.Equal(nes.Message, gameBoy.Message);
        var nesAdapter = DiagnosticAssert.ThrowsCode(() =>
            NesRomCompiler.CompileSource(source, sdkLibraryRegistry: SdkLibraryRegistry.Default, sdkLibraryImports: []),
            DiagnosticCodes.UndeclaredVariable);
        var gameBoyAdapter = DiagnosticAssert.ThrowsCode(() =>
            GameBoyRomCompiler.CompileSource(source, sdkLibraryRegistry: SdkLibraryRegistry.Default, sdkLibraryImports: []),
            DiagnosticCodes.UndeclaredVariable);
        Assert.Equal(nes.Message, nesAdapter.Message);
        Assert.Equal(gameBoy.Message, gameBoyAdapter.Message);
    }

    [Fact]
    public void Direct_target_compilers_compile_language_only_with_an_empty_registry_from_an_isolated_directory()
    {
        var workspace = Directory.CreateTempSubdirectory("retrosharp-sdk-tests-");
        try
        {
            const string languageOnly = "void Main() { }";
            Assert.NotEmpty(targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSource(
                Portable2DFrontend.Instance,
                languageOnly,
                baseDirectory: workspace.FullName,
                sdkLibraryRegistry: SdkLibraryRegistry.Default));
            Assert.NotEmpty(targetNes::RetroSharp.NES.NesRomCompiler.CompileSource(
                Portable2DFrontend.Instance,
                languageOnly,
                baseDirectory: workspace.FullName,
                sdkLibraryRegistry: SdkLibraryRegistry.Default));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    [Fact]
    public void Direct_target_compilers_accept_an_explicit_external_source_only_manifest_library()
    {
        var workspace = Directory.CreateTempSubdirectory("retrosharp-sdk-tests-");
        try
        {
            var packageDirectory = Path.Combine(workspace.FullName, "external-library");
            Directory.CreateDirectory(packageDirectory);
            File.WriteAllText(
                Path.Combine(packageDirectory, "retrosharp-library.json"),
                """
                {
                  "import": "Acme.External",
                  "sources": [ "api.rcs" ],
                  "targets": [ "gb", "nes" ]
                }
                """);
            File.WriteAllText(
                Path.Combine(packageDirectory, "api.rcs"),
                "static class Acme { static inline void Tick() { } }");
            var registry = SdkLibraryRegistry.FromDirectories([packageDirectory]);
            const string imported = "import Acme.External; void Main() { Acme.Tick(); }";

            Assert.NotEmpty(targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSource(Portable2DFrontend.Instance, imported, sdkLibraryRegistry: registry));
            Assert.NotEmpty(targetNes::RetroSharp.NES.NesRomCompiler.CompileSource(Portable2DFrontend.Instance, imported, sdkLibraryRegistry: registry));
        }
        finally
        {
            workspace.Delete(recursive: true);
        }
    }

    // Two entries of the project's data whose names make one table name: the project's error, naming both files.
    [Fact]
    public void A_table_name_two_project_entries_make_is_the_projects_error()
    {
        var tables = new[] { new ProjectImmutableDataTable("a_b_c", "assets/a.json", [1]), new ProjectImmutableDataTable("a_b_c", "assets/a_b.json", [2]) };

        var error = DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSourceWithReport("void Main() { }", projectImmutableData: tables), DiagnosticCodes.ProjectFieldInvalid);

        Assert.Equal(
            "ROM table 'a_b_c' is declared by both project immutable data 'assets/a.json' and project immutable data 'assets/a_b.json': rename the project's table or its entry.",
            error.Diagnostics[0].Message);
    }

    [Fact]
    public void Project_immutable_function_collisions_identify_the_artifact_on_both_targets()
    {
        const string source = "u8 data_values(u8 index) => index; void Main() { }";
        var tables = new[] { new ProjectImmutableDataTable("data_values", "assets/data.json", [1, 2]) };
        var gb = DiagnosticAssert.ThrowsCode(() => GbCompiler.CompileSourceWithReport(source, projectImmutableData: tables), DiagnosticCodes.ReservedFunctionName);
        var nes = DiagnosticAssert.ThrowsCode(() => NesCompiler.CompileSourceWithReport(source, projectImmutableData: tables), DiagnosticCodes.ReservedFunctionName);
        Assert.Equal(gb.Message, nes.Message);
        Assert.Equal(source.IndexOf("data_values", StringComparison.Ordinal), gb.Diagnostics[0].Location.Start);
        Assert.Contains("ROM table of project immutable data 'assets/data.json'", gb.Message, StringComparison.Ordinal);
    }

    // What the pipeline declares after the bind, a project table's lookup and a target constant, is in scope for the
    // author's calls and default values, beside an intrinsic and a static field.
    [Fact]
    public void A_program_that_names_what_the_pipeline_declares_later_compiles_on_both_targets()
    {
        const string source = """
            import RetroSharp.Portable2D;
            static class Pace { static u8 step = 1; }
            u8 Advance(i16 edge = Viewport.Width, u8 by = Pace.step) => by;
            void Main() {
                Video.Init();
                u8 first = data_values(1);
                portable2d_vblank_wait();
                Pace.step = Advance() + first;
            }
            """;
        var tables = new[] { new ProjectImmutableDataTable("data_values", "assets/data.json", [1, 2]) };

        _ = GbCompiler.CompileSourceWithReport(source, projectImmutableData: tables);
        _ = NesCompiler.CompileSourceWithReport(source, projectImmutableData: tables);
    }

    private const string PortableSource = """
        import RetroSharp.Portable2D;

        pure u8 Next(u8 value) => value + 1;

        void Main() {
            Video.Init();
            Audio.Init();
            Scene.Column(0, 1, 2);
            Scene.Column(1, 2, 3);
            Scene.Map(2, 0, 2);
            Camera.Init(2, 0, 2);
            while (true) {
                Video.WaitVBlank();
                Input.Poll();
                let cameraX = Next((u8)Input.HoldTicks(Button.Right));
                Camera.SetPosition(cameraX, 0);
                Camera.Apply();
                Audio.Update();
            }
        }
        """;

    public static TheoryData<string, string> FrontendDiagnostics => new()
    {
        {
            """
            import RetroSharp.Portable2D;

            static class Viewport
            {
                const i16 Width = 32;
            }

            void Main() {
                Video.Init();
            }
            """,
            "'Viewport' is provided by the target; rename the type."
        },
    };

    // The errors of the language's own rules are diagnostics placed on the source that causes them.
    public static TheoryData<string, string, string, string> PlacedFrontendDiagnostics => new()
    {
        {
            """
            import RetroSharp.Experimental;

            void Main() {
                let speed = 2;
                speed = 3;
            }
            """,
            "Unknown import 'RetroSharp.Experimental'. Check the library name or add its package to the project.",
            DiagnosticCodes.SdkUnknownImport,
            "import RetroSharp.Experimental;"
        },
        {
            """
            enum Viewport { Wide, Tall }
            void Main() {
            }
            """,
            "'Viewport' is provided by the target; rename the type.",
            DiagnosticCodes.ProvidedTypeName,
            "enum Viewport { Wide, Tall }"
        },
        {
            """
            import RetroSharp.Portable2D;
            struct SceneAsset { u8 a; u8 b; }
            struct H { SceneAsset s; u8 n; }
            void Main() {
            }
            """,
            "'SceneAsset' is provided by the SDK; rename the type.",
            DiagnosticCodes.ProvidedTypeName,
            "struct SceneAsset { u8 a; u8 b; }"
        },
        {
            """
            import RetroSharp.Portable2D;
            struct Box<MusicAsset> { u8 n; }
            void Main() {
            }
            """,
            "'MusicAsset' is provided by the SDK; rename the type.",
            DiagnosticCodes.ProvidedTypeName,
            "MusicAsset"
        },
        {
            """
            void Main() {
                Video.WaitVBlank();
            }
            """,
            "Use of undeclared name 'Video' in 'Main'; no variable, type or namespace of that name is in scope: a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it. Pass it as a parameter, declare it or import the namespace that declares it.",
            DiagnosticCodes.UndeclaredVariable,
            "Video"
        },
        {
            """
            struct P { i16 a[2]; }
            void Main() {
                P p;
                u16 w = 300;
                if (p.a[0] + w > 255) { w = 0; }
            }
            """,
            "'p.a[0] + w' in function 'Main' mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "p.a[0] + w"
        },
        {
            """
            struct P { i16 a[2]; }
            void Main() {
                P p;
                u16 w = 300;
                let t = p.a[0] + w;
            }
            """,
            "Cannot infer type of let 't': expression mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "p.a[0] + w"
        },
        {
            """
            struct P { i16 a[2]; }
            struct Q { P p; }
            struct R { Q q; }
            void Main() {
                R r;
                u16 w = 300;
                let t = r.q.p.a[0] + w;
            }
            """,
            "Cannot infer type of let 't': expression mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "r.q.p.a[0] + w"
        },
        {
            // A let that reads the local it hides takes a name of its own (#2995); a message names it as written.
            """
            void Main() {
                i16 t = -5;
                u16 w = 300;
                { let t = t + w; }
            }
            """,
            "Cannot infer type of let 't': expression mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "t + w"
        },
        {
            // A ref local's target is written for its name in the rest of its block, so a nested local that would capture
            // the target, or be taken for the alias, takes a name of its own (#3473); a message names it as written.
            """
            void Main() {
                u8 counter = 1;
                ref u8 c = ref counter;
                { const u8 counter = 3; counter = 4; }
                c = 2;
            }
            """,
            "Cannot write to constant 'counter' in function 'Main': it is a value fixed at compile time, not storage. To change it at run time, declare an ordinary variable instead.",
            DiagnosticCodes.ConstantWrite,
            "counter"
        },
        {
            """
            void Main() {
                u8 counter = 1;
                ref u8 c = ref counter;
                { const u8 c = 3; c = 4; }
                c = 2;
            }
            """,
            "Cannot write to constant 'c' in function 'Main': it is a value fixed at compile time, not storage. To change it at run time, declare an ordinary variable instead.",
            DiagnosticCodes.ConstantWrite,
            "c"
        },
        {
            // The outer alias renames k, then the inner alias renames it again: the message still names it as written.
            """
            void Main() {
                u8 counter = 1;
                ref u8 c = ref counter;
                { u8 counter = 0; }
                { ref u8 d = ref counter; { u8 d = 0; } { const u8 k = 3; k = 4; } d = 1; }
                c = 2;
            }
            """,
            "Cannot write to constant 'k' in function 'Main': it is a value fixed at compile time, not storage. To change it at run time, declare an ordinary variable instead.",
            DiagnosticCodes.ConstantWrite,
            "k"
        },
        {
            """
            i16 gi = -5;
            u16 gu = 1;
            void Main() {
                let t = gi + gu;
            }
            """,
            "Cannot infer type of let 't': expression mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "gi + gu"
        },
        {
            """
            void Main() {
                u16 wideUnsigned = 300u16;
                i16 wideSigned = -2i16;
                if (wideUnsigned + wideSigned < 0) { wideSigned = 0; }
            }
            """,
            "'wideUnsigned + wideSigned' in function 'Main' mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "wideUnsigned + wideSigned"
        },
        {
            // A compound assignment is the operation it does (#2021): that error alone, whether the parser keeps it (+=)
            // or writes it as a = a / b (/=).
            """
            void Main() {
                i16 a = -6;
                u16 b = 2;
                a += b;
            }
            """,
            "'a += b' in function 'Main' mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "a += b"
        },
        {
            """
            void Main() {
                i16 a = -6;
                u16 b = 2;
                a /= b;
            }
            """,
            "'a /= b' in function 'Main' mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "a /= b"
        },
        {
            // A compound whose operation fails for another reason still stores its value into the target's type.
            """
            void Main() {
                u8 x = 1;
                x += 70000;
            }
            """,
            "Constant 70000 does not fit u8 'x' (allowed 0..255). Use a value in that range, or store it in a wider type.",
            DiagnosticCodes.ConstantOutOfRange,
            "70000"
        },
        {
            // A switch arm reads its designation as a local of the case type.
            """
            struct Playing { i16 a; } struct Paused { u8 m; } union State(Playing, Paused);
            u8 Take(i16 v) => 1;
            void Main() {
                State s;
                u16 w = 300;
                u8 r = s switch { Playing playing => Take(playing.a + w), Paused paused => 0 };
            }
            """,
            "'playing.a + w' in function 'Main' mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues,
            "playing.a + w"
        },
        {
            """
            void Main() {
                u8 value = 5u16;
            }
            """,
            "Integer literal 5u16 has suffix 'u16' but is stored in u8 'value'. Write 5 or 5u8.",
            DiagnosticCodes.ConstantOutOfRange,
            "5u16"
        },
        {
            """
            void Main() {
                u8 value = (u8)256;
            }
            """,
            "Constant 256 does not fit a cast to u8 (allowed -128..255). Use a value in that range.",
            DiagnosticCodes.ConstantOutOfRange,
            "256"
        },
    };

    // A source that imports the SDK library is merged with it before the rules run; these entry points take the source as a
    // string and keep no position map, so the diagnostic has its code but no place in the author's text (the build command does).
    public static TheoryData<string, string, string> MergedLibraryDiagnostics => new()
    {
        {
            """
            import RetroSharp.Portable2D;

            void Main() {
                u16 wideUnsigned = 300u16;
                i16 wideSigned = -2i16;
                let mixed = wideUnsigned + wideSigned;
            }
            """,
            "Cannot infer type of let 'mixed': expression mixes i16 and u16 word values; cast one operand to the type of the other, such as (i16)value.",
            DiagnosticCodes.MixedWordValues
        },
        {
            """
            import RetroSharp.Portable2D;

            pure void draw() {
                Video.WaitVBlank();
            }

            void Main() {
                draw();
            }
            """,
            "pure function 'draw' writes outside its own locals here; a pure function writes only its locals and its by-value parameters, so write to a local and return it, or remove 'pure'.",
            DiagnosticCodes.FunctionContractViolation
        },
    };

    [Fact]
    public void Compile_and_collect_paths_apply_equivalent_frontend_preparation_on_both_targets()
    {
        var gbOperations = GbCompiler.CollectSdkOperations(PortableSource);
        var nesOperations = NesCompiler.CollectSdkOperations(PortableSource);
        var gbAudio = GbCompiler.CollectSdkAudioOperations(PortableSource);
        var nesAudio = NesCompiler.CollectSdkAudioOperations(PortableSource);

        Assert.Equal(
            gbOperations.Select(operation => operation.GetType()),
            nesOperations.Select(operation => operation.GetType()));
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
        var gbPrepared = PrepareGameBoy(PortableSource, plugins, []);
        var nesPrepared = PrepareNes(PortableSource, plugins, []);
        Assert.True(gbPrepared.CameraProgram.HasApply);
        Assert.True(nesPrepared.CameraProgram.HasApply);
        Assert.Contains(gbPrepared.CameraProgram.EachOnce(), operation => operation is SdkCameraApplyCall);
        Assert.Equal(
            gbPrepared.CameraProgram.EachOnce().Select(operation => operation.GetType()),
            nesPrepared.CameraProgram.EachOnce().Select(operation => operation.GetType()));
        Assert.Equal(gbAudio, nesAudio);
        Assert.Contains(SdkAudioCall.Init, gbAudio);
        Assert.Contains(SdkAudioCall.Update, gbAudio);

        _ = GbCompiler.CompileSource(PortableSource);
        _ = NesCompiler.CompileSource(PortableSource);
    }

    [Fact]
    public void Inline_statement_value_helper_is_erased_by_shared_preparation_for_both_targets()
    {
        const string source = """
            struct State { u8 value; }
            inline bool Try(ref State state)
            {
                state.value = 7;
                return true;
            }
            void Main()
            {
                State states[2];
                u8 index = 1;
                bool result = Try(ref states[index]);
            }
            """;

        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
        var gameBoy = PrepareGameBoy(source, plugins, []);
        var nes = PrepareNes(source, plugins, []);

        AssertInlineStatementValueErased(gameBoy.LoweredProgram);
        AssertInlineStatementValueErased(nes.LoweredProgram);
        _ = GbCompiler.CompileSource(source);
        _ = NesCompiler.CompileSource(source);
    }

    [Fact]
    public void Inline_statement_value_helper_composition_is_erased_for_both_targets()
    {
        const string source = """
            struct State { u8 value; }
            inline bool Inner(ref State state)
            {
                u8 innerFresh = 1;
                state.value += innerFresh;
                return true;
            }
            inline bool Outer(ref State state)
            {
                bool innerResult = Inner(ref state);
                if (innerResult) { state.value += 2; }
                return innerResult;
            }
            void Main()
            {
                State states[2];
                u8 index = 0;
                bool result = Outer(ref states[index]);
            }
            """;

        var gameBoy = PrepareGameBoy(source, SdkPluginRegistry.Empty, []);
        var nes = PrepareNes(source, SdkPluginRegistry.Empty, []);

        Assert.DoesNotContain(
            gameBoy.LoweredProgram.Functions.SelectMany(function => function.Block.Statements).OfType<ExpressionStatementSyntax>(),
            statement => statement.Expression is FunctionCall { Name: "Inner" or "Outer" });
        Assert.DoesNotContain(
            nes.LoweredProgram.Functions.SelectMany(function => function.Block.Statements).OfType<ExpressionStatementSyntax>(),
            statement => statement.Expression is FunctionCall { Name: "Inner" or "Outer" });
        _ = GbCompiler.CompileSource(source);
        _ = NesCompiler.CompileSource(source);
    }

    [Theory]
    [MemberData(nameof(FrontendDiagnostics))]
    public void All_entry_paths_preserve_frontend_diagnostic_precedence(string source, string expectedMessage)
    {
        foreach (var (entryPath, invoke) in EntryPaths())
        {
            var exception = Assert.ThrowsAny<InvalidOperationException>(() => invoke(source));
            Assert.True(
                string.Equals(expectedMessage, exception.Message, StringComparison.Ordinal),
                $"{entryPath} produced '{exception.Message}' instead of '{expectedMessage}'.");
        }
    }

    [Theory]
    [MemberData(nameof(MergedLibraryDiagnostics))]
    public void All_entry_paths_give_a_diagnostic_code_to_a_frontend_error_in_a_merged_library_source(string source, string expectedMessage, string code)
    {
        foreach (var (entryPath, invoke) in EntryPaths())
        {
            var exception = Assert.Throws<CompilerDiagnosticException>(() => invoke(source));
            Assert.Equal(code, exception.Diagnostics[0].Code);
            Assert.True(
                string.Equals(expectedMessage, exception.Message, StringComparison.Ordinal),
                $"{entryPath} produced '{exception.Message}' instead of '{expectedMessage}'.");
        }
    }

    [Theory]
    [MemberData(nameof(PlacedFrontendDiagnostics))]
    public void All_entry_paths_place_a_frontend_diagnostic_on_the_source_that_causes_it(string source, string expectedMessage, string code, string located)
    {
        foreach (var (entryPath, invoke) in EntryPaths())
        {
            var exception = DiagnosticAssert.Throws(() => invoke(source), code, source, located);
            Assert.True(
                string.Equals(expectedMessage, exception.Message, StringComparison.Ordinal),
                $"{entryPath} produced '{exception.Message}' instead of '{expectedMessage}'.");
        }
    }

    // The storage of a local is laid out when a target compiles it, under the name a ref local's lowering gave it apart
    // from the alias (#3473); a message about it names it as written.
    [Fact]
    public void A_local_renamed_apart_from_a_ref_local_is_named_as_written_where_its_storage_is_laid_out()
    {
        const string source = """
            void Main() {
                u8 counter = 1;
                ref u8 c = ref counter;
                { u8 counter[9000]; counter[5] = 1; c = counter[5]; }
                c = 2;
            }
            """;

        foreach (var compile in new Action<string>[] { CompileGameBoyDirect, CompileNesDirect })
        {
            var exception = DiagnosticAssert.Throws(() => compile(source), DiagnosticCodes.SdkArgumentOutOfRange, source, "u8 counter[9000];");
            Assert.Equal("counter array length must be between 1 and 255.", exception.Message);
        }
    }

    [Fact]
    public void All_entry_paths_accept_explicit_runtime_narrowing_and_in_range_literal_casts()
    {
        const string source = """
            void Main() {
                u16 word = 300u16;
                u8 narrowedRuntime = (u8)word;
                u8 castLiteral = (u8)5u16;
                i8 bytePattern = (i8)200;
            }
            """;

        foreach (var (_, invoke) in EntryPaths())
        {
            invoke(source);
        }
    }

    [Fact]
    public void Target_viewport_constants_fold_to_the_screen_size_of_each_target()
    {
        const string source = """
            import RetroSharp.Portable2D;

            static class Follow
            {
                const i16 Left = Viewport.Width / 4;
                const i16 Top = Viewport.Height / 4;
            }

            void Main() {
                Video.Init();
                Scene.Column(0, 1, 2);
                Scene.Column(1, 2, 3);
                Scene.Map(2, 0, 2);
                Camera.Init(2, 0, 2);
                while (true) {
                    Video.WaitVBlank();
                    let inside = Camera.AabbTiles(Follow.Left, Follow.Top, 8, 8, 1);
                }
            }
            """;

        AssertCameraAabbOrigin(RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyLowering.OperationsOf(GbCompiler.PrepareVideoProgram(source, null, null, null, null, null, null, null).MachineExtensions).CollisionProgram.InCallOrder(), 40, 36);
        AssertCameraAabbOrigin(NesCompiler.OperationsOf(NesCompiler.PrepareVideoProgram(source, null, null, null, null, null, null, null).VideoProgram).CollisionProgram.InCallOrder(), 64, 60);

        _ = GbCompiler.CompileSource(source);
        _ = NesCompiler.CompileSource(source);
    }

    [Fact]
    public void Plugin_asset_imports_add_the_same_logical_source_and_tables_before_both_target_preparations()
    {
        const string source = "void Main() { u8 count = imported_count(); u8 value = a_lookup(0); }";
        var contexts = new List<SdkPluginAssetImportContext>();
        var registry = AssetPlugin(context =>
        {
            contexts.Add(context);
            return new SdkPluginAssetImportResult(
                "inline pure u8 imported_count() => 2;",
                [
                    new SdkPluginAssetImportTable("z_lookup", [30, 40]),
                    new SdkPluginAssetImportTable("a_lookup", [10, 20]),
                ]);
        });
        var requests = new[]
        {
            AssetRequest(),
        };

        var gameBoy = PrepareGameBoy(source, registry, requests);
        var nes = PrepareNes(source, registry, requests);

        Assert.Equal(2, contexts.Count);
        Assert.All(contexts, context =>
        {
            Assert.Equal(AssetResourceId, context.ResourceId);
            Assert.Equal("levels", context.AssetId);
            Assert.Equal("assets/levels.sok", context.DeclaredPath);
            Assert.Equal("/project/assets/levels.sok", context.ResolvedPath);
            Assert.Equal([1, 2, 3], context.Bytes);
        });
        Assert.Contains(gameBoy.LoweredProgram.Functions, function => function.Name == "imported_count");
        Assert.Contains(gameBoy.LoweredProgram.Functions, function => function.Name == "a_lookup");
        Assert.Equal(["a_lookup", "z_lookup"], gameBoy.GeneratedRomTables.Keys);
        Assert.Equal(gameBoy.GeneratedRomTables.Keys, nes.GeneratedRomTables.Keys);
        foreach (var functionName in gameBoy.GeneratedRomTables.Keys)
        {
            Assert.Equal(
                gameBoy.GeneratedRomTables[functionName].Data,
                nes.GeneratedRomTables[functionName].Data);
        }
    }

    // Each source the program is made of is read in its own document, so its error is placed in it: the generated
    // asset code beside a physical library (Portable2D), and a plugin's source package joined to a plain library (#2712).
    [Fact]
    public void A_syntax_error_in_generated_asset_code_is_placed_in_the_generated_document()
    {
        const string generated = "u8 imported = ;\n";
        var registry = AssetPlugin(_ => new SdkPluginAssetImportResult(generated, []));

        var error = Assert.Throws<CompilerDiagnosticException>(() =>
            PrepareGameBoy("import RetroSharp.Portable2D;\nvoid Main() { }\n", registry, [AssetRequest()]));

        var location = error.Diagnostics[0].Location;
        Assert.Equal(("<generated assets>", generated.IndexOf(';', StringComparison.Ordinal)), (location.Document!.Path, location.Start));
    }

    [Fact]
    public void A_syntax_error_in_a_plugin_package_joined_to_a_plain_library_is_placed_in_the_package()
    {
        const string package = "u8 Broken( { }\n";
        var libraries = new SdkLibraryRegistry([new SdkLibrary("Test.Lib", _ => "u8 LibValue() { return 1; }\n")]);
        var plugins = SdkPluginRegistry.Empty.Register(new SdkPluginDescriptor(
            "Test.Lib", "1.0.0", SdkPluginDescriptor.StaticCompilerAbi,
            new SdkPluginSourcePackageDescriptor("Test.Lib", package), [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified));

        var error = Assert.Throws<CompilerDiagnosticException>(() => TargetFrontendPreparation.Prepare(new FrontendRequest(
            "import Test.Lib;\nvoid Main() { }\n",
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities)
        {
            PluginRegistry = plugins,
            BaseLibraryRegistry = libraries,
        }));

        var location = error.Diagnostics[0].Location;
        Assert.Equal(("<sdk plugin Test.Lib>", package.IndexOf('{', StringComparison.Ordinal)), (location.Document!.Path, location.Start));
    }

    [Fact]
    public void An_error_in_a_plain_library_file_is_placed_in_that_file()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-plain-library-");
        try
        {
            const string library = "u8 LibValue() { return missing; }\n";
            var file = Path.Combine(directory.FullName, "lib.rcs");
            File.WriteAllText(file, library);
            File.WriteAllText(Path.Combine(directory.FullName, "retrosharp-library.json"), """{ "importPath": "Test.Plain", "sources": ["lib.rcs"] }""");

            var error = Assert.Throws<CompilerDiagnosticException>(() => TargetFrontendPreparation.Prepare(new FrontendRequest(
                "import Test.Plain;\nvoid Main() { u8 v = LibValue(); }\n",
                RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
                RetroSharp.GameBoy.GameBoyTarget.Capabilities)
            {
                BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories([directory.FullName]),
            }));

            var location = error.Diagnostics[0].Location;
            Assert.Equal(file, location.Document!.Path);
            Assert.Equal("missing", library.Substring(location.Start, location.Length));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // An importer's error about the asset is the author's, in the asset's file, as the importer words it (#3518).
    [Fact]
    public void Plugin_asset_import_author_error_is_reported_in_the_asset_file_on_both_targets()
    {
        var registry = AssetPlugin(_ => throw new SdkPluginAuthorException("Level 3: invalid player count."));

        var gameBoy = Assert.Single(Assert.Throws<CompilerDiagnosticException>(() =>
            PrepareGameBoy("void Main() { }", registry, [AssetRequest()])).Diagnostics);
        var nes = Assert.Single(Assert.Throws<CompilerDiagnosticException>(() =>
            PrepareNes("void Main() { }", registry, [AssetRequest()])).Diagnostics);

        var expected = (DiagnosticCodes.ResourceContentInvalid, "/project/assets/levels.sok", true, "Level 3: invalid player count.");
        Assert.Equal(expected, (gameBoy.Code, gameBoy.Location.Document!.Path, gameBoy.Location.IsWholeFile, gameBoy.Message));
        Assert.Equal(expected, (nes.Code, nes.Location.Document!.Path, nes.Location.IsWholeFile, nes.Message));
    }

    // A failure the importer does not type as the author's is not turned into one: it propagates as thrown (#3518).
    [Fact]
    public void Plugin_asset_import_failure_of_another_type_propagates_as_thrown()
    {
        var thrown = new InvalidOperationException("index out of range");

        var caught = Record.Exception(() => PrepareGameBoy("void Main() { }", AssetPlugin(_ => throw thrown), [AssetRequest()]));

        Assert.Same(thrown, caught);
    }

    public static TheoryData<Func<SdkPluginAssetImportContext, SdkPluginAssetImportResult>, string> AssetContractBreaks => new()
    {
        { _ => throw new SdkPluginContractException("the importer's own invariant."), "the importer's own invariant." },
        { _ => null!, "The importer returned no result." },
        { _ => new SdkPluginAssetImportResult(string.Empty, [new SdkPluginAssetImportTable("bad-name", [1])]), "ROM table name 'bad-name' must be an identifier that is not a keyword." },
        { _ => new SdkPluginAssetImportResult(string.Empty, [new SdkPluginAssetImportTable("valid_name", new byte[257])]), "ROM table 'valid_name' must hold 1..256 bytes, got 257." },
    };

    // A contract the importer breaks, its own or the host's rules of its result, is an internal error naming the
    // importer and the asset it imported (#3518).
    [Theory]
    [MemberData(nameof(AssetContractBreaks))]
    public void Plugin_asset_import_contract_break_is_an_internal_error_naming_the_importer(
        Func<SdkPluginAssetImportContext, SdkPluginAssetImportResult> import, string message)
    {
        var error = Assert.Throws<InternalCompilerError>(() => PrepareGameBoy("void Main() { }", AssetPlugin(import), [AssetRequest()]));

        Assert.StartsWith(
            $"SDK plugin 'Test.Assets' asset importer '{AssetResourceId}' importing SDK plugin asset 'levels' declared at 'assets/levels.sok'",
            error.Message,
            StringComparison.Ordinal);
        Assert.EndsWith($"broke the plugin API's contract: {message}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Plugin_asset_table_function_collision_names_the_asset_and_path()
    {
        var registry = AssetPlugin(_ => new SdkPluginAssetImportResult(
            string.Empty,
            [new SdkPluginAssetImportTable("lookup", [1])]));

        var exception = DiagnosticAssert.ThrowsCode(() => PrepareGameBoy(
            "u8 lookup(u8 index) => index; void Main() { }",
            registry,
            [AssetRequest()]), DiagnosticCodes.ReservedFunctionName);

        Assert.Contains("Function 'lookup' has the name of the ROM table of SDK plugin asset 'levels'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("asset 'levels'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("declared at 'assets/levels.sok'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("resolved to '/project/assets/levels.sok'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Plugin_asset_table_ignores_function_collisions_gated_to_the_other_target()
    {
        const string source = "[target(\"nes\")] u8 lookup(u8 index) => index; void Main() { }";
        var registry = AssetPlugin(_ => new SdkPluginAssetImportResult(
            string.Empty,
            [new SdkPluginAssetImportTable("lookup", [1])]));

        _ = PrepareGameBoy(source, registry, [AssetRequest()]);
        var exception = DiagnosticAssert.ThrowsCode(() =>
            PrepareNes(source, registry, [AssetRequest()]), DiagnosticCodes.ReservedFunctionName);

        Assert.Contains("Function 'lookup' has the name of the ROM table of SDK plugin asset 'levels'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Static_interface_conformance_is_checked_after_target_selection()
    {
        const string source = """
                              interface IValue { pure u8 Read(); }
                              struct Item : IValue
                              {
                                  pure [target("gb")] u8 Read() => 1;
                                  pure [target("nes")] u8 Read() => 2;
                              }
                              void Main() { }
                              """;

        var gameBoy = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities));
        var nes = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities));

        Assert.Equal("1", ReturnConstant(gameBoy.LoweredProgram, "Read"));
        Assert.Equal("2", ReturnConstant(nes.LoweredProgram, "Read"));
    }

    [Fact]
    public void A_type_that_writes_a_member_for_one_target_takes_the_interface_body_on_the_others()
    {
        const string source = """
                              interface IValue { pure u8 Read() => 3; }
                              struct Item : IValue { pure [target("gb")] u8 Read() => 1; }
                              void Main() { }
                              """;

        var gameBoy = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities));
        var nes = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities));

        Assert.Equal("1", ReturnConstant(gameBoy.LoweredProgram, "Read"));
        Assert.Equal("3", ReturnConstant(nes.LoweredProgram, "Read"));
    }

    // A body names what its interface's scope names: a field of the type that takes it is not in that scope.
    [Fact]
    public void A_body_reads_the_global_its_interface_names_not_a_field_of_that_name()
    {
        const string source = """
                              const limit = 9;
                              interface ILimited { pure u8 Limit() => limit; }
                              struct Item : ILimited { u8 limit; }
                              void Main() { Item item; item.limit = 4; u8 value = item.Limit(); }
                              """;

        var gameBoy = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities));

        Assert.Equal("9", ReturnConstant(gameBoy.LoweredProgram, "Limit"));
    }

    [Fact]
    public void Each_target_keeps_its_own_variant_of_a_static_method()
    {
        const string source = """
                              static class Colors
                              {
                                  static pure [target("gb")] u8 Read() => 1;
                                  static pure [target("nes")] u8 Read() => 2;
                              }
                              void Main() { u8 value = Colors.Read(); }
                              """;

        var gameBoy = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities));
        var nes = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities));

        Assert.Equal("1", ReturnConstant(gameBoy.LoweredProgram, "Colors::Read"));
        Assert.Equal("2", ReturnConstant(nes.LoweredProgram, "Colors::Read"));
    }

    // A method whose two variants are both for the Game Boy is named alone, not with a method for the NES of another
    // class whose class and name hold the same letters and underscores (#2671).
    [Theory]
    [InlineData("static class A_B { static [target(\"nes\")] u8 C() { return 1; } }\nstatic class A { static [target(\"gb\")] u8 B_C() { return 2; }\nstatic [target(\"gb\")] u8 B_C() { return 3; } }", "A.B_C", "static [target(\"gb\")] u8 B_C() { return 3; }")]
    [InlineData("static class A_B { static [target(\"gb\")] u8 C() { return 1; }\nstatic [target(\"gb\")] u8 C() { return 2; } }\nstatic class A { static [target(\"nes\")] u8 B_C() { return 3; } }", "A_B.C", "static [target(\"gb\")] u8 C() { return 2; }")]
    public void A_static_method_declared_twice_for_the_target_is_the_only_one_the_error_names(string classes, string repeated, string located)
    {
        var source = classes + "\nvoid Main() { }";

        var error = DiagnosticAssert.Throws(() => TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities)), DiagnosticCodes.ReceiverMethodDeclaration, source, located);

        Assert.StartsWith($"Function '{repeated}' is declared more than once", error.Diagnostics.Single().Message, StringComparison.Ordinal);
    }

    // A call that one target's variant and a function every target keeps both take is ambiguous on that target's build
    // alone, which the bind judges for the target it builds (#3093): a generic helper beside a receiver function, which
    // specialization would otherwise call unreported (#2765).
    [Fact]
    public void A_tie_with_a_targets_variant_is_an_error_of_that_targets_build_alone()
    {
        const string source = """
                              interface IKind { }
                              struct Mark : IKind { u8 v; }
                              [target("gb")] void Bump<T>(T self, u8 v) where T : IKind { }
                              void Bump(this Mark m, u8 v) { }
                              void Main() { Mark m; Bump(m, 1); }
                              """;

        _ = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities));
        DiagnosticAssert.Throws(() =>
            TargetFrontendPreparation.Prepare(new FrontendRequest(
                source,
                RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
                RetroSharp.GameBoy.GameBoyTarget.Capabilities)), DiagnosticCodes.InterfaceReceiverCall, source, "Bump(m, 1)");
    }

    [Fact]
    public void Static_interface_conformance_rejects_a_member_missing_from_the_selected_target()
    {
        const string source = """
                              interface IValue { pure u8 Read(); }
                              struct Item : IValue { pure [target("gb")] u8 Read() => 1; }
                              void Main() { }
                              """;

        _ = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities));
        var exception = DiagnosticAssert.Throws(() =>
            TargetFrontendPreparation.Prepare(new FrontendRequest(
                source,
                RetroSharp.NES.NesTarget.Intrinsics,
                RetroSharp.NES.NesTarget.Capabilities)), DiagnosticCodes.StaticInterfaceViolation, source, "struct Item : IValue { pure [target(\"gb\")] u8 Read() => 1; }");

        Assert.Contains("does not implement required member", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_import_hook_names_the_plugin_and_the_manifest_entry()
    {
        var file = new SourceFile("game.retrosharp.json", "\"Test.Assets.Tables\"");
        var request = AssetRequest() with { ImporterLocation = new SourceSpan(file, 0, file.Text.Length) };

        var error = DiagnosticAssert.ThrowsAt(() => PrepareGameBoy("void Main() { }", AssetPlugin(null!), [request]),
            DiagnosticCodes.ProjectFieldInvalid, file.Text);

        Assert.Contains("Test.Assets", error.Message);
    }

    [Fact]
    public void Duplicate_plugin_asset_identity_is_rejected_before_the_importer_executes()
    {
        var importCount = 0;
        var registry = AssetPlugin(_ =>
        {
            importCount++;
            return new SdkPluginAssetImportResult(string.Empty, []);
        });

        var exception = DiagnosticAssert.ThrowsProgram(() => PrepareGameBoy(
            "void Main() { }",
            registry,
            [AssetRequest(), AssetRequest("other/levels.sok")]), DiagnosticCodes.ProjectDeclaredTwice);

        Assert.Contains("is declared more than once", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, importCount);
    }

    // The preparation describes the program's camera once from its scenes' sizes, however the program declares the
    // scene (#3620): over a scene narrower than the screen the NES's camera starts left of 0, and above 0 over one shorter
    // than the playfield whose band starts at its top row (#3637), so a call that sets its X and Y to 0 moves it (#3609).
    // A program whose world repeats vertically starts it at row 0.
    [Theory]
    [InlineData("SceneAsset Stage1 = Scene.Load(\"stage1.tmj\");", "", ScrollAxes.Horizontal | ScrollAxes.Vertical)]
    [InlineData("", "Scene.Load(\"stage1.tmj\");", ScrollAxes.Horizontal | ScrollAxes.Vertical)]
    [InlineData("", "Scene.Column(0, 1, 2); Scene.Map(2, 20, 2);", ScrollAxes.Horizontal)]
    [InlineData("", "Scene.Column(0, 1, 2); Scene.Map(2, 0, 2);", ScrollAxes.Horizontal | ScrollAxes.Vertical)]
    [InlineData("", "Scene.Column(0, 1, 2); Scene.Map(2, 0, 2); Scene.RepeatVertically();", ScrollAxes.Horizontal)]
    public void The_camera_starts_left_of_a_narrow_scene_however_the_program_declares_it(string declaration, string setup, ScrollAxes starts)
    {
        var source = $$"""
                       import RetroSharp.Portable2D;
                       {{declaration}}
                       void Main()
                       {
                           Video.Init();
                           {{setup}}
                           while (true) { Video.WaitVBlank(); Camera.SetPosition(0, 0); Camera.Apply(); }
                       }
                       """;

        var camera = TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities)
        {
            // Its stage1.tmj is one cell wide.
            BaseDirectory = TestRepository.Path("validation/fixtures/world-activation-cross-target-v1/assets"),
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        }).StaticSetupPlan.Camera;

        Assert.Equal((starts, starts), (camera.StartsOffOrigin, camera.MovingAxes));
    }

    // The preparation's camera says whether each scene repeats horizontally: only where the program declares
    // Scene.RepeatHorizontally (#3900, #4016), whatever its width.
    [Theory]
    [InlineData("Scene.Column(0, 1, 2); Scene.Map(40, 0, 2);", false)]
    [InlineData("Scene.Column(0, 1, 2); Scene.Map(40, 0, 2); Scene.RepeatHorizontally();", true)]
    [InlineData("Scene.RepeatHorizontally(); Scene.Column(0, 1, 2); Scene.Map(32, 0, 2);", true)]
    [InlineData("Scene.Strip(\"strip.png\", 1, 2); Scene.RepeatHorizontally();", true)]
    public void Scenes_repeat_horizontally_only_where_the_program_declares_it(string setup, bool repeats)
    {
        var camera = RepeatCamera(setup);
        Assert.Equal(repeats, camera.RepeatsHorizontally());
        Assert.Equal(repeats, camera.RepeatsAnySceneHorizontally);
        Assert.Equal(!repeats, camera.ShowsAnySceneOnceHorizontally);
        Assert.False(camera.MixesHorizontalRepeat);
    }

    // Scene.RepeatHorizontally(scene) marks only the named SceneAsset, so a narrow non-repeating scene coexists with a
    // wide repeating one, and the camera tracks each scene independently (#4016).
    [Fact]
    public void Named_scenes_declare_horizontal_repeat_individually()
    {
        var directory = TestRepository.Path("samples/top-down-rooms");
        const string source = """
                              import RetroSharp.Portable2D;
                              enum TileKind { None, Chest, Bush, Heart, Gem }
                              SceneAsset Wide = Scene.Load("assets/maps/field.tmj");
                              SceneAsset Narrow = Scene.Load("assets/maps/hall.tmj");
                              void Setup(SceneAsset s) { Scene.RepeatHorizontally(s); }
                              void Main()
                              {
                                  Video.Init();
                                  Setup(Wide);
                                  while (true) { Video.WaitVBlank(); Camera.SetPosition(0, 0); Camera.Apply(); }
                              }
                              """;
        var prepared = PrepareRepeat(source, directory);
        var camera = prepared.StaticSetupPlan.Camera;
        var wide = Assert.Single(prepared.TypedResources.OfType<WorldAssetDeclaration>(), scene => scene.Handle.Name == "Wide");
        var narrow = Assert.Single(prepared.TypedResources.OfType<WorldAssetDeclaration>(), scene => scene.Handle.Name == "Narrow");

        Assert.True(camera.RepeatsHorizontally(wide.Handle.Symbol));
        Assert.False(camera.RepeatsHorizontally(narrow.Handle.Symbol));
        Assert.True(camera.RepeatsAnySceneHorizontally);
        Assert.True(camera.ShowsAnySceneOnceHorizontally);
        Assert.True(camera.MixesHorizontalRepeat);
    }

    // SdkCameraStreamingFeatures compares its per-scene horizontal repeat set by value regardless of scene order (#4016).
    [Fact]
    public void Camera_streaming_features_compare_horizontal_repeat_by_value()
    {
        var target = RetroSharp.NES.NesTarget.Capabilities;
        SdkSceneShape[] shapesA = [new(new(80, 24), RepeatsHorizontally: true, Symbol: "wide"), new(new(20, 24), RepeatsHorizontally: false, Symbol: "narrow")];
        SdkSceneShape[] shapesB = [new(new(20, 24), RepeatsHorizontally: false, Symbol: "narrow"), new(new(80, 24), RepeatsHorizontally: true, Symbol: "wide")];
        SdkSceneShape[] shapesNone = [new(new(80, 24), RepeatsHorizontally: false, Symbol: "wide"), new(new(20, 24), RepeatsHorizontally: false, Symbol: "narrow")];
        var first = SdkCameraStreamingFeatures.From([], shapesA, target);
        var second = SdkCameraStreamingFeatures.From([], shapesB, target);
        var noneRepeating = SdkCameraStreamingFeatures.From([], shapesNone, target);

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, noneRepeating);
    }

    // Scene.RepeatHorizontally(scene) refuses any non-constant argument whose scene is not known at build time (such as
    // a reassigned or uninitialized local), pointing at the argument in both manual and Camera.Follow programs (#4016).
    [Theory]
    [InlineData(false, "SceneAsset s = Wide; s = Narrow; Scene.RepeatHorizontally(s);")]
    [InlineData(true, "SceneAsset s = Wide; s = Narrow; Scene.RepeatHorizontally(s);")]
    [InlineData(false, "SceneAsset s; Scene.RepeatHorizontally(s);")]
    [InlineData(true, "SceneAsset s; Scene.RepeatHorizontally(s);")]
    public void A_horizontal_repeat_argument_unknown_at_build_time_is_refused_at_the_argument(bool follows, string setup)
    {
        var directory = TestRepository.Path("samples/top-down-rooms");
        var body = follows
            ? """
              FollowGame game;
              Game.Run(ref game);
              """
            : """
              Video.Init();
              while (true) { Video.WaitVBlank(); Camera.SetPosition(0, 0); Camera.Apply(); }
              """;
        var source = $$"""
                       import RetroSharp.Portable2D;
                       enum TileKind { None, Chest, Bush, Heart, Gem }
                       SceneAsset Wide = Scene.Load("assets/maps/field.tmj");
                       SceneAsset Narrow = Scene.Load("assets/maps/hall.tmj");
                       struct Target : ICameraTarget
                       {
                           i16 x;
                           i16 y;
                           pure i16 X() => x;
                           pure i16 Y() => y;
                       }
                       struct FollowGame : IGame
                       {
                           Target target;
                           void Start() { Camera.Follow(target); }
                           void Update() { }
                           void Draw() { }
                       }
                       void Main()
                       {
                           {{setup}}
                           {{body}}
                       }
                       """;
        var error = Assert.Throws<CompilerDiagnosticException>(() => PrepareRepeat(source, directory));
        var diagnostic = error.Diagnostics[0];
        Assert.Equal(
            (RetroSharp.Core.DiagnosticCodes.PluginSourceError,
                "Portable2D scene: Scene.RepeatHorizontally needs the scene known at build time; pass a declared SceneAsset (such as Scene.RepeatHorizontally(Wide))."),
            (diagnostic.Code, diagnostic.Message));
        Assert.Equal(source.IndexOf("Scene.RepeatHorizontally(s)", StringComparison.Ordinal) + "Scene.RepeatHorizontally(".Length, diagnostic.Location.Start);
    }

    // The scene a statement loads has no name the author could pass: an argument unknown at build time is told to leave
    // the argument out, which marks that scene (#4946).
    [Fact]
    public void A_horizontal_repeat_argument_unknown_at_build_time_beside_a_loaded_scene_is_told_to_leave_it_out()
    {
        const string source = """
                              import RetroSharp.Portable2D;
                              void Main()
                              {
                                  Video.Init();
                                  Scene.Load("assets/maps/field.tmj");
                                  u8 s = 0;
                                  Scene.RepeatHorizontally(s);
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => PrepareRepeat(source, TestRepository.Path("samples/top-down-rooms")));

        Assert.Equal(
            (RetroSharp.Core.DiagnosticCodes.PluginSourceError,
                "Portable2D scene: Scene.RepeatHorizontally needs the scene known at build time; leave the argument out to mark the scene the program loads (Scene.RepeatHorizontally())."),
            (error.Diagnostics[0].Code, error.Diagnostics[0].Message));
    }

    // Scene.RepeatHorizontally is refused at its call where it would do nothing or omit the scene in a program with
    // declared SceneAssets: declared twice, over a scene narrower than the target's screen, or without a scene when
    // SceneAssets are declared (#3900, #4016).
    [Theory]
    [InlineData("Scene.Column(0, 1, 2); Scene.Map(40, 0, 2); Scene.RepeatHorizontally(); Scene.RepeatHorizontally();", "Scene.RepeatHorizontally() is already declared.")]
    [InlineData(
        "Scene.Column(0, 1, 2); Scene.Map(31, 0, 2); Scene.RepeatHorizontally();",
        "Scene.RepeatHorizontally() repeats scenes at least as wide as the screen, 32 tiles here; the scene is 31 tiles wide and shows once. Make the scene 32 tiles wide or more, or remove the declaration.")]
    public void A_horizontal_repeat_that_would_do_nothing_is_refused_at_its_call(string setup, string message)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => RepeatCamera(setup));

        var diagnostic = error.Diagnostics[0];
        Assert.Equal((RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, message), (diagnostic.Code, diagnostic.Message));
        Assert.Equal(RepeatSource(setup).LastIndexOf("Scene.RepeatHorizontally()", StringComparison.Ordinal), diagnostic.Location.Start);
    }

    [Theory]
    [InlineData(
        "Scene.RepeatHorizontally();",
        "Scene.RepeatHorizontally()",
        "Scene.RepeatHorizontally() without a scene applies only to an unnamed scene (Scene.Map, Scene.Strip or statement-form Scene.Load); name the scene to repeat, such as Scene.RepeatHorizontally(Wide).")]
    [InlineData(
        "Scene.RepeatHorizontally(Wide); Scene.RepeatHorizontally(Wide);",
        "Scene.RepeatHorizontally(Wide)",
        "Scene.RepeatHorizontally(Wide) is already declared.")]
    [InlineData(
        "Scene.RepeatHorizontally(Narrow);",
        "Scene.RepeatHorizontally(Narrow)",
        "Scene.RepeatHorizontally(Narrow) repeats scenes at least as wide as the screen, 32 tiles here; scene 'Narrow' is 20 tiles wide and shows once. Make the scene 32 tiles wide or more, or remove the declaration.")]
    public void A_per_scene_horizontal_repeat_error_points_at_its_call(string setup, string needle, string message)
    {
        var directory = TestRepository.Path("samples/top-down-rooms");
        var source = $$"""
                       import RetroSharp.Portable2D;
                       enum TileKind { None, Chest, Bush, Heart, Gem }
                       SceneAsset Wide = Scene.Load("assets/maps/field.tmj");
                       SceneAsset Narrow = Scene.Load("assets/maps/hall.tmj");
                       void Main()
                       {
                           Video.Init();
                           {{setup}}
                           while (true) { Video.WaitVBlank(); Camera.SetPosition(0, 0); Camera.Apply(); }
                       }
                       """;
        var error = Assert.Throws<CompilerDiagnosticException>(() => PrepareRepeat(source, directory));

        var diagnostic = error.Diagnostics[0];
        Assert.Equal((RetroSharp.Core.DiagnosticCodes.SdkOperationTarget, message), (diagnostic.Code, diagnostic.Message));
        Assert.Equal(source.LastIndexOf(needle, StringComparison.Ordinal), diagnostic.Location.Start);
    }

    private static string RepeatSource(string setup) => $$"""
                                                         import RetroSharp.Portable2D;
                                                         void Main()
                                                         {
                                                             Video.Init();
                                                             {{setup}}
                                                             while (true) { Video.WaitVBlank(); Camera.SetPosition(0, 0); Camera.Apply(); }
                                                         }
                                                         """;

    private static PreparedTargetProgram PrepareRepeat(string source, string baseDirectory) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static SdkCameraStreamingFeatures RepeatCamera(string setup) =>
        PrepareRepeat(RepeatSource(setup), TestRepository.Path("validation/fixtures/world-activation-cross-target-v1/assets")).StaticSetupPlan.Camera;

    private static void AssertCameraAabbOrigin(IEnumerable<SdkCollisionOperation> operations, int expectedX, int expectedY)
    {
        var query = Assert.Single(operations.OfType<SdkCameraAabbCall>());
        Assert.Equal(expectedX, Assert.IsType<SdkWordExpression.Constant>(query.ScreenX).Value);
        Assert.Equal(expectedY, Assert.IsType<SdkWordExpression.Constant>(query.WorldY).Value);
    }

    private static string ReturnConstant(ProgramSyntax program, string functionName)
    {
        var function = Assert.Single(program.Functions, function => function.Name == functionName);
        var statement = Assert.IsType<ReturnSyntax>(Assert.Single(function.Block.Statements));
        return Convert.ToString(Assert.IsType<ConstantSyntax>(statement.Expression.Value).Value)!;
    }

    private const string AssetResourceId = "Test.Assets.Tables";

    private static SdkPluginRegistry AssetPlugin(
        Func<SdkPluginAssetImportContext, SdkPluginAssetImportResult> import)
    {
        var descriptor = new SdkPluginDescriptor(
            Id: "Test.Assets",
            Version: "1.0.0",
            RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
            SourcePackage: new SdkPluginSourcePackageDescriptor("Test.Assets", string.Empty),
            ResourceDeclarations: [],
            Operations: [],
            Capabilities: [],
            Validators: [],
            TargetLoweringHooks: [],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified,
            AssetImporters: [new SdkPluginAssetImporterDescriptor(AssetResourceId, import)]);
        return SdkPluginRegistry.Empty.Register(descriptor);
    }

    private static SdkPluginAssetImportRequest AssetRequest(string declaredPath = "assets/levels.sok") =>
        new(
            AssetResourceId,
            "levels",
            declaredPath,
            "/project/assets/levels.sok",
            [1, 2, 3]);

    private static PreparedTargetProgram PrepareGameBoy(
        string source,
        SdkPluginRegistry pluginRegistry,
        IReadOnlyList<SdkPluginAssetImportRequest> assetImports,
        TargetIntrinsicCatalog? targetIntrinsics = null) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            targetIntrinsics ?? RetroSharp.GameBoy.GameBoyTarget.Intrinsics,
            RetroSharp.GameBoy.GameBoyTarget.Capabilities)
        {
            PluginRegistry = pluginRegistry,
            AssetImports = assetImports,
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
        });

    private static PreparedTargetProgram PrepareNes(
        string source,
        SdkPluginRegistry pluginRegistry,
        IReadOnlyList<SdkPluginAssetImportRequest> assetImports) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            RetroSharp.NES.NesTarget.Intrinsics,
            RetroSharp.NES.NesTarget.Capabilities)
        {
            PluginRegistry = pluginRegistry,
            AssetImports = assetImports,
            BaseLibraryRegistry = NesTestAssets.Portable2DRegistry,
        });

    private static IReadOnlyList<(string Name, Action<string> Invoke)> EntryPaths()
    {
        return
        [
            ("Game Boy compile", CompileGameBoyDirect),
            ("Game Boy SDK collect", CollectGameBoySdkDirect),
            ("NES compile", CompileNesDirect),
        ];
    }

    private static void CompileGameBoyDirect(string source)
    {
        var plugins = PluginsFor(source);
        _ = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.CompileSource(Portable2DFrontend.Instance, source, sdkLibraryRegistry: RegistryFor(source), sdkLibraryImports: ImportsFor(source), sdkPluginRegistry: plugins, machineExtensions: RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyLowering.ForPlugins(plugins));
    }

    private static void CollectGameBoySdkDirect(string source)
    {
        var plugins = PluginsFor(source);
        _ = targetGameBoy::RetroSharp.GameBoy.GameBoyRomCompiler.PrepareVideoProgram(Portable2DFrontend.Instance, source, null, sdkLibraryRegistry: RegistryFor(source), sdkLibraryImports: ImportsFor(source), sdkPluginRegistry: plugins, machineExtensions: RetroSharp.Sdk.Portable2D.GameBoy.Portable2DGameBoyLowering.ForPlugins(plugins));
    }

    private static void CompileNesDirect(string source)
    {
        var plugins = PluginsFor(source);
        _ = targetNes::RetroSharp.NES.NesRomCompiler.CompileSource(Portable2DFrontend.Instance, source, sdkLibraryRegistry: RegistryFor(source), sdkLibraryImports: ImportsFor(source), sdkPluginRegistry: plugins, machineExtensions: RetroSharp.Sdk.Portable2D.NES.Portable2DNesLowering.ForPlugins(plugins));
    }

    private static SdkLibraryRegistry? RegistryFor(string source) =>
        source.Contains("import RetroSharp.Portable2D", StringComparison.Ordinal) ? NesTestAssets.Portable2DRegistry : null;

    private static IReadOnlyList<string>? ImportsFor(string source) =>
        RegistryFor(source) is null ? null : [Portable2DTestLibrary.Import];

    private static SdkPluginRegistry? PluginsFor(string source) =>
        RegistryFor(source) is null ? null : new SdkPluginRegistry([Portable2DPlugin.Create()]);

    private static void AssertInlineStatementValueErased(ProgramSyntax program)
    {
        var main = Assert.Single(program.Functions, function => function.Name == "Main");
        Assert.DoesNotContain(
            main.Block.Statements.OfType<DeclarationSyntax>(),
            declaration => declaration.Initialization.HasValue
                           && declaration.Initialization.Value is FunctionCall { Name: "Try" });
        Assert.DoesNotContain(
            main.Block.Statements.OfType<ExpressionStatementSyntax>(),
            statement => statement.Expression is FunctionCall { Name: "Try" });
        Assert.Contains(
            main.Block.Statements.OfType<DeclarationSyntax>(),
            declaration => declaration.Name == "$indexed_ref_0_0");
    }
}
