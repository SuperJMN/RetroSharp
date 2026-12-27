namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using System.Runtime.CompilerServices;
using RetroSharp.GameBoy;
using RetroSharp.MasterSystem;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Sdk.Portable2D.MegaDrive;

public sealed class StaticSetupArchitectureTests
{
    [Fact]
    public void Static_setup_walk_and_its_targets_consume_parser_free_steps_without_frontend_callbacks()
    {
        AssertParserFreeMaterializer(typeof(SdkStaticSetupWalk));
        AssertParserFreeMaterializer(typeof(Portable2DGameBoyBackgroundSetup));
        AssertParserFreeMaterializer(typeof(NesStaticSetupTarget));
        AssertParserFreeMaterializer(typeof(MegaDriveStaticSetup));
        AssertParserFreeMaterializer(typeof(MasterSystemStaticSetupTarget));
    }

    // Each Portable2D implementation consumes the same setup walk.
    [Fact]
    public void Targets_take_static_setup_only_through_the_shared_walk()
    {
        var walkers = new[]
        {
            typeof(Portable2DGameBoyBackgroundSetup).Assembly,
            typeof(NesStaticSetupTarget).Assembly,
            typeof(MegaDriveStaticSetup).Assembly,
            typeof(Portable2DMasterSystemBackgroundSetup).Assembly,
        };

        foreach (var walker in walkers)
        {
            var types = walker.GetTypes();
            Assert.Contains(types, type => typeof(ISdkStaticSetupTarget).IsAssignableFrom(type));
            Assert.DoesNotContain(types, type => typeof(ISdkStaticSetupStepVisitor).IsAssignableFrom(type));
            Assert.Empty(StepTypeTests(types));
        }

        foreach (var target in new[] { typeof(GameBoyVideoProgram).Assembly, typeof(NesVideoProgram).Assembly, typeof(MasterSystemProfile).Assembly, typeof(MegaDrive.Vdp).Assembly })
        {
            var types = target.GetTypes();
            Assert.DoesNotContain(types, type => typeof(ISdkStaticSetupTarget).IsAssignableFrom(type));
            Assert.DoesNotContain(types, type => typeof(ISdkStaticSetupStepVisitor).IsAssignableFrom(type));
            Assert.Empty(StepTypeTests(types));
        }

        var walk = typeof(SdkStaticSetupWalk);
        Assert.Empty(StepTypeTests([walk, .. walk.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)]));
    }

    [Fact]
    public void Step_visitor_guard_rejects_a_type_switch_over_the_steps()
    {
        var fixture = typeof(StepTypeSwitchFixture);

        Assert.Equal(
            new[]
            {
                $"{fixture.Name} tests {nameof(SdkStaticSetupStep.FillTiles)}",
                $"{fixture.Name} tests {nameof(SdkStaticSetupStep.SetTile)}",
                $"{fixture.Name} tests {nameof(SdkStaticSetupStep.WorldColumn)}",
                $"{fixture.Name} tests {nameof(SdkStaticSetupStep.WorldMap)}",
            },
            StepTypeTests([fixture, .. fixture.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)]));
    }

    [Fact]
    public void Static_setup_step_union_contains_no_parser_nodes()
    {
        var parserAssembly = typeof(ProgramSyntax).Assembly;
        var stepTypes = typeof(SdkStaticSetupStep).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic);

        Assert.NotEmpty(stepTypes);
        foreach (var stepType in stepTypes)
        {
            Assert.DoesNotContain(
                stepType.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance),
                property => ReferencesAssembly(property.PropertyType, parserAssembly));
            Assert.DoesNotContain(
                stepType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance),
                field => ReferencesAssembly(field.FieldType, parserAssembly));
        }
    }

    [Fact]
    public void Compiler_model_does_not_reference_parser()
    {
        Assert.DoesNotContain(
            typeof(RetroSharp.Sdk.CompilerModel.Target2DCapabilities).Assembly.GetReferencedAssemblies(),
            reference => reference.Name == typeof(ProgramSyntax).Assembly.GetName().Name);
    }

    [Fact]
    public void Sdk_frontend_contains_no_hardcoded_target_identity_literals()
    {
        // The host's frontend and Portable2D's, its compile-time assembly.
        var src = Path.Combine(TestRepository.Root(), "src");
        var forbidden = new[] { "\"gb\"", "\"nes\"", "\"Game Boy\"", "\"NES\"", "\"md\"", "\"Mega Drive\"" };
        var offenders = new[] { "RetroSharp.Sdk.Frontend", "RetroSharp.Sdk.Portable2D" }
            .SelectMany(directory => Directory.EnumerateFiles(Path.Combine(src, directory), "*.cs", SearchOption.AllDirectories))
            .Select(path => new { Path = path, Source = File.ReadAllText(path) })
            .Where(file => forbidden.Any(literal => file.Source.Contains(literal, StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(src, file.Path))
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(offenders);
    }

    private static void AssertParserFreeMaterializer(Type materializer)
    {
        var parserAssembly = typeof(ProgramSyntax).Assembly;
        var methods = materializer.GetMethods(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        Assert.All(methods, method =>
        {
            Assert.False(ReferencesAssembly(method.ReturnType, parserAssembly));
            Assert.DoesNotContain(method.GetParameters(), parameter => ReferencesAssembly(parameter.ParameterType, parserAssembly));
        });

        var forbiddenOwners = new[]
        {
            typeof(LanguageFrontend),
            typeof(SdkCallReader),
        };
        Assert.DoesNotContain(
            methods.SelectMany(ArchitectureSymbolAssertions.CalledMethods),
            call => call.DeclaringType?.Assembly == parserAssembly
                    || forbiddenOwners.Contains(call.DeclaringType));
    }

    // A target that tests a step's type instead of visiting it compiles when a new step appears and
    // fails only when a game uses that step.
    private static string[] StepTypeTests(IEnumerable<Type> types) =>
        types
            .SelectMany(type => ArchitectureSymbolAssertions.TestedTypes(type)
                .Where(tested => tested != typeof(SdkStaticSetupStep) && typeof(SdkStaticSetupStep).IsAssignableFrom(tested))
                .Select(tested => $"{SourceOwner(type).Name} tests {tested.Name}"))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

    // A lambda or local function compiles into a nested generated type; name the type that wrote it.
    private static Type SourceOwner(Type type)
    {
        while (type.IsDefined(typeof(CompilerGeneratedAttribute)) && type.DeclaringType is { } declaring)
        {
            type = declaring;
        }

        return type;
    }

    // The forms a target could use instead of the visitor: a type switch, a type test inside a
    // lambda, and a filter by step type.
    private static class StepTypeSwitchFixture
    {
        internal static int Classify(SdkStaticSetupStep step) => step switch
        {
            SdkStaticSetupStep.SetTile => 1,
            SdkStaticSetupStep.WorldColumn => 2,
            _ => throw new InvalidOperationException("Unsupported step."),
        };

        internal static bool AnyFill(IEnumerable<SdkStaticSetupStep> steps) =>
            steps.Any(step => step is SdkStaticSetupStep.FillTiles);

        internal static int MapCount(IEnumerable<SdkStaticSetupStep> steps) =>
            steps.OfType<SdkStaticSetupStep.WorldMap>().Count();
    }

    private static bool ReferencesAssembly(Type type, Assembly assembly)
    {
        if (type.Assembly == assembly)
        {
            return true;
        }

        if (type.IsArray || type.IsByRef || type.IsPointer)
        {
            return ReferencesAssembly(type.GetElementType()!, assembly);
        }

        return type.IsGenericType && type.GetGenericArguments().Any(argument => ReferencesAssembly(argument, assembly));
    }
}
