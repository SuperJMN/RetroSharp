namespace RetroSharp.Architecture.Tests;

using System.Reflection;
using System.Text.RegularExpressions;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// ADR 0019. Language, SDK host and machines must remain usable without Portable2D.
/// </summary>
public sealed class SdkHostVocabularyTests
{
    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    internal static readonly Assembly[] Host =
    [
        typeof(Core.IntegerLiteral).Assembly,
        typeof(AggregateSyntax).Assembly,
        typeof(Language.Frontend.LanguageFrontend).Assembly,
        typeof(GameBoyRomCompiler).Assembly,
        typeof(MasterSystem.MasterSystemRomCompiler).Assembly,
        typeof(MegaDrive.MegaDriveRomCompiler).Assembly,
        typeof(NES.NesRomCompiler).Assembly,
        typeof(Z80Family.Z80FamilyBuilder).Assembly,
        typeof(SdkLibraryRegistry).Assembly,
        typeof(TargetIntrinsicCatalog).Assembly,
        typeof(SdkPluginDescriptor).Assembly,
    ];

    internal static bool IsPortable2D(string? name) =>
        name?.Split('.').Contains("Portable2D", StringComparer.OrdinalIgnoreCase) == true;

    private static readonly string[] PackageNames = ["RetroSharp.Portable2D", "RetroSharp_Portable2D"];

    // Portable2D's concepts, each as the words of a name that spell it. A word that names hardware, such as sprite,
    // palette, tile or scroll, is not Portable2D's.
    private static readonly string[][] Concepts =
    [
        ["scene"], ["world"], ["worldpack"], ["collision", "grid"], ["collision", "plane"],
        ["collision", "lookup"], ["collision", "rows"], ["collision", "flags"], ["collision", "aabb"], ["collision", "hit"],
        ["camera"], ["hud"], ["collectible"], ["actor"], ["tiled"],
        ["tile", "change"], ["redraw"], ["text", "print"], ["sprite", "effect"], ["portable", "2", "d"],
    ];

    [Fact]
    public void No_host_assembly_references_portable2d()
    {
        var references = Host
            .SelectMany(assembly => assembly.GetReferencedAssemblies().Select(reference => (Host: assembly.GetName().Name, reference.Name)))
            .Where(pair => IsPortable2D(pair.Name))
            .Select(pair => $"{pair.Host} references {pair.Name}")
            .ToArray();

        Assert.True(references.Length == 0,
            "Move what needs Portable2D's types into its compile-time assembly:" + Environment.NewLine + string.Join(Environment.NewLine, references));
    }

    [Fact]
    public void No_host_type_spells_a_portable2d_id_or_the_package_name()
    {
        var ids = typeof(Portable2DIds).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("world_load", ids);

        var spelled = HostTypes()
            .SelectMany(type => Strings(type).Select(text => (Type: type, Text: text)))
            .Where(item => ids.Contains(item.Text) || PackageNames.Any(name => item.Text.Contains(name, StringComparison.Ordinal)))
            .Select(item => $"{Name(item.Type)}: \"{item.Text}\"")
            .Distinct()
            .ToArray();

        Assert.True(spelled.Length == 0,
            "The host reads what a library declares, in its manifest or its plugin descriptor, instead of spelling its ids or "
            + "its name:" + Environment.NewLine + string.Join(Environment.NewLine, spelled));
    }

    [Fact]
    public void No_host_type_or_member_carries_a_portable2d_concept_in_its_name()
    {
        var named = ConceptNames(DeclaredTypes(Host))
            .ToArray();

        Assert.True(named.Length == 0,
            "Name the host's form for what it does, generically, and let the library fill it in with its concept (ADR 0019):"
            + Environment.NewLine + string.Join(Environment.NewLine, named));
    }

    [Fact]
    public void No_host_text_spells_a_portable2d_call()
    {
        var calls = Portable2DCalls();
        Assert.Contains("Scene.SetTile", calls);

        var call = new Regex($@"\b(?:{string.Join("|", calls.Select(Regex.Escape))})\b");
        var spelled = HostTypes()
            .SelectMany(type => Strings(type).SelectMany(text => call.Matches(text).Select(match => $"{Name(type)}: {match.Value}")))
            .Distinct()
            .ToArray();

        Assert.True(spelled.Length == 0,
            "The library writes the text that names its calls and the host gives it a form to fill in (ADR 0019):"
            + Environment.NewLine + string.Join(Environment.NewLine, spelled));
    }

