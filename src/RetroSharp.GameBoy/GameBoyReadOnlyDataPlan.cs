namespace RetroSharp.GameBoy;

using System.Security.Cryptography;
using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;

internal enum GameBoyReadOnlyDataPlacementKind
{
    Inline,
    Banked,
}

internal enum GameBoyReadOnlyDataTransferKind
{
    Startup,
    MapLoad,
}

internal sealed class GameBoyReadOnlyDataContent
{
    private readonly byte[] bytes;

    private GameBoyReadOnlyDataContent(byte[] bytes)
    {
        this.bytes = bytes;
        Identity = Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    public string Identity { get; }

    public ReadOnlySpan<byte> Bytes => bytes;

    public static GameBoyReadOnlyDataContent Create(ReadOnlySpan<byte> bytes) => new(bytes.ToArray());
}

internal sealed record GameBoyReadOnlyDataSlice(int Offset, int Length);

internal sealed record GameBoyReadOnlyDataPhysicalRange(
    GameBoyReadOnlyDataPlacementKind Kind,
    int PhysicalStart,
    int Length,
    byte Bank,
    ushort Address,
    int BankSlack,
    string ReportOwner,
    GameBoyReadOnlyDataPhysicalBlob? Blob = null,
    bool IsPhysicalAlias = false)
{
    public int BlobStart => Blob?.PhysicalStart ?? PhysicalStart;

    public int BlobLength => Blob?.Length ?? Length;

    public string BlobOwner => Blob?.Owner ?? ReportOwner;
}

internal sealed record GameBoyReadOnlyDataPhysicalBlob(int PhysicalStart, int Length, string Owner);

internal sealed record GameBoyReadOnlyDataBankedPlacement(byte Bank, ushort Address, string BlobLabel);

internal sealed record GameBoyReadOnlyDataTransfer(
    GameBoyReadOnlyDataTransferKind Kind,
    string SourceLabel,
    ushort Destination,
    int Length,
    string? CopyLabel,
    byte? MapId);

internal sealed record GameBoyReadOnlyDataSubLabel(string Label, int Offset);

internal sealed class GameBoyReadOnlyDataEntry
{
    internal GameBoyReadOnlyDataEntry(
        string label,
        string logicalOwner,
        string inlineReportOwner,
        GameBoyReadOnlyDataContent content,
        GameBoyReadOnlyDataSlice slice,
        GameBoyReadOnlyDataEntryKind kind,
        bool isAlias,
        int inlineEmissionOrder = int.MaxValue,
        int transferLength = 0,
        GameBoyReadOnlyDataPhysicalRange? physicalRange = null,
        byte? loadTileMapRuntimeId = null,
        IReadOnlyList<GameBoyReadOnlyDataSubLabel>? subLabels = null)
    {
        Label = label;
        LogicalOwner = logicalOwner;
        InlineReportOwner = inlineReportOwner;
        Content = content;
        Slice = slice;
        Kind = kind;
        IsAlias = isAlias;
        InlineEmissionOrder = inlineEmissionOrder;
        TransferLength = transferLength;
        PhysicalRange = physicalRange;
        LoadTileMapRuntimeId = loadTileMapRuntimeId;
        SubLabels = subLabels;
    }

    public string Label { get; }

    public string LogicalOwner { get; }

    public GameBoyReadOnlyDataContent Content { get; }

    public GameBoyReadOnlyDataSlice Slice { get; }

    public ReadOnlySpan<byte> Bytes => Content.Bytes.Slice(Slice.Offset, Slice.Length);

    public bool IsAlias { get; }

    public int LogicalBytes => Slice.Length;

    public int PhysicalBytes => PhysicalRange is null
        ? 0
        : PhysicalRange.IsPhysicalAlias || (PhysicalRange.Kind == GameBoyReadOnlyDataPlacementKind.Inline && IsAlias)
            ? 0
            : PhysicalRange.BlobLength;

    public int TransferLength { get; }

    public int BankSlack => PhysicalRange?.BankSlack ?? 0;

    public GameBoyReadOnlyDataPhysicalRange? PhysicalRange { get; }

