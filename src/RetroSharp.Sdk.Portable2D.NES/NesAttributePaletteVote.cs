namespace RetroSharp.Sdk.Portable2D.NES;

/// <summary>The background palette slot of one tile, and whether the tile belongs to the world layer.</summary>
internal readonly record struct NesPaletteCell(int Slot, bool IsWorldLayer);

/// <summary>
/// The one NES attribute heuristic: the palette slot a 2x2-tile attribute quadrant takes. The
/// initial nametable upload, the streamed columns and the WorldPack attribute tables all use it,
/// so a streamed column gets the slot the initial upload would have given it and no palette seam
/// appears between them.
/// </summary>
internal static class NesAttributePaletteVote
{
    /// <summary>
    /// The most common slot of the quadrant whose top-left tile is (baseX, baseY). Ties go to the
    /// slot with more world-layer tiles, then more world-layer tiles on the upper row, then more
    /// tiles on the lower row, then the lowest slot.
    /// </summary>
    public static int MostCommonSlot(int baseX, int baseY, Func<int, int, NesPaletteCell> cellAt)
    {
        Span<int> counts = stackalloc int[4];
        Span<int> worldCounts = stackalloc int[4];
        Span<int> upperWorldCounts = stackalloc int[4];
        Span<int> lowerRowCounts = stackalloc int[4];
        for (var y = baseY; y < baseY + 2; y++)
        {
            for (var x = baseX; x < baseX + 2; x++)
            {
                var cell = cellAt(x, y);
                var slot = cell.Slot;
                counts[slot]++;
                if (cell.IsWorldLayer)
                {
                    worldCounts[slot]++;
                    if (y == baseY)
                    {
                        upperWorldCounts[slot]++;
                    }
                }

                if (y == baseY + 1)
                {
                    lowerRowCounts[slot]++;
                }
            }
        }

        var bestSlot = 0;
        for (var slot = 1; slot < counts.Length; slot++)
        {
            if (IsBetter(slot, bestSlot, counts, worldCounts, upperWorldCounts, lowerRowCounts))
            {
                bestSlot = slot;
            }
        }

        return bestSlot;
    }

    private static bool IsBetter(
        int candidate,
        int incumbent,
        ReadOnlySpan<int> counts,
        ReadOnlySpan<int> worldCounts,
        ReadOnlySpan<int> upperWorldCounts,
        ReadOnlySpan<int> lowerRowCounts)
    {
        if (counts[candidate] != counts[incumbent])
        {
            return counts[candidate] > counts[incumbent];
        }

        if (worldCounts[candidate] != worldCounts[incumbent])
        {
            return worldCounts[candidate] > worldCounts[incumbent];
        }

        if (upperWorldCounts[candidate] != upperWorldCounts[incumbent])
        {
            return upperWorldCounts[candidate] > upperWorldCounts[incumbent];
        }

        return lowerRowCounts[candidate] > lowerRowCounts[incumbent];
    }
}
