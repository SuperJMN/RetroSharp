namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Parser;

/// <summary>The program's tile kinds in code order, the first standing for no kind, and the kinds it collects.</summary>
internal sealed record SdkTileKinds(IReadOnlyList<string> Kinds, IReadOnlyDictionary<int, SourceSpan> Collected);

/// <summary>
/// Game-defined tile kinds (#1442, #2717). The game declares its kinds as <c>enum TileKind { None, ... }</c>: <c>None</c>
/// first, then up to 31 kinds of its own, each worth its position, which a world cell keeps in bits 3..7 of its flags
/// byte. The enum is the one whose author's name is <c>TileKind</c> in the bind's declarations, in whatever namespace.
/// The kinds the program collects (#1444) are those its <c>Scene.Collect</c> operations read, each the constant the
/// language folded the call's kind to: the scene import numbers each world's cells of those kinds.
/// </summary>
internal static class SdkTileKindBinder
{
    private const string EnumName = "TileKind";
    private const string NoKind = "None";
    private const int MaxKinds = 31;

    /// <summary>
    /// The kinds of the program and those it collects: <paramref name="written"/> are the collects of every arm, each
    /// checked against the kinds, and <paramref name="compiled"/> those of the code the targets compile, which the
    /// program collects (#2880).
    /// </summary>
    public static SdkTileKinds Bind(
        SdkProgramIndex index,
        IEnumerable<SdkCollectWorldTilesCall> written,
        IEnumerable<SdkCollectWorldTilesCall> compiled)
    {
        var kinds = Kinds(index);
        foreach (var collect in written)
        {
            if (kinds.Count == 0)
            {
                throw Diagnostics.Error(collect.KindSpan, DiagnosticCodes.SdkArgumentOutOfRange,
                    $"Scene.Collect collects the tiles of one of the game's tile kinds, and the game declares none; declare them as 'enum {EnumName} {{ {NoKind}, Coin }}' and give each coin tile its kind with a 'kind' property in Tiled.");
            }

            if (collect.KindCode <= 0 || collect.KindCode >= kinds.Count)
            {
                var kind = collect.KindCode == 0 ? $"{NoKind}, the kind of a tile without one" : $"{collect.KindCode}, which enum {EnumName} does not declare";
                var declared = kinds.Count == 1 ? $"it declares none besides {NoKind}" : $"its kinds are {string.Join(", ", kinds.Skip(1))}";
                throw Diagnostics.Error(collect.KindSpan, DiagnosticCodes.SdkArgumentOutOfRange,
                    $"Scene.Collect collects tiles of kind {kind}; {declared}.");
            }
        }

        // Preserve enum order for the runtime and the first call of each kind for import diagnostics.
        var collected = new SortedDictionary<int, SourceSpan>();
        foreach (var collect in compiled)
        {
            collected.TryAdd(collect.KindCode, collect.Span);
        }

        return new SdkTileKinds(kinds, collected);
    }

    // enum TileKind { None, A, B }: the members in order, None first, each worth its position.
    private static IReadOnlyList<string> Kinds(SdkProgramIndex index)
    {
        var declared = index.Declarations
            .Where(symbol => symbol.Kind == DeclarationKind.Type && symbol.Name == EnumName)
            .Select(symbol => index.Enums.GetValueOrDefault(symbol.Lowered))
            .OfType<EnumSyntax>()
            .ToArray();
        if (declared.Length == 0)
        {
            return [];
        }

        if (declared.Length > 1)
        {
            throw Error(declared[1], $"the game declares more than one enum {EnumName}; declare one.");
        }

        var members = declared[0].Members;
        if (members.FirstOrDefault(member => member.Value.HasValue) is { } valued)
        {
            throw Error(valued, $"enum {EnumName} lists its kinds by name only, as 'enum {EnumName} {{ {NoKind}, Mud, Spring }}': each kind's code is its position, which Tiled maps store, so a kind takes no value of its own.");
        }

        if (members.Count == 0 || members[0].Name != NoKind)
        {
            throw Error(members.Count == 0 ? declared[0] : members[0],
                $"enum {EnumName} starts with '{NoKind}', the kind of a tile without one, as 'enum {EnumName} {{ {NoKind}, {(members.Count == 0 ? "Mud" : members[0].Name)} }}'.");
        }

        if (members.Count - 1 > MaxKinds)
        {
            throw Error(members[MaxKinds + 1], $"enum {EnumName} declares {members.Count - 1} kinds besides {NoKind}; a scene tile keeps its kind in 5 bits of its flags byte, so a game has at most {MaxKinds}.");
        }

        return members.Select(member => member.Name).ToArray();
    }

    private static CompilerDiagnosticException Error(Syntax node, string message) =>
        Diagnostics.Error(node.Span, Portable2DDiagnosticCodes.SdkDeclarationForm, message);
}