    // The runtime id of the world whose tilemap this entry holds; null for every other entry.
    public byte? LoadTileMapRuntimeId { get; }

    internal string InlineReportOwner { get; }

    internal GameBoyReadOnlyDataEntryKind Kind { get; }

    internal int InlineEmissionOrder { get; }

    internal IReadOnlyList<GameBoyReadOnlyDataSubLabel>? SubLabels { get; }

    internal GameBoyReadOnlyDataEntry WithTransferLength(int transferLength) => new(
        Label,
        LogicalOwner,
        InlineReportOwner,
        Content,
        Slice,
        Kind,
        IsAlias,
        InlineEmissionOrder,
        transferLength,
        PhysicalRange,
        LoadTileMapRuntimeId,
        SubLabels);

    internal GameBoyReadOnlyDataEntry WithPhysicalRange(GameBoyReadOnlyDataPhysicalRange physicalRange) => new(
        Label,
        LogicalOwner,
        InlineReportOwner,
        Content,
        Slice,
        Kind,
        IsAlias,
        InlineEmissionOrder,
        TransferLength,
        physicalRange,
        LoadTileMapRuntimeId,
        SubLabels);
}

internal enum GameBoyReadOnlyDataEntryKind
{
    Primary,
    LegacyMapData,
    LegacyMapRowAlias,
    LegacyMapFlags,
    GeneratedRomTable,

    // A generated table read in place, which the fixed bank holds so that no bank switch reaches it.
    FixedRomTable,
}

internal sealed class GameBoyReadOnlyDataPlan
{
    private const int BankSize = 16 * 1024;
    private const int BankedWindowStart = 0x4000;
    private const int BankedWindowEnd = 0x8000;
    private const int FixedBankProgramStart = 0x0150;
    internal const string TileDataLabel = "tile_data";
    internal const string SpriteTileDataLabel = "sprite_tile_data";
    internal const string BackgroundTileDataLabel = "background_tile_data";
    internal const string TileMapLabel = "tilemap";
    internal const string MapDataLabel = "map_data";
    internal const string MapFlagDataLabel = "map_flags_data";
    internal const string MapRowPointerLowLabel = "map_row_ptr_lo";
    internal const string MapRowPointerHighLabel = "map_row_ptr_hi";
    private readonly IReadOnlyDictionary<string, GameBoyReadOnlyDataEntry> entriesByLabel;

    internal static string MapRowLabel(int row) => row < 0 ? $"map_row_above_{-row}" : $"map_row_{row}";

    internal static string LoadTileMapLabel(byte runtimeId) => $"map_tiles_{runtimeId}";

    // A scene's own tiles, a ROM entry for each run of them consecutive in video memory (GameBoyBackgroundTiles.Runs):
    // a second one holds those past tile 127 of a background its sprites split from.
    internal static string MapPatternDataLabel(byte runtimeId, int run = 0) =>
        run == 0 ? $"map_pattern_data_{runtimeId}" : $"map_pattern_data_{runtimeId}_high";

    internal GameBoyReadOnlyDataPlan(
        IReadOnlyList<GameBoyReadOnlyDataEntry> entries,
        IReadOnlyList<GameBoyReadOnlyDataTransfer> startupTransfers,
        IReadOnlyList<GameBoyReadOnlyDataTransfer> activationTransfers)
    {
        Entries = Array.AsReadOnly(entries.ToArray());
        StartupTransfers = Array.AsReadOnly(startupTransfers.ToArray());
        ActivationTransfers = Array.AsReadOnly(activationTransfers.ToArray());
        Transfers = Array.AsReadOnly(StartupTransfers.Concat(ActivationTransfers).ToArray());
        entriesByLabel = Entries.ToDictionary(entry => entry.Label, StringComparer.Ordinal);
    }

    public static GameBoyReadOnlyDataPlan Empty { get; } = new([], [], []);

    public IReadOnlyList<GameBoyReadOnlyDataEntry> Entries { get; }

    public IReadOnlyList<GameBoyReadOnlyDataTransfer> StartupTransfers { get; }

    public IReadOnlyList<GameBoyReadOnlyDataTransfer> ActivationTransfers { get; }

