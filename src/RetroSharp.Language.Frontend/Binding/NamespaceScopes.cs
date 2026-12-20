using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// The names a file of a program with namespaces sees (<see cref="NamespaceCoinage"/>), innermost first, each level a
/// scope around the program's top-level scope. A file is on one of two sides (<see cref="NamespaceCoinage.Authored"/>):
/// the author's, or a library's, which sees no declaration of the author's but through <c>global::</c>, as a C# library
/// does not see its consumer. For a file of the author's with a namespace:
/// 1. its own namespace and then each one around it, nearest first, with every declaration there;
/// 2. the globals of the author's files with a namespace, which are one name for the whole program;
/// 3. the namespaces the file's <c>using</c> directives open;
/// 4. the first names of paths into the author's namespaces (<see cref="NameBinder.Scope.Starts"/>), so the author's
///    folder <c>hud/</c> starts <c>Hud.Rows</c> before any later name of that spelling; a start is taken only for a path
///    whose next name its namespace declares (<see cref="Reaches"/>), so a game rooted at <c>Game</c> still calls
///    Portable2D's <c>Game.Run</c>;
/// 5. the declarations of the files without a namespace;
/// 6. the roots (<see cref="NamespaceCoinage.Roots"/>), which every file opens, as an import opens its library;
/// 7. the top-level scope, which knows every declaration by its internal name.
/// A library's file with a namespace has levels 1, 2 (the libraries' globals), 3, 6 and 7, each with the libraries'
/// declarations only; a file without a namespace has the declarations of the files without one, its usings, 6 and 7.
/// A namespace inside or beside the file's own one is not seen without a <c>using</c>, as in C#. At each level a name
/// enters only for a kind whose declarations there have one internal name, values, types and calls apart, and a value
/// before a type. A path may start with a namespace where no scope has its name (<see cref="Root"/>), found as C# finds
/// one: inside the file's own namespace, then inside each namespace around it, then as written, then inside the
/// namespaces the file opens and the roots, which, unlike C#'s, also open the namespaces inside them; a library's file
/// and a file without a namespace start none of the author's.
/// </summary>
internal sealed class NamespaceScopes
{
    private readonly NameBinder.Scope topLevel;
    private readonly IReadOnlyList<NamespacedDeclaration> declarations;
    private readonly IReadOnlyDictionary<SourceFile, (string Name, IReadOnlyList<string> Path, IReadOnlyList<string> Opens)> files;
    private readonly (string Name, IReadOnlyList<string> Path, IReadOnlyList<string> Opens) namespaceless;
    private readonly IReadOnlySet<SourceFile> authored;
    private readonly Side all;
    private readonly Side libraries;
    private readonly Dictionary<SourceFile, NameBinder.Scope> chains = new();
    private readonly IReadOnlyList<string> roots;
    private NameBinder.Scope? global;

    public NamespaceScopes(ProgramSyntax program, NamespaceCoinage coinage, NameBinder.Scope topLevel)
    {
        this.topLevel = topLevel;
        declarations = coinage.Declarations;
        authored = coinage.Authored;
        files = Files(program).ToDictionary(
            file => file.Key,
            file => (file.Value.Name, file.Value.Path, (IReadOnlyList<string>)file.Value.Usings
                .Select(directive => string.Join(".", directive.Path.Select(NamespaceCoinage.NormalizeSegment)))
                .Distinct(StringComparer.Ordinal)
                .ToList()));
        roots = coinage.Roots;
        namespaceless = ("", [], []);
        all = SideOf(_ => true);
        libraries = SideOf(document => !authored.Contains(document));
    }

    // The declarations a side sees and the namespaces they and its files are in.
    private sealed record Side(IReadOnlyList<NamespacedDeclaration> Declarations, IReadOnlyList<string> Known);

    private Side SideOf(Func<SourceFile, bool> sees)
    {
        var seen = declarations.Where(declaration => declaration.Node.Span.Document is not { } document || sees(document)).ToList();
        return new Side(seen, seen.Select(declaration => declaration.Namespace)
            .Concat(files.Where(file => sees(file.Key)).Select(file => file.Value.Name))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList());
    }

    private bool IsAuthored(SourceFile? document) => document is not null && authored.Contains(document);

    // What a file sees: the author's file every declaration, any other file the libraries'.
    private Side SideOf(SourceFile? document) => IsAuthored(document) ? all : libraries;

