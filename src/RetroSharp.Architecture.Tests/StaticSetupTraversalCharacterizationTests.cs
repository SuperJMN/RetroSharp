namespace RetroSharp.Architecture.Tests;

using RetroSharp.GameBoy;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.NES;
using Xunit;

public sealed class StaticSetupTraversalCharacterizationTests
{
    [Fact]
    public void Production_preparation_exposes_one_index_and_two_ordered_setup_phases()
    {
        const string source = """
            import RetroSharp.Portable2D;

            BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);

            void Paint(i16 first, i16 second = 9)
            {
                Tilemap.Set(0, 0, first);
                Tilemap.Set(1, 0, second);
                if (true) { Tilemap.Set(3, 0, 99); }
            }

            void Main()
            {
                Video.Init();
                Paint(second: 7, first: 5);
                Tilemap.Set(2, 0, 8);
            }
            """;

        var gameBoy = Prepare(source, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities);
        var nes = Prepare(source, NesTarget.Intrinsics, NesTarget.Capabilities);

        Assert.Contains("Main", gameBoy.ProgramIndex.Functions.Keys);
        Assert.Contains("Paint", gameBoy.ProgramIndex.Functions.Keys);
        Assert.NotNull(gameBoy.ProgramIndex.Main);
        Assert.Single(gameBoy.StaticSetupPlan.TypedResources);
        Assert.IsType<SdkPluginPaletteResourceDeclaration>(gameBoy.StaticSetupPlan.TypedResources[0]);

        Assert.Equal(
            new[] { (0, 0, 5), (1, 0, 7), (3, 0, 99), (2, 0, 8) },
            gameBoy.StaticSetupPlan.LegacySteps
                .OfType<SdkStaticSetupStep.SetTile>()
                .Select(step => (step.X, step.Y, step.Tile)));
        Assert.Equal(
            gameBoy.StaticSetupPlan.LegacySteps.OfType<SdkStaticSetupStep.SetTile>().Select(step => (step.X, step.Y, step.Tile)),
            nes.StaticSetupPlan.LegacySteps.OfType<SdkStaticSetupStep.SetTile>().Select(step => (step.X, step.Y, step.Tile)));
    }

    [Fact]
    public void Direct_statement_calls_expand_helpers_in_order_and_ignore_nested_control_flow()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Paint(i16 first, i16 second = 9)
            {
                Tilemap.Set(0, 0, first);
                Tilemap.Set(1, 0, second);
                if (true) { Tilemap.Set(4, 0, 99); }
            }

            void Main()
            {
                Tilemap.Set(0, 0, 1);
                Paint(second: 7, first: 5);
                while (false) { Tilemap.Set(3, 0, 99); }
                Tilemap.Set(2, 0, 8);
            }
            """;

        var gameBoy = GameBoyRomCompiler.PrepareVideoProgram(Portable2DFrontend.Instance, source, null, Portable2DRegistry, null, Portable2DPluginRegistry, machineExtensions: Portable2DGameBoyLowering.CreateExtensions());
        var nes = NesRomCompiler.PrepareVideoProgram(Portable2DFrontend.Instance, source, null, Portable2DRegistry, null, Portable2DPluginRegistry, machineExtensions: Portable2DNesLowering.CreateExtensions()).VideoProgram;

        Assert.Equal(new byte[] { 5, 7, 8, 0 }, gameBoy.BackgroundImage.TileMap[..4]);
        Assert.Equal(new byte[] { 5, 7, 8, 0 }, nes.BackgroundImage.NameTables[..4]);
    }

    [Fact]
    public void Static_setup_expands_non_extern_helpers_into_steps_and_physical_effects()
    {
        const string source =
            """
            import RetroSharp.Portable2D;

            inline void Paint()
            {
                Tilemap.Set(0, 0, 6);
            }

