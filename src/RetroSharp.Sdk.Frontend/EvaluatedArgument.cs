namespace RetroSharp.Sdk;

using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed record ArgumentStorage(int Address, string Type) : SdkStorageLocation;

// Planning sees the call before argument binding and optimization. Emission
// consumes evaluated operands but must use the same plan, even when a value
// has since folded to a constant.
public sealed class EvaluatedCall : FunctionCall
{
    internal EvaluatedCall(FunctionCall bound, ExpressionSyntax[] arguments)
        : base(bound.Name, arguments, bound.HasExplicitReceiver)
    {
        Bound = bound;
        IsGlobal = bound.IsGlobal;
    }

    // Visit operands in evaluation order, placing each in its bound parameter slot.
    // The target only needs to make nonconstant values available at a fixed address.
    internal static FunctionCall Materialize(Instruction.Primitive primitive, Func<ScalarValue, int> address,
        Func<ScalarLocation, int> storageAddress)
    {
        var call = primitive.Site;
        if (primitive.Arguments.Count == 0)
        {
            return call;
        }

        var arguments = call.Parameters.ToArray();
        foreach (var (slot, argument, location) in primitive.Arguments)
        {
            var source = arguments[slot];
            if (argument.Constant is { } bits)
            {
                var number = argument.Signed ? argument.Word ? (short)bits : (sbyte)bits : bits;
                arguments[slot] = new ConstantSyntax(number.ToString(System.Globalization.CultureInfo.InvariantCulture)).From(source);
            }
            else
            {
                var slotAddress = location is null ? address(argument) : storageAddress(location);
                var storage = new ArgumentStorage(slotAddress, argument.Type);
                arguments[slot] = new EvaluatedArgument(source, storage, argument.Type).From(source);
            }
        }
        return new EvaluatedCall(call, arguments).From(call);
    }

    /// <summary>Source operands in parameter order, before constant propagation.</summary>
    public FunctionCall Bound { get; }
}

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
            type == "i8" ? SdkWordByteExtension.Sign : LocalStorageTypes.IsWordBackedType(type)
                ? SdkWordByteExtension.None : SdkWordByteExtension.Zero);
    }

    public SdkStorageLocation Location { get; }

    public SdkWordExpression.Variable Word { get; }

    public override void Accept(ISyntaxVisitor visitor) => source.Accept(visitor);
}
