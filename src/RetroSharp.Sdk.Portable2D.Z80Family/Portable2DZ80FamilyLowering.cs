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
    // Row zero is boot. The other rows use the same one-based ids as the activation descriptors.
    // The pointer table and rows stay visible across switches of the asset and code banks.
    public static void EmitPalettes(IZ80FamilyCodeBuilder builder, byte[] boot, IEnumerable<int> scenes)
    {
        var rows = scenes.Order().ToArray();
        if (rows.Length != 0)
        {
            builder.Label("scene_palettes");
            builder.EmitLabelAddress("palette_boot");
            foreach (var id in rows) builder.EmitLabelAddress(PaletteLabel(id));
        }
        builder.Label("palette_boot");
        builder.Emit(boot);
    }

    public static string PaletteLabel(int id) => $"palette_row_{id}";

    // A holds the byte index. During activation the SDK stages the requested picture before its first transfer.
    public static void EmitColor(IZ80FamilyCodeBuilder builder, ushort? pending, ushort? active)
    {
        builder.LoadEFromA();
        builder.Emit(0x16, 0); // LD D,0
        if (pending is { } request && active is { } current)
        {
            var selected = builder.CreateLabel("palette_selected");
            builder.LoadA(request);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x20, selected);
            builder.LoadA(current);
            builder.Label(selected);
            builder.LoadLFromA();
            builder.LoadHImmediate(0);
            builder.Emit(0x29); // ADD HL,HL
            builder.Emit(0x01); // LD BC,table
            builder.EmitLabelAddress("scene_palettes");
            builder.Emit(0x09, 0x4E, 0x23, 0x66, 0x69); // ADD HL,BC / LD C,(HL) / INC HL / LD H,(HL) / LD L,C
        }
        else builder.LoadHlLabel("palette_boot");
        builder.AddHlDe();
        builder.LoadAFromHl();
    }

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