    public IReadOnlyList<GameBoyReadOnlyDataTransfer> Transfers { get; }

    internal IReadOnlyList<GameBoyReadOnlyDataEntry> PrimaryEntries =>
        Entries.Where(entry => entry.Kind == GameBoyReadOnlyDataEntryKind.Primary).ToArray();

    internal IReadOnlyList<GameBoyReadOnlyDataEntry> GeneratedRomTableEntries =>
        Entries.Where(entry => entry.Kind is GameBoyReadOnlyDataEntryKind.GeneratedRomTable or GameBoyReadOnlyDataEntryKind.FixedRomTable).ToArray();

    internal bool HasFixedRomTables => Entries.Any(entry => entry.Kind == GameBoyReadOnlyDataEntryKind.FixedRomTable);

    internal bool HasLegacyMapData => Entries.Any(entry => entry.Kind == GameBoyReadOnlyDataEntryKind.LegacyMapData);

    public GameBoyReadOnlyDataEntry Entry(string label) => entriesByLabel.TryGetValue(label, out var entry)
        ? entry
        : throw new InternalCompilerError($"Unknown Game Boy read-only data label '{label}'.");

    public bool TryEntry(string label, out GameBoyReadOnlyDataEntry entry) =>
        entriesByLabel.TryGetValue(label, out entry!);

