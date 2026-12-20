namespace RetroSharp.NES.Lowering;

/// <summary>Loops over runs of RAM bytes on the NES, in chunks of at most 256 so each keeps direct <c>abs,X</c> addressing.</summary>
public static class NesRamFill
{
    /// <summary>Fills <paramref name="count"/> bytes from <paramref name="baseAddress"/> with <paramref name="value"/>, leaving A = the value (when count > 0). Clobbers A and X.</summary>
    public static void EmitFill(INesCodeBuilder builder, ushort baseAddress, int count, byte value, string labelPrefix)
    {
        if (count == 0)
        {
            return;
        }

        builder.LoadAImmediate(value);
        ForEachChunk(count, (offset, length) =>
        {
            var loop = builder.CreateLabel(labelPrefix);
            builder.LoadXImmediate(length & 0xFF);
            builder.Label(loop);
            builder.DecrementX();
            builder.StoreAAbsoluteX((ushort)(baseAddress + offset));
            builder.BranchRelative(0xD0, loop); // BNE (STA preserves Z from DEX)
        });
    }

    /// <summary>Splits [0, <paramref name="count"/>) into compile-time chunks of at most 256 bytes, each given as its offset and length.</summary>
    public static void ForEachChunk(int count, Action<int, int> emitChunk)
    {
        for (var offset = 0; offset < count; offset += 256)
        {
            emitChunk(offset, Math.Min(256, count - offset));
        }
    }

    /// <summary>The CPX of a chunk's length (1..256) after an INX: none for 256, where X wraps to 0 by itself.</summary>
    public static void EmitCompareChunkLength(INesCodeBuilder builder, int length)
    {
        if (length < 256)
        {
            builder.CompareXImmediate(length);
        }
    }
}
