namespace RetroSharp.Sdk;

using Antlr4.Runtime;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;

/// <summary>
/// Extension points: top-level functions of SDK library source marked <c>[extension]</c>, whose body is a default that
/// an implementation replaces, as a weak definition a strong one overrides. A generated document of the point's library
/// implements one with a function of its name and signature (<see cref="Implement"/>). The language does not know the
/// attribute.
/// </summary>
public static class SdkExtensionPoints
{
    public const string Attribute = "extension";

    public static bool IsPoint(FunctionSyntax function) => function.Attributes.Any(attribute => attribute.Name == Attribute);

    // Whether the function is an extension point declared in a file of the library of importPath.
    private static bool IsPointOf(FunctionSyntax function, string importPath, IReadOnlyDictionary<string, IReadOnlyCollection<SourceFile>> libraries) =>
        IsPoint(function) && function.Span.Document is { } declared && libraries.TryGetValue(importPath, out var files) && files.Contains(declared);

    /// <summary>The rules of the declarations of points, which hold for every program: each broken one is an error at its function.</summary>
    public static void CheckDeclarations(ProgramSyntax program)
    {
        var variants = program.Functions.Where(function => function.VariantTarget() is not null).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
        var methods = program.Aggregates.SelectMany(type => type.StaticMethods.Concat(type.InstanceMethods)).Where(IsPoint).Select(method => (method, true));
        var errors = new List<Diagnostic>();
        foreach (var (function, isMethod) in program.Functions.Where(IsPoint).Select(function => (function, false)).Concat(methods))
        {
            var error = function.Span.IsAuthored
                ? $"'[extension]' on '{function.Name}': only SDK library source declares an extension point; remove the attribute, and the function is an ordinary one."
                : isMethod || function.IsExtern || function.Parameters.FirstOrDefault() is { IsReceiver: true }
                    ? $"'[extension]' on '{function.Name}': it marks only a top-level function with a body, not a method, a receiver function or an extern."
                    : variants.Contains(function.Name)
                        ? $"'[extension]' on '{function.Name}': a function with target variants is no extension point, since a variant beside its implementation would stay on its target; declare the point once, for every target."
                        : null;
            if (error is not null) errors.Add(Error(function.Span, error));
        }

        Diagnostics.ThrowIfAny(errors);
    }

    /// <summary>
    /// An extension point is its library's: only the files of the library that declares it, its source package and its
    /// generated documents included, name it, as only an assembly names its internal members. Every other name the bind
    /// resolves to one, by any spelling, is an error at the name, as Roslyn reports an inaccessible member at its use.
    /// </summary>
    public static void RequireOwnLibrary(NameBinding binding, SdkPluginProgramViewBuilder view, IReadOnlyDictionary<string, IReadOnlyCollection<SourceFile>> libraries)
    {
        var errors = new List<Diagnostic>();
        var seen = new HashSet<Syntax>(ReferenceEqualityComparer.Instance);
        foreach (var (node, symbol) in binding.References)
        {
            if (symbol.Kind != NameSymbolKind.Function || !seen.Add(node)
                || symbol.Declarations.Select(declaration => declaration.Node).OfType<FunctionSyntax>().FirstOrDefault(IsPoint) is not { Span.Document: { } declared }
                || libraries.FirstOrDefault(library => library.Value.Contains(declared)) is not { Key: { } library, Value: var files }
                || node.Span.Document is not { } calling || files.Contains(calling))
                continue;
            errors.Add(Error(node.Span,
                $"'{Written(symbol, node, view)}' is an extension point of {library}, which only that library's source calls; call the SDK's public API instead."));
        }

        Diagnostics.ThrowIfAny(errors);
    }