    public static GameBoyReadOnlyDataPlan Create(
        GameBoyVideoProgram program,
        bool omitColumns,
        IReadOnlyList<Z80FamilyRomDataBlob>? extensionBlobs = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        var entries = new List<GameBoyReadOnlyDataEntry>();
        var inlineOrder = 0;
        var splitTilePayloads = SplitTilePayloads(program);
        if (splitTilePayloads is { } split)
        {
            if (split.Sprites.Bytes.Length != 0)
            {
                AddStandalone(
                    entries,
                    SpriteTileDataLabel,
                    "sprite-tile-data",
                    "read-only:sprite-tile-data",
                    split.Sprites.Bytes,
                    GameBoyReadOnlyDataEntryKind.Primary,
                    inlineOrder++);
            }

            AddStandalone(
                entries,
                BackgroundTileDataLabel,
                "background-tile-data",
                "read-only:background-tile-data",
                split.Backgrounds,
                GameBoyReadOnlyDataEntryKind.Primary,
                inlineOrder++);
        }
        else
        {
            AddStandalone(
                entries,
                TileDataLabel,
                "tile-data",
                "read-only:tile-data",
                GameBoyRomBuilder.BuildTileData(program),
                GameBoyReadOnlyDataEntryKind.Primary,
                inlineOrder++);
        }
        AddStandalone(
            entries,
            TileMapLabel,
            "tilemap",
            "read-only:tilemap",
            program.BackgroundImage.TileMap,
            GameBoyReadOnlyDataEntryKind.Primary,
            inlineOrder++);
        if (program.BackgroundImage.Activations is { } activationPlan)
        {
            var inlineOrders = activationPlan.Maps.ToDictionary(
                map => map.RuntimeId,
                map => (TileMap: inlineOrder++, Patterns: MapPatternRuns(program, activationPlan.FirstTile, map).Select(_ => inlineOrder++).ToArray()));
            foreach (var map in activationPlan.Maps)
            {
                AddStandalone(
                    entries,
                    LoadTileMapLabel(map.RuntimeId),
                    $"tilemap:{map.Name}",
                    $"tilemap:{map.Name}",
                    map.TileMap,
                    GameBoyReadOnlyDataEntryKind.Primary,
                    inlineOrders[map.RuntimeId].TileMap,
                    loadTileMapRuntimeId: map.RuntimeId);
            }

            // Each scene's own tiles, which its activation loads (#3702).
            foreach (var map in activationPlan.Maps)
            {
                foreach (var (run, label, bytes, _) in MapPatternRuns(program, activationPlan.FirstTile, map))
                {
                    var owner = run == 0 ? $"map-patterns:{map.Name}" : $"map-patterns-high:{map.Name}";
                    AddStandalone(
                        entries,
                        label,
                        owner,
                        owner,
                        bytes,
                        GameBoyReadOnlyDataEntryKind.Primary,
                        inlineOrders[map.RuntimeId].Patterns[run]);
                }
            }

            // The object pattern sets the activations load with the display off (#4570), each once.
            var activeSpriteSetIndices = activationPlan.Maps
                .Select(map => program.ObjectPatterns.SetOf(map.Symbol!))
                .OfType<GameBoyPatternSetPlace>()
                .Select(place => place.Index)
                .ToHashSet();
            foreach (var set in program.ObjectPatterns.Sets)
            {
                if (!activeSpriteSetIndices.Contains(set.Index))
                {
                    continue;
                }

                var label = MapSpriteDataLabel(set.Index);
                var owner = $"map-sprites:{set.Index}";
                AddStandalone(
                    entries,
                    label,
                    owner,
                    owner,
                    set.Data,
                    GameBoyReadOnlyDataEntryKind.Primary,
                    inlineOrder++);
            }
        }

        if (!omitColumns)
        {
            AddLegacyMapData(entries, program);
        }

        if (extensionBlobs is { Count: > 0 })
        {
            foreach (var blob in extensionBlobs)
            {
                if (blob.Data is null || blob.BankAligned || !blob.Labels.TryGetValue(blob.Label, out var mainOffset) || mainOffset != 0)
                {
                    throw new InternalCompilerError(
                        $"Extension ROM data blob '{blob.Label}' requires relocatable or bank-aligned placement, which Game Boy does not implement yet.");
                }

                var owner = blob.Owner ?? $"extension:{blob.Label}";
                AddStandalone(
                    entries,
                    blob.Label,
                    owner,
                    owner,
                    blob.Data,
                    GameBoyReadOnlyDataEntryKind.Primary,
                    inlineOrder++,
                    subLabels: blob.Labels
                        .Where(entry => !string.Equals(entry.Key, blob.Label, StringComparison.Ordinal))
                        .OrderBy(entry => entry.Value)
                        .Select(entry => new GameBoyReadOnlyDataSubLabel(entry.Key, entry.Value))
                        .ToArray());
            }
        }

        var referencedBanked = program.BankReadWork.ReferencedBankedTables.Select(table => table.FunctionName).ToHashSet(StringComparer.Ordinal);
        foreach (var table in program.GeneratedRomTables.Values.OrderBy(table => table.FunctionName, StringComparer.Ordinal))
        {
            if (table.IsBanked)
            {
                if (!referencedBanked.Contains(table.FunctionName))
                {
                    continue;
                }

                var data = table.Data;
                if (data.Length > GameBoyBankRead.BankSize)
                {
                    var chunks = GameBoyBankRead.ChunkCount(data.Length);
                    for (var chunk = 0; chunk < chunks; chunk++)
                    {
                        var offset = chunk * GameBoyBankRead.BankSize;
                        var length = Math.Min(GameBoyBankRead.BankSize, data.Length - offset);
                        var chunkBytes = new byte[length];
                        Array.Copy(data, offset, chunkBytes, 0, length);
                        AddStandalone(
                            entries,
                            GameBoyBankRead.ChunkLabel(table.Label, chunk),
                            $"banked-data:{table.FunctionName}",
                            $"banked-data:{table.FunctionName}",
                            chunkBytes,
                            GameBoyReadOnlyDataEntryKind.GeneratedRomTable);
                    }

                    continue;
                }

                AddStandalone(
                    entries,
                    table.Label,
                    $"banked-data:{table.FunctionName}",
                    $"banked-data:{table.FunctionName}",
                    data,
                    GameBoyReadOnlyDataEntryKind.GeneratedRomTable);
                continue;
            }

            AddStandalone(
                entries,
                table.Label,
                $"generated-rom-table:{table.FunctionName}",
                $"generated-rom-table:{table.FunctionName}",
                table.Data,
                table.ReadInPlace ? GameBoyReadOnlyDataEntryKind.FixedRomTable : GameBoyReadOnlyDataEntryKind.GeneratedRomTable);
        }

        var startupTransfers = new List<GameBoyReadOnlyDataTransfer>();
        if (splitTilePayloads is { } bootSplit)
        {
            if (bootSplit.Sprites.Bytes.Length != 0)
            {
                startupTransfers.Add(CreateTransfer(
                    entries,
                    GameBoyReadOnlyDataTransferKind.Startup,
                    SpriteTileDataLabel,
                    bootSplit.Sprites.Destination,
                    "copy_sprite_tiles"));
            }

            startupTransfers.Add(CreateTransfer(
                entries,
                GameBoyReadOnlyDataTransferKind.Startup,
                BackgroundTileDataLabel,
                0x9000,
                "copy_background_tiles"));
        }
        else
        {
            startupTransfers.Add(CreateTransfer(
                entries, GameBoyReadOnlyDataTransferKind.Startup, TileDataLabel, 0x8000, "copy_tiles"));
        }

        startupTransfers.Add(CreateTransfer(entries, GameBoyReadOnlyDataTransferKind.Startup, TileMapLabel, 0x9800, "copy_tilemap"));
        var activationTransfers = BuildActivationTransfers(program, entries);
        var transferredLabels = startupTransfers
            .Concat(activationTransfers)
            .Select(transfer => transfer.SourceLabel)
            .ToHashSet(StringComparer.Ordinal);
        entries = entries
            .Select(entry => transferredLabels.Contains(entry.Label)
                ? entry.WithTransferLength(entry.Slice.Length)
                : entry)
            .ToList();
        return new GameBoyReadOnlyDataPlan(entries, startupTransfers, activationTransfers);
    }

