namespace RetroSharp.Parser;

/// <summary>
/// A call for which only other targets have candidates. The written names survive expansion and the
/// result type is the one the candidates agree on, if any. Only emission reports the missing variant.
/// </summary>
public sealed record MissingTargetVariant(string Name, string Caller, bool IsAuthored, string? ResultType, string Written);

public class FunctionCall : ExpressionSyntax
{
    public FunctionCall(string name, IEnumerable<ExpressionSyntax> parameters, bool hasExplicitReceiver = false)
    {
        Name = name;
        Parameters = parameters as IReadOnlyList<ExpressionSyntax> ?? parameters.ToList();
        HasExplicitReceiver = hasExplicitReceiver;
    }

    /// <summary>
    /// A deferred diagnostic with operands to evaluate in order. It has no receiver or parameter
    /// conventions, and its name cannot resolve to another function of the same source name.
    /// </summary>
    public static FunctionCall Unavailable(int ordinal, MissingTargetVariant missing, IEnumerable<ExpressionSyntax> operands) =>
        new($"<missing:{ordinal}>", operands) { MissingVariant = missing };

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitFunctionCall(this);
    }

    public string Name { get; internal set; }

    public MissingTargetVariant? MissingVariant { get; internal set; }

    /// <summary>The source call whose expansion supplied this call's location, through nested library calls.</summary>
    public string? ExpansionName { get; internal set; }

    /// <summary>Written after <c>global::</c>: the function is looked up in the global namespace only.</summary>
    public bool IsGlobal { get; init; }
    public IEnumerable<ExpressionSyntax> Parameters { get; }

    /// <summary>The type arguments as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeArgumentSyntax> WrittenTypeArguments { get; internal set; } = [];

    /// <summary>
    /// The source wrote the call on a receiver, as in <c>walkers[i].Update(1)</c>, and the first
    /// parameter is that receiver. Such a call names a method of the receiver's type, never a
    /// method of the enclosing type nor an unrelated helper of the same name.
    /// </summary>
    /// <remarks>
    /// The parser sets it. Instance method lowering and generic specialization read it, and
    /// <see cref="SyntaxRewriter"/>, static call lowering, generic specialization, type alias
    /// resolution and constant folding keep it. Static interface lowering binds the call to one concrete receiver
    /// helper and keeps it: from there on it says that the first argument is the receiver as the
    /// author wrote it, which messages quote. A rewrite that replaces that receiver clears it.
    /// </remarks>
    public bool HasExplicitReceiver { get; }

    /// <summary>
    /// The source stops before the call's <c>)</c>, as in <c>f(a,</c>, so its arguments are those read so far; only
    /// <see cref="RetroSharpParser.ParseRecovering"/> sets it, and <see cref="SyntaxRewriter"/> keeps it.
    /// </summary>
    public bool IsUnclosed { get; internal set; }

    /// <summary>The same call with other arguments, which stands for this one (<see cref="Syntax.RebuiltFrom"/>).</summary>
    public FunctionCall WithParameters(IEnumerable<ExpressionSyntax> parameters) =>
        new FunctionCall(Name, parameters, HasExplicitReceiver) { IsUnclosed = IsUnclosed, IsGlobal = IsGlobal }.Rebuilt(this);
}
