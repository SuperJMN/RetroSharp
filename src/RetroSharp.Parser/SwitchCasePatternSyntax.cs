using RetroSharp.Core;

namespace RetroSharp.Parser;

public class SwitchCasePatternSyntax
{
    public SwitchCasePatternSyntax(ExpressionSyntax value)
        : this(value, Maybe<ExpressionSyntax>.None)
    {
    }

    public SwitchCasePatternSyntax(ExpressionSyntax start, ExpressionSyntax end)
        : this(start, Maybe.From(end))
    {
    }

    private SwitchCasePatternSyntax(ExpressionSyntax start, Maybe<ExpressionSyntax> end)
    {
        Start = start;
        End = end;
        TypePattern = Maybe<UnionTypePatternSyntax>.None;
    }

    public SwitchCasePatternSyntax(string type, string designation, SourceSpan designationSpan = default, TypeSyntax? writtenType = null)
    {
        Start = new IdentifierSyntax(type);
        End = Maybe<ExpressionSyntax>.None;
        TypePattern = Maybe.From(new UnionTypePatternSyntax(type, designation) { NameSpan = designationSpan, WrittenType = writtenType });
    }

    public ExpressionSyntax Start { get; }
    public Maybe<ExpressionSyntax> End { get; }
    public Maybe<UnionTypePatternSyntax> TypePattern { get; internal set; }
}

/// <summary>A type pattern, <c>Circle c</c>: the case type and the name it declares for the selected payload.</summary>
public sealed record UnionTypePatternSyntax(string Type, string Designation) : IWrittenType
{
    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; init; }

    /// <summary>Where the designation is written; none for a pattern no source produced.</summary>
    public SourceSpan NameSpan { get; init; }
}
