using System.Reflection;
using System.Runtime.CompilerServices;
using RetroSharp.MasterSystem;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Tests;
using RetroSharp.NES;
using RetroSharp.NES.Tests;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

namespace RetroSharp.Architecture.Tests;

public sealed class TargetFrontendPreparationArchitectureTests
{
    private static readonly string[] OrderedPreparationStageTypes =
    [
        "RetroSharp.Sdk.SdkPluginAssetImportPreparation",
        "RetroSharp.Sdk.SdkLibrarySource",
        "RetroSharp.Sdk.TargetProgramSelector",
        "RetroSharp.Sdk.TargetConstants",
        "RetroSharp.Language.Frontend.ILanguageFrontend",
        "RetroSharp.Sdk.SdkResourceBinder",
        "RetroSharp.Language.Frontend.ILanguageFrontend",
        "RetroSharp.Sdk.SdkProgramIndex",
        "RetroSharp.Sdk.Portable2D.SdkWorldActivationOperationCollector",
    ];

    private static readonly string[] MonolithicCompilerForbiddenStageTypes =
    [
        "RetroSharp.Sdk.SdkPluginAssetImportPreparation",
        "RetroSharp.Sdk.TargetProgramSelector",
    ];

    [Fact]
    public void Shared_frontend_symbol_owns_the_complete_ordered_preparation_sequence()
    {
        var assembly = typeof(Portable2DAnalysis).Assembly;
        var preparation = ArchitectureSymbolAssertions.RequiredType(assembly, "RetroSharp.Sdk.Portable2D.TargetFrontendPreparation");
        var preparedProgram = ArchitectureSymbolAssertions.RequiredType(assembly, "RetroSharp.Sdk.Portable2D.PreparedTargetProgram");
        // One run of the preparation, which Prepare runs again when the program reads Hud.UsesSprites and the run decides
        // the other value (#3375).
        var prepare = preparation.GetMethod(
            "PrepareOnce",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        Assert.NotNull(prepare);
        var calls = ArchitectureSymbolAssertions.CalledMethods(prepare).ToList();

        Assert.False(preparation.IsPublic);
        Assert.True(typeof(IFrontendProgram).IsAssignableFrom(preparedProgram));
        Assert.False(preparedProgram.IsPublic);

        ArchitectureSymbolAssertions.AssertExclusiveFrontendPreparation(
            preparation,
            OrderedPreparationStageTypes
                .Select(typeName => calls
                    .Select(call => call.DeclaringType)
                    .First(type => type?.FullName == typeName)!)
                .ToArray(),
            typeof(GameBoyRomCompiler),
            typeof(NesRomCompiler),
            typeof(MasterSystemRomCompiler));

        var previousStageIndex = -1;
        foreach (var stageTypeName in OrderedPreparationStageTypes)
        {
            var stageIndex = calls.FindIndex(
                previousStageIndex + 1,
                call => call.DeclaringType?.FullName == stageTypeName);
            Assert.True(stageIndex >= 0, $"Shared frontend preparation must call stage type '{stageTypeName}'.");
            Assert.True(stageIndex > previousStageIndex, $"Shared frontend stage type '{stageTypeName}' is out of order.");
            previousStageIndex = stageIndex;
        }

        AssertTargetRoutesThroughPreparation(typeof(GameBoyRomCompiler));
        AssertTargetRoutesThroughPreparation(typeof(NesRomCompiler));
        AssertTargetRoutesThroughPreparation(typeof(MasterSystemRomCompiler));
    }

    [Fact]
    public void No_target_has_access_to_library_internals()
    {
        var friends = typeof(Portable2DAnalysis).Assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(friend => new AssemblyName(friend.AssemblyName).Name);

        Assert.DoesNotContain(friends, name =>
            name is "RetroSharp.GameBoy" or "RetroSharp.NES" or "RetroSharp.MasterSystem" or "RetroSharp.Z80Family");
    }

    [Fact]
    public void Monolithic_compiler_regressions_do_not_reconstruct_extracted_frontend_stages()
    {
        var preparation = ArchitectureSymbolAssertions.RequiredType(
            typeof(Portable2DAnalysis).Assembly,
            "RetroSharp.Sdk.Portable2D.TargetFrontendPreparation");
        var preparationCalls = ArchitectureSymbolAssertions.CalledMethods(preparation);
        var forbiddenStageTypes = MonolithicCompilerForbiddenStageTypes
            .Select(typeName => preparationCalls
                .Select(call => call.DeclaringType)
                .First(type => type?.FullName == typeName)!)
            .Append(typeof(RetroSharpParser))
            .ToHashSet();

        foreach (var compilerSuite in new[] { typeof(GameBoyRomCompilerTests), typeof(NesRomCompilerTests) })
        {
            ArchitectureSymbolAssertions.AssertCallsToTypesHaveDeclaredTestOwnership(
                compilerSuite,
                forbiddenStageTypes,
                "FocusedFrontend");
        }
    }

    // The frontend reads the author's text and each library file once; the preparation reads the trees already read, and
    // parses nothing itself (#2714).
    [Fact]
    public void The_preparation_parses_no_source_of_its_own()
    {
        var assembly = typeof(Portable2DAnalysis).Assembly;
        Assert.DoesNotContain(
            ArchitectureSymbolAssertions.CalledMethods(ArchitectureSymbolAssertions.RequiredType(assembly, "RetroSharp.Sdk.Portable2D.TargetFrontendPreparation")),
            call => call.DeclaringType == typeof(RetroSharpParser));
    }

    [Fact]
    public void Generic_frontend_has_no_portable2d_default_or_content_copy()
    {
        var root = TestRepository.Root();
        var frontendProject = System.Xml.Linq.XDocument.Load(
            Path.Combine(root, "src", "RetroSharp.Sdk.Frontend", "RetroSharp.Sdk.Frontend.csproj"));
        var cliProject = System.Xml.Linq.XDocument.Load(
            Path.Combine(root, "src", "RetroSharp.Cli", "RetroSharp.Cli.csproj"));
        var frontendContent = frontendProject.Descendants("Content")
            .Select(element => (string?)element.Attribute("Include"))
            .Where(include => include is not null)
            .ToArray();
        var cliContent = cliProject.Descendants("Content")
            .Select(element => (string?)element.Attribute("Include"))
            .Where(include => include is not null)
            .ToArray();

        Assert.DoesNotContain(frontendContent, include => include!.Contains("RetroSharp.Portable2D", StringComparison.Ordinal));
        Assert.Contains(cliContent, include => include!.Contains("RetroSharp.Portable2D", StringComparison.Ordinal));
    }

    private static void AssertTargetRoutesThroughPreparation(Type targetCompiler)
    {
        Assert.Contains(
            ArchitectureSymbolAssertions.CalledMethods(targetCompiler),
            call => call.DeclaringType == typeof(ITargetFrontend) && call.Name == nameof(ITargetFrontend.Prepare));
    }

}
