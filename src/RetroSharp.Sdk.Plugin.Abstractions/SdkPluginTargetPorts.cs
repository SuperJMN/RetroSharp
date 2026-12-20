namespace RetroSharp.Sdk.Plugin;

/// <summary>Bounded terminal for an SDK plugin integer result on the active target: a <c>u8</c> byte or an
/// <c>i16</c> word.</summary>
public sealed class SdkPluginIntegerResultTargetPort
{
    private readonly Action<byte>? emitByte;
    private readonly Action<ushort>? emitWord;

    public SdkPluginIntegerResultTargetPort(
        Action<byte>? emitByte = null,
        Action<ushort>? emitWord = null)
    {
        this.emitByte = emitByte;
        this.emitWord = emitWord;
    }

    public bool SupportsByte => emitByte is not null;
    public bool SupportsWord => emitWord is not null;

    public void Require(SdkPluginReturnKind kind)
    {
        if (kind is not (SdkPluginReturnKind.Bool or SdkPluginReturnKind.U8 or SdkPluginReturnKind.I16))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if ((kind is SdkPluginReturnKind.Bool or SdkPluginReturnKind.U8 && !SupportsByte) || (kind == SdkPluginReturnKind.I16 && !SupportsWord))
        {
            throw new NotSupportedException($"The target integer result port does not support {kind}.");
        }
    }

    public void EmitByte(byte value)
    {
        Require(SdkPluginReturnKind.U8);
        emitByte!(value);
    }

    public void EmitWord(ushort value)
    {
        Require(SdkPluginReturnKind.I16);
        emitWord!(value);
    }

    /// <summary>Restricts a context to the one result kind declared by its operation.</summary>
    public SdkPluginIntegerResultTargetPort For(SdkPluginReturnKind kind)
    {
        Require(kind);
        return kind is SdkPluginReturnKind.Bool or SdkPluginReturnKind.U8
            ? new SdkPluginIntegerResultTargetPort(emitByte)
            : new SdkPluginIntegerResultTargetPort(emitWord: emitWord);
    }
}
