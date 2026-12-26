namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using RetroSharp.Cli;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.MasterSystem;
using RetroSharp.NES;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.AI;
using RetroSharp.Sdk.Plugins.Platformer2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;

public sealed class CompilerModelArchitectureTests
{
    private const string CompilerModelAssemblyName = "RetroSharp.Sdk.CompilerModel";
    private const string PluginAbstractionsAssemblyName = "RetroSharp.Sdk.Plugin.Abstractions";
    private const string CoreAssemblyName = "RetroSharp.Core";
    private const string CompilerModelProject = "src/RetroSharp.Sdk.CompilerModel/RetroSharp.Sdk.CompilerModel.csproj";

    private static readonly string[] CoreAndLanguageProjects =
    [
        "src/RetroSharp.Core/RetroSharp.Core.csproj",
        "src/RetroSharp.Parser/RetroSharp.Parser.csproj",
        "src/RetroSharp.Language.Frontend/RetroSharp.Language.Frontend.csproj",
    ];

    private static readonly string[] ProductionCompilerModelConsumers =
    [
        "src/RetroSharp.Cli/RetroSharp.Cli.csproj",
        "src/RetroSharp.Sdk.Bundle/RetroSharp.Sdk.Bundle.csproj",
        "src/RetroSharp.GameBoy/RetroSharp.GameBoy.csproj",
        "src/RetroSharp.MasterSystem/RetroSharp.MasterSystem.csproj",
        "src/RetroSharp.MegaDrive/RetroSharp.MegaDrive.csproj",
        "src/RetroSharp.NES/RetroSharp.NES.csproj",
        "src/RetroSharp.Sdk.Frontend/RetroSharp.Sdk.Frontend.csproj",
    ];

    // Portable2D's compile-time assembly (ADR 0019 D1), used by the library and bundle.
    private const string Portable2DCompileTimeProject = "src/RetroSharp.Sdk.Portable2D/RetroSharp.Sdk.Portable2D.csproj";

    // Portable2D's per-target lowering assemblies (ADR 0019 D1, Stage D of #3341): wired by the bundle and test harnesses,
    // never referenced by any target, language compiler, or SDK host project.
    private static readonly string[] Portable2DPerTargetProjects =
    [
        "src/RetroSharp.Sdk.Portable2D.Z80Family/RetroSharp.Sdk.Portable2D.Z80Family.csproj",
        "src/RetroSharp.Sdk.Portable2D.GameBoy/RetroSharp.Sdk.Portable2D.GameBoy.csproj",
        "src/RetroSharp.Sdk.Portable2D.MasterSystem/RetroSharp.Sdk.Portable2D.MasterSystem.csproj",
        "src/RetroSharp.Sdk.Portable2D.NES/RetroSharp.Sdk.Portable2D.NES.csproj",
        "src/RetroSharp.Sdk.Portable2D.MegaDrive/RetroSharp.Sdk.Portable2D.MegaDrive.csproj",
    ];

    private static readonly string[] Portable2DPerTargetAssemblyNames =
    [
        "RetroSharp.Sdk.Portable2D.Z80Family",
        "RetroSharp.Sdk.Portable2D.GameBoy",
        "RetroSharp.Sdk.Portable2D.MasterSystem",
        "RetroSharp.Sdk.Portable2D.NES",
        "RetroSharp.Sdk.Portable2D.MegaDrive",
    ];

    private const string Portable2DPluginProject =
        "src/RetroSharp.Sdk.Plugins.Portable2D/RetroSharp.Sdk.Plugins.Portable2D.csproj";

    private const string AIPluginProject =
        "src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj";

    [Fact]
    public void Compiler_model_only_references_core_and_plugin_abstractions()
    {
        var document = LoadProject(CompilerModelProject);
        var isPackable = document.Descendants("IsPackable").Single().Value;

        Assert.Equal("false", isPackable, ignoreCase: true);
        Assert.Equal(new string[] { CoreAssemblyName, PluginAbstractionsAssemblyName }, ProjectReferences(document));

        Assert.Subset(new HashSet<string> { CoreAssemblyName, PluginAbstractionsAssemblyName }, RetroSharpReferences(typeof(Target2DCapabilities).Assembly).ToHashSet());
    }