            void Main() { Paint(); }
            """;

        var gameBoyPlan = Prepare(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities).StaticSetupPlan;
        var nesPlan = Prepare(
            source,
            NesTarget.Intrinsics,
            NesTarget.Capabilities).StaticSetupPlan;
        var gameBoyStep = Assert.IsType<SdkStaticSetupStep.SetTile>(Assert.Single(gameBoyPlan.LegacySteps));
        var nesStep = Assert.IsType<SdkStaticSetupStep.SetTile>(Assert.Single(nesPlan.LegacySteps));
        Assert.Equal((0, 0, 6), (gameBoyStep.X, gameBoyStep.Y, gameBoyStep.Tile));
        Assert.Equal((0, 0, 6), (nesStep.X, nesStep.Y, nesStep.Tile));

        var gameBoy = GameBoyRomCompiler.PrepareVideoProgram(
            Portable2DFrontend.Instance,
            source,
            baseDirectory: null,
            sdkLibraryRegistry: Portable2DRegistry,
            sdkLibraryImports: null,
            sdkPluginRegistry: Portable2DPluginRegistry,
            machineExtensions: Portable2DGameBoyLowering.CreateExtensions());
        var nes = NesRomCompiler.PrepareVideoProgram(
            Portable2DFrontend.Instance,
            source,
            baseDirectory: null,
            sdkLibraryRegistry: Portable2DRegistry,
            sdkLibraryImports: null,
            sdkPluginRegistry: Portable2DPluginRegistry,
            machineExtensions: Portable2DNesLowering.CreateExtensions()).VideoProgram;
        Assert.Equal(6, gameBoy.BackgroundImage.TileMap[0]);
        Assert.Equal(6, nes.BackgroundImage.NameTables[0]);
    }

    [Theory]
    [InlineData("Game Boy")]
    [InlineData("NES")]
    public void Resource_alias_range_diagnostics_preserve_the_invoked_function_name(string target)
    {
        const string source =
            """
            inline [resource("tilemap_set")] void Paint(i16 x, i16 y, i16 tile) { }
            void Main() { Paint(-1, 0, 6); }
            """;

        var plan = target == "Game Boy"
            ? Prepare(source, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities).StaticSetupPlan
            : Prepare(source, NesTarget.Intrinsics, NesTarget.Capabilities).StaticSetupPlan;
        var step = Assert.IsType<SdkStaticSetupStep.SetTile>(Assert.Single(plan.LegacySteps));

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
        {
            if (target == "Game Boy")
            {
                _ = GameBoyRomCompiler.PrepareVideoProgram(
                    Portable2DFrontend.Instance,
                    source,
                    baseDirectory: null,
                    sdkLibraryRegistry: Portable2DRegistry,
                    sdkLibraryImports: null,
                    sdkPluginRegistry: Portable2DPluginRegistry,
                    machineExtensions: Portable2DGameBoyLowering.CreateExtensions());
            }
            else
            {
                _ = NesRomCompiler.PrepareVideoProgram(
                    Portable2DFrontend.Instance,
                    source,
                    baseDirectory: null,
                    sdkLibraryRegistry: Portable2DRegistry,
                    sdkLibraryImports: null,
                    sdkPluginRegistry: Portable2DPluginRegistry,
                    machineExtensions: Portable2DNesLowering.CreateExtensions());
            }
        });

        Assert.Equal($"'Paint' argument 1 must be between 0 and 31 on {target}.", exception.Message);
    }

    [Fact]
    public void A_program_tilemap_fill_of_another_arity_is_refused_at_its_call()
    {
        const string source =
            """
            [resource("tilemap_fill")] void Cover(i16 x, i16 y, i16 width, i16 height) { }
            void Main() { Cover(0, 0, 2, 2); }
            """;

        var exception = Assert.Throws<CompilerDiagnosticException>(
            () => GameBoyRomCompiler.PrepareVideoProgram(Portable2DFrontend.Instance, source, null, Portable2DRegistry, null, Portable2DPluginRegistry, machineExtensions: Portable2DGameBoyLowering.CreateExtensions()));

        Assert.Equal(("'Cover' expects 5 arguments, got 4.", DiagnosticCodes.SdkArgumentForm), (exception.Message, exception.Diagnostics[0].Code));
    }

    [Fact]
    public void A_setup_call_out_of_setup_position_is_located_at_the_call()
    {
        const string source = "inline [resource(\"world_column\")] void Tint(i16 index, i16 tile) { }\nvoid Main() { u8 s = 0; if (s == 0) { Tint(0, 1); } }";

        AssertLocated(source, Portable2DDiagnosticCodes.SdkCallOutsideSetup, "Tint(0, 1)");
    }

    // An instance method named Main is not the entry point, as in C#.
    [Theory]
    [InlineData("void Helper() { }")]
    [InlineData("struct Tool { u8 v; void Main() { v = 1; } }")]
    public void Shared_preflight_records_missing_main_without_throwing_and_targets_require_it_later(string source)
    {
        var prepared = Prepare(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities);

        Assert.Null(prepared.ProgramIndex.Main);
        Assert.Empty(prepared.StaticSetupPlan.LegacySteps);

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            GameBoyRomCompiler.MaterializeVideoProgram(prepared, null, RetroSharp.Language.Frontend.SharedBodyRoom.All));
        Assert.Equal(DiagnosticCodes.MissingMain, exception.Diagnostics[0].Code);
        Assert.Equal("The program has no entry; declare 'void Main()', where it starts.", exception.Message);
    }

    [Fact]
    public void Shared_preflight_refuses_a_repeated_function_as_a_broken_invariant()
    {
        Assert.Throws<InternalCompilerError>(() => SdkProgramIndex.Create(Parse("void Main() { } void Main() { }")));
    }

    [Fact]
    public void Nes_reserved_attribute_precheck_still_precedes_missing_main_preflight()
    {
        var prepared = TargetFrontendPreparation.Prepare(
            new FrontendRequest("[__rs_nes_authored] void Helper() { }", NesTarget.Intrinsics, NesTarget.Capabilities));
        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            NesVideoProgram.FromPreparedProgram(prepared, prepared.GeneratedRomTables));

        var error = Assert.Single(exception.Diagnostics);
        Assert.Equal(DiagnosticCodes.ReservedName, error.Code);
        Assert.Equal("[__rs_nes_authored]", error.Location.Document!.Text.Substring(error.Location.Start, error.Location.Length));
    }

    [Theory]
    [InlineData("Game Boy", "'Tilemap.Fill' arguments 1 and 3 must be between 1 and 32 on Game Boy.")]
    [InlineData("NES", "'Tilemap.Fill' arguments 1 and 3 must be between 1 and 32 on NES.")]
    public void Earlier_physical_step_precedes_a_later_deferred_diagnostic(string target, string expected)
    {
        const string source = "import RetroSharp.Portable2D;\nvoid Main() { u8 s = 0; Tilemap.Fill(31, 0, 2, 1, 0); Tilemap.Fill(s, 0, 1, 1, 0); }";

        var exception = Assert.Throws<CompilerDiagnosticException>(() => PrepareVideoProgram(target, source));

        Assert.Equal(expected, exception.Message);
        var diagnostic = exception.Diagnostics[0];
        Assert.Equal(DiagnosticCodes.SdkArgumentOutOfRange, diagnostic.Code);
        Assert.Equal("Tilemap.Fill(31, 0, 2, 1, 0)", source.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
    }

    private static PreparedTargetProgram Prepare(
        string source,
        RetroSharp.Sdk.CompilerModel.TargetIntrinsicCatalog intrinsics,
        RetroSharp.Sdk.CompilerModel.Target2DCapabilities capabilities) =>
        TargetFrontendPreparation.Prepare(
            new FrontendRequest(source, intrinsics, capabilities)
            {
                BaseLibraryRegistry = Portable2DRegistry,
                PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
            });

    private static ProgramSyntax Parse(string source)
    {
        var result = new RetroSharpParser().Parse(source);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : string.Empty);
        return result.Value;
    }

    private static void AssertLocated(string source, string code, string located)
    {
        var diagnostic = Assert.Throws<CompilerDiagnosticException>(() => PrepareVideoProgram("Game Boy", source)).Diagnostics[0];
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(located, source.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
    }

    private static void PrepareVideoProgram(string target, string source)
    {
        if (target == "Game Boy")
        {
            _ = GameBoyRomCompiler.PrepareVideoProgram(
                Portable2DFrontend.Instance,
                source,
                baseDirectory: null,
                sdkLibraryRegistry: Portable2DRegistry,
                sdkLibraryImports: null,
                sdkPluginRegistry: Portable2DPluginRegistry,
                machineExtensions: Portable2DGameBoyLowering.CreateExtensions());
        }
        else
        {
            _ = NesRomCompiler.PrepareVideoProgram(
                Portable2DFrontend.Instance,
                source,
                baseDirectory: null,
                sdkLibraryRegistry: Portable2DRegistry,
                sdkLibraryImports: null,
                sdkPluginRegistry: Portable2DPluginRegistry,
                machineExtensions: Portable2DNesLowering.CreateExtensions());
        }
    }

    private static SdkPluginSpriteAssetResourceDeclaration Sprite(string name, string path)
    {
        var contract = Assert.Single(
            Portable2DPlugin.Create().ResourceDeclarations,
            resource => resource.ResourceId == Portable2DPlugin.SpriteAssetResourceId);
        return new SdkPluginSpriteAssetResourceDeclaration(
            new SdkResourceHandle(name, contract.ResourceId, contract.DeclarationType, Portable2DPlugin.PluginId),
            new RetroSharp.Sdk.Portable2D.SdkPluginSpriteAssetDescriptor(name, name, path, null, null, 2),
            default);
    }

    private static SdkLibraryRegistry Portable2DRegistry { get; } =
        SdkLibraryRegistry.FromDirectories(
        [
            Path.Combine(
                TestRepository.Root(),
                "sdk",
                "RetroSharp.Portable2D"),
        ]);

    private static SdkPluginRegistry Portable2DPluginRegistry { get; } =
        new([Portable2DPlugin.Create()]);
}
