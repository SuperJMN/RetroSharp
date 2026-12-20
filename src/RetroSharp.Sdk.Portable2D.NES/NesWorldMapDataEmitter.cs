using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

namespace RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// Emits the resident world-map tables the map streams, tile reads and collision lookups read:
/// tile and flag rows, the flag-row pointer tables and the per-row column
/// attributes, in fixed PRG or, on MMC3, partly in pinned R7. It owns the labels of those tables.
/// </summary>
internal static class NesWorldMapDataEmitter
{
    internal const string WorldMapFlagRowPointerLowLabel = "world_map_flags_row_ptr_lo";
    internal const string WorldMapFlagRowPointerHighLabel = "world_map_flags_row_ptr_hi";

    internal static string WorldMapRowLabel(int row) => $"world_map_row_{row}";

    internal static string WorldMapFlagRowLabel(int row) => $"world_map_flags_row_{row}";

    internal static string WorldMapColumnAttributeRowLabel(int row) => $"world_map_col_attr_row_{row}";

    /// <summary>
    /// The world tables fixed PRG holds, of <paramref name="scenes"/>' map. Mapper 0 holds all of them; MMC3 moves the flag-row
    /// pointers and column attributes to pinned R7 and, without legacy world data, keeps only the
    /// flag rows a resident collision grid reads.
    /// </summary>
    internal static void EmitFixedWorldData(
        INesCodeBuilder builder,
        NesResidentMapDataInput data,
        Portable2DNesScenes scenes,
        bool isMmc3)
    {
        if (data.IncludeLegacyData)
        {
            EmitWorldMapRows(builder, scenes.Map, scenes.MapTiles);
            EmitWorldMapFlagRows(builder, scenes.Map);
            if (!isMmc3)
            {
                EmitWorldMapFlagRowPointerTables(builder, scenes.Map);
                EmitWorldColumnAttributes(builder, data.ColumnAttributeRows);
            }
        }
        else if (data.UsesResidentGrid)
        {
            // MMC3 always has pinned R7, where the row pointers live.
            EmitWorldMapFlagRows(builder, scenes.Map);
        }
    }

    /// <summary>
    /// Defines the pinned R7 labels of the flag-row pointers and column attributes from
    /// <paramref name="startAddress"/>, and returns the address after them.
    /// </summary>
    internal static int DefinePinnedWorldLabels(
        INesCodeBuilder builder,
        NesResidentMapDataInput data,
        Portable2DNesScenes scenes,
        int startAddress)
    {
        var address = startAddress;
        if (IncludesWorldFlagGrid(data) && scenes.Map is { } worldMap)
        {
            builder.DefineExternalLabel(WorldMapFlagRowPointerLowLabel, checked((ushort)address));
            address = checked(address + worldMap.Height);
            builder.DefineExternalLabel(WorldMapFlagRowPointerHighLabel, checked((ushort)address));
            address = checked(address + worldMap.Height);
        }

        if (data.IncludeLegacyData && data.ColumnAttributeRows is { } attributes)
        {
            for (var row = 0; row < attributes.Count; row++)
            {
                builder.DefineExternalLabel(WorldMapColumnAttributeRowLabel(row), checked((ushort)address));
                address = checked(address + attributes[row].Length);
            }
        }

        return address;
    }

    /// <summary>
    /// Emits the pinned R7 flag-row pointers, which point at the flag rows linked into fixed PRG,
    /// and the column attributes.
    /// </summary>
    internal static void EmitPinnedWorldData(
        INesCodeBuilder pinnedBuilder,
        IReadOnlyDictionary<string, ushort> fixedSymbolAddresses,
        NesResidentMapDataInput data,
        Portable2DNesScenes scenes)
    {
        if (IncludesWorldFlagGrid(data) && scenes.Map is { } worldMap)
        {
            for (var row = 0; row < worldMap.Height; row++)
            {
                pinnedBuilder.DefineExternalLabel(
                    WorldMapFlagRowLabel(row),
                    fixedSymbolAddresses[WorldMapFlagRowLabel(row)]);
            }

            EmitWorldMapFlagRowPointerTables(pinnedBuilder, worldMap);
        }

        if (data.IncludeLegacyData)
        {
            EmitWorldColumnAttributes(pinnedBuilder, data.ColumnAttributeRows);
        }
    }

    internal static bool IncludesWorldFlagGrid(NesResidentMapDataInput data) =>
        data.IncludeLegacyData || data.UsesResidentGrid;

    private static void EmitWorldMapRows(INesCodeBuilder builder, WorldMap2D? worldMap, WorldTileGrid? tileGrid)
    {
        if (worldMap is null || tileGrid is null)
        {
            return;
        }

        for (var row = 0; row < worldMap.Height; row++)
        {
            builder.Label(WorldMapRowLabel(row));
            for (var column = 0; column < worldMap.Width; column++)
            {
                var tileId = tileGrid.TileIdAt(column, row);
                if (tileId is < 0 or > 255)
                {
                    throw new InternalCompilerError("NES scene map tile ids must fit one byte.");
                }

                builder.Emit((byte)tileId);
            }
        }
    }

    private static void EmitWorldMapFlagRows(INesCodeBuilder builder, WorldMap2D? worldMap)
    {
        if (worldMap is null)
        {
            return;
        }

        for (var row = 0; row < worldMap.Height; row++)
        {
            builder.Label(WorldMapFlagRowLabel(row));
            for (var column = 0; column < worldMap.Width; column++)
            {
                builder.Emit((byte)worldMap.FlagsAt(column, row));
            }
        }
    }

    // Emits one attribute-byte table per visible attribute row, indexed by the streamed source column
    // divided by four (one entry per 4-column attribute block). Horizontal column streaming uses these to
    // refresh the NES attribute table so streamed background columns keep the palette slots the initial
    // upload derived.
    private static void EmitWorldColumnAttributes(INesCodeBuilder builder, IReadOnlyList<byte[]>? attributes)
    {
        if (attributes is null)
        {
            return;
        }

        for (var row = 0; row < attributes.Count; row++)
        {
            builder.Label(WorldMapColumnAttributeRowLabel(row));
            builder.Emit(attributes[row]);
        }
    }

    private static void EmitWorldMapFlagRowPointerTables(INesCodeBuilder builder, WorldMap2D? worldMap)
    {
        if (worldMap is null)
        {
            return;
        }

        builder.Label(WorldMapFlagRowPointerLowLabel);
        for (var row = 0; row < worldMap.Height; row++)
        {
            builder.EmitLabelLowByte(WorldMapFlagRowLabel(row));
        }

        builder.Label(WorldMapFlagRowPointerHighLabel);
        for (var row = 0; row < worldMap.Height; row++)
        {
            builder.EmitLabelHighByte(WorldMapFlagRowLabel(row));
        }
    }
}