    [Fact]
    public void Targeting_is_owned_by_the_compiler_model_and_portable2d_operation_model_by_its_compile_time_assembly()
    {
        var compilerModelAssembly = typeof(Target2DCapabilities).Assembly;

        Assert.Equal(CompilerModelAssemblyName, compilerModelAssembly.GetName().Name);
        Assert.Equal(compilerModelAssembly, typeof(SdkPluginAdapter).Assembly);
        Assert.NotEqual(compilerModelAssembly, typeof(IntegerLiteral).Assembly);
        Assert.All(
            [typeof(SpriteDraw), typeof(Portable2DIds), typeof(SdkCameraStreamPlan),
                typeof(SdkAabbQueryPlan), typeof(WorldCollectibles), typeof(SdkWorldCatalog), typeof(SpriteDrawPlan),
                typeof(PalettePlan), typeof(LogicalTileset)],
            type => Assert.Equal("RetroSharp.Sdk.Portable2D", type.Assembly.GetName().Name));
    }

    [Fact]
    public void Compiler_model_and_portable2d_types_are_declared_in_their_assembly_namespace()
    {
        var strays = new[]
            {
                typeof(Target2DCapabilities).Assembly,
                typeof(SdkCameraOperation).Assembly,
                typeof(Portable2DZ80FamilyLowering).Assembly,
                typeof(Portable2DGameBoyLowering).Assembly,
                typeof(Portable2DMasterSystemLowering).Assembly,
                typeof(Portable2DNesLowering).Assembly,
            }
            .SelectMany(assembly => assembly.GetTypes()
                .Where(type => !type.IsNested && !type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                .Where(type => !IsInNamespace(type, assembly.GetName().Name!))
                .Select(type => $"{type.FullName} in {assembly.GetName().Name}"))
            .ToArray();

        Assert.Empty(strays);
    }

    [Fact]
    public void Targets_language_and_sdk_host_cannot_reference_portable2d_and_portable2d_cannot_reference_its_machine_lowerings()
    {
        var forbiddenSet = Portable2DPerTargetAssemblyNames.ToHashSet(StringComparer.Ordinal);
        string[] protectedProjects =
        [
            .. CoreAndLanguageProjects,
            CompilerModelProject,
            "src/RetroSharp.Sdk.Frontend/RetroSharp.Sdk.Frontend.csproj",
            "src/RetroSharp.Sdk.Plugin.Abstractions/RetroSharp.Sdk.Plugin.Abstractions.csproj",

            "src/RetroSharp.Z80Family/RetroSharp.Z80Family.csproj",
            "src/RetroSharp.GameBoy/RetroSharp.GameBoy.csproj",
            "src/RetroSharp.MasterSystem/RetroSharp.MasterSystem.csproj",
            "src/RetroSharp.MegaDrive/RetroSharp.MegaDrive.csproj",
            "src/RetroSharp.NES/RetroSharp.NES.csproj",
        ];

        var projectViolations = protectedProjects.Concat([Portable2DCompileTimeProject, Portable2DPluginProject])
            .SelectMany(project =>
            {
                var doc = LoadProject(project);
                return ProjectReferences(doc)
                    .Concat(RetroSharpNonProjectReferences(doc))
                    .Where(reference => protectedProjects.Contains(project)
                        ? SdkHostVocabularyTests.IsPortable2D(reference)
                        : forbiddenSet.Contains(reference))
                    .Select(reference => $"{project} references {reference}");
            })
            .ToArray();
        Assert.Empty(projectViolations);

        var protectedAssemblies = SdkHostVocabularyTests.Host.Append(typeof(Portable2DIds).Assembly);

        var peViolations = protectedAssemblies
            .SelectMany(assembly => RetroSharpReferences(assembly)
                .Where(reference => assembly == typeof(Portable2DIds).Assembly
                    ? forbiddenSet.Contains(reference)
                    : SdkHostVocabularyTests.IsPortable2D(reference))
                .Select(reference => $"{assembly.GetName().Name} references {reference}"))
            .ToArray();
        Assert.Empty(peViolations);

        // The machine-lowering seam is public and library-neutral: targets and SDK hosts grant no
        // InternalsVisibleTo back to Portable2D's per-target assemblies.
        var friendViolations = protectedAssemblies
            .SelectMany(assembly => assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
                .Where(attribute => assembly == typeof(Portable2DIds).Assembly
                    ? forbiddenSet.Contains(attribute.AssemblyName)
                    : SdkHostVocabularyTests.IsPortable2D(attribute.AssemblyName))
                .Select(attribute => $"{assembly.GetName().Name} grants InternalsVisibleTo({attribute.AssemblyName})"))
            .ToArray();
        Assert.Empty(friendViolations);

        // ADR 0016 D3.4: NES stays separate from Z80Family, and Z80Family stays target-neutral.
        var nesPortableRefs = ProjectReferences(LoadProject("src/RetroSharp.Sdk.Portable2D.NES/RetroSharp.Sdk.Portable2D.NES.csproj"));
        Assert.DoesNotContain("RetroSharp.Z80Family", nesPortableRefs);
        Assert.DoesNotContain("RetroSharp.Sdk.Portable2D.Z80Family", nesPortableRefs);
        Assert.DoesNotContain("RetroSharp.GameBoy", nesPortableRefs);
        Assert.DoesNotContain("RetroSharp.MasterSystem", nesPortableRefs);

        var z80PortableRefs = ProjectReferences(LoadProject("src/RetroSharp.Sdk.Portable2D.Z80Family/RetroSharp.Sdk.Portable2D.Z80Family.csproj"));
        Assert.DoesNotContain("RetroSharp.GameBoy", z80PortableRefs);
        Assert.DoesNotContain("RetroSharp.MasterSystem", z80PortableRefs);
        Assert.DoesNotContain("RetroSharp.NES", z80PortableRefs);
    }

    private static bool IsInNamespace(Type type, string name) =>
        type.Namespace == name || type.Namespace?.StartsWith(name + ".", StringComparison.Ordinal) == true;

    [Fact]
    public void Core_and_language_projects_cannot_reference_the_compiler_model()
    {
        var violations = CoreAndLanguageProjects
            .Where(project => ProjectReferences(LoadProject(project)).Any(reference =>
                reference is CompilerModelAssemblyName or PluginAbstractionsAssemblyName))
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Plugin_abstractions_is_a_packable_authoring_leaf()
    {
        var project = LoadProject("src/RetroSharp.Sdk.Plugin.Abstractions/RetroSharp.Sdk.Plugin.Abstractions.csproj");

        Assert.Equal("true", project.Descendants("IsPackable").Single().Value, ignoreCase: true);
        Assert.Equal(PluginAbstractionsAssemblyName, project.Descendants("PackageId").Single().Value);
        Assert.Empty(ProjectReferences(project));
        Assert.Empty(RetroSharpReferences(typeof(SdkPluginDescriptor).Assembly));
    }

    [Fact]
    public void Sdk_frontend_is_the_parser_aware_bridge_to_the_compiler_model()
    {
        var references = ProjectReferences(LoadProject("src/RetroSharp.Sdk.Frontend/RetroSharp.Sdk.Frontend.csproj"));

        Assert.Contains(CompilerModelAssemblyName, references);
        Assert.Contains("RetroSharp.Parser", references);
        Assert.Contains("RetroSharp.Language.Frontend", references);
    }

    [Fact]
    public void Production_compiler_model_consumers_declare_direct_references()
    {
        var missingReferences = ProductionCompilerModelConsumers
            .Where(project => !ProjectReferences(LoadProject(project)).Contains(CompilerModelAssemblyName, StringComparer.Ordinal))
            .ToArray();

        Assert.Empty(missingReferences);
    }

    [Fact]
    public void Reusable_plugins_compile_against_only_the_plugin_abstractions()
    {
        string[] pluginProjects =
        [
            "src/RetroSharp.Sdk.Plugins.Platformer2D/RetroSharp.Sdk.Plugins.Platformer2D.csproj",
            Portable2DPluginProject,
            AIPluginProject,
        ];

        Assert.All(pluginProjects, project =>
        {
            var references = ProjectReferences(LoadProject(project));
            Assert.Equal(new string[] { PluginAbstractionsAssemblyName }, references);
        });

        Assert.All([typeof(Platformer2DPlugin).Assembly, typeof(AIPlugin).Assembly], assembly =>
            Assert.Equal(new[] { PluginAbstractionsAssemblyName }, RetroSharpReferences(assembly)));
    }

    [Fact]
    public void Production_cli_keeps_bundled_and_path_loaded_plugins_out_of_its_pe_references()
    {
        const string platformer2DAssemblyName = "RetroSharp.Sdk.Plugins.Platformer2D";
        const string portable2DAssemblyName = "RetroSharp.Sdk.Plugins.Portable2D";
        const string aiPluginAssemblyName = "RetroSharp.Sdk.Plugins.AI";
        var cliProject = LoadProject("src/RetroSharp.Cli/RetroSharp.Cli.csproj");
        var cliProjectReferences = ProjectReferences(cliProject);
        var portable2DProjectReference = cliProject.Descendants("ProjectReference")
            .Single(reference => Path.GetFileNameWithoutExtension(
                reference.Attribute("Include")!.Value.Replace('\\', Path.DirectorySeparatorChar)) == portable2DAssemblyName);

        Assert.DoesNotContain(platformer2DAssemblyName, cliProjectReferences);
        Assert.DoesNotContain(aiPluginAssemblyName, cliProjectReferences);
        Assert.Equal("false", portable2DProjectReference.Attribute("ReferenceOutputAssembly")?.Value, ignoreCase: true);
        Assert.DoesNotContain(platformer2DAssemblyName, RetroSharpReferences(typeof(CliRunner).Assembly));
        Assert.DoesNotContain(portable2DAssemblyName, RetroSharpReferences(typeof(CliRunner).Assembly));
        Assert.DoesNotContain(aiPluginAssemblyName, RetroSharpReferences(typeof(CliRunner).Assembly));
    }

    [Fact]
    public void Production_compiler_projects_cannot_reference_game_owned_plugin_projects()
    {
        // Compiler ownership is a closed dependency graph. Every new production module must
        // explicitly enter this graph; a game or plugin cannot enter merely by choosing a name.
        var productionProjects = ProductionCompilerModelConsumers.Concat(CoreAndLanguageProjects)
            .Append(CompilerModelProject)
            .Append("src/RetroSharp.Sdk.Plugin.Abstractions/RetroSharp.Sdk.Plugin.Abstractions.csproj")
            .Append(Portable2DPluginProject)
            .Append(Portable2DCompileTimeProject)
            .Concat(Portable2DPerTargetProjects)
            // ADR 0004: the Z80-family codegen library that Game Boy and Master System build on.
            .Append("src/RetroSharp.Z80Family/RetroSharp.Z80Family.csproj")
            // `retrosharp lsp`: protocol and source navigation over the parser, hosted by the CLI.
            .Append("src/RetroSharp.LanguageServer/RetroSharp.LanguageServer.csproj")
            // Standalone wrapper executable over RetroSharp.Cli.
            .Append("src/RetroSharp.Standalone/RetroSharp.Standalone.csproj")
            .Distinct(StringComparer.Ordinal).ToArray();
        var allowedNames = productionProjects.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.Ordinal);
        var allowedPaths = productionProjects.Select(path => Path.GetFullPath(Path.Combine(TestRepository.Root(), path)))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var project in productionProjects)
        {
            var document = LoadProject(project);
            foreach (var include in ProjectItemIncludes(document, "ProjectReference"))
            {
                var resolved = Path.GetFullPath(Path.Combine(TestRepository.Root(), Path.GetDirectoryName(project)!, include.Replace('\\', Path.DirectorySeparatorChar)));
                Assert.Contains(resolved, allowedPaths);
            }

            foreach (var reference in RetroSharpNonProjectReferences(document))
            {
                Assert.Contains(reference, allowedNames);
            }
        }
        Assert.All(RetroSharpReferences(typeof(CliRunner).Assembly), reference => Assert.Contains(reference, allowedNames));
    }

