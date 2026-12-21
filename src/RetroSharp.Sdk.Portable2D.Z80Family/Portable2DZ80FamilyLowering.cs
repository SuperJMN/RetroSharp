namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Shared Z80-family lowering root for Portable2D (Game Boy, Master System, and Game Gear).
/// Portable2D's shared Z80 emitters write through
/// <see cref="RetroSharp.Z80Family.Lowering.IZ80FamilyCodeBuilder"/>.
/// </summary>
public static class Portable2DZ80FamilyLowering
{
    public const string ExtensionId = Portable2DLibrary.PluginId;

    /// <summary>
    /// Adds two signed pixels in HL and DE before dividing by eight. HL receives the signed column,
    /// D the low byte of the pixel sum. Keeps BC unless a mixed scene also needs the unwrapped pixel.
    /// </summary>
    public static void EmitCameraColumn(IZ80FamilyCodeBuilder builder, ushort? unwrappedPixel = null)
    {
        // Bit 16 is the XOR of the sign extensions and the carry out of the word.
        var sign = builder.CreateLabel("camera_column_sign");
        builder.LoadAFromH();
        builder.Emit(0xAA); // XOR D
        builder.AddHlDe();
        builder.JumpRelative(0x30, sign); // JR NC
        builder.Emit(0x2F); // CPL
        builder.Label(sign);
        if (unwrappedPixel is { } address)
        {
            builder.Emit(0x4F); // LD C,A
            builder.StoreHlAbsolute(address);
            builder.LoadAFromC();
        }

        builder.Emit(0x55); // LD D,L
        builder.Emit(0x87); // ADD A,A: carry = bit 16
        builder.Emit(0xCB, 0x1C); // RR H
        builder.Emit(0xCB, 0x1D); // RR L
        for (var shift = 1; shift < 3; shift++)
        {
            builder.Emit(0xCB, 0x2C); // SRA H
            builder.Emit(0xCB, 0x1D); // RR L
        }
    }
}
