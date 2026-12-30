using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

namespace RetroSharp.LanguageServer;

/// <summary>A name that fits where the cursor is: a declaration, or a keyword or built-in type when <see cref="Declaration"/> is null.</summary>
/// <param name="Rank">How near the scope the name comes from is, so editors list it first: 0 for locals, parameters and
/// members after a dot, 1 for members of the enclosing type, 2 for top-level declarations and 3 for keywords.</param>
/// <param name="Detail">For a keyword, whether it is a keyword or a built-in type.</param>
public sealed record CompletionCandidate(string Name, int Rank, Declaration? Declaration, string? Detail = null);

/// <summary>An overload of a call with the parameters its argument list fills.</summary>
/// <param name="Parameters">The parameters written between the parentheses: a receiver before the dot is not among
/// them.</param>
/// <param name="ActiveParameter">The parameter the argument under the cursor fills, or -1 when the overload has none for it.</param>
public sealed record CallSignature(Declaration Function, IReadOnlyList<Declaration> Parameters, int ActiveParameter);

/// <summary>The overloads of the call around a position and the active one.</summary>
public sealed record CallSignatures(IReadOnlyList<CallSignature> Signatures, int ActiveSignature);

/// <summary>
/// The files of a layout bound together as the compiler's front binds them: the library files and then the program's, as
/// the compilation joins them, each as its own tree, syntax errors included, in the namespace the layout gives it, and
/// bound through those namespaces (<see cref="NamespaceCoinage.Bind"/>), so two types of one name in two namespaces are
/// two symbols. It answers which symbol a name of a file names or declares, where each symbol is declared and named,
/// which names fit at a position and which call holds it.
/// </summary>
internal sealed class BoundWorkspace
{
    private static readonly HashSet<string> BuiltInTypes = new(["void", "u8", "i8", "u16", "i16", "bool", "string", "ptr"], StringComparer.Ordinal);

    /// <summary>The words of the grammar, which the lexer never reads as names.</summary>
    private static readonly IReadOnlyList<string> Keywords = LanguageKeywords.All
        .Where(word => char.IsAsciiLetter(word[0]))
        .Order(StringComparer.Ordinal)
        .ToArray();

    private readonly IReadOnlyList<SourceDocument> documents;
    private readonly IReadOnlyList<IReadOnlyList<string>> namespaces;
    private readonly IReadOnlyList<string> roots;
    private readonly IReadOnlyList<string> authored;
    private readonly Dictionary<SourceFile, int> order = new(ReferenceEqualityComparer.Instance);
    private readonly ProgramSyntax program;
    private readonly NameBinding binding;
    private readonly IReadOnlyList<Name> names;

    /// <summary>The coined declarations' internal names, which the author never writes, so completion never offers them.</summary>
    private readonly HashSet<string> internalNames;

    /// <param name="documents">The layout's files, in the compilation's order.</param>
    /// <param name="layout">The layout that gives each file its namespace and the roots every file opens.</param>
    public BoundWorkspace(IReadOnlyList<SourceDocument> documents, WorkspaceLayout layout)
    {
        this.documents = documents;
        namespaces = NamespacesOf(documents, layout);
        roots = layout.NamespaceRoots;
        authored = layout.SourcePaths;
        foreach (var document in documents)
        {
            order[document.Tree.File] = order.Count;
        }

        var trees = documents.Zip(namespaces, (document, name) => document.Tree with { Namespace = name }).ToArray();
        var coinage = NamespaceCoinage.Coin(new RetroSharp.Parser.RetroSharpParser().ParseRecovering(trees).Program, roots,
            documents.Where(document => authored.Contains(document.Path)).Select(document => document.Tree.File).ToHashSet());
        program = coinage.Program;
        binding = coinage.Bind();
        internalNames = coinage.Declarations.Where(declaration => declaration.Coined).Select(declaration => declaration.InternalName).ToHashSet(StringComparer.Ordinal);
        var declarations = binding.Symbols.SelectMany(symbol =>
            symbol.Declarations.Select(declaration => new Name(declaration.Name, symbol, IsDeclaration: true)));
        var references = binding.References.Select(reference => new Name(NameOf(reference.Key), reference.Value, IsDeclaration: false));
        names = declarations.Concat(references)
            .Where(name => name.Location.Document is { } file && order.ContainsKey(file))
            .DistinctBy(name => (name.Location, name.Symbol))
            .OrderBy(name => order[name.Location.Document!])
            .ThenBy(name => name.Location.Start)
            .ToArray();
    }

