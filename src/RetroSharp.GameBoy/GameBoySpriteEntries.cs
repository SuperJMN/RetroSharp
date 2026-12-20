namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;

/// <summary>
/// Target-owned hardware work for <c>sprite_entry_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs)</c> on the Game Boy
/// (#3346, #4823): writes one raw 4-byte entry to shadow OAM (<c>$C200..$C29F</c>) published by VBlank OAM DMA, and
/// encodes built-in 2bpp tiles 1..5 when a program calls <c>sprite_entry_set</c> without generated background tiles.
/// </summary>
internal static class GameBoySpriteEntries
{
    internal const string RoutineLabel = "sprite_entry_set";

    internal static void EmitCall(GbBuilder builder, FunctionCall call, Z80FamilyLanguageCompiler core, bool isUsed)
    {
        if (!isUsed)
        {
            throw new InternalCompilerError("A Game Boy sprite_entry_set call was not found before emission.");
        }

        Z80FamilySpriteEntry.EmitCall(core, builder, call, RoutineLabel);
    }

    // Fixed-bank routine: A = index, B = x, C = y, D = tile, E = attrs.
    // Writes (y, x, tile, attrs) into shadow OAM at $C200 + index * 4; drops index >= 40.
    internal static void EmitRoutine(GbBuilder builder)
    {
        builder.Label(RoutineLabel);
        builder.CompareImmediate(GameBoyRuntimeMemoryLayout.Sprites.HardwareSpriteCount);
        builder.Emit(0xD0); // RET NC
        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadLFromA();
        builder.LoadHImmediate(GameBoyRuntimeMemoryLayout.Sprites.OamShadowPage);
        builder.LoadAFromC();
        builder.StoreAToHlIncrement(); // Y
        builder.LoadAFromB();
        builder.StoreAToHlIncrement(); // X
        builder.LoadAFromD();
        builder.StoreAToHlIncrement(); // tile
        builder.LoadAFromE();
        builder.StoreHlA();            // attrs
        builder.Emit(0xC9);            // RET
    }

    // Encodes BuiltinTilePatterns 1..5 into 2bpp interleaved Game Boy tile data at $8010..$805F.
    internal static void WriteBuiltinTiles(byte[] tiles)
    {
        for (var tile = 1; tile < BuiltinTilePatterns.Count; tile++)
        {
            for (var row = 0; row < BuiltinTilePatterns.Size; row++)
            {
                var lo = 0;
                var hi = 0;
                for (var column = 0; column < BuiltinTilePatterns.Size; column++)
                {
                    var color = BuiltinTilePatterns.PixelColor(tile, column, row);
                    var bit = 7 - column;
                    if ((color & 1) != 0) lo |= 1 << bit;
                    if ((color & 2) != 0) hi |= 1 << bit;
                }

                var offset = (tile * 16) + (row * 2);
                tiles[offset] = (byte)lo;
                tiles[offset + 1] = (byte)hi;
            }
        }
    }
}