    // A split program's video memory at boot (GameBoyRomBuilder.BuildTileData) as two copies, without the gap between
    // them: from $8000 the sprites' tiles and the background's past 127, and from $9000 the background's others.
    private static ((byte[] Bytes, ushort Destination) Sprites, byte[] Backgrounds)? SplitTilePayloads(GameBoyVideoProgram program)
    {
        if (!program.UsesSplitVideoTileRegions)
        {
            return null;
        }

        var image = GameBoyRomBuilder.BuildTileData(program);
        var first = program.FirstSpriteTile * 16;
        var bootSpriteTileCount = program.ObjectPatterns.BootTileCount(program.BackgroundImage.Activations?.StartupSymbol);
        var bootSpriteEnd = (program.FirstSpriteTile + bootSpriteTileCount) * 16;
        var end = GameBoyRomBuilder.BackgroundTileRuns(program)
            .Where(run => run.Address < 0x9000)
            .Select(run => run.Address - 0x8000 + run.Count * 16)
            .Append(bootSpriteEnd)
            .Max();
        var spriteBytes = end > first ? image[first..end] : [];
        return ((spriteBytes, checked((ushort)(0x8000 + first))), image[0x1000..]);
    }

    // The runs of a scene's own tiles consecutive in video memory, each with its ROM entry's label and bytes.
    private static IEnumerable<(int Run, string Label, byte[] Bytes, ushort Destination)> MapPatternRuns(
        GameBoyVideoProgram program,
        int firstTile,
        GameBoyMapImage map) =>
        program.BackgroundTiles
            .Runs(firstTile, map.TileCount, program.UsesSplitVideoTileRegions)
            .Select((run, index) => (
                index,
                MapPatternDataLabel(map.RuntimeId, index),
                map.Patterns[((run.Slot - firstTile) * 16)..((run.Slot - firstTile + run.Count) * 16)],
                run.Address));

    internal GameBoyReadOnlyDataPlan WithBankedPlacements(
        IReadOnlyDictionary<string, GameBoyReadOnlyDataBankedPlacement> placements)
    {
        var entriesByLabel = Entries.ToDictionary(entry => entry.Label, StringComparer.Ordinal);
        var placed = Entries.Select(entry =>
        {
            if (!placements.TryGetValue(entry.Label, out var placement))
            {
                return entry;
            }

            var blob = entriesByLabel[placement.BlobLabel];
            var blobPlacement = placements[blob.Label];
            var physicalStart = placement.Bank * BankSize + placement.Address - BankedWindowStart;
            var slack = BankedWindowEnd - placement.Address - entry.Slice.Length;
            var blobStart = blobPlacement.Bank * BankSize + blobPlacement.Address - BankedWindowStart;
            return entry.WithPhysicalRange(new GameBoyReadOnlyDataPhysicalRange(
                GameBoyReadOnlyDataPlacementKind.Banked,
                physicalStart,
                entry.Slice.Length,
                placement.Bank,
                placement.Address,
                slack,
                $"read-only:{blob.Label}",
                new GameBoyReadOnlyDataPhysicalBlob(blobStart, blob.Slice.Length, $"read-only:{blob.Label}"),
                IsPhysicalAlias: entry.Label != blob.Label));
        }).ToArray();
        return new GameBoyReadOnlyDataPlan(placed, StartupTransfers, ActivationTransfers);
    }

