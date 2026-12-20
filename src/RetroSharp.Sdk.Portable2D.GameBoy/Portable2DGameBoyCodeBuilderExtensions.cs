namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Game Boy hardware-primitive helper overloads for Portable2D's Game Boy lowering assembly.
/// </summary>
internal static class Portable2DGameBoyCodeBuilderExtensions
{
    internal static void EmitSelectRomBankFromA(this IGameBoyHardwarePrimitives hardware, IZ80FamilyCodeBuilder builder, bool waitOutsideVBlank = false)
    {
        if (waitOutsideVBlank)
        {
            builder.Emit(0xF5); // PUSH AF; LY polling must not replace the requested bank.
            GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlank(builder);
            builder.Emit(0xF1); // POP AF
        }

        hardware.EmitSelectRomBankFromA();
    }
}
