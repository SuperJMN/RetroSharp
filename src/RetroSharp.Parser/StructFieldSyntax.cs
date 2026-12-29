namespace RetroSharp.Parser;

public class StructFieldSyntax : Syntax, IWrittenType
{
    public StructFieldSyntax(string type, string name, int? storageOffset = null, Maybe<ExpressionSyntax> arrayLength = default)
    {
        Type = type;
        Name = name;
        StorageOffset = storageOffset;
        ArrayLength = arrayLength;
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }

    /// <summary>The field's name; a member of a union's layout spread into an aggregate is named by its <see cref="Path"/> joined by dots.</summary>
    public string Name { get; }
    public int? StorageOffset { get; }
    public Maybe<ExpressionSyntax> ArrayLength { get; }

    /// <summary>The member of a union's layout the fixed-union lowering declares this field as; null for any other field.</summary>
    public UnionLayoutMember? Union { get; init; }

    /// <summary>
    /// The names that reach the field from its aggregate, one member access each: the union field and the member for a
    /// member of a union's layout spread into the aggregate, as clang's indirect field keeps its chain of fields; the
    /// name for any other field.
    /// </summary>
    public IReadOnlyList<string> Path => Union is { SpreadFrom: { } owner } member ? [owner, member.Member] : [Name];

    /// <summary>The same field with another type and array length.</summary>
    public StructFieldSyntax With(string type, Maybe<ExpressionSyntax> arrayLength) =>
        new StructFieldSyntax(type, Name, StorageOffset, arrayLength) { Union = Union }
            .MarkName<StructFieldSyntax>(NameSpan).From(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitStructField(this);
    }
}

/// <summary>
/// A field of a union's layout, which the fixed-union lowering declares: the tag, a payload byte, or a case's field
/// (<paramref name="IsCaseField"/>), which shares the payload's bytes with the other cases' fields. A single union field of
/// an aggregate is spread into the aggregate's own layout (<paramref name="SpreadFrom"/>, the union field's name).
/// <paramref name="HeldAs"/> is the type of the value the field is a part of, which no field of the layout has: its case's,
/// or, spread, the union's; null for the tag and the payload bytes of a layout on its own.
/// </summary>
public sealed record UnionLayoutMember(string Member, bool IsCaseField, string? SpreadFrom = null, string? HeldAs = null);
