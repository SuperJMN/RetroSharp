using System.Reflection;
using System.Runtime.CompilerServices;
using RetroSharp.GameBoy;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;

namespace RetroSharp.Architecture.Tests;

public sealed class LanguageFrontendArchitectureTests
{
    [Fact]
    public void Root_seam_has_exactly_two_named_phases_and_named_results()
    {
        var methods = typeof(ILanguageFrontend)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .OrderBy(method => method.Name, StringComparer.Ordinal)
            .ToList();

        Assert.Collection(
            methods,
            method =>
            {
                Assert.Equal("FinalizeGeneratedProgram", method.Name);
                Assert.Equal(typeof(TargetProgramFinalization), method.ReturnType);
                Assert.Equal([typeof(ProgramSyntax), typeof(NameBinding)], method.GetParameters().Select(parameter => parameter.ParameterType));
            },
            method =>
            {
                Assert.Equal("PrepareAuthoredProgram", method.Name);
                Assert.Equal(typeof(AuthoredProgramPreparation), method.ReturnType);
                Assert.Equal([typeof(ProgramSyntax), typeof(NameBinding), typeof(IReadOnlyDictionary<string, string>)], method.GetParameters().Select(parameter => parameter.ParameterType));
            });
    }

    [Fact]
    public void Language_frontend_exports_only_its_root_seam()
    {
        var exported = typeof(ILanguageFrontend).Assembly.ExportedTypes.ToHashSet();

        Assert.Equal(
            new HashSet<Type>
            {
                typeof(ILanguageFrontend),
                typeof(LanguageFrontend),
                typeof(AuthoredProgramPreparation),
                typeof(TargetProgramFinalization),
                typeof(LanguageSourceProgram),
                typeof(OperandTypes),
                typeof(CountedLoop),
                typeof(WholeProgram),
                typeof(ProgramFunctions),
                typeof(NameBinding),
                typeof(NameSymbol),
                typeof(NameSymbolKind),
                typeof(SymbolDeclaration),
                typeof(ResolvedType),
                typeof(VisibleName),
                typeof(CompiledCodeWalker),
                typeof(SharedBodyChoice),
                typeof(SharedBodyCosts),
                typeof(SharedBody),
                typeof(SharedBodyPlan),
                typeof(SharedBodyRoom),
                typeof(NamespaceCoinage),
                typeof(NamespacedDeclaration),
                typeof(NamespacedKind),
                typeof(CoinedNameCollision),
                typeof(TrackedStorageLayout),
                typeof(TrackedStorageKind),
            },
            exported);
    }

    [Fact]
    public void External_consumers_call_only_exported_language_frontend_types()
    {
        var languageAssembly = typeof(ILanguageFrontend).Assembly;
        var exported = languageAssembly.ExportedTypes.ToHashSet();
        var consumerAssemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Where(assembly => assembly != languageAssembly)
            .Where(assembly => assembly.GetReferencedAssemblies()
                .Any(reference => reference.Name == languageAssembly.GetName().Name));

        var leakedCalls = consumerAssemblies
            .SelectMany(assembly => assembly.GetTypes())
            .SelectMany(type => ArchitectureSymbolAssertions.CalledMethods(type)
                .Select(call => (Consumer: type, Call: call)))
            .Where(edge => edge.Call.DeclaringType?.Assembly == languageAssembly)
            .Where(edge => !exported.Contains(edge.Call.DeclaringType!))
            .Select(edge => $"{edge.Consumer.FullName} -> {edge.Call.DeclaringType?.FullName}.{edge.Call.Name}")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(leakedCalls);
    }

    [Fact]
    public void Language_frontend_does_not_grant_friend_access_to_its_internal_passes()
    {
        var friendAssemblies = typeof(ILanguageFrontend).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName)
            .ToArray();

        Assert.Empty(friendAssemblies);
    }

    [Fact]
    public void Language_frontend_does_not_export_a_second_syntax_tree()
    {
        var languageAssembly = typeof(ILanguageFrontend).Assembly;

        Assert.DoesNotContain(
            languageAssembly.GetTypes(),
            type => typeof(ISyntax).IsAssignableFrom(type));
    }

    [Fact]
    public void Language_frontend_results_cannot_be_forged_outside_the_semantic_boundary()
    {
        Assert.DoesNotContain(typeof(AuthoredProgramPreparation).GetConstructors(), constructor => constructor.IsPublic);
        Assert.DoesNotContain(typeof(TargetProgramFinalization).GetConstructors(), constructor => constructor.IsPublic);
    }

    [Fact]
    public void Dependency_direction_is_parser_to_nothing_and_language_to_parser_only()
    {
        var parserReferences = typeof(RetroSharpParser).Assembly.GetReferencedAssemblies();
        var languageReferences = typeof(ILanguageFrontend).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(parserReferences, reference => reference.Name == "RetroSharp.Language.Frontend");
        Assert.Contains(languageReferences, reference => reference.Name == "RetroSharp.Parser");
        Assert.DoesNotContain(languageReferences, reference =>
            reference.Name is "RetroSharp.Sdk.Frontend" or "RetroSharp.GameBoy" or "RetroSharp.MasterSystem" or "RetroSharp.NES");
    }

    [Fact]
    public void Shared_target_preparation_calls_only_the_root_language_seam_and_its_results()
    {
        var preparation = ArchitectureSymbolAssertions.RequiredType(
            typeof(Portable2DAnalysis).Assembly,
            "RetroSharp.Sdk.Portable2D.TargetFrontendPreparation");
        var calls = ArchitectureSymbolAssertions.CalledMethods(preparation)
            .Where(call => call.DeclaringType?.Assembly == typeof(ILanguageFrontend).Assembly)
            .ToList();

        Assert.Contains(calls, call => call.DeclaringType == typeof(ILanguageFrontend)
                                      && call.Name == "PrepareAuthoredProgram");
        Assert.Contains(calls, call => call.DeclaringType == typeof(ILanguageFrontend)
                                      && call.Name == "FinalizeGeneratedProgram");
        Assert.All(calls, call => Assert.Contains(
            call.DeclaringType,
            new[]
            {
                typeof(ILanguageFrontend),
                typeof(LanguageFrontend),
                typeof(AuthoredProgramPreparation),
                typeof(TargetProgramFinalization),
                typeof(WholeProgram),
                typeof(ProgramFunctions),
            }));
    }
}
