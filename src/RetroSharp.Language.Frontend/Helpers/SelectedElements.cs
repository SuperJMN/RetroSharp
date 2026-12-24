namespace RetroSharp.Language.Frontend;

internal static class SelectedElementAnalysis
{
    public static bool IsElementIndexCapture(StatementSyntax statement, out DeclarationSyntax capture)
    {
        if (statement is DeclarationSyntax { CompilerStorage.SelectsElement: true } declaration)
        {
            capture = declaration;
            return true;
        }

        capture = null!;
        return false;
    }

    // Whether a value is a name that reads an index capture (CompilerStorageOrigin.SelectsElement).
    public static bool ReadsCapture(ExpressionSyntax value) => value is IdentifierSyntax { CompilerStorage.SelectsElement: true };

    // A capture can read its index in place when the scope cannot write the index, by the fact of what the scope
    // reads and writes (FunctionEffects), and no helper body can name it on its own: its root is a name that no helper
    // names without binding it, a global a helper writes having the same name in every function. A helper local bound
    // to a fresh name is one, and so is another capture: a body that declares one binds it to a fresh name, and no
    // body names one a call makes. An index in a fixed union's case view shares its bytes with the union's other
    // cases, so any write inside the union counts. A scope that declares a variable of the root's name does not read
    // the index in place: there the name is that variable. The path is returned joined by dots, the name the targets
    // give its storage.
    public static string? InPlaceIndex(
        DeclarationSyntax capture, IReadOnlyList<StatementSyntax> scope, IReadOnlySet<string> freelyNamedRoots, FunctionEffects effects)
    {
        if (!capture.Initialization.HasValue
            || PathOf(capture.Initialization.Value) is not { } path
            || path.Contains(StoragePath.AnyElement)
            || freelyNamedRoots.Contains(path[0]))
        {
            return null;
        }

        var block = new BlockSyntax([.. scope]);
        if (DeclaredNames.VariablesIn(block).Contains(path[0]))
        {
            return null;
        }

        var written = StoragePath.UnionOf(StorageOf(capture.Initialization.Value)) is { } union ? StoragePath.Of(union)! : path;
        return effects.PathsOf(block).MayWrite(written) ? null : string.Join('.', path);
    }

    // The names along the storage a value, an assigned place or an argument names, through a cast too: `slot`,
    // `game.carried` (StoragePath.OfTarget).
    private static IReadOnlyList<string>? PathOf(ISyntax value) => StoragePath.OfTarget(StorageOf(value));

    // What a value reads under its casts, `ref` and argument name.
    private static ISyntax StorageOf(ISyntax value) => value switch
    {
        CastSyntax cast => StorageOf(cast.Expression),
        RefArgumentSyntax reference => StorageOf(reference.Target),
        NamedArgumentSyntax named => StorageOf(named.Expression),
        _ => value,
    };
}
