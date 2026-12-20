namespace RetroSharp.Parser;

/// <summary>
/// Compiler IR: the release of a <c>transient</c> capture, which a lowering writes after the capture's last read and
/// a backend reads as the pop of that capture off the CPU stack.
/// </summary>
public sealed class TransientReleaseSyntax(string capture) : StatementSyntax
{
    /// <summary>The name of the capture's declaration (<see cref="DeclarationSyntax.Name"/>).</summary>
    public string Capture { get; } = capture;

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitTransientRelease(this);
}