    /// <summary>The scope the top-level declarations of a file of <paramref name="document"/> find their names from.</summary>
    public NameBinder.Scope ScopeOf(SourceFile? document)
    {
        if (document is null)
        {
            return topLevel;
        }

        if (chains.TryGetValue(document, out var known))
        {
            return known;
        }

        var file = FileOf(document);
        var side = SideOf(document);
        var chain = Level(topLevel, Opened(side, roots));
        if (file.Name.Length == 0)
        {
            chain = Level(Level(chain, Opened(side, file.Opens)), declarations.Where(declaration => declaration.Namespace.Length == 0));
        }
        else
        {
            if (IsAuthored(document))
            {
                chain = Level(chain, declarations.Where(declaration => declaration.Namespace.Length == 0));
                chain = new NameBinder.Scope(chain);
                foreach (var start in AuthoredStarts(file))
                {
                    chain.Starts[start] = new NamespaceSymbol([start]);
                }
            }

            chain = Level(chain, Opened(side, file.Opens));
            chain = Level(chain, side.Declarations.Where(declaration => declaration.Kind == NamespacedKind.Global && declaration.Namespace.Length > 0
                && IsAuthored(declaration.Node.Span.Document) == IsAuthored(document)));
            for (var count = 1; count <= file.Path.Count; count++)
            {
                chain = Level(chain, Opened(side, [string.Join(".", file.Path.Take(count))]));
            }
        }

        return chains[document] = chain;
    }

    // The first names of the paths a file of the author's starts into the author's namespaces, in the forms Root tries:
    // each name of an author's namespace whose names before it are the file's own namespace or one around it, the global
    // namespace, a namespace the file opens or a root.
    private IEnumerable<string> AuthoredStarts(
        (string Name, IReadOnlyList<string> Path, IReadOnlyList<string> Opens) file)
    {
        var prefixes = Enumerable.Range(1, file.Path.Count).Select(count => string.Join(".", file.Path.Take(count)))
            .Append("")
            .Concat(file.Opens)
            .Concat(roots)
            .ToHashSet(StringComparer.Ordinal);
        return files.Where(each => authored.Contains(each.Key)).Select(each => each.Value.Path)
            .SelectMany(path => Enumerable.Range(0, path.Count)
                .Where(count => prefixes.Contains(string.Join(".", path.Take(count))))
                .Select(count => path[count]))
            .Distinct(StringComparer.Ordinal);
    }

    // The declarations of these namespaces a side sees, which share one level, its globals apart.
    private static IEnumerable<NamespacedDeclaration> Opened(Side side, IReadOnlyList<string> namespaces) =>
        side.Declarations.Where(declaration => namespaces.Contains(declaration.Namespace) && declaration.Kind != NamespacedKind.Global);

    /// <summary>The namespace a path's first name starts, in <paramref name="document"/>, or null when it starts none.</summary>
    public NamespaceSymbol? Root(SourceFile? document, string name) => Starts(document, [name]) ? new NamespaceSymbol([name]) : null;

    /// <summary>
    /// The scope of the global namespace, which a name after <c>global::</c> is found in, from any file: the declarations of
    /// the files without a namespace, before the top-level scope.
    /// </summary>
    public NameBinder.Scope Global => global ??= Level(topLevel, declarations.Where(declaration => declaration.Namespace.Length == 0));

    /// <summary>The namespace a path after <c>global::</c> starts, as written from the root, or null when it starts none.</summary>
    public NamespaceSymbol? GlobalRoot(string name) =>
        Starts(null, [name], global: true) ? new NamespaceSymbol([name]) { IsGlobal = true } : null;

    /// <summary>
    /// What a name after a namespace names: a value, else a type, of that namespace, else a longer namespace; for a type
    /// position (<paramref name="isType"/>) only a type or a namespace.
    /// </summary>
    public NameSymbol? Member(SourceFile? document, NamespaceSymbol owner, string name, bool isType)
    {
        var named = Named(document, owner, name);
        var value = isType ? null : One(named, NamespacedKind.Constant) is { } constant ? topLevel.Find(constant) : null;
        var type = One(named, NamespacedKind.Type) is { } typeName ? (isType ? topLevel.FindType(typeName) : topLevel.Find(typeName)) : null;
        var path = owner.Path.Append(name).ToList();
        return value ?? type ?? (Starts(document, path, owner.IsGlobal) ? new NamespaceSymbol(path) { IsGlobal = owner.IsGlobal } : null);
    }

    /// <summary>Whether a path through <paramref name="owner"/> goes on with <paramref name="name"/>: a value, type, function or namespace of it.</summary>
    public bool Reaches(SourceFile? document, NamespaceSymbol owner, string name) =>
        Member(document, owner, name, isType: false) is not null || Functions(document, owner, name) is not null;

    /// <summary>The functions of that name a namespace declares, when they have one internal name.</summary>
    public IReadOnlyList<NameSymbol>? Functions(SourceFile? document, NamespaceSymbol owner, string name) =>
        One(Named(document, owner, name), NamespacedKind.Function) is { } function ? topLevel.FindMethods(function) : null;

    // What a path sees: after 'global::' every declaration, otherwise its file's side.
    private Side Seen(SourceFile? document, bool global) => global ? all : SideOf(document);