    /// <summary>Whether these are the files, as parsed, and the namespaces this workspace was bound from.</summary>
    public bool Binds(IReadOnlyList<SourceDocument> files, WorkspaceLayout layout) =>
        documents.SequenceEqual(files) && roots.SequenceEqual(layout.NamespaceRoots, StringComparer.Ordinal) && authored.SequenceEqual(layout.SourcePaths)
        && namespaces.Zip(NamespacesOf(files, layout)).All(pair => pair.First.SequenceEqual(pair.Second, StringComparer.Ordinal));

    private static IReadOnlyList<IReadOnlyList<string>> NamespacesOf(IReadOnlyList<SourceDocument> files, WorkspaceLayout layout) =>
        files.Select(document => layout.Namespaces.GetValueOrDefault(document.Path) ?? []).ToArray();

    /// <summary>
    /// The symbol whose name, as declared or named, is written at <paramref name="position"/> of the file; the column right
    /// after a name still counts. Null where the bind names no one symbol.
    /// </summary>
    public NameSymbol? SymbolAt(string path, TextPosition position) =>
        Document(path) is { } document && document.OffsetOf(position) is var offset
            ? names.FirstOrDefault(name => ReferenceEquals(name.Location.Document, document.Tree.File) &&
                name.Location.Start <= offset && offset <= name.Location.Start + name.Location.Length)?.Symbol
            : null;

    /// <summary>Where the symbol is declared and, unless only declarations are asked for, named, in the files' order.</summary>
    public IEnumerable<(string Path, TextRange Range)> LocationsOf(NameSymbol symbol, bool declarations, bool references) =>
        names.Where(name => ReferenceEquals(name.Symbol, symbol) && (name.IsDeclaration ? declarations : references))
            .Select(name => (name.Location.Document!.Path, TextRange.Of(name.Location)));

    /// <summary>
    /// What the files show of the symbol's declarations: their signatures, documentation and kinds, each the declaration
    /// the file declares at the symbol's name.
    /// </summary>
    public IEnumerable<Declaration> DeclarationsOf(NameSymbol symbol) =>
        symbol.Declarations.Select(declaration => Shown(declaration.Name)).OfType<Declaration>();

    /// <summary>The names the file declares or names, in source order, each with the first declaration it shows.</summary>
    public IEnumerable<(TextRange Range, Declaration Declaration, bool IsDeclaration)> NamesIn(string path) =>
        names.Where(name => name.Location.Document!.Path == path)
            .Select(name => (TextRange.Of(name.Location), Declaration: DeclarationsOf(name.Symbol).FirstOrDefault(), name.IsDeclaration))
            .Where(name => name.Declaration is not null)
            .Select(name => (name.Item1, name.Declaration!, name.IsDeclaration));

    /// <summary>
    /// The names that fit at <paramref name="position"/>, nearest scope first and each name once, the nearest hiding the
    /// others. After a dot, as the tree reads it, they are the members of what precedes it (<see cref="NameBinding.MembersOf"/>); elsewhere the names
    /// the bind sees there (<see cref="NameBinding.NamesAt"/>), then the keywords. Nothing is offered in a comment or a
    /// literal, nor in text the parser skipped. A name no file declares is not offered.
    /// </summary>
    public IReadOnlyList<CompletionCandidate> CompletionsAt(string path, TextPosition position)
    {
        if (Document(path) is not { } document || document.IsInCommentOrLiteral(position))
        {
            return [];
        }

        var file = document.Tree.File;
        var at = NamePosition(document, position);
        if (program.NodesAt(file, at).Any(node => node is SkippedSyntax))
        {
            return [];
        }

        var (anchor, end) = LeftToken(document, position);
        if (anchor >= 0 && program.NodesAt(file, anchor).LastOrDefault() is { } node
            && MemberTarget(node) is { } target && end <= node.NameSpan.Start + node.NameSpan.Length)
        {
            return Candidates(binding.MembersOf(target), _ => 0).ToArray();
        }

        return Candidates(binding.NamesAt(file, at).DistinctBy(name => name.Name, StringComparer.Ordinal), Rank)
            .Concat(Keywords.Select(keyword => new CompletionCandidate(keyword, 3, null, BuiltInTypes.Contains(keyword) ? "built-in type" : "keyword")))
            .ToArray();
    }

