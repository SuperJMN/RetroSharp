namespace RetroSharp.Sdk;

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public sealed class SdkProgramIndex
{
    private SdkProgramIndex(
        FunctionSyntax? main,
        ProgramFunctions functions,
        IReadOnlyDictionary<string, EnumSyntax> enums,
        IReadOnlyDictionary<string, StructSyntax> structs,
        IReadOnlyList<DeclarationSymbol> declarations,
        IReadOnlyDictionary<string, UserStorageGroup> storageGroupTypes)
    {
        Main = main;
        Functions = functions;
        Enums = enums;
        Structs = structs;
        Declarations = declarations;
        StorageGroupTypes = storageGroupTypes;
    }

    public FunctionSyntax? Main { get; }

    public ProgramFunctions Functions { get; }

    public IReadOnlyDictionary<string, EnumSyntax> Enums { get; }

    public IReadOnlyDictionary<string, StructSyntax> Structs { get; }

    /// <summary>What the program's declarations are, which a message spells them by.</summary>
    public IReadOnlyList<DeclarationSymbol> Declarations { get; }

    /// <summary>
    /// The group of the storage report each type of the lowered program is in, by its name there: a type a plugin
    /// declares a group for (<see cref="SdkPluginRegistry.StorageGroups"/>) and each specialization that closes one.
    /// </summary>
    public IReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypes { get; }

    /// <summary>
    /// The name in the lowered program of the type a library's descriptor names by its namespace and name as the library's
    /// source writes them (<c>Game.Moves.Repeat</c>), or null when the program declares none or the descriptor names none.
    /// </summary>
    public static string? LoweredType(IEnumerable<DeclarationSymbol> declarations, string? writtenType) =>
        declarations.FirstOrDefault(symbol => symbol.Kind == DeclarationKind.Type
            && string.Equals($"{symbol.Namespace}.{symbol.Name}", writtenType, StringComparison.Ordinal))?.Lowered;

    /// <summary>
    /// Every specialization in <paramref name="declarations"/> that closes the lowered type <paramref name="loweredOwner"/>.
    /// </summary>
    public static IReadOnlyList<DeclarationSymbol> SpecializationsOf(
        IEnumerable<DeclarationSymbol> declarations,
        string loweredOwner) =>
        declarations
            .Where(symbol => symbol.Kind == DeclarationKind.Specialization
                && string.Equals(symbol.Owner, loweredOwner, StringComparison.Ordinal))
            .ToArray();

    public void Require()
    {
        if (Main is null)
        {
            throw LanguageFrontend.MissingEntry();
        }
    }

    /// <summary>
    /// Returns a new index for a rewritten <paramref name="program"/> whose types, declarations and plugin storage
    /// groups are unchanged, rebuilding only <see cref="Main"/> and <see cref="Functions"/>.
    /// </summary>
    public SdkProgramIndex WithProgram(ProgramSyntax program) => new(
        program.Functions.FirstOrDefault(LanguageFrontend.IsEntry),
        LanguageFrontend.FunctionsByName(program),
        Enums,
        Structs,
        Declarations,
        StorageGroupTypes);

    public static SdkProgramIndex Create(ProgramSyntax program, SdkPluginRegistry? plugins = null)
    {
        var main = program.Functions.FirstOrDefault(LanguageFrontend.IsEntry);
        var functions = LanguageFrontend.FunctionsByName(program);
        var enums = program.Enums.ToDictionary(item => item.Name, StringComparer.Ordinal);
        var structs = program.Structs.ToDictionary(item => item.Name, StringComparer.Ordinal);
        return new SdkProgramIndex(
            main,
            functions,
            new ReadOnlyDictionary<string, EnumSyntax>(enums),
            new ReadOnlyDictionary<string, StructSyntax>(structs),
            program.Declarations,
            StorageGroupTypesOf(program.Declarations, (plugins ?? SdkPluginRegistry.Empty).StorageGroups));
    }

    private static ReadOnlyDictionary<string, UserStorageGroup> StorageGroupTypesOf(
        IReadOnlyList<DeclarationSymbol> declarations,
        IReadOnlyDictionary<string, UserStorageGroup> declared)
    {
        var types = new Dictionary<string, UserStorageGroup>(StringComparer.Ordinal);
        foreach (var (writtenType, group) in declared)
        {
            if (LoweredType(declarations, writtenType) is not { } lowered)
            {
                continue;
            }

            types[lowered] = group;
            foreach (var specialization in SpecializationsOf(declarations, lowered))
            {
                types[specialization.Lowered] = group;
            }
        }

        return new ReadOnlyDictionary<string, UserStorageGroup>(types);
    }
}