    // The declarations of that name in the namespaces the path names at the nearest level that names one.
    private IReadOnlyList<NamespacedDeclaration> Named(SourceFile? document, NamespaceSymbol owner, string name)
    {
        var side = Seen(document, owner.IsGlobal);
        var namespaces = Forms(document, owner.Path, owner.IsGlobal)
            .Select(level => level.Where(side.Known.Contains).ToList())
            .FirstOrDefault(level => level.Count > 0) ?? [];
        return side.Declarations.Where(declaration => declaration.Kind != NamespacedKind.Global && declaration.Name == name && namespaces.Contains(declaration.Namespace)).ToList();
    }

    // The namespaces a path may name, nearest level first: inside the file's own namespace and each one around it, as
    // written, inside the namespaces the file's usings open, which are one level, and inside the roots.
    private IEnumerable<IReadOnlyList<string>> Forms(SourceFile? document, IEnumerable<string> path, bool global = false)
    {
        var written = string.Join(".", path.Select(NamespaceCoinage.NormalizeSegment));
        if (global)
        {
            yield return [written];
            yield break;
        }

        var file = FileOf(document);
        for (var count = file.Path.Count; count > 0; count--)
        {
            yield return [string.Join(".", file.Path.Take(count)) + "." + written];
        }

        yield return [written];
        yield return file.Opens.Select(opened => opened + "." + written).ToList();
        yield return roots.Select(root => root + "." + written).ToList();
    }

    /// <summary>
    /// The namespace, path and using directives of the file of each document a node of <paramref name="program"/> is in:
    /// the file's own document and those it places nodes in (<see cref="NamespaceSyntax.Placed"/>). A file with a
    /// namespace is read in its own document, so no other file places a node there; files without one that place nodes
    /// in one document open together the namespaces each opens.
    /// </summary>
    internal static IReadOnlyDictionary<SourceFile, (string Name, IReadOnlyList<string> Path, IReadOnlyList<UsingSyntax> Usings)> Files(ProgramSyntax program)
    {
        var files = new Dictionary<SourceFile, (string Name, IReadOnlyList<string> Path, IReadOnlyList<UsingSyntax> Usings)>(ReferenceEqualityComparer.Instance);
        foreach (var file in program.Namespaces)
        {
            if (file.Name.Length > 0 && file.Placed.Count > 0)
            {
                throw new InternalCompilerError($"The file of namespace '{file.Name}' places nodes outside its own document.");
            }

            foreach (var document in file.Documents)
            {
                if (!files.TryGetValue(document, out var other))
                {
                    files[document] = (file.Name, file.Path, file.Usings);
                }
                else if (other.Name.Length > 0 || file.Name.Length > 0)
                {
                    throw new InternalCompilerError($"Two files place nodes in '{document.Path}', one of them in a namespace.");
                }
                else
                {
                    files[document] = ("", [], other.Usings.Concat(file.Usings).ToList());
                }
            }
        }

        return files;
    }

    // The file a node of a document is in; a document no file of the program places a node in is a file without a namespace.
    private (string Name, IReadOnlyList<string> Path, IReadOnlyList<string> Opens) FileOf(SourceFile? document) =>
        document is not null && files.TryGetValue(document, out var file) ? file : namespaceless;

    private bool Starts(SourceFile? document, IEnumerable<string> path, bool global = false)
    {
        var known = Seen(document, global).Known;
        return Forms(document, path, global).SelectMany(level => level).Any(form => known.Any(name => name == form || name.StartsWith(form + ".", StringComparison.Ordinal)));
    }

    // The one internal name the declarations of these kinds have, or null when they have none or several.
    private static string? One(IEnumerable<NamespacedDeclaration> named, params NamespacedKind[] kinds) =>
        named.Where(declaration => kinds.Contains(declaration.Kind)).Select(declaration => declaration.InternalName).Distinct(StringComparer.Ordinal).ToList() is [var name] ? name : null;

    private NameBinder.Scope Level(NameBinder.Scope parent, IEnumerable<NamespacedDeclaration> level)
    {
        var scope = new NameBinder.Scope(parent);
        foreach (var named in level.GroupBy(declaration => declaration.Name, StringComparer.Ordinal))
        {
            var values = named.Where(declaration => declaration.Kind is NamespacedKind.Constant or NamespacedKind.Global).Select(declaration => declaration.InternalName).Distinct(StringComparer.Ordinal).ToList();
            var type = One(named, NamespacedKind.Type);
            if (values is [var value] && topLevel.Find(value) is { } valueSymbol)
            {
                scope.Names[named.Key] = valueSymbol;
            }
            else if (values.Count == 0 && type is not null && topLevel.Find(type) is { } typeValue)
            {
                scope.Names[named.Key] = typeValue;
            }

            if (type is not null && topLevel.FindType(type) is { } typeSymbol)
            {
                scope.Types[named.Key] = typeSymbol;
            }

            if (One(named, NamespacedKind.Function) is { } function && topLevel.FindMethods(function) is { } group)
            {
                scope.Methods[named.Key] = group;
            }
        }

        return scope;
    }
}