    [Fact]
    public void No_host_label_or_diagnostic_contains_a_portable2d_concept()
    {
        var spelled = HostTypes()
            .SelectMany(type => Strings(type).Where(CarriesConcept).Select(text => $"{Name(type)}: {text}"))
            .Distinct()
            .ToArray();

        Assert.True(spelled.Length == 0, string.Join(Environment.NewLine, spelled));
    }

    // Portable2D's calls as a program writes them, Class.Method, from the classes its sources declare.
    private static IReadOnlySet<string> Portable2DCalls()
    {
        var merged = SdkLibrarySource.Merge(
            GameBoyTarget.Intrinsics,
            SdkProjectSources.Plain([new PhysicalNamespaceSourceFile("main.rcs", "void Main() { }")]),
            SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")]),
            [PackageNames[0]]);
        return merged.Definitions
            .Where(definition => definition.Node is AggregateSyntax)
            .SelectMany(definition => ((AggregateSyntax)definition.Node).StaticMethods
                .Concat(((AggregateSyntax)definition.Node).InstanceMethods)
                .Select(method => $"{definition.Name}.{method.Name}"))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Declared non-generated types of <paramref name="assemblies"/> and their declared non-generated members whose own
    /// name spells one of <see cref="Concepts"/>, qualified so identical names across assemblies or namespaces stay
    /// distinct.
    /// </summary>
    internal static IEnumerable<string> ConceptNames(IEnumerable<Type> types)
    {
        foreach (var type in types.Where(type => !IsGenerated(type)).Distinct())
        {
            var qualifiedType = type.FullName ?? Name(type);
            if (CarriesConcept(type.Name))
            {
                yield return qualifiedType;
            }

            foreach (var member in Members(type))
            {
                var shortName = member[(member.LastIndexOf('.') + 1)..];
                if (CarriesConcept(shortName))
                {
                    yield return $"{qualifiedType}.{member}";
                }
            }
        }
    }

    internal static IEnumerable<Type> DeclaredTypes(IEnumerable<Assembly> assemblies) =>
        assemblies.SelectMany(assembly => assembly.GetTypes()).Where(type => !IsGenerated(type));

    // The types the source declares; what the compiler generates in one is read as the type's own (Strings).
    private static IEnumerable<Type> HostTypes() => DeclaredTypes(Host);

    private static bool IsGenerated(Type type) =>
        type.Name.Contains('<') || type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false);

    // A member by the name its source declares: a property, not its accessors; no nested types (counted as types) or
    // compiler-generated members.
    private static IEnumerable<string> Members(Type type) =>
        type.GetMembers(Declared)
            .Where(member => !member.Name.Contains('<') && !member.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), inherit: false))
            .Where(member => member is not Type and not MethodInfo { IsSpecialName: true })
            .SelectMany(member => member is MethodBase method
                ? method.GetParameters().Select(parameter => parameter.Name ?? string.Empty).Prepend(member.Name)
                : [member.Name])
            .Distinct(StringComparer.Ordinal);

    // The strings a type spells: its constants and the literals its code loads, those of its lambdas, iterators and
    // async methods among them, which the compiler places in nested types of its own.
    private static IEnumerable<string> Strings(Type type) =>
        type.GetFields(Declared)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .Concat(ArchitectureSymbolAssertions.ExecutableMembers(type).SelectMany(ArchitectureSymbolAssertions.LoadedStrings))
            .Concat(type.GetNestedTypes(Declared).Where(IsGenerated).SelectMany(Strings));

    private static string Name(Type type) => type.DeclaringType is { } outer ? $"{Name(outer)}+{type.Name}" : type.Name;

    private static bool CarriesConcept(string name)
    {
        var words = Regex.Matches(name, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])|[0-9]+")
            .Select(word => word.Value.ToLowerInvariant())
            .ToArray();
        return Concepts.Any(concept => Enumerable.Range(0, Math.Max(0, words.Length - concept.Length + 1))
            .Any(start => concept.Select((word, index) => words[start + index] == word || words[start + index] == word + "s").All(match => match)));
    }
}
