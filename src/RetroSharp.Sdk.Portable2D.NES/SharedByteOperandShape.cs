namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.CompilerModel;

internal enum SharedByteOperandKind
{
    None,
    Constant,
    Runtime,
}

internal readonly record struct SharedByteOperandShape(SharedByteOperandKind Kind, int Constant)
{
    internal static SharedByteOperandShape From(SdkByteExpression? expression) => expression switch
    {
        null => new(SharedByteOperandKind.None, 0),
        SdkByteExpression.Constant constant => new(SharedByteOperandKind.Constant, constant.Value),
        _ => new(SharedByteOperandKind.Runtime, 0),
    };
}
