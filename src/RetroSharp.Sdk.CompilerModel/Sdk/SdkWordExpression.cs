namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;

public abstract record SdkWordExpression
{
    public sealed record Constant(int Value) : SdkWordExpression;

    public sealed record Variable(
        SdkStorageLocation Location,
        SdkWordByteExtension ByteExtension = SdkWordByteExtension.None) : SdkWordExpression;

    /// <summary>
    /// Whether the value needs its high byte: a constant outside 0-255, a byte cast to a signed
    /// byte, or a variable read from 16-bit storage without a byte cast. Other bytes are 0-255.
    /// </summary>
    public bool IsWord(Func<SdkStorageLocation, bool> isWordStorage) => this switch
    {
        Constant constant => constant.Value is < 0 or > 255,
        Variable { ByteExtension: SdkWordByteExtension.Sign } => true,
        Variable { ByteExtension: SdkWordByteExtension.None } variable => isWordStorage(variable.Location),
        _ => false,
    };

    /// <summary>
    /// Whether the value may need its high byte, known before the storage's type is (a fixed routine laid out before
    /// the code that reads the value): a constant outside 0-255, a byte cast to a signed byte, or a variable read
    /// without a byte cast. A variable of byte storage answers yes here and no to <see cref="IsWord"/>.
    /// </summary>
    public bool MayBeWord => IsWord(_ => true);

    /// <summary>The value of a constant; none for a variable.</summary>
    public int? ConstantValue => this is Constant constant ? constant.Value : null;

    /// <summary>The low byte of the value: a constant's, or the byte at the variable's storage.</summary>
    public SdkByteExpression LowByte => this switch
    {
        Constant constant => new SdkByteExpression.Constant(constant.Value & 0xFF),
        Variable variable => new SdkByteExpression.Variable(variable.Location),
        _ => throw new InternalCompilerError($"Unsupported SDK word expression '{GetType().Name}'."),
    };

    /// <summary>A byte read as a word whose high byte is 0.</summary>
    public static SdkWordExpression ZeroExtended(SdkByteExpression value) => value switch
    {
        SdkByteExpression.Constant constant => new Constant(constant.Value),
        SdkByteExpression.Variable variable => new Variable(variable.Location, SdkWordByteExtension.Zero),
        _ => throw new InternalCompilerError($"Unsupported SDK byte expression '{value.GetType().Name}'."),
    };
}

public enum SdkWordByteExtension
{
    None,
    Zero,
    Sign,
}
