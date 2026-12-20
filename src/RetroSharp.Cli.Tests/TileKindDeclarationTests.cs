namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The game's tile kinds and the kinds it collects reach the scene import from the bound program (#2717): the enum
/// whose author's name is TileKind, and the kind each Scene.Collect operation reads, whatever constant expression
/// gives it.
/// </summary>
public sealed class TileKindDeclarationTests
{
    [Fact]
    public void The_plan_takes_the_kinds_from_the_enum_and_the_collected_kinds_from_the_constants_the_calls_fold_to()
    {
        var plan = Prepare(Program("enum TileKind { None, Coin, Gem, Dust }", "Scene.Collect(8, 16, 8, 8, (TileKind.Gem)) + Scene.Collect(8, 16, 8, 8, TileKind.Coin)")).StaticSetupPlan;

        Assert.Equal(["None", "Coin", "Gem", "Dust"], plan.WorldTileKinds);
        Assert.Equal(["Coin", "Gem"], plan.WorldCollectibleKinds);
    }

    [Theory]
    [InlineData("enum TileKind { Coin, None }", "Coin", "enum TileKind starts with 'None'")]
    [InlineData("enum TileKind { None, Coin = 3 }", "Coin = 3", "enum TileKind lists its kinds by name only")]
    [InlineData("enum TileKind { None, K1, K2, K3, K4, K5, K6, K7, K8, K9, K10, K11, K12, K13, K14, K15, K16, K17, K18, K19, K20, K21, K22, K23, K24, K25, K26, K27, K28, K29, K30, K31, K32 }", "K32",
        "enum TileKind declares 32 kinds besides None; a scene tile keeps its kind in 5 bits of its flags byte, so a game has at most 31.")]
    public void A_kinds_enum_of_the_wrong_shape_is_reported_at_its_declaration(string kinds, string located, string message)
    {
        var source = Program(kinds, "0");

        var error = Located(source, Portable2DDiagnosticCodes.SdkDeclarationForm, located);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Collecting_the_kind_of_no_kind_is_reported_at_the_argument()
    {
        var source = Program("enum TileKind { None, Coin }", "Scene.Collect(8, 16, 8, 8, TileKind.None)");

        var error = Located(source, DiagnosticCodes.SdkArgumentOutOfRange, "TileKind.None");
        Assert.Contains("Scene.Collect collects tiles of kind None", error.Message, StringComparison.Ordinal);
    }

    // Two files of a project with namespaceMode "physical" each declare TileKind, under namespaces of their own.
    [Fact]
    public void Two_kinds_enums_are_reported_at_the_second()
    {
        var root = Path.Combine(Path.GetTempPath(), "rs-tile-kinds", "src");
        var second = new PhysicalNamespaceSourceFile(Path.Combine(root, "b", "kinds.rcs"), "enum TileKind { None, Gem }\n");
        var project = SdkProjectSources.InNamespaces(
            [
                new PhysicalNamespaceSourceFile(Path.Combine(root, "main.rcs"), Program("", "0")),
                new PhysicalNamespaceSourceFile(Path.Combine(root, "a", "kinds.rcs"), "enum TileKind { None, Coin }\n"),
                second,
            ],
            "Game",
            root);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(project));

        Assert.Equal(Portable2DDiagnosticCodes.SdkDeclarationForm, error.Diagnostics[0].Code);
        Assert.Equal(second.Path, error.Diagnostics[0].Location.Document!.Path);
        Assert.Contains("the game declares more than one enum TileKind", error.Message, StringComparison.Ordinal);
    }

    // A program of one scene of Scene.Map, which a Scene.Collect needs.
    private static string Program(string kinds, string taken) => $$"""
        import RetroSharp.Portable2D;

        {{kinds}}

        void Main()
        {
            Scene.Column(0, 0, 4);
            Scene.Map(1, 11, 2);
            i16 taken = {{taken}};
            while (true) { }
        }
        """;

    // The error, placed in the program's text as the plugin stages left it, which a program compiled from a string is.
    private static CompilerDiagnosticException Located(string source, string code, string located)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));
        return DiagnosticAssert.Located(error, code, error.Diagnostics[0].Location.Document!.Text, located);
    }

    private static PreparedTargetProgram Prepare(SdkProjectSources source) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(source, NesTarget.Intrinsics, NesTarget.Capabilities)
        {
            BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories([Path.Combine(TestRepository.Root(), "sdk/RetroSharp.Portable2D")]),
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });
}
