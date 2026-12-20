namespace RetroSharp.GameBoy;

// This is deliberately a placement-only policy. It proves that the existing
// activation copy can consume one complete tilemap from one MBC1 window; it
// neither changes the reader nor gives source code a bank-visible concept.
internal static class GameBoyTileMapBankPacking
{
    internal const int FullTileMapBytes = 32 * 32;

    internal static bool IsEligible(
        GameBoyReadOnlyDataEntry entry,
        GameBoyReadOnlyDataPlan plan,
        GameBoyVideoProgram program)
    {
        if (entry.Kind != GameBoyReadOnlyDataEntryKind.Primary
            || entry.IsAlias
            || entry.PhysicalRange is not null
            || entry.Slice.Offset != 0
            || entry.Slice.Length != entry.Content.Bytes.Length
            || entry.Slice.Length != FullTileMapBytes
            || entry.Slice.Length > 16 * 1024
            || program.BackgroundImage.Activations is not { } activationPlan)
        {
            return false;
        }

        var maps = activationPlan.Maps
            .Where(map => entry.LoadTileMapRuntimeId == map.RuntimeId)
            .ToArray();
        if (maps.Length != 1)
        {
            return false;
        }

        var map = maps[0];
        if (map.TileMap.Length != FullTileMapBytes
            || !map.TileMap.AsSpan().SequenceEqual(entry.Bytes))
        {
            return false;
        }

        return plan.ActivationTransfers.Count(transfer =>
                   transfer.Kind == GameBoyReadOnlyDataTransferKind.MapLoad
                   && transfer.MapId == map.RuntimeId
                   && transfer.Length == entry.Slice.Length
                   && string.Equals(transfer.SourceLabel, entry.Label, StringComparison.Ordinal)) == 1;
    }
}