    /// <param name="physicalStartOf">
    /// Where a program offset lands in the ROM image; by default, contiguously after the header.
    /// </param>
    internal GameBoyReadOnlyDataPlan ResolveInlinePlacements(GbBuilder builder, Func<int, int>? physicalStartOf = null)
    {
        physicalStartOf ??= offset => checked(FixedBankProgramStart + offset);
        var placed = Entries.Select(entry =>
        {
            if (entry.PhysicalRange is not null || !builder.TryLabelOffset(entry.Label, out var offset))
            {
                return entry;
            }

            var physicalStart = physicalStartOf(offset);
            var bank = checked((byte)(physicalStart / BankSize));
            var address = checked((ushort)(bank == 0
                ? physicalStart
                : BankedWindowStart + physicalStart % BankSize));
            var endInBank = (physicalStart + entry.Slice.Length) % BankSize;
            var slack = endInBank == 0 ? 0 : BankSize - endInBank;
            var isPhysicalAlias = entry.IsAlias;
            GameBoyReadOnlyDataPhysicalBlob? blob = null;
            if (isPhysicalAlias
                && TryFindContainingInlineEntry(entry, builder, out var owner, out var ownerOffset))
            {
                var ownerPhysicalStart = physicalStartOf(ownerOffset);
                blob = new GameBoyReadOnlyDataPhysicalBlob(
                    ownerPhysicalStart,
                    owner.Slice.Length,
                    owner.InlineReportOwner);
            }

            return entry.WithPhysicalRange(new GameBoyReadOnlyDataPhysicalRange(
                GameBoyReadOnlyDataPlacementKind.Inline,
                physicalStart,
                entry.Slice.Length,
                bank,
                address,
                slack,
                blob?.Owner ?? entry.InlineReportOwner,
                blob,
                isPhysicalAlias));
        }).ToArray();
        return new GameBoyReadOnlyDataPlan(placed, StartupTransfers, ActivationTransfers);
    }

    private bool TryFindContainingInlineEntry(
        GameBoyReadOnlyDataEntry alias,
        GbBuilder builder,
        out GameBoyReadOnlyDataEntry owner,
        out int ownerOffset)
    {
        foreach (var candidate in Entries.Where(candidate => !candidate.IsAlias && candidate.Kind == GameBoyReadOnlyDataEntryKind.LegacyMapData))
        {
            if (!builder.TryLabelOffset(candidate.Label, out ownerOffset)
                || !builder.TryLabelOffset(alias.Label, out var aliasOffset)
                || aliasOffset < ownerOffset
                || aliasOffset + alias.Slice.Length > ownerOffset + candidate.Slice.Length)
            {
                continue;
            }

            owner = candidate;
            return true;
        }

        owner = null!;
        ownerOffset = 0;
        return false;
    }

    internal void RegisterBankedLabels(GbBuilder builder)
    {
        foreach (var entry in Entries.Where(entry =>
                     entry.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Banked))
        {
            builder.ExternalLabel(entry.Label, entry.PhysicalRange!.Address);
        }
    }

