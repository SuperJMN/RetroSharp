namespace RetroSharp.MasterSystem;

using RetroSharp.Z80Family.Lowering;

/// <summary>Pure Z80 math helpers shared by Master System lowering and machine extensions.</summary>
internal static class MasterSystemMathHelpers
{
    /// <summary>
    /// HL = HL mod <paramref name="cells"/>, or mod the word at <paramref name="size"/>; when <paramref name="signed"/>,
    /// HL is a signed word and the result is floored, from 0 up. Keeps BC.
    /// </summary>
    internal static void EmitHlModulo(IZ80FamilyCodeBuilder builder, int cells, ushort? size, bool signed = false)
    {
        var reduce = builder.CreateLabel("signed_modulo");
        if (size is { } address)
        {
            builder.Emit(0xED, 0x5B, (byte)(address & 0xFF), (byte)(address >> 8)); // LD DE,(size)
        }
        else
        {
            builder.LoadDe((ushort)cells);
        }

        if (signed)
        {
            var negative = builder.CreateLabel("signed_modulo_negative");
            builder.Label(negative);
            builder.Emit(0xCB, 0x7C); // BIT 7,H
            builder.JumpRelative(0x28, reduce); // JR Z
            builder.AddHlDe();
            builder.JumpRelative(0x18, negative); // JR
        }

        builder.Label(reduce);
        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE
        builder.JumpRelative(0x30, reduce); // JR NC
        builder.AddHlDe();
    }
}
