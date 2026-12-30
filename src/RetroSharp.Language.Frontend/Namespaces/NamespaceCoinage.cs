using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>What a top-level declaration is, for the names a namespace holds.</summary>
public enum NamespacedKind
{
    Type,
    Function,
    Constant,

    /// <summary>A global (a top-level variable, such as a resource): never coined, one name for the whole program.</summary>
    Global,
}

/// <summary>
/// A top-level declaration as its author wrote it, in the namespace of its file (empty for a file without one), and as
/// the program names it: the name is coined when the declaration's namespace gives it, and otherwise is the one written.
/// </summary>
public sealed record NamespacedDeclaration(Syntax Node, NamespacedKind Kind, string Keyword, string Namespace, string Name, string InternalName, bool Coined)
{
    public bool IsDeclaredAs(NamespacedDeclaration other) => Namespace == other.Namespace && Name == other.Name;

    /// <summary>The declaration in the author's words, with its namespace when it has one.</summary>
    public string Described()
    {
        var named = Kind == NamespacedKind.Type ? $"'{Keyword} {Name}'" : $"{Keyword} '{Name}'";
        return Namespace.Length > 0 ? $"{named} in namespace '{Namespace}'" : named;
    }

    /// <summary>Where a diagnostic about the declaration goes: from its start through its name.</summary>
    public SourceSpan Span => Node.NameSpan.Document is null
        ? Node.Span
        : Node.Span with { Length = Node.NameSpan.Start + Node.NameSpan.Length - Node.Span.Start };
}

/// <summary>Two declarations of one kind that would be compiled under one name, at the later one.</summary>
public sealed record CoinedNameCollision(NamespacedDeclaration At, string Code, string Message);

/// <summary>
/// The lowering that gives each top-level declaration of a file with a namespace its internal name, the namespace's
/// names joined by '_' before its own, as <c>Game_Level_Board</c> for <c>Board</c> in <c>Game.Level</c>: types of every
/// kind, functions except the entry point <c>Main</c>, externs, constants and const arrays. A global keeps its name. The
/// coined declaration is the parser's node under the new name, with everything else it read
/// (<see cref="DeclarationNames.WithName"/>), and the program records the author's name and namespace of each type and
/// function in a namespace among its <see cref="ProgramSyntax.Declarations"/>. The bind then finds a name a file writes
/// through its namespace (<see cref="NameBinding"/>), and <see cref="Lower"/> writes each coined name into the tree.
/// </summary>
public sealed class NamespaceCoinage
{
    private readonly IReadOnlyDictionary<Syntax, string> coined;

    private NamespaceCoinage(ProgramSyntax program, IReadOnlyList<NamespacedDeclaration> declarations, IReadOnlyList<string> roots, IReadOnlySet<SourceFile> authored)
    {
        Program = program;
        Declarations = declarations;
        Roots = roots;
        Authored = authored;
        coined = declarations.Where(declaration => declaration.Coined)
            .ToDictionary<NamespacedDeclaration, Syntax, string>(declaration => declaration.Node, declaration => declaration.InternalName, ReferenceEqualityComparer.Instance);
    }

    /// <summary>The program with its declarations under their internal names.</summary>
    public ProgramSyntax Program { get; }

    /// <summary>Every top-level declaration, file by file in the program's order, each file's types first, in source order.</summary>
    public IReadOnlyList<NamespacedDeclaration> Declarations { get; }

    /// <summary>The namespaces every file opens after those its <c>using</c> directives open, as an import opens its library.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>
    /// The documents of the author's files, whose names a library's file never sees but through <c>global::</c>
    /// (<see cref="NamespaceScopes"/>); every other file is a library's.
    /// </summary>
    public IReadOnlySet<SourceFile> Authored { get; }

    /// <summary>The internal name of a declaration named <paramref name="name"/> in <paramref name="namespaceName"/>.</summary>
    public static string InternalName(string namespaceName, string name) =>
        namespaceName.Length == 0 ? name : namespaceName.Replace('.', '_') + "_" + name;