    internal void EmitPrimaryInline(GbBuilder builder)
    {
        foreach (var entry in Entries
                     .Where(entry => entry.Kind == GameBoyReadOnlyDataEntryKind.Primary)
                     .OrderBy(entry => entry.InlineEmissionOrder))
        {
            builder.Label(entry.Label);
            if (entry.SubLabels is not { Count: > 0 } subLabels)
            {
                builder.Emit(entry.Bytes.ToArray());
                continue;
            }

            var bytes = entry.Bytes;
            var cursor = 0;
            foreach (var sub in subLabels)
            {
                if (sub.Offset > cursor)
                {
                    builder.Emit(bytes.Slice(cursor, sub.Offset - cursor).ToArray());
                    cursor = sub.Offset;
                }

                builder.Label(sub.Label);
            }

            if (cursor < bytes.Length)
            {
                builder.Emit(bytes.Slice(cursor).ToArray());
            }
        }
    }

    internal void EmitGeneratedRomTables(GbBuilder builder) => EmitEntries(builder, GameBoyReadOnlyDataEntryKind.GeneratedRomTable);

    internal void EmitFixedRomTables(GbBuilder builder) => EmitEntries(builder, GameBoyReadOnlyDataEntryKind.FixedRomTable);

    private void EmitEntries(GbBuilder builder, GameBoyReadOnlyDataEntryKind kind)
    {
        foreach (var entry in Entries.Where(entry => entry.Kind == kind))
        {
            builder.Label(entry.Label);
            builder.Emit(entry.Bytes.ToArray());
        }
    }

    internal void EmitLegacyMapData(GbBuilder builder)
    {
        var map = Entries.SingleOrDefault(entry => entry.Kind == GameBoyReadOnlyDataEntryKind.LegacyMapData);
        if (map is null)
        {
            return;
        }

        var rows = Entries.Where(entry => entry.Kind == GameBoyReadOnlyDataEntryKind.LegacyMapRowAlias).ToArray();
        builder.Label(map.Label);
        foreach (var row in rows)
        {
            builder.Label(row.Label);
            foreach (var value in row.Bytes)
            {
                builder.Emit(value);
            }
        }

        builder.Label(MapRowPointerLowLabel);
        foreach (var row in rows)
        {
            builder.EmitLabelLowByte(row.Label);
        }

        builder.Label(MapRowPointerHighLabel);
        foreach (var row in rows)
        {
            builder.EmitLabelHighByte(row.Label);
        }

        var flags = Entries.SingleOrDefault(entry => entry.Kind == GameBoyReadOnlyDataEntryKind.LegacyMapFlags);
        if (flags is not null)
        {
            builder.Label(flags.Label);
            builder.Emit(flags.Bytes.ToArray());
        }
    }

    private static void AddLegacyMapData(List<GameBoyReadOnlyDataEntry> entries, GameBoyVideoProgram program)
    {
        var columns = program.BackgroundImage.Columns;
        if (columns.Height == 0)
        {
            return;
        }

        var columnCount = columns.Map.Keys.Max() + 1;
        var padding = columns.RowPadding;
        var mapContent = GameBoyReadOnlyDataContent.Create(
            [.. Enumerable.Range(0, padding).SelectMany(row => BuildMapRow(columns.Background, columnCount, row)),
                .. BuildMapRows(columns.Map, columnCount, columns.Height)]);
        entries.Add(new GameBoyReadOnlyDataEntry(
            MapDataLabel,
            "map-data:default",
            "map-data:default",
            mapContent,
            new GameBoyReadOnlyDataSlice(0, mapContent.Bytes.Length),
            GameBoyReadOnlyDataEntryKind.LegacyMapData,
            isAlias: false));
        for (var row = -padding; row < columns.Height; row++)
        {
            entries.Add(new GameBoyReadOnlyDataEntry(
                MapRowLabel(row),
                $"legacy-map-row:{row}",
                "map-data:default",
                mapContent,
                new GameBoyReadOnlyDataSlice((row + padding) * columnCount, columnCount),
                GameBoyReadOnlyDataEntryKind.LegacyMapRowAlias,
                isAlias: true));
        }

        if (columns.FlagHeight == 0)
        {
            return;
        }

        var flagColumnCount = columns.Flags.Keys.Max() + 1;
        AddStandalone(
            entries,
            MapFlagDataLabel,
            "legacy-map-flags:default",
            "map-data:default",
            BuildMapRows(columns.Flags, flagColumnCount, columns.FlagHeight),
            GameBoyReadOnlyDataEntryKind.LegacyMapFlags);
    }

