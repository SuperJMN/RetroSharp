namespace RetroSharp.Z80Family;

using RetroSharp.Parser;

/// <summary>
/// Shared call-site operand evaluation for the <c>sprite_entry_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs)</c>
/// hardware intrinsic on Z80-family targets (#3346, #4823): evaluates all five arguments left-to-right with tracked
/// stack depth and invokes the target's fixed-bank routine with <c>A = index, B = x, C = y, D = tile, E = attrs</c>.
/// </summary>
internal static class Z80FamilySpriteEntry
{
    internal static void EmitCall(Z80FamilyLanguageCompiler core, Z80FamilyBuilder builder, FunctionCall call, string routineLabel)
    {
        var args = call.Parameters.ToList();
        core.EmitExpressionToA(args[0]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[1]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[2]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[3]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[4]);
        builder.LoadEFromA();
        core.PopTemporaryAf();
        builder.LoadDFromA();
        core.PopTemporaryAf();
        builder.LoadCFromA();
        core.PopTemporaryAf();
        builder.LoadBFromA();
        core.PopTemporaryAf();
        builder.JumpAbsolute(0xCD, routineLabel); // CALL
    }
}