    [Fact]
    public void Generic_project_immutable_data_has_no_game_specific_vocabulary()
    {
        string[] paths =
        [
            "src/RetroSharp.Sdk.CompilerModel/Sdk/ProjectImmutableDataTable.cs",
            "src/RetroSharp.Sdk.Frontend/ProjectImmutableDataReader.cs",
            "src/RetroSharp.Sdk.Frontend/ProjectImmutableDataPreparation.cs",
            "src/RetroSharp.Cli/ProjectBuildInputResolver.cs",
            "src/RetroSharp.Cli/ProjectManifestReader.cs",
        ];
        foreach (var path in paths)
        {
            var source = File.ReadAllText(Path.Combine(TestRepository.Root(), path));
            Assert.DoesNotMatch(@"(?i)\b(?:pushbox|sokoban|board|player|goal|box)\w*", source);
        }
    }

    [Fact]
    public void Local_loader_fixtures_reference_only_the_authoring_contract_and_not_the_cli()
    {
        string[] fixtureProjects =
        [
            "src/RetroSharp.Sdk.Plugin.TestFixture/RetroSharp.Sdk.Plugin.TestFixture.csproj",
            "src/RetroSharp.Sdk.Plugin.TestFixture.Multiple/RetroSharp.Sdk.Plugin.TestFixture.Multiple.csproj",
        ];

        Assert.All(fixtureProjects, project =>
            Assert.Equal(new string[] { PluginAbstractionsAssemblyName }, ProjectReferences(LoadProject(project))));

        var cliReferences = ProjectReferences(LoadProject("src/RetroSharp.Cli/RetroSharp.Cli.csproj"));
        Assert.Contains(PluginAbstractionsAssemblyName, cliReferences);
        Assert.DoesNotContain("RetroSharp.Sdk.Plugin.TestFixture", cliReferences);
        Assert.DoesNotContain("RetroSharp.Sdk.Plugin.TestFixture.Multiple", cliReferences);
    }