    private static IReadOnlyList<GameBoyReadOnlyDataTransfer> BuildActivationTransfers(
        GameBoyVideoProgram program,
        IReadOnlyList<GameBoyReadOnlyDataEntry> entries)
    {
        if (program.BackgroundImage.Activations is not { } activationPlan)
        {
            return [];
        }

        var transfers = new List<GameBoyReadOnlyDataTransfer>();
        foreach (var map in activationPlan.Maps)
        {
            // The scene's own tiles, over those of the scene it replaces, then its tilemap. The copy also puts the
            // scene's animated tiles back on their first frame.
            foreach (var (_, label, _, destination) in MapPatternRuns(program, activationPlan.FirstTile, map))
            {
                transfers.Add(CreateTransfer(
                    entries,
                    GameBoyReadOnlyDataTransferKind.MapLoad,
                    label,
                    destination,
                    copyLabel: null,
                    map.RuntimeId));
            }

            transfers.Add(CreateTransfer(
                entries,
                GameBoyReadOnlyDataTransferKind.MapLoad,
                LoadTileMapLabel(map.RuntimeId),
                0x9800,
                copyLabel: null,
                map.RuntimeId));

            if (program.ObjectPatterns.SetOf(map.Symbol!) is { } mapSprites)
            {
                transfers.Add(CreateTransfer(
                    entries,
                    GameBoyReadOnlyDataTransferKind.MapLoad,
                    MapSpriteDataLabel(mapSprites.Index),
                    checked((ushort)(0x8000 + (mapSprites.FirstTile * 16))),
                    copyLabel: null,
                    map.RuntimeId));
            }
        }

        return transfers;
    }

    private static string MapSpriteDataLabel(int setIndex) => $"map_sprite_data_{setIndex}";

    private static GameBoyReadOnlyDataTransfer CreateTransfer(
        IReadOnlyList<GameBoyReadOnlyDataEntry> entries,
        GameBoyReadOnlyDataTransferKind kind,
        string sourceLabel,
        ushort destination,
        string? copyLabel,
        byte? mapId = null)
    {
        var source = entries.Single(entry => entry.Label == sourceLabel);
        return new GameBoyReadOnlyDataTransfer(
            kind,
            sourceLabel,
            destination,
            source.Slice.Length,
            copyLabel,
            mapId);
    }

    private static void AddStandalone(
        ICollection<GameBoyReadOnlyDataEntry> entries,
        string label,
        string logicalOwner,
        string inlineReportOwner,
        ReadOnlySpan<byte> bytes,
        GameBoyReadOnlyDataEntryKind kind,
        int inlineEmissionOrder = int.MaxValue,
        byte? loadTileMapRuntimeId = null,
        IReadOnlyList<GameBoyReadOnlyDataSubLabel>? subLabels = null)
    {
        var content = GameBoyReadOnlyDataContent.Create(bytes);
        entries.Add(new GameBoyReadOnlyDataEntry(
            label,
            logicalOwner,
            inlineReportOwner,
            content,
            new GameBoyReadOnlyDataSlice(0, content.Bytes.Length),
            kind,
            isAlias: false,
            inlineEmissionOrder,
            loadTileMapRuntimeId: loadTileMapRuntimeId,
            subLabels: subLabels));
    }

    private static byte[] BuildMapRow(IReadOnlyDictionary<int, byte[]> columns, int columnCount, int row)
    {
        var result = new byte[columnCount];
        for (var column = 0; column < columnCount; column++)
        {
            result[column] = columns.TryGetValue(column, out var tiles) ? tiles[row] : (byte)0;
        }

        return result;
    }

    private static byte[] BuildMapRows(IReadOnlyDictionary<int, byte[]> columns, int columnCount, int rowCount)
    {
        var result = new byte[checked(columnCount * rowCount)];
        for (var row = 0; row < rowCount; row++)
        {
            for (var column = 0; column < columnCount; column++)
            {
                result[row * columnCount + column] = columns.TryGetValue(column, out var tiles) ? tiles[row] : (byte)0;
            }
        }

        return result;
    }
}
