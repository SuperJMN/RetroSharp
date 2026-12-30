namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed record ArgumentStorage(int Address, string Type) : SdkStorageLocation;

/// <summary>
/// The value of a run-time argument the compiler worked out after its call's plan read it. It has no address: a loader
/// reads it as the immediate <see cref="Read(SdkByteExpression)"/> gives, and nothing else asks for it.
/// </summary>
internal sealed record KnownArgument(int Value, string Type) : SdkStorageLocation
{
    /// <summary><paramref name="operand"/>, or the constant to load in its place when it names a known value.</summary>
    public static SdkByteExpression Read(SdkByteExpression operand) =>
        operand is SdkByteExpression.Variable { Location: KnownArgument known } ? new SdkByteExpression.Constant(known.Value & 255) : operand;

    /// <summary><paramref name="operand"/>, or the constant its storage would widen to when it names a known value.</summary>
    public static SdkWordExpression Read(SdkWordExpression operand) =>
        operand is SdkWordExpression.Variable { Location: KnownArgument known } variable
            ? new SdkWordExpression.Constant(known.Word(variable.ByteExtension))
            : operand;

    private int Word(SdkWordByteExtension extension) =>
        extension == SdkWordByteExtension.Sign ? (sbyte)Value
        : extension == SdkWordByteExtension.None && LocalStorageTypes.IsWordBackedType(Type) ? (ushort)Value
        : Value & 255;
}

/// <summary>
/// The call an emitter receives, whose operands say what its plan read: a constant where its author wrote one, and a
/// run-time value everywhere else, also where the compiler has since worked the value out. So an emitter that asks
/// whether an operand is a constant gets the plan's answer.
/// </summary>
internal static class EvaluatedCall
{
    // Visit operands in evaluation order, placing each in its bound parameter slot.
    // The target only needs to make values the compiler does not know available at a fixed address.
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
            // What the plan read: a constant only where the call's author wrote one.
            if (SdkCallReader.IntegerValue(source) is not null)
            {
                arguments[slot] = new ConstantSyntax(argument.ConstantNumber ?? throw new InternalCompilerError(
                    $"The constant argument {slot} of '{call.Name}' reached its emitter without its value.")).From(source);
                continue;
            }

            SdkStorageLocation storage = argument.ConstantNumber is { } known
                ? new KnownArgument(known, argument.Type)
                : new ArgumentStorage(location is null ? address(argument) : storageAddress(location), argument.Type);
            arguments[slot] = new EvaluatedArgument(source, storage, argument.Type).From(source);
        }
        return call.WithParameters(arguments).From(call);
    }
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
