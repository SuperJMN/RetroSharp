namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Z80Family;

/// <summary>
/// Target-owned hardware work for <c>vblank_scroll_set(u8 x, u8 y)</c> on the Game Boy (#1183, #3346, #4818): keeps
/// SCX and SCY in WRAM so the next frame wait publishes them in VBlank right after OAM DMA (or writes SCX/SCY directly
/// in a program that never waits for frames).
/// </summary>
internal static class GameBoyVBlankScroll
{
    internal static void EmitCall(
        GbBuilder builder,
        FunctionCall call,
        Z80FamilyLanguageCompiler core,
        GameBoyFramePlan boundary)
    {
        SdkCallReader.RequireArity(call, 2);
        if (boundary.WaitsForFrames && !boundary.PublishesVBlankScroll)
        {
            throw new InternalCompilerError("Game Boy vblank_scroll_set was not found before emission.");
        }

        var args = call.Parameters.ToArray();
        core.EmitExpressionToA(args[0]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[1]);
        if (boundary.PublishesVBlankScroll)
        {
            builder.StoreA(GameBoyRuntimeMemoryLayout.VBlankScroll.Y);
            core.PopTemporaryAf();
            builder.StoreA(GameBoyRuntimeMemoryLayout.VBlankScroll.X);
        }
        else
        {
            builder.StoreHighRamA(0x42); // LDH (SCY),A
            core.PopTemporaryAf();
            builder.StoreHighRamA(0x43); // LDH (SCX),A
        }
    }
}