    /// <summary>
    /// The overloads of the innermost call whose argument list holds <paramref name="position"/>, as the tree reads it, or
    /// null outside one. They are the declarations of the function the bind names, or of each it may name. The active
    /// parameter is the one a named argument names, else the one the argument under the cursor fills.
    /// </summary>
    public CallSignatures? SignaturesAt(string path, TextPosition position)
    {
        if (Document(path) is not { } document || LeftToken(document, position) is not (>= 0 and var anchor, var cursor))
        {
            return null;
        }

        var call = program.NodesAt(document.Tree.File, anchor).LastOrDefault(node => node is FunctionCall or QualifiedCallSyntax && Holds(node, cursor));
        if (call is null)
        {
            return null;
        }

        var chosen = binding.SymbolOf(call) ?? binding.MemberOf(call);
        var functions = binding.CandidatesOf(call) is { Count: > 0 } group ? group : chosen is null ? [] : [chosen];
        var onValue = call is QualifiedCallSyntax qualified && binding.SymbolOf(qualified.Receiver)?.Kind is not (NameSymbolKind.Type or NameSymbolKind.Namespace);
        var overloads = (from function in functions
                         from declaration in function.Declarations
                         let shown = Signature(call, declaration.Node, onValue, cursor)
                         where shown.HasValue
                         select (shown.Value.Signature, shown.Value.Fits, Chosen: function == chosen)).ToArray();
        if (overloads.Length == 0)
        {
            return null;
        }

        var fitting = Array.FindIndex(overloads, overload => overload.Chosen && overload.Fits);
        if (fitting < 0)
        {
            fitting = Array.FindIndex(overloads, overload => overload.Fits);
        }

        return new CallSignatures(overloads.Select(overload => overload.Signature).ToArray(), Math.Max(0, fitting));
    }

    // An overload of the call, and whether the argument under the cursor fits it: its parameters lined up with the
    // arguments written between the parentheses. A value written before them (a call on a value, an explicit receiver) takes
    // the implicit receiver of an instance method the bind looks up through it or offers as a candidate, or else the
    // function's first parameter, its 'this' one. A function form of an instance method ('Move(actor, 3)'),
    // which the bind names by its first argument or among the call's candidates, has its receiver as that argument,
    // which takes no parameter. A bare call the bind names on the receiver passes it as a value before the parentheses.
    private (CallSignature Signature, bool Fits)? Signature(Syntax call, Syntax declaration, bool onValue, int cursor)
    {
        var (function, parameters) = declaration switch
        {
            FunctionSyntax method => (Shown(method.NameSpan), (IReadOnlyList<ParameterSyntax>)method.Parameters),
            InterfaceMethodSyntax method => (Shown(method.NameSpan), method.Parameters.ToList()),
            _ => (null, []),
        };
        if (function is null)
        {
            return null;
        }

        var instanceMethod = declaration is InterfaceMethodSyntax || (declaration is FunctionSyntax written && program.Aggregates.Any(source => source.InstanceMethods.Contains(written)));
        var (arguments, valueBefore) = call switch
        {
            FunctionCall { HasExplicitReceiver: true } explicitCall => (explicitCall.Parameters.Skip(1).ToList(), true),
            FunctionCall plain => (plain.Parameters.ToList(), binding.IsOnReceiver(plain)),
            QualifiedCallSyntax qualified => (qualified.Parameters.ToList(), onValue),
            _ => ([], false),
        };
        if (valueBefore && !instanceMethod)
        {
            parameters = parameters.Skip(1).ToList();
        }
        else if (call is FunctionCall && !valueBefore && instanceMethod)
        {
            arguments = arguments.Skip(1).ToList();
        }

        var shown = parameters.Select(parameter => Shown(parameter.NameSpan)).OfType<Declaration>().ToList();
        var named = arguments.FirstOrDefault(argument => argument is NamedArgumentSyntax && Holds(argument, cursor, unclosed: true)) as NamedArgumentSyntax;
        var active = named is not null
            ? parameters.ToList().FindIndex(parameter => parameter.Name == named.Name)
            : arguments.FindIndex(argument => argument.Span.Start + argument.Span.Length >= cursor) is var index and >= 0 ? index : arguments.Count;
        var fits = active >= 0 && active < shown.Count;
        return (new CallSignature(function, shown, fits ? active : -1), fits || (shown.Count == 0 && arguments.Count == 0));
    }

