using RetroSharp.Core;

namespace RetroSharp.Parser;

public class QualifiedCallSyntax : ExpressionSyntax
{
    /// <summary>The call of a method on a value written as names, such as <c>Level.map</c>.</summary>
    public QualifiedCallSyntax(
        ExpressionSyntax receiver,
        string method,
        IEnumerable<ExpressionSyntax> parameters)
    {
        Receiver = NamePath.Required(receiver, nameof(QualifiedCallSyntax));
        Method = method;
        Parameters = parameters as IReadOnlyList<ExpressionSyntax> ?? parameters.ToList();
    }

    /// <summary>
    /// The receiver's names joined by dots: what messages quote and the SDK's factory names spell, and, until #2699, the
    /// key the type scopes of generics and static interfaces look a receiver up by.
    /// </summary>
    public string Qualifier => NamePath.Text(Receiver);

    /// <summary>
    /// What the method is called on, a name path (<see cref="NamePath"/>): a name, then one member access per next name.
    /// As written it may name a type, as in <c>Video.Clear()</c>, and the bind and the lowering of aggregates read it as a
    /// value, as an element's base, such as <c>Lamp::this.items</c> for <c>items</c>; once aggregates are lowered, the
    /// value every stage that needs the receiver reads.
    /// </summary>
    public ExpressionSyntax Receiver { get; }

    public string Method { get; }
    public IEnumerable<ExpressionSyntax> Parameters { get; }

    /// <summary>The type arguments as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeArgumentSyntax> WrittenTypeArguments { get; internal set; } = [];

    /// <summary>The owner's type arguments as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeArgumentSyntax> WrittenOwnerTypeArguments { get; internal set; } = [];

    /// <summary>
    /// The source stops before the call's <c>)</c>, as in <c>x.M(a,</c>, so its arguments are those read so far; only
    /// <see cref="RetroSharpParser.ParseRecovering"/> sets it, and <see cref="SyntaxRewriter"/> keeps it.
    /// </summary>
    public bool IsUnclosed { get; internal set; }

    /// <summary>The same call with other arguments.</summary>
    public QualifiedCallSyntax WithParameters(IEnumerable<ExpressionSyntax> parameters) => With(Receiver, parameters);

    /// <summary>The same call on another receiver, with other arguments.</summary>
    public QualifiedCallSyntax With(ExpressionSyntax receiver, IEnumerable<ExpressionSyntax> parameters) =>
        new QualifiedCallSyntax(receiver, Method, parameters) { IsUnclosed = IsUnclosed }.Rebuilt(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitQualifiedCall(this);
    }
}
