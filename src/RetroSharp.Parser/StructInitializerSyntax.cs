namespace RetroSharp.Parser;

public class StructInitializerSyntax : ExpressionSyntax, IWrittenType
{
    public StructInitializerSyntax(IEnumerable<StructFieldInitializerSyntax> fields, string? type = null)
    {
        Fields = fields.ToList();
        Type = type;
    }

    /// <summary>The type written before the braces of <c>target = T { ... };</c>; null where the declaration gives the type.</summary>
    public string? Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }

    public IReadOnlyList<StructFieldInitializerSyntax> Fields { get; }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitStructInitializer(this);
    }
}

public class StructFieldInitializerSyntax
{
    public StructFieldInitializerSyntax(string name, ExpressionSyntax expression)
        : this([name], expression)
    {
    }

    /// <summary>
    /// An entry the compiler writes for a field it reaches by several names: a field of a nested struct
    /// (<c>[motion, x]</c>), or a member of a union's layout spread into an aggregate (<c>[mount, __rs_union_tag]</c>,
    /// <see cref="StructFieldSyntax.Path"/>).
    /// </summary>
    public StructFieldInitializerSyntax(IReadOnlyList<string> path, ExpressionSyntax expression)
    {
        Path = path;
        Name = string.Join('.', path);
        Expression = expression;
    }

    /// <summary>The names that reach the field from the initialized aggregate, one member access each; one written by the author is its name.</summary>
    public IReadOnlyList<string> Path { get; }

    /// <summary>The names of <see cref="Path"/> joined by dots, as the field's <see cref="StructFieldSyntax.Name"/> and a diagnostic spell it.</summary>
    public string Name { get; }

    public ExpressionSyntax Expression { get; }

    /// <summary>The entry of the same field with another value.</summary>
    public StructFieldInitializerSyntax With(ExpressionSyntax expression) => new(Path, expression);
}