    [Fact]
    public void Compiler_model_friend_access_is_limited_to_internal_consumers_and_tests()
    {
        var friends = typeof(Target2DCapabilities).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "RetroSharp.Cli.Tests",
                "RetroSharp.CrossTarget.Tests",
                "RetroSharp.GameBoy",
                "RetroSharp.GameBoy.Tests",
                "RetroSharp.MasterSystem",
                "RetroSharp.MasterSystem.Tests",
                "RetroSharp.NES",
                "RetroSharp.NES.Testing",
                "RetroSharp.NES.Tests",
                "RetroSharp.Sdk.CompilerModel.Tests",
                "RetroSharp.Sdk.Frontend",
                "RetroSharp.Z80Family",
                "RetroSharp.Z80Family.Tests",
            },
            friends);
    }

    [Fact]
    public void Core_compiler_model_and_contract_tests_follow_the_ownership_boundary()
    {
        var coreTestReferences = ProjectReferences(LoadProject("src/RetroSharp.Core.Tests/RetroSharp.Core.Tests.csproj"));
        var compilerModelTestReferences = ProjectReferences(
            LoadProject("src/RetroSharp.Sdk.CompilerModel.Tests/RetroSharp.Sdk.CompilerModel.Tests.csproj"));

        Assert.DoesNotContain(CompilerModelAssemblyName, coreTestReferences);
        Assert.Equal(new string[] { CompilerModelAssemblyName }, compilerModelTestReferences);
        Assert.Equal(
            new string[] { PluginAbstractionsAssemblyName },
            ProjectReferences(LoadProject("src/RetroSharp.Sdk.Plugin.Abstractions.Tests/RetroSharp.Sdk.Plugin.Abstractions.Tests.csproj")));
    }

    [Fact]
    public void Exported_plugin_contract_signatures_only_expose_bcl_or_contract_types()
    {
        var contract = typeof(SdkPluginDescriptor).Assembly;
        var violations = contract.GetExportedTypes()
            .SelectMany(PublicSignatureTypes)
            .SelectMany(FlattenTypes)
            .Where(type => type.Assembly != contract &&
                Path.GetDirectoryName(type.Assembly.Location) != Path.GetDirectoryName(typeof(object).Assembly.Location))
            .Select(type => type.Assembly.GetName().Name)
            .Distinct()
            .ToArray();

        Assert.Empty(violations);
    }

    [Fact]
    public void Signature_guard_finds_compiler_types_in_generic_constraints_and_delegate_arguments()
    {
        var constraintTypes = PublicSignatureTypes(typeof(CompilerModelConstraint<>)).SelectMany(FlattenTypes);
        var delegateTypes = FlattenTypes(typeof(Action<IReadOnlyList<SdkCameraOperation[]>>));

        Assert.Contains(typeof(SdkCameraOperation), constraintTypes);
        Assert.Contains(typeof(SdkCameraOperation), delegateTypes);
    }

    private sealed class CompilerModelConstraint<T> where T : SdkCameraOperation;

    private static IEnumerable<Type> PublicSignatureTypes(Type type)
    {
        yield return type;
        if (type.BaseType is not null) yield return type.BaseType;
        foreach (var implemented in type.GetInterfaces()) yield return implemented;
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)) yield return field.FieldType;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)) yield return property.PropertyType;
        foreach (var @event in type.GetEvents(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)) yield return @event.EventHandlerType!;
        foreach (var constructor in type.GetConstructors()) foreach (var parameter in constructor.GetParameters()) yield return parameter.ParameterType;
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
        {
            yield return method.ReturnType;
            foreach (var parameter in method.GetParameters()) yield return parameter.ParameterType;
            foreach (var generic in method.GetGenericArguments()) foreach (var constraint in generic.GetGenericParameterConstraints()) yield return constraint;
        }
    }

    private static IEnumerable<Type> FlattenTypes(Type type)
    {
        var pending = new Stack<Type>();
        var visited = new HashSet<Type>();
        pending.Push(type);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current)) continue;
            yield return current;
            if (current.HasElementType) pending.Push(current.GetElementType()!);
            if (current.IsGenericType)
                foreach (var argument in current.GetGenericArguments()) pending.Push(argument);
            if (current.IsGenericParameter)
                foreach (var constraint in current.GetGenericParameterConstraints()) pending.Push(constraint);
        }
    }

    private static string[] RetroSharpReferences(Assembly assembly) => assembly.GetReferencedAssemblies()
        .Select(reference => reference.Name!)
        .Where(name => name.StartsWith("RetroSharp.", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal)
        .ToArray();

    private static XDocument LoadProject(string relativePath) =>
        XDocument.Load(Path.Combine(TestRepository.Root(), relativePath));

    private static string[] ProjectReferences(XDocument project) =>
        ProjectItemIncludes(project, "ProjectReference")
            .Select(include => Path.GetFileNameWithoutExtension(include.Replace('\\', '/')))
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static IEnumerable<string> ProjectItemIncludes(XDocument project, string itemName) =>
        project.Descendants(itemName)
            .Select(item => item.Attribute("Include")?.Value)
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => include!);

    // RetroSharp.* assembly names brought in without a ProjectReference: packages, direct assembly references (or their
    // HintPath), and bundled DLL Content items (such as the Portable2D plugin in RetroSharp.Cli.csproj).
    private static IEnumerable<string> RetroSharpNonProjectReferences(XDocument project)
    {
        foreach (var include in ProjectItemIncludes(project, "PackageReference"))
        {
            if (include.StartsWith("RetroSharp.", StringComparison.Ordinal))
            {
                yield return include;
            }
        }

        foreach (var reference in project.Descendants("Reference"))
        {
            if (reference.Attribute("Include")?.Value is { Length: > 0 } include)
            {
                var name = include.Split(',')[0].Trim();
                if (name.StartsWith("RetroSharp.", StringComparison.Ordinal))
                {
                    yield return name;
                }
            }

            if (reference.Element("HintPath")?.Value is { Length: > 0 } hintPath)
            {
                var name = Path.GetFileNameWithoutExtension(hintPath.Replace('\\', '/'));
                if (name.StartsWith("RetroSharp.", StringComparison.Ordinal))
                {
                    yield return name;
                }
            }
        }

        foreach (var include in ProjectItemIncludes(project, "Content"))
        {
            var normalized = include.Replace('\\', '/');
            if (normalized.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(normalized);
                if (name.StartsWith("RetroSharp.", StringComparison.Ordinal))
                {
                    yield return name;
                }
            }
        }
    }
}
