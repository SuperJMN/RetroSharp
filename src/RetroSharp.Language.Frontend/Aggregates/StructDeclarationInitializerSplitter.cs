
namespace RetroSharp.Language.Frontend;

/// <summary>
/// Splits a declaration with a struct initializer into the declaration and the stores of the listed fields:
/// <c>T x = { a: 1 };</c>, also written <c>T x = T { a: 1 };</c>, becomes <c>T x; x.a = 1;</c>, in a block or among the
/// bindings an expression holds (<see cref="BoundArgumentsExpressionSyntax"/>). It runs last, on the program the targets receive, after
/// every validator has checked the initializer as written, so the targets only reserve storage and store fields.
/// </summary>
/// <remarks>
/// The declaration reserves the struct zeroed, so only the listed fields are stored, in the order of the
/// struct's fields, and a value that reads the new struct reads zero or a field listed before it, as it always
/// has. <c>for (T x = { ... }; c; i) body</c> becomes <c>{ T x; stores; for (; c; i) body }</c>, so that x keeps
/// the loop as its scope.
/// </remarks>
internal sealed class StructDeclarationInitializerSplitter : SyntaxRewriter
{
    private readonly IReadOnlyDictionary<string, StructSyntax> structures;

    private StructDeclarationInitializerSplitter(ProgramSyntax program)
    {
        structures = program.Structs
            .GroupBy(structure => structure.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }

    public static ProgramSyntax Split(ProgramSyntax program) =>
        program.Structs.Any(structure => structure.DeclarationKind is AggregateDeclarationKind.Struct or AggregateDeclarationKind.Class)
            ? (ProgramSyntax)new StructDeclarationInitializerSplitter(program).Rewrite(program)
            : program;

    protected override BlockSyntax RewriteBlock(BlockSyntax node) => node.WithStatements(Statements(node.Statements));

    // The bindings an expression holds are statements as a block's are: a struct local among them is split alike.
    protected override BoundArgumentsExpressionSyntax RewriteBoundArgumentsExpression(BoundArgumentsExpressionSyntax node) =>
        new(Statements(node.Bindings), (ExpressionSyntax)Rewrite(node.Expression));

    private List<StatementSyntax> Statements(IReadOnlyList<StatementSyntax> written)
    {
        var statements = new List<StatementSyntax>();
        foreach (var statement in written)
        {
            if (statement is DeclarationSyntax declaration && TrySplit(declaration) is { } split)
            {
                statements.AddRange(split.Select(part => ((StatementSyntax)Rewrite(part)).From(declaration)));
            }
            else if (statement is ForSyntax { Initializer: { HasValue: true, Value: DeclarationSyntax initial } } loop
                     && TrySplit(initial) is { } head)
            {
                var rest = ((StatementSyntax)Rewrite(new ForSyntax(Maybe<StatementSyntax>.None, loop.Condition, loop.Increment, loop.Body))).From(loop);
                statements.Add(new BlockSyntax([.. head.Select(part => part.From(initial)), rest]).From(loop));
            }
            else
            {
                statements.Add((StatementSyntax)Rewrite(statement));
            }
        }

        return statements;
    }

    private IReadOnlyList<StatementSyntax>? TrySplit(DeclarationSyntax declaration)
    {
        if (declaration.Initialization is not { HasValue: true, Value: StructInitializerSyntax initializer }
            || initializer.Type is not null && declaration.IsImmutable
            || declaration.ArrayLength.HasValue
            || declaration.IsTransient
            || !structures.TryGetValue(declaration.Type, out var structure))
        {
            return null;
        }

        var order = Leaves(structure, []).ToList();
        var target = new IdentifierSyntax(declaration.Name);
        var statements = new List<StatementSyntax>
        {
            declaration.With(initialization: Maybe<ExpressionSyntax>.None),
        };
        statements.AddRange(initializer.Fields
            .Select(listed => (Listed: listed, Leaf: order.FindIndex(leaf => leaf.Path.SequenceEqual(listed.Path))))
            .OrderBy(entry => entry.Leaf >= 0 ? entry.Leaf : int.MaxValue)
            .Select(entry => new ExpressionStatementSyntax(new AssignmentSyntax(
                new MemberAccessLValue(MemberAccessSyntax.Along(target, entry.Listed.Path, entry.Leaf >= 0 ? order[entry.Leaf].Field.Union : null)),
                entry.Listed.Expression))));
        return statements;
    }

    // The scalar fields of a struct, each with the names that reach it (a nested struct's through its field), in the
    // order its storage is reserved.
    private IEnumerable<(IReadOnlyList<string> Path, StructFieldSyntax Field)> Leaves(StructSyntax structure, IReadOnlyList<string> prefix)
    {
        foreach (var field in structure.Fields.Where(field => !field.ArrayLength.HasValue))
        {
            IReadOnlyList<string> path = [.. prefix, .. field.Path];
            if (structures.TryGetValue(field.Type, out var nested))
            {
                foreach (var leaf in Leaves(nested, path))
                {
                    yield return leaf;
                }
            }
            else
            {
                yield return (path, field);
            }
        }
    }
}
