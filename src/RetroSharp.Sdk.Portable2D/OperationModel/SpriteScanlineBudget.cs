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
        IEnumerable<int> pieceOffsets,
        int spriteHeight,
        int screenHeight)
    {
        if (y is SdkWordExpression.Variable { Location: SdkStorageLocation.RuntimeIndexedField _ })
        {
            return RelativeScanlineCounts(pieceOffsets, spriteHeight);
        }

        if (y is not SdkWordExpression.Constant constant)
        {
            return new Dictionary<int, int>();
        }

        var result = new Dictionary<int, int>();
        foreach (var (row, count) in RelativeScanlineCounts(pieceOffsets, spriteHeight))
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
    /// The hardware sprites a draw of pieces at <paramref name="pieceOffsets"/> puts on each row
    /// relative to its origin, counting each piece over <paramref name="spriteHeight"/> rows.
    /// </summary>
    public static IReadOnlyDictionary<int, int> RelativeScanlineCounts(
        IEnumerable<int> pieceOffsets,
        int spriteHeight)
    {
        var counts = new Dictionary<int, int>();
        foreach (var offset in pieceOffsets)
        {
            for (var row = offset; row < offset + spriteHeight; row++)
            {
                counts[row] = counts.GetValueOrDefault(row) + 1;
            }
        }

        return counts;
    }
}
