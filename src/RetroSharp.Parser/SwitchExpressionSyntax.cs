using RetroSharp.Core;

namespace RetroSharp.Parser;

public class SwitchExpressionSyntax : ExpressionSyntax
{
    public SwitchExpressionSyntax(ExpressionSyntax subject, IReadOnlyList<SwitchExpressionArmSyntax> arms, Maybe<ExpressionSyntax> defaultValue)
    {
        Subject = subject;
        Arms = arms;
        DefaultValue = defaultValue;
    }

    public ExpressionSyntax Subject { get; }
    public IReadOnlyList<SwitchExpressionArmSyntax> Arms { get; }
    public Maybe<ExpressionSyntax> DefaultValue { get; }

    /// <summary>
    /// Whether the default value converts to the type the switch computes in, as
    /// <see cref="ConditionalExpressionSyntax.WhenTrueConverts"/> says of an arm of a <c>?:</c>.
    /// </summary>
    public bool DefaultConverts { get; init; }

    /// <summary>The integer type of the default value, as <see cref="ConditionalExpressionSyntax.WhenTrueType"/> says of an arm of a <c>?:</c>.</summary>
    public string? DefaultType { get; init; }

    /// <summary>The same switch over other parts, whose default converts as this one's does and has its type.</summary>
    public SwitchExpressionSyntax With(ExpressionSyntax subject, IReadOnlyList<SwitchExpressionArmSyntax> arms, Maybe<ExpressionSyntax> defaultValue) =>
        new(subject, arms, defaultValue) { DefaultConverts = DefaultConverts, DefaultType = DefaultType };

    /// <summary>
    /// The default arms written after the first, which the bind reports; almost always none. The stages after the bind
    /// do not keep them.
    /// </summary>
    public IReadOnlyList<RepeatedDefaultArm> RepeatedDefaults { get; internal set; } = [];

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitSwitchExpression(this);
    }
}

/// <summary>A default arm <c>_ =&gt; value</c> written after the first one of its switch expression, at <paramref name="Span"/>.</summary>
public sealed record RepeatedDefaultArm(ExpressionSyntax Value, SourceSpan Span);