    /// <summary>
    /// The program with the generated <paramref name="documents"/> composed in: each point a document implements takes
    /// the body of the document's function, keeping its own declaration (its defaults, its attributes, where it is
    /// declared), and the document's function goes; a document's other declarations, its own helpers, types, constants
    /// and const arrays, stay. A document's function of a generic point's name and shape with no type parameters of its
    /// own specializes the point instead, as C++'s explicit specialization: it stays under a name of the compiler's, and
    /// the language makes it the body of the point's specialization for the types its signature gives, or reports why it
    /// cannot be one. Throws together every rule a document breaks, each at its declaration or directive in the
    /// document. Returns too the default bodies they replace, and the specializations, by name, with the name of the
    /// point each specializes.
    /// </summary>
    public static (ProgramSyntax Program, IReadOnlyList<SourceSpan> Replaced, IReadOnlyDictionary<string, string> Specializations) Implement(
        ProgramSyntax program,
        IReadOnlyList<(string ImportPath, PhysicalNamespaceSourceFile File)> documents,
        IReadOnlyDictionary<string, IReadOnlyCollection<SourceFile>> libraries)
    {
        var libraryOf = documents.ToDictionary(document => document.File.Document!, document => document.ImportPath);
        var errors = new List<Diagnostic>();
        foreach (var (_, file) in documents)
        {
            var tree = file.Tree!.Program;
            foreach (var directive in tree.importDeclaration().Select(directive => ("import", (ParserRuleContext)directive))
                         .Concat(tree.usingDeclaration().Select(directive => ("using", (ParserRuleContext)directive))))
                errors.Add(Error(
                    new SourceSpan(file.Document, directive.Item2.Start.StartIndex, directive.Item2.Stop.StopIndex - directive.Item2.Start.StartIndex + 1),
                    $"A generated document writes no '{directive.Item1}': it is a file of its plugin's library, and sees the names the library's own files see."));
        }

        Diagnostics.ThrowIfAny(errors);
        foreach (var variable in program.TopLevelDeclarations.Where(declaration => InDocument(declaration.Span) && !declaration.IsConstArray))
            errors.Add(Error(variable.Span, $"'{variable.Name}': a generated document declares no top-level variable but a const array, since one would be a resource of the program; keep its state in a static class's field."));
        foreach (var method in program.Aggregates.Where(type => InDocument(type.Span)).SelectMany(type => type.StaticMethods.Concat(type.InstanceMethods)).Where(IsPoint))
            errors.Add(Error(method.Span, NoPointHere(method.Name)));

        var implementations = new Dictionary<FunctionSyntax, FunctionSyntax>(ReferenceEqualityComparer.Instance);
        var specializations = new Dictionary<FunctionSyntax, string>(ReferenceEqualityComparer.Instance);
        foreach (var function in program.Functions.Where(function => InDocument(function.Span)))
        {
            var library = libraryOf[function.Span.Document!];
            var points = program.Functions.Where(candidate => candidate.Name == function.Name && !InDocument(candidate.Span)
                && IsPointOf(candidate, library, libraries)).ToList();
            var point = points.SingleOrDefault(candidate => SameSignature(candidate, function));
            if (IsPoint(function))
                errors.Add(Error(function.Span, NoPointHere(function.Name)));
            else if (points.Count == 0)
                continue;
            else if (point is null && points.Any(candidate => Specializes(candidate, function)))
                specializations.Add(function, $"{SpecializationPrefix}{specializations.Count}_{function.Name}");
            else if (point is null)
                errors.Add(Error(function.Span, OtherSignature(function.Name, library)));
            else if (!implementations.TryAdd(point, function))
                errors.Add(Error(function.Span, $"'{function.Name}' is already implemented by {implementations[point].Span.Document!.Path}: at most one generated document implements an extension point."));
        }

        var names = specializations.Values.ToHashSet(StringComparer.Ordinal);
        foreach (var taken in program.TypeDeclarations.Select(type => (type.Name, type.Node.Span))
                     .Concat(program.Functions.Select(function => (function.Name, function.Span)))
                     .Concat(program.Constants.Select(constant => (constant.Name, constant.Span)))
                     .Concat(program.TopLevelDeclarations.Select(variable => (variable.Name, variable.Span)))
                     .Where(declaration => names.Contains(declaration.Name)))
            errors.Add(Error(taken.Span, $"'{taken.Name}' is the name the compiler gives a document's specialization of an extension point; rename it."));

        Diagnostics.ThrowIfAny(errors);
        var bodies = implementations.Values.ToHashSet(ReferenceEqualityComparer.Instance);
        var implemented = program.Functions.Where(function => !bodies.Contains(function))
            .Select(function => implementations.TryGetValue(function, out var body) ? function.WithBodyOf(body)
                : specializations.TryGetValue(function, out var name) ? function.WithName(name) : function)
            .ToList();
        return (program.With(functions: implemented),
            implementations.Keys.Select(point => point.Block.Span).ToList(),
            specializations.ToDictionary(pair => pair.Value, pair => pair.Key.Name, StringComparer.Ordinal));

        bool InDocument(SourceSpan span) => span.Document is { } document && libraryOf.ContainsKey(document);
    }

