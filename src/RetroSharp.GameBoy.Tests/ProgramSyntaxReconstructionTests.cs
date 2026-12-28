namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class ProgramSyntaxReconstructionTests
{
    [Fact]
    [Trait("RetroSharp.TestOwnership", "FocusedFrontend")]
    public void Current_frontend_reconstruction_seams_preserve_top_level_declarations_by_construction()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              type Resource = SpriteAsset;
                              Resource Sentinel = Sprite.Asset("marker.png");

                              void Main()
                              {
                                  u8 marker = 1;
                              }
                              """;
        var plugins = new SdkPluginRegistry([Portable2DPlugin.Create()]);
        var targetIntrinsics = GameBoyTarget.Intrinsics.WithSdkPlugins(plugins);
        var merged = SdkLibrarySource.Merge(
            targetIntrinsics,
            SdkProjectSources.Plain([new PhysicalNamespaceSourceFile("main.rcs", source)]),
            GameBoyTestSupport.Portable2DRegistry.WithSdkPlugins(plugins),
            [Portable2DTestLibrary.Import]).Program;

        var program = merged.With(functions: merged.Functions.ToList());
        AssertSentinel(program, "ProgramSyntax.With");

        var values = Portable2DConstants.All.Values(GameBoyTarget.Capabilities);
        var binding = LanguageFrontend.Bind(program, targetConstants: Portable2DConstants.All.Symbols, targetValues: TargetConstants.Definitions(values));
        program = LanguageFrontend.LowerAggregates(binding);
        AssertSentinel(program, nameof(LanguageFrontend.LowerAggregates));

        program = TargetProgramSelector.Select(program, targetIntrinsics);
        AssertSentinel(program, nameof(TargetProgramSelector));

        program = Portable2DConstants.All.Inject(program, values);
        AssertSentinel(program, nameof(TargetConstants));

        program = SdkResourceSelectorLowering.Lower(program, SdkResourceDeclarationRegistry.Default.Register(Portable2DPlugin.Create()), binding);
        AssertSentinel(program, nameof(SdkResourceSelectorLowering));

        program = LanguageFrontend.Default.PrepareAuthoredProgram(program, binding).Program;
        AssertSentinel(program, nameof(ILanguageFrontend.PrepareAuthoredProgram));

        program = LanguageFrontend.Default.FinalizeGeneratedProgram(program, binding).Program;
        AssertSentinel(program, nameof(ILanguageFrontend.FinalizeGeneratedProgram));

        program = LanguageFrontend.ReserveStorage(program);
        AssertSentinel(program, nameof(LanguageFrontend.ReserveStorage));

        Assert.Empty(program.With(topLevelDeclarations: []).TopLevelDeclarations);
    }

    private static void AssertSentinel(ProgramSyntax program, string stage)
    {
        var declaration = Assert.Single(
            program.TopLevelDeclarations,
            declaration => string.Equals(declaration.Name, "Sentinel", StringComparison.Ordinal));
        Assert.True(declaration.Initialization.HasValue, $"{stage} dropped the sentinel initializer.");
    }
}
