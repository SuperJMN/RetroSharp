namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

// Machine extensions still receive the source call for its declaration, spans and
// compile-time operands. A runtime argument is already evaluated at this point.
// Visitors inspecting its source can see the expression, but readers use its storage.
public sealed class EvaluatedArgument : ExpressionSyntax
{
    private readonly ExpressionSyntax source;

    internal EvaluatedArgument(ExpressionSyntax source, SdkStorageLocation location, string type)
    {
        this.source = source;
        Location = location;
        Word = new SdkWordExpression.Variable(location,
            type == "i8" ? SdkWordByteExtension.Sign : SdkWordByteExtension.None);
    }

    public SdkStorageLocation Location { get; }

    public SdkWordExpression.Variable Word { get; }

    public override void Accept(ISyntaxVisitor visitor) => source.Accept(visitor);
}
