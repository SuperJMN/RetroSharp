using System.Globalization;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Lowers <c>const</c> arrays, which hold byte-sized constants (<c>u8</c>, <c>i8</c>, <c>bool</c> or an
/// enum), to what they cost by hand: a constant index reads the element as a literal, and a runtime
/// index calls a compiler-generated table lookup whose bytes a target places in ROM and reads in
/// place. The declarations reserve no RAM and are removed. Writing to an element of a const array is an error; the
/// bind judges a whole one (<see cref="ValuePositions"/>).
/// </summary>
/// <remarks>
/// It runs after constant folding, so elements, lengths and indexes that name constants are literals.
/// A runtime index is unchecked, as for an ordinary array.
/// </remarks>
internal sealed class ConstArrayLowerer : ConstantFolder.ConstantSubstitution
{
    private const int MaxElements = 256;
    private const string FunctionPrefix = "__rs_const_";

    private readonly HashSet<string> enums;
    private readonly HashSet<string> usedNames;
    private readonly ProgramFunctions functions;
    private readonly StaticMethodSpellings spellings;
    private readonly IReadOnlyDictionary<string, DeclarationSymbol> classConstants;
    private readonly List<Dictionary<string, ConstArray?>> scopes = [];
    private readonly List<FunctionSyntax> lookups = [];
    private readonly List<ConstArray> indexing = [];
    private readonly Dictionary<string, IReadOnlyList<byte>> tables = new(StringComparer.Ordinal);
    private string functionName = string.Empty;

    private ConstArrayLowerer(ProgramSyntax program)
    {
        enums = program.Enums.Select(enumSyntax => enumSyntax.Name).ToHashSet(StringComparer.Ordinal);
        usedNames = program.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
        functions = ProgramFunctions.Of(program);
        spellings = StaticMethodSpellings.Build(program);
        classConstants = program.Declarations
            .Where(symbol => symbol is { Kind: DeclarationKind.Constant, Owner.Length: > 0 })
            .DistinctBy(symbol => symbol.Lowered, StringComparer.Ordinal)
            .ToDictionary(symbol => symbol.Lowered, StringComparer.Ordinal);
    }

    public static (ProgramSyntax Program, IReadOnlyDictionary<string, IReadOnlyList<byte>> Tables) Lower(ProgramSyntax program)
    {
        if (!program.TopLevelDeclarations.Any(declaration => declaration.IsConstArray)
            && !program.Functions.Any(function => ConstArrayFinder.Declares(function.Block)))
        {
            return (program, new Dictionary<string, IReadOnlyList<byte>>());
        }

        var lowerer = new ConstArrayLowerer(program);
        lowerer.scopes.Add(program.TopLevelDeclarations
            .Where(declaration => declaration.IsConstArray)
            .ToDictionary(declaration => declaration.Name, declaration => (ConstArray?)lowerer.Declare(declaration, function: null), StringComparer.Ordinal));
        var declarations = program.TopLevelDeclarations
            .Where(declaration => !declaration.IsConstArray)
            .Select(declaration => (DeclarationSyntax)lowerer.Rewrite(declaration))
            .ToList();
        var functions = program.Functions.Select(function => (FunctionSyntax)lowerer.Rewrite(function)).ToList();
        var lowered = program.With(
            topLevelDeclarations: declarations,
            functions: functions.Concat(lowerer.lookups).ToList());
        return Reached(lowered, lowerer.tables);
    }

    // The tables, and their lookups, that the code reached from the entry reads: a const array that only code the
    // program never runs indexes, such as a library's for a feature the program does not use, takes no ROM.
    private static (ProgramSyntax Program, IReadOnlyDictionary<string, IReadOnlyList<byte>> Tables) Reached(
        ProgramSyntax program, IReadOnlyDictionary<string, IReadOnlyList<byte>> tables)
    {
        var walk = new CompiledCodeWalker(pruneConstantArms: true);
        walk.VisitReached(program.Functions);
        var read = walk.Calls.Select(call => call.Name).Where(tables.ContainsKey).ToHashSet(StringComparer.Ordinal);
        if (read.Count == tables.Count)
        {
            return (program, tables);
        }

        var kept = program.With(functions: program.Functions
            .Where(function => !tables.ContainsKey(function.Name) || read.Contains(function.Name))
            .ToList());
        return (kept, tables.Where(table => read.Contains(table.Key)).ToDictionary(StringComparer.Ordinal));
    }

    protected override FunctionSyntax RewriteFunction(FunctionSyntax node)
    {
        functionName = node.Name;
        scopes.Add(node.Parameters.ToDictionary(parameter => parameter.Name, _ => (ConstArray?)null, StringComparer.Ordinal));
        try
        {
            return base.RewriteFunction(node);
        }
        finally
        {
            scopes.RemoveAt(scopes.Count - 1);
        }
    }

    protected override BlockSyntax RewriteBlock(BlockSyntax node)
    {
        scopes.Add(new Dictionary<string, ConstArray?>(StringComparer.Ordinal));
        try
        {
            var statements = new List<StatementSyntax>();
            var changed = false;
            foreach (var statement in node.Statements)
            {
                if (statement is DeclarationSyntax { IsConstArray: true } constArray)
                {
                    scopes[^1][constArray.Name] = Declare(constArray, functionName);
                    changed = true;
                    continue;
                }

                if (statement is ExpressionStatementSyntax { Expression: FunctionCall call } && PassesConstArray(call, out var callee))
                {
                    var expanded = CallExpansion.ExpandStatement(callee, call, functions, spell: null);
                    statements.Add((StatementSyntax)Rewrite(expanded));
                    changed = true;
                    continue;
                }

                var rewritten = (StatementSyntax)Rewrite(statement);
                if (statement is DeclarationSyntax declaration)
                {
                    scopes[^1][declaration.Name] = null;
                }

                changed |= !ReferenceEquals(rewritten, statement);
                statements.Add(rewritten);
            }

            return changed ? node.WithStatements(statements) : node;
        }
        finally
        {
            scopes.RemoveAt(scopes.Count - 1);
        }
    }

    protected override ForSyntax RewriteFor(ForSyntax node)
    {
        scopes.Add(new Dictionary<string, ConstArray?>(StringComparer.Ordinal));
        try
        {
            if (node.Initializer.HasValue && node.Initializer.Value is DeclarationSyntax declaration)
            {
                scopes[^1][declaration.Name] = null;
            }

            return base.RewriteFor(node);
        }
        finally
        {
            scopes.RemoveAt(scopes.Count - 1);
        }
    }

    protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node)
    {
        scopes.Add(new Dictionary<string, ConstArray?>(StringComparer.Ordinal) { [node.Identifier] = null });
        try
        {
            return base.RewriteRangeFor(node);
        }
        finally
        {
            scopes.RemoveAt(scopes.Count - 1);
        }
    }

    protected override ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node)
    {
        if (PassesConstArray(node, out var callee) && InlineValueStatementContract.SingleReturnExpression(callee) is not null)
        {
            var expanded = CallExpansion.ExpandValue(callee, node, functions);
            return (ExpressionSyntax)Rewrite(expanded);
        }

        return base.RewriteFunctionCallExpression(node);
    }

    private bool PassesConstArray(FunctionCall call, out FunctionSyntax callee)
    {
        if (!functions.TryGetValue(call.Name, out callee!) || callee.IsExtern)
        {
            return false;
        }

        return call.Parameters.Any(argument =>
        {
            var value = argument is NamedArgumentSyntax named ? named.Expression : argument;
            return value is IdentifierSyntax name && Find(name.Identifier) is not null;
        });
    }

    protected override ExpressionSyntax RewriteIndexExpressionValue(IndexExpressionSyntax node)
    {
        var array = node.Base is IdentifierSyntax name ? Find(name.Identifier) : null;
        if (array is null)
        {
            return RewriteIndexExpression(node);
        }

        // The base names the table the read looks up, not a use of the whole array: only the index is rewritten.
        indexing.Add(array);
        var indexed = node.WithIndex((ExpressionSyntax)Rewrite(node.Index));
        indexing.RemoveAt(indexing.Count - 1);

        // The bind judges each index it values, and the validation after the fold each one the fold makes constant
        // (ArrayIndexRange), so a constant index here is inside the table. An integer element is its value stored in the
        // array's type, as the fold reads one at a constant index (BoundTypes.ElementAt, ConstantFolder.FoldElement), so
        // an operation over it folds as there.
        if (SourceConstants.TryReadLiteral(indexed.Index, out var index))
        {
            return index >= 0 && index < array.Elements.Count
                ? ConstantEvaluator.TryStore(array.Elements[index], array.Type, ConstantNames.None) is { WrittenType: not null } element
                    ? element.Written(node)
                    : array.Elements[index]
                : throw new InternalCompilerError($"Index {index} of const array '{array.Name}' is outside its {array.Elements.Count} elements, which the rule of a constant index rules out.");
        }

        // The analyses that expand a lookup take one called inside its own argument for recursion (#1917).
        if (indexing.Contains(array))
        {
            throw Diagnostics.Error(
                node.Span,
                DiagnosticCodes.ConstArrayReadInOwnIndex,
                $"Const array '{array.Name}' is read inside its own index, which the compiler cannot lower yet: " +
                $"store the inner element in a local first, as in '{array.Type} k = {array.Name}[{ExpressionSourceText.Write(node.Index, null, spellings)}];', and index with 'k'.");
        }

        return new FunctionCall(Lookup(array), [indexed.Index]).Rebuilt(indexed);
    }

    // A whole const array, read or written, is the bind's error (ValuePositions): only an element's write reaches here.
    protected override AssignmentSyntax RewriteAssignment(AssignmentSyntax node)
    {
        if (node.Left is IndexLValue { Base: IdentifierSyntax name } && Find(name.Identifier) is { } array)
        {
            throw Diagnostics.Error(node.Span, DiagnosticCodes.ConstArrayWrite, WriteMessage(array.Name, array.Type, array.Member, array.Class));
        }

        return base.RewriteAssignment(node);
    }

    /// <summary>
    /// The error of a write to a const array named as its author writes it, of its element type and member name, declared
    /// in a class or not: of an element's here, of the whole array's in the bind (<see cref="ValuePositions"/>).
    /// </summary>
    internal static string WriteMessage(string name, string type, string member, string? owner)
    {
        // A class holds no array storage, so the ordinary array a class's const array becomes goes outside it.
        var ordinary = $"'{type} {member}[] = [...];'";
        return $"Cannot write to const array '{name}': its elements are constants placed in ROM. " +
               (owner is null
                   ? $"To change them, declare an ordinary array ({ordinary}) instead."
                   : $"To change them, declare an ordinary array ({ordinary}) outside class '{owner}' instead.");
    }

    private ConstArray? Find(string name) =>
        Enumerable.Reverse(scopes).FirstOrDefault(scope => scope.ContainsKey(name)) is { } scope ? scope[name] : null;

    /// <summary>The error for a const array whose elements are not byte-sized.</summary>
    internal static CompilerDiagnosticException UnsupportedElementType(string name, string type, SourceSpan at) => Diagnostics.Error(
        at,
        DiagnosticCodes.ConstArrayDeclaration,
        $"Const array '{name}' has '{type}' elements, but a const array holds byte-sized elements " +
        "for now: u8, i8, bool or an enum whose values fit 0..255. Declare an ordinary array instead.");

    // A class's const array is named in messages as its author spells it, 'Limits.Steps', and its table after its entry,
    // 'Limits_Steps'; a function's after the function.
    private ConstArray Declare(DeclarationSyntax declaration, string? function)
    {
        var name = spellings.SpellVariable(declaration.Name) ?? declaration.Name;
        var entry = classConstants.GetValueOrDefault(declaration.Name);
        if (declaration.Type is not ("u8" or "i8" or "bool") && !enums.Contains(declaration.Type))
        {
            throw UnsupportedElementType(name, declaration.Type, declaration.Span);
        }

        if (!SourceConstants.TryReadLiteral(declaration.ArrayLength.Value, out var length))
        {
            throw Diagnostics.Error(
                declaration.Span,
                DiagnosticCodes.ConstArrayDeclaration,
                $"Const array '{name}' needs a constant length: write a number or a constant between the brackets, " +
                "or leave them empty to take the initializer's count, as in 'const u8 Steps[] = [1, 2, 4];'.");
        }

        var written = ((ArrayInitializerSyntax)declaration.Initialization.Value).Elements;
        if (length < 1)
        {
            throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ConstArrayDeclaration, $"Const array '{name}' has no elements: give it at least one, or remove it.");
        }

        if (length > MaxElements)
        {
            throw Diagnostics.Error(
                declaration.Span,
                DiagnosticCodes.ConstArrayDeclaration,
                $"Const array '{name}' has {length} elements, but a const array holds at most {MaxElements} for now: " +
                $"split it into const arrays of up to {MaxElements} elements each.");
        }

        if (written.Count > length)
        {
            throw Diagnostics.Error(
                declaration.Span,
                DiagnosticCodes.ConstArrayDeclaration,
                $"Const array '{name}' declares {length} element{(length == 1 ? string.Empty : "s")}, but its initializer lists {written.Count}: " +
                "raise the length, or leave the brackets empty to take the initializer's count.");
        }

        // As for an ordinary array, the elements the initializer leaves out are zero.
        var elements = written.Concat(Enumerable.Repeat<ExpressionSyntax>(new ConstantSyntax("0"), length - written.Count)).ToList();
        var bytes = elements.Select(element => ElementByte(name, element)).ToList();
        return new ConstArray(
            name,
            declaration.Type,
            entry is null ? null : spellings.TypeName(entry.Owner),
            entry?.Name ?? declaration.Name,
            entry is not null ? $"{entry.Owner}_{entry.Name}" : function is null ? declaration.Name : $"{function}_{declaration.Name}",
            elements,
            bytes);
    }

    // The integer conversion rules have checked that each element fits the array's type.
    private byte ElementByte(string name, ExpressionSyntax element) => element switch
    {
        ConstantSyntax { Value: "true" } or IdentifierSyntax { Identifier: "true" } => 1,
        ConstantSyntax { Value: "false" } or IdentifierSyntax { Identifier: "false" } => 0,
        _ when SourceConstants.TryReadLiteral(element, out var value) => unchecked((byte)value),
        _ => throw Diagnostics.Error(
            element.Span,
            DiagnosticCodes.ConstArrayDeclaration,
            $"Const array '{name}' has element '{ExpressionSourceText.Write(element, null, spellings)}', which is not a constant."),
    };

    private string Lookup(ConstArray array)
    {
        if (array.FunctionName is { } existing)
        {
            return existing;
        }

        var stem = FunctionPrefix + Identifier(array.Stem);
        var name = stem;
        for (var suffix = 2; !usedNames.Add(name); suffix++)
        {
            name = $"{stem}_{suffix.ToString(CultureInfo.InvariantCulture)}";
        }

        array.FunctionName = name;
        tables.Add(name, array.Bytes);
        lookups.Add(GeneratedRomTableLookup.Declare(array.Type, name));
        return name;
    }

    private static string Identifier(string text) =>
        new(text.Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_').ToArray());

    // Name is the array as its author spells it, Class the class that declares it, if any, and Member its own name in
    // that class, and Stem names its table.
    private sealed class ConstArray(
        string name,
        string type,
        string? @class,
        string member,
        string stem,
        IReadOnlyList<ExpressionSyntax> elements,
        IReadOnlyList<byte> bytes)
    {
        public string Name { get; } = name;
        public string Type { get; } = type;
        public string? Class { get; } = @class;
        public string Member { get; } = member;
        public string Stem { get; } = stem;
        public IReadOnlyList<ExpressionSyntax> Elements { get; } = elements;
        public IReadOnlyList<byte> Bytes { get; } = bytes;
        public string? FunctionName { get; set; }
    }

    private sealed class ConstArrayFinder : SyntaxRewriter
    {
        private bool found;

        public static bool Declares(BlockSyntax block)
        {
            var finder = new ConstArrayFinder();
            finder.Rewrite(block);
            return finder.found;
        }

        protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
        {
            found |= node.IsConstArray;
            return base.RewriteDeclaration(node);
        }
    }
}