    /// <summary>
    /// What the generated documents changed of the names outside them, which must name what they named before them: each
    /// name of <paramref name="before"/>, the bind without the documents, that <paramref name="after"/> binds to another
    /// declaration or to none, a name in a default body a document replaced apart. In the author's code it is an error at
    /// the name; in a library file, which the author cannot edit, the contract error of the analyzer whose document
    /// declares the name (<paramref name="analyzers"/>, by document). Each bind comes with its view, which gives a
    /// symbol's name as written.
    /// </summary>
    public static void CheckBindings(
        (NameBinding Binding, SdkPluginProgramViewBuilder View) before,
        (NameBinding Binding, SdkPluginProgramViewBuilder View) after,
        IReadOnlyDictionary<SourceFile, string> analyzers,
        IReadOnlyList<SourceSpan> replaced,
        ProgramSyntax program)
    {
        var bound = new Dictionary<(SourceFile?, int, int, Type), NameSymbol>();
        foreach (var (node, symbol) in after.Binding.References)
            bound.TryAdd(Key(node), symbol);
        var errors = new List<Diagnostic>();
        var seen = new HashSet<(SourceFile?, int, int, Type)>();
        foreach (var (node, symbol) in before.Binding.References)
        {
            if (node.Span.Document is not { } document || analyzers.ContainsKey(document) || replaced.Any(body => body.Contains(node.Span))
                || !seen.Add(Key(node)) || bound.TryGetValue(Key(node), out var now) && Place(now) == Place(symbol))
                continue;

            var name = Written(symbol, node, before.View);
            var declaring = DeclaringDocuments(name, now, program, after, analyzers);
            var paths = string.Join(", ", declaring.Select(each => each.Path));
            if (node.Span.IsAuthored)
            {
                errors.Add(Error(node.Span,
                    $"'{name}' would name a declaration of the generated document {paths} instead of what it names without it: code outside the generated documents never names what a generator declares; qualify the name with its namespace."));
                continue;
            }

            var position = document.PositionOf(node.Span.Start);
            throw new InternalCompilerError(
                $"{string.Join(", ", declaring.Select(each => analyzers[each]).Distinct())} broke the plugin API's contract: its generated document {paths} declares '{name}', which changes what '{name}' names at {document.Path}:{position.Line}:{position.Column}.");
        }

        Diagnostics.ThrowIfAny(errors);

        static (SourceFile?, int, int, Type) Key(Syntax node) => (node.Span.Document, node.Span.Start, node.Span.Length, node.GetType());

        // Where a symbol is declared, which two binds share; its kind for one the program declares without writing it.
        static (SourceFile?, int, int) Place(NameSymbol symbol) =>
            symbol.Declarations is [var declared, ..] ? (declared.Name.Document, declared.Name.Start, declared.Name.Length) : (null, (int)symbol.Kind, -1);
    }