    // The target of a member access, a qualified call or a call on an explicit receiver: what the member is looked up in.
    private static ExpressionSyntax? MemberTarget(Syntax node) => node switch
    {
        MemberAccessSyntax access => access.Target,
        QualifiedCallSyntax call => call.Receiver,
        FunctionCall { HasExplicitReceiver: true } call => call.Parameters.First(),
        _ => null,
    };

    // A call's argument list holds the cursor after its name and its written type arguments, and before its ')', or up to
    // where the text stops for a call the source leaves unclosed.
    private static bool Holds(Syntax call, int cursor)
    {
        var start = call.NameSpan.Start + call.NameSpan.Length;
        var typeArguments = call switch
        {
            FunctionCall function => function.WrittenTypeArguments,
            QualifiedCallSyntax qualified => qualified.WrittenTypeArguments,
            _ => [],
        };
        foreach (var argument in typeArguments.Where(argument => argument.Type is not null))
        {
            start = Math.Max(start, argument.Type!.Span.Start + argument.Type.Span.Length);
        }

        var unclosed = call is FunctionCall { IsUnclosed: true } or QualifiedCallSyntax { IsUnclosed: true };
        return cursor > start && Holds(call, cursor, unclosed);
    }

    private static bool Holds(Syntax node, int cursor, bool unclosed) =>
        node.Span.Start <= cursor && (unclosed ? cursor <= node.Span.Start + node.Span.Length : cursor < node.Span.Start + node.Span.Length);

    // The token on the cursor's left, as Roslyn's FindTokenOnLeftOfPosition: the one that holds the position or ends before
    // it, by its start, which locates the nodes, and its end, the cursor that the bounds of a call or a name compare to.
    // A token the parser's repair conjures sits right after the token before it, so a call the text leaves unclosed ends there.
    private static (int Start, int End) LeftToken(SourceDocument document, TextPosition position) =>
        document.TokenBefore(position) is var index and >= 0 && document.Tokens[index] is var token
            ? (token.StartIndex, Math.Min(token.StopIndex + 1, document.OffsetOf(position)))
            : (-1, -1);

    // Where the names a name written at the cursor sees are looked up: the start of the name the cursor touches, which
    // a scope that ends with that name (an expression body, a switch arm) still holds; elsewhere the cursor itself, which
    // a block closed before it no longer holds.
    private static int NamePosition(SourceDocument document, TextPosition position)
    {
        var cursor = document.OffsetOf(position);
        return document.TokenBefore(position) is var index and >= 0 && document.Tokens[index] is { Type: RetroSharpLexer.IDENTIFIER } name
            && name.StopIndex + 1 >= cursor
                ? name.StartIndex
                : cursor;
    }

    // Each name with the declaration the files show for its symbol; a name whose symbol no file declares is not offered,
    // nor the internal name of a declaration its namespace names.
    private IEnumerable<CompletionCandidate> Candidates(IEnumerable<VisibleName> found, Func<Declaration, int> rank) =>
        found.Where(name => !internalNames.Contains(name.Name))
            .Select(name => (name.Name, Declaration: DeclarationsOf(name.Symbol).FirstOrDefault()))
            .Where(name => name.Declaration is not null)
            .Select(name => new CompletionCandidate(name.Name, rank(name.Declaration!), name.Declaration));

    private static int Rank(Declaration declaration) => declaration.IsLocal ? 0 : declaration.Container is not null ? 1 : 2;

    // A reference is written at the name its node names; an identifier is its own name.
    private static SourceSpan NameOf(Syntax node) => node is IdentifierSyntax or IdentifierLValue ? node.Span : node.NameSpan;

    private SourceDocument? Document(string path) => documents.FirstOrDefault(document => document.Path == path);

    // The declaration a file shows at a name.
    private Declaration? Shown(SourceSpan name) =>
        documents.FirstOrDefault(document => ReferenceEquals(document.Tree.File, name.Document))?.Declarations
            .FirstOrDefault(shown => shown.NameRange == TextRange.Of(name));

    private sealed record Name(SourceSpan Location, NameSymbol Symbol, bool IsDeclaration);
}
