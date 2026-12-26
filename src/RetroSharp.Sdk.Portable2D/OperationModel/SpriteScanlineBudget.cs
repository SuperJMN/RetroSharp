using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

public static class SpriteScanlineBudget
{
    /// <summary>
    /// The most hardware sprites each scanline needs across alternatives, such as the frames a
    /// runtime frame index may select.
    /// </summary>
    public static IReadOnlyDictionary<int, int> MaximumPerScanline(this IEnumerable<IReadOnlyDictionary<int, int>> alternatives)
    {
        var maximums = new Dictionary<int, int>();
        foreach (var counts in alternatives)
        {
            foreach (var (scanline, count) in counts)
            {
                maximums[scanline] = Math.Max(maximums.GetValueOrDefault(scanline), count);
            }
        }

        return maximums;
    }

    public static IReadOnlyDictionary<int, int> HardwareSpriteScanlineCounts(
        SdkWordExpression y,
        IEnumerable<SdkSpriteBudgetPiece> pieces,
        int spriteHeight,
        int screenHeight)
    {
        if (y is SdkWordExpression.Variable { Location: SdkStorageLocation.RuntimeIndexedField _ })
        {
            return RelativeScanlineCounts(pieces, spriteHeight);
        }

        if (y is not SdkWordExpression.Constant constant)
        {
            return new Dictionary<int, int>();
        }

        var result = new Dictionary<int, int>();
        foreach (var (row, count) in RelativeScanlineCounts(pieces, spriteHeight))
        {
            var scanline = constant.Value + row;
            if (scanline >= 0 && scanline < screenHeight)
            {
                result[scanline] = count;
            }
        }

        return result;
    }

    /// <summary>
    /// The hardware sprites a draw of pieces at <paramref name="pieces"/> puts on each row
    /// relative to its origin, counting each piece over its own height or the target’s fixed <paramref name="spriteHeight"/>.
    /// </summary>
    public static IReadOnlyDictionary<int, int> RelativeScanlineCounts(
        IEnumerable<SdkSpriteBudgetPiece> pieces,
        int spriteHeight)
    {
        var counts = new Dictionary<int, int>();
        foreach (var piece in pieces)
        {
            for (var row = piece.YOffset; row < piece.YOffset + (piece.Height ?? spriteHeight); row++)
            {
                counts[row] = counts.GetValueOrDefault(row) + 1;
            }
        }

        return counts;
    }
}