    /// <summary>A namespace's name as written in a path or a <c>using</c>, spelled as the layout spells a folder: <c>level-art</c> is <c>LevelArt</c>.</summary>
    public static string NormalizeSegment(string segment)
    {
        var parts = segment
            .Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => char.ToUpperInvariant(part[0]) + part[1..])
            .ToArray();
        return NormalizeIdentifier(parts.Length == 0 ? segment : string.Concat(parts));
    }

    /// <summary>A name made an identifier: its letters and digits, never empty, never starting with a digit.</summary>
    public static string NormalizeIdentifier(string value)
    {
        var filtered = new string(value.Where(char.IsLetterOrDigit).ToArray());
        if (string.IsNullOrEmpty(filtered))
        {
            return "_";
        }

        return char.IsLetter(filtered[0]) || filtered[0] == '_' ? filtered : "_" + filtered;
    }

    /// <summary>
    /// Coins the declarations of every file of <paramref name="program"/> whose namespace (<see cref="ProgramSyntax.Namespaces"/>)
    /// is not empty; every file opens <paramref name="roots"/>, and <paramref name="authored"/> are the documents of the
    /// author's files (<see cref="Authored"/>).
    /// </summary>
    public static NamespaceCoinage Coin(ProgramSyntax program, IReadOnlyList<string> roots, IReadOnlySet<SourceFile> authored)
    {
        var namespaces = program.Namespaces.ToDictionary(file => file.Document);
        string NamespaceOf(Syntax node) => node.Span.Document is { } document && namespaces.TryGetValue(document, out var file) ? file.Name : "";

        var declarations = new List<NamespacedDeclaration>();
        var renamed = new Dictionary<Syntax, Syntax>(ReferenceEqualityComparer.Instance);
        T Coin<T>(T node, string name, NamespacedKind kind, string keyword, bool coins) where T : Syntax
        {
            var namespaceName = NamespaceOf(node);
            var coined = coins && namespaceName.Length > 0;
            var declared = coined ? node.WithName(InternalName(namespaceName, name)) : node;
            renamed[node] = declared;
            declarations.Add(new NamespacedDeclaration(declared, kind, keyword, namespaceName, name, coined ? InternalName(namespaceName, name) : name, coined));
            return declared;
        }

        // File by file, in the program's order; each file's types in source order, so a repeated type name is reported at
        // the later declaration.
        var types = program.Aggregates.Select(type => ((Syntax)type, type.Name, type.DeclarationKind.Keyword()))
            .Concat(program.Structs.Select(type => ((Syntax)type, type.Name, "struct")))
            .Concat(program.Enums.Select(type => ((Syntax)type, type.Name, "enum")))
            .Concat(program.Interfaces.Select(type => ((Syntax)type, type.Name, "interface")))
            .Concat(program.Unions.Select(type => ((Syntax)type, type.Name, "union")))
            .Concat(program.TypeAliases.Select(type => ((Syntax)type, type.Name, "type")))
            .ToList();
        var files = program.Namespaces.Select(file => (SourceFile?)file.Document)
            .Concat(types.Select(type => type.Item1.Span.Document))
            .Concat(program.Functions.Select(function => function.Span.Document))
            .Concat(program.Constants.Select(constant => constant.Span.Document))
            .Concat(program.TopLevelDeclarations.Select(declaration => declaration.Span.Document))
            .Distinct()
            .ToList();
        foreach (var file in files)
        {
            foreach (var (node, name, keyword) in types.Where(type => type.Item1.Span.Document == file).OrderBy(type => type.Item1.Span.Start))
            {
                Coin(node, name, NamespacedKind.Type, keyword, coins: true);
            }

            foreach (var function in program.Functions.Where(function => function.Span.Document == file).OrderBy(function => function.IsExtern ? 1 : 0))
            {
                Coin(function, function.Name, NamespacedKind.Function, "function", coins: function.IsExtern || function.Name != "Main");
            }

            foreach (var constant in program.Constants.Where(constant => constant.Span.Document == file))
            {
                Coin(constant, constant.Name, NamespacedKind.Constant, "constant", coins: true);
            }

            foreach (var declaration in program.TopLevelDeclarations.Where(declaration => declaration.Span.Document == file))
            {
                Coin(declaration, declaration.Name, declaration.IsConstArray ? NamespacedKind.Constant : NamespacedKind.Global, declaration.IsConstArray ? "constant" : "global", coins: declaration.IsConstArray);
            }
        }

        T Renamed<T>(T node) where T : Syntax => (T)renamed.GetValueOrDefault(node, node);
        var coinedProgram = program.With(
            typeAliases: program.TypeAliases.Select(Renamed).ToList(),
            constants: program.Constants.Select(Renamed).ToList(),
            enums: program.Enums.Select(Renamed).ToList(),
            interfaces: program.Interfaces.Select(Renamed).ToList(),
            unions: program.Unions.Select(Renamed).ToList(),
            structs: program.Structs.Select(Renamed).ToList(),
            topLevelDeclarations: program.TopLevelDeclarations.Select(Renamed).ToList(),
            functions: program.Functions.Select(Renamed).ToList(),
            // Each type and function in a namespace, once under its internal name, with its author's name and namespace,
            // which every message that names it reads.
            declarations: [.. program.Declarations, .. declarations
                .Where(declaration => declaration.Namespace.Length > 0 && declaration.Kind is NamespacedKind.Type or NamespacedKind.Function)
                .DistinctBy(declaration => (declaration.Kind, declaration.InternalName))
                .Select(declaration => new DeclarationSymbol(
                    declaration.Kind == NamespacedKind.Type ? DeclarationKind.Type : DeclarationKind.Function,
                    declaration.InternalName, "", declaration.Name, declaration.Namespace))],
            aggregates: program.Aggregates.Select(Renamed).ToList());
        return new NamespaceCoinage(coinedProgram, declarations, roots, authored);
    }

    /// <summary>
    /// Binds <see cref="Program"/>, each file's names found through its namespace, without lowering it; its errors are
    /// the binding's and not reported, since the program's own bind reports them.
    /// </summary>
    public NameBinding Bind() => AggregateLowerer.Bind(Program, null, null, this);

    /// <summary>
    /// The first two declarations of one kind that would be compiled under one name, at the later one and in the
    /// authors' words: two types of one name in one namespace, in the language's wording, and two of different names
    /// or namespaces whose internal names meet, as <c>Actors_Door</c> in <c>Game</c> and <c>Door</c> in
    /// <c>Game.Actors</c>, or an author's name that spells a library's coined one; also a declaration whose coined name
    /// begins with the prefix the compiler and the SDK reserve. A name no namespace coins is judged as
    /// written by the language, as are the target variants of one function; a global is never coined.
    /// </summary>
    public CoinedNameCollision? Collision()
    {
        var earlier = new Dictionary<(NamespacedKind Kind, string InternalName), List<NamespacedDeclaration>>();
        foreach (var declaration in Declarations.Where(declaration => declaration.Kind != NamespacedKind.Global))
        {
            // A namespace with no letter or digit is '_', which joins '__' before the name: the compiled name may then
            // begin with the prefix the compiler and the SDK reserve, whatever the written name (NameBinder.ReservedPrefix).
            if (declaration.Coined && declaration.InternalName.StartsWith(NameBinder.ReservedPrefix, StringComparison.Ordinal))
            {
                return new CoinedNameCollision(declaration, DiagnosticCodes.ReservedName, $"Cannot declare {declaration.Described()}: its namespace makes the name it compiles to begin with '{NameBinder.ReservedPrefix}', which only the compiler and the SDK may declare; give the namespace a name that begins with a letter.");
            }

            if (!earlier.TryGetValue((declaration.Kind, declaration.InternalName), out var named))
            {
                earlier[(declaration.Kind, declaration.InternalName)] = named = [];
            }

            foreach (var other in named)
            {
                if (declaration.IsDeclaredAs(other) && declaration.Kind == NamespacedKind.Type && declaration.Coined)
                {
                    return new CoinedNameCollision(declaration, DiagnosticCodes.DuplicateTypeDeclaration, LanguageFrontend.DuplicateTypeNameMessage($"{declaration.Keyword} {declaration.Name}", $"{other.Keyword} {other.Name}"));
                }

                if (!declaration.IsDeclaredAs(other) && (declaration.Coined || other.Coined))
                {
                    return new CoinedNameCollision(declaration, DiagnosticCodes.CompiledNameCollision, $"Cannot declare {declaration.Described()}: {other.Described()} compiles to the same name, since a declaration in a namespace compiles to the namespace's names and its own joined by '_'; rename one of them.");
                }
            }

            named.Add(declaration);
        }

        // A type, constant or global outside every namespace would hide, after 'global::', an author's namespace of its
        // name, which is searched after the declarations there; C# rejects a type and a namespace of one name.
        var roots = Program.Namespaces.Where(file => Authored.Contains(file.Document) && file.Path.Count > 0)
            .Select(file => file.Path[0]).ToHashSet(StringComparer.Ordinal);
        return Declarations.FirstOrDefault(declaration => declaration.Namespace.Length == 0 && declaration.Kind != NamespacedKind.Function && roots.Contains(declaration.Name)) is { } hiding
            ? new CoinedNameCollision(hiding, DiagnosticCodes.DeclarationHidesNamespace,
                $"Cannot declare {hiding.Described()}: the project's namespace '{hiding.Name}' has that name, which 'global::{hiding.Name}' would no longer reach; rename the {hiding.Keyword}.")
            : null;
    }

    /// <summary>
    /// <see cref="Program"/> with each reference to a coined declaration under its internal name, written into the
    /// tree the parser built as the parser would build it from the text with those names written
    /// (<see cref="RetroSharp.Parser.WrittenNames"/>). The tree changes in place: only its builder lowers it, once
    /// <paramref name="binding"/>, its bind, has decided.
    /// </summary>
    public ProgramSyntax Lower(NameBinding binding) => RetroSharp.Parser.WrittenNames.Write(Program, References(binding));

    // Each reference the bind finds to be a coined declaration, and the internal name to write there.
    private IReadOnlyList<WrittenName> References(NameBinding binding)
    {
        var authoredTypes = Declarations.Where(declaration => declaration.Coined && declaration.Kind == NamespacedKind.Type)
            .ToDictionary(declaration => declaration.InternalName, declaration => declaration.Name, StringComparer.Ordinal);
        var writer = new CoinedNameWriter(binding, coined, authoredTypes);
        writer.Visit(Program);
        return writer.Written;
    }

    // The coined names a walk of the program finds at the references the bind recorded.
    private sealed class CoinedNameWriter(NameBinding binding, IReadOnlyDictionary<Syntax, string> coined, IReadOnlyDictionary<string, string> authoredTypes) : SyntaxWalker
    {
        public List<WrittenName> Written { get; } = [];

        private void Write(Syntax node, SourceSpan span, string name, bool path = false) => Written.Add(new WrittenName(node, name, span, path));

        // The one internal name of what a symbol, or each symbol of a group, declares, when every one is coined. A symbol
        // declared inside a declaration, as a type's const type parameter, is declared at a name of its own.
        private string? CoinedName(IEnumerable<NameSymbol> symbols)
        {
            var names = symbols.SelectMany(symbol => symbol.Declarations)
                .Select(declaration => declaration.Name == declaration.Node.NameSpan ? coined.GetValueOrDefault(declaration.Node) : null)
                .Distinct()
                .ToList();
            return names is [{ } name] ? name : null;
        }

        private string? CoinedName(Syntax node) =>
            binding.LookupGroupOf(node) is { Count: > 0 } group ? CoinedName(group)
            : binding.SymbolOf(node) is { } symbol ? CoinedName([symbol])
            : null;

        private bool IsNamespace(Syntax node) => binding.SymbolOf(node) is NamespaceSymbol;

        // Where a path through namespaces starts: its first name.
        private static SourceSpan Start(ExpressionSyntax path) => path switch
        {
            MemberAccessSyntax access => Start(access.Target),
            _ => path.Span,
        };

        private static SourceSpan Through(SourceSpan start, SourceSpan end) => start with { Length = end.Start + end.Length - start.Start };

        protected override void VisitIdentifier(IdentifierSyntax node)
        {
            if (CoinedName(node) is { } name)
            {
                Write(node, node.Span, name);
            }
        }

        protected override void VisitIdentifierLValue(IdentifierLValue node)
        {
            if (CoinedName(node) is { } name)
            {
                Write(node, node.Span, name);
            }

            base.VisitIdentifierLValue(node);
        }

        // A path through namespaces to a declaration is written whole as its internal name. A member of a coined type
        // reached through a value named like the type (C#'s Color Color) writes the value's name as the type's.
        protected override void VisitMemberAccess(MemberAccessSyntax node)
        {
            if (IsNamespace(node.Target) && CoinedName(node) is { } name)
            {
                Write(node, Through(Start(node.Target), node.NameSpan), name, path: true);
                return;
            }

            if (node.Target is IdentifierSyntax value
                && binding.SymbolOf(value) is { } valueSymbol
                && CoinedName([valueSymbol]) is null
                && binding.SymbolOf(node) is { } member
                && OwnerOf(member) is { } typeName
                && authoredTypes.GetValueOrDefault(typeName) == value.Identifier)
            {
                Write(value, value.Span, typeName);
                return;
            }

            base.VisitMemberAccess(node);
        }

        // A call on the receiver names a member of the method's type by the name its author wrote, which the lowered call
        // on the receiver finds it by, whatever name its function was coined under.
        protected override void VisitFunctionCall(FunctionCall node)
        {
            if (!binding.IsOnReceiver(node) && CoinedName(node) is { } name)
            {
                Write(node, node.NameSpan, name);
            }

            base.VisitFunctionCall(node);
        }

        // A function a path through namespaces names is written whole, from the path's first name to the function's.
        protected override void VisitQualifiedCall(QualifiedCallSyntax node)
        {
            if (IsNamespace(node.Receiver) && CoinedName(node) is { } name)
            {
                Write(node, Through(Start(node.Receiver), node.NameSpan), name, path: true);
                VisitArguments(node);
                return;
            }

            base.VisitQualifiedCall(node);
        }

        // A type is written from the first name of a path through namespaces before it, or as its own name.
        protected override void VisitType(TypeSyntax node)
        {
            if (CoinedName(node) is { } name)
            {
                var start = node;
                while (start.Qualifier is { } qualifier && IsNamespace(qualifier))
                {
                    start = qualifier;
                }

                Write(node, start == node ? node.NameSpan : Through(start.Span, node.NameSpan), name, path: start != node);
                if (start != node)
                {
                    VisitWritten(node.Arguments);
                    return;
                }
            }

            base.VisitType(node);
        }

        private void VisitArguments(QualifiedCallSyntax node)
        {
            VisitWritten(node.WrittenOwnerTypeArguments);
            VisitWritten(node.WrittenTypeArguments);
            foreach (var argument in node.Parameters)
            {
                Visit(argument);
            }
        }

        // The internal name of the type that declares a member: an enum's member, a type's constant or static field.
        private static string? OwnerOf(NameSymbol member) => member switch
        {
            EnumMemberSymbol enumMember => enumMember.Enum.Name,
            StaticValueSymbol value => value.Entry.Owner,
            _ => null,
        };
    }
}