    // The generated documents a changed name is found in: the one that declares what it names now, else each one that
    // declares a top-level name or a member written as the name.
    private static IReadOnlyList<SourceFile> DeclaringDocuments(
        string name, NameSymbol? now, ProgramSyntax program, (NameBinding Binding, SdkPluginProgramViewBuilder View) after, IReadOnlyDictionary<SourceFile, string> analyzers)
    {
        if (now is { Declarations: [{ Name.Document: { } document }, ..] } && analyzers.ContainsKey(document))
            return [document];
        var declared = program.TypeDeclarations.Select(type => type.Node)
            .Concat(program.Functions)
            .Concat(program.Constants)
            .Concat(program.TopLevelDeclarations)
            .Concat(program.Aggregates.SelectMany(type => type.StaticFields.Cast<Syntax>().Concat(type.StaticMethods).Concat(type.Constants)));
        var documents = declared
            .Where(node => node.Span.Document is { } document && analyzers.ContainsKey(document)
                && after.Binding.SymbolOf(node) is { } symbol && Written(symbol, node, after.View) == name)
            .Select(node => node.Span.Document!).Distinct().ToList();
        return documents.Count == 0 ? analyzers.Keys.ToList() : documents;
    }

    // The name a symbol is written with, which its bind's view gives; for one the program declares without writing it,
    // the name its node names, which no composition renames.
    private static string Written(NameSymbol symbol, Syntax node, SdkPluginProgramViewBuilder view) =>
        view.WrittenName(symbol) ?? node switch
        {
            FunctionCall call => call.Name,
            IdentifierSyntax identifier => identifier.Identifier,
            MemberAccessSyntax access => access.Member,
            QualifiedCallSyntax call => call.Method,
            FunctionSyntax function => function.Name,
            _ => node.NameSpan.Document is { } document ? document.Text.Substring(node.NameSpan.Start, node.NameSpan.Length) : symbol.Kind.ToString(),
        };

    private static string NoPointHere(string name) =>
        $"'[extension]' on '{name}': a generated document declares no extension point, it implements those of its library; remove the attribute.";

    private static string OtherSignature(string name, string library) =>
        $"'{name}' has the name of an extension point of {library} but not its signature: a document's function of a point's name implements it, with the point's return type, type parameters, parameters (their types, names and ref, without defaults, which the point's declaration gives) and pure; give a helper of its own another name.";

    // Same return type, type parameters, parameters (their types, names and ref; the document writes no defaults, the
    // point's apply) and pure, with a body. inline is a placement choice of the implementation, not part of the signature.
    private static bool SameSignature(FunctionSyntax point, FunctionSyntax implementation) =>
        !implementation.IsExtern
        && point.Type == implementation.Type && point.IsPure == implementation.IsPure
        && point.TypeParameters.Select(Shape).SequenceEqual(implementation.TypeParameters.Select(Shape))
        && point.Parameters.Count == implementation.Parameters.Count
        && point.Parameters.Zip(implementation.Parameters).All(pair => pair.First.Type == pair.Second.Type && pair.First.Name == pair.Second.Name
            && pair.First.IsRef == pair.Second.IsRef && pair.First.IsReceiver == pair.Second.IsReceiver && !pair.Second.DefaultValue.HasValue);

    // What a specialization of a generic point shares with it whatever its types: no type parameters of its own, and the
    // point's parameters (their names and ref, without defaults) and pure, with a body. Whether its types are the
    // point's for one type vector is the language's to judge.
    private static bool Specializes(FunctionSyntax point, FunctionSyntax specialization) =>
        point.TypeParameters.Count != 0 && specialization.TypeParameters.Count == 0 && !specialization.IsExtern
        && point.IsPure == specialization.IsPure
        && point.Parameters.Count == specialization.Parameters.Count
        && point.Parameters.Zip(specialization.Parameters).All(pair => pair.First.Name == pair.Second.Name
            && pair.First.IsRef == pair.Second.IsRef && pair.First.IsReceiver == pair.Second.IsReceiver && !pair.Second.DefaultValue.HasValue);

    private const string SpecializationPrefix = "__rs_spec_";

    private static string Shape(TypeParameterSyntax parameter) => $"{(parameter.IsConst ? "const " : "")}{parameter.Name}:{string.Join(",", parameter.Constraints)}";

    private static Diagnostic Error(SourceSpan at, string message) => Diagnostics.At(at, DiagnosticCodes.PluginSourceError, message);
}
