namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// A kind the game collects with <c>Scene.Collect</c> (#1444) as one world holds it: the code of the kind and
/// its name in the game's <c>enum TileKind</c>, the tile a collected cell shows (the tileset tile the collectible's <c>collected</c> property names, by
/// its global id in the world's map, and by that name), the kind code that tile carries, 0 for none, and the authored cell
/// where the world first shows that tile, whose picture each target copies for a collected cell.
/// </summary>
public sealed record WorldCollectibleKind(int Code, string Kind, uint ReplacementGid, string ReplacementName, int ReplacementCode, int ReplacementColumn, int ReplacementRow);

/// <summary>
/// The collectibles of one world (#1444), the target-neutral tables every target reads them from. A
/// collectible is one authored Tiled cell whose world-layer tile has a kind the game collects; it covers
/// <see cref="CellWidth"/> by <see cref="CellHeight"/> 8x8 world cells, and the game remembers it with one
/// bit, its index in this world. Collectibles are numbered column by column, top to bottom.
/// </summary>
/// <remarks>
/// <see cref="ColumnStarts"/> holds, for each authored column and one past the last, the index of its
/// first collectible, and <see cref="Rows"/> the authored row of each, so a cell finds its index by
/// scanning its own column's entries. <see cref="KindIndexes"/> says which of <see cref="Kinds"/> each one
/// is. A world holds at most <see cref="MaxCollectibles"/>, so an index and a count fit a byte. A camera that
/// streams rows (#1503) walks a row's collectibles through <see cref="RowStarts"/>, <see cref="RowOrder"/> and
/// <see cref="RowColumns"/>.
/// </remarks>
public sealed class WorldCollectibles
{
    /// <summary>The most collectibles one world holds: each index and the count past them fit a byte.</summary>
    public const int MaxCollectibles = 255;

    /// <summary>The bytes of RAM that remember the collectibles of any world: one bit each.</summary>
    public const int MaxStateBytes = (MaxCollectibles + 7) / 8;

    /// <summary>The reserve of <see cref="MaxStateBytes"/> Scene.Collect remembers collected tiles in (#1444).</summary>
    public static CapacityLimit Reserve { get; } = CapacityLimit.Bytes(
        "collectibles",
        MaxStateBytes,
        "collectibles is the RAM Scene.Collect remembers collected tiles in: one bit per collectible of the scene " +
        $"that holds the most, of a fixed reserve of {MaxStateBytes} bytes ({MaxCollectibles} collectibles). Its queue of redraws and its " +
        "scratch take a further fixed region the target documents, and a program that never calls Scene.Collect " +
        "has none of it.",
        "Place fewer collectibles in the scene that holds the most: Scene.Collect remembers each with one bit of " +
        $"RAM, which every scene shares, and a scene holds at most {MaxCollectibles}.");

    /// <summary>The Tiled property that names the tile a collected cell shows.</summary>
    public const string CollectedProperty = TiledTileNames.CollectedProperty;

    /// <summary>The Tiled property that gives a tile the name another tile's property refers to.</summary>
    public const string NameProperty = TiledTileNames.NameProperty;

    private WorldCollectibles(
        int cellWidth,
        int cellHeight,
        int columns,
        int authoredRows,
        byte[] columnStarts,
        byte[] rows,
        byte[] kindIndexes,
        IReadOnlyList<WorldCollectibleKind> kinds,
        string map,
        SourceSpan sceneLayerAt)
    {
        Map = map;
        SceneLayerAt = sceneLayerAt;
        CellWidth = cellWidth;
        CellHeight = cellHeight;
        Columns = columns;
        AuthoredRows = authoredRows;
        ColumnStarts = columnStarts;
        Rows = rows;
        KindIndexes = kindIndexes;
        Kinds = kinds;
        var order = Enumerable.Range(0, rows.Length).OrderBy(index => rows[index]).ThenBy(ColumnOf).ToArray();
        RowOrder = order.Select(index => (byte)index).ToArray();
        RowColumns = order.Select(index => (byte)ColumnOf(index)).ToArray();
        RowStarts = Enumerable.Range(0, authoredRows + 1).Select(row => (byte)rows.Count(collectibleRow => collectibleRow < row)).ToArray();
    }

    /// <summary>The file name of the world's Tiled map, as diagnostics name it.</summary>
    public string Map { get; }

    /// <summary>Where the map's scene layer lies, for an error about the collectibles it places (#3712).</summary>
    public SourceSpan SceneLayerAt { get; }

    /// <summary>8x8 world cells across one authored cell, a power of two.</summary>
    public int CellWidth { get; }

    /// <summary>8x8 world cells down one authored cell, a power of two.</summary>
    public int CellHeight { get; }

    /// <summary>Shift from a world cell column to its authored column.</summary>
    public int ShiftX => int.Log2(CellWidth);

    /// <summary>Shift from a world cell row to its authored row.</summary>
    public int ShiftY => int.Log2(CellHeight);

    /// <summary>Authored columns of the world.</summary>
    public int Columns { get; }

    /// <summary>Authored rows of the world.</summary>
    public int AuthoredRows { get; }

    /// <summary>The world's height in 8x8 tiles.</summary>
    public int Height => AuthoredRows * CellHeight;

    /// <summary>The world's size in 8x8 tiles.</summary>
    public Size2D Size => new(Columns * CellWidth, Height);

    /// <summary>For each authored column, and one past the last, the index of its first collectible.</summary>
    public IReadOnlyList<byte> ColumnStarts { get; }

    /// <summary>
    /// For each authored row, and one past the last, where its collectibles start in <see cref="RowOrder"/> and
    /// <see cref="RowColumns"/> (#1503).
    /// </summary>
    public IReadOnlyList<byte> RowStarts { get; }

    /// <summary>The index of each collectible, row by row from the top, each row from the left (#1503).</summary>
    public IReadOnlyList<byte> RowOrder { get; }

    /// <summary>The authored column of each collectible of <see cref="RowOrder"/>, in its order (#1503).</summary>
    public IReadOnlyList<byte> RowColumns { get; }

    /// <summary>The authored row, counted from the world's first row, of each collectible.</summary>
    public IReadOnlyList<byte> Rows { get; }

    /// <summary>Which of <see cref="Kinds"/> each collectible is.</summary>
    public IReadOnlyList<byte> KindIndexes { get; }

    /// <summary>The collectible kinds this world holds, in code order.</summary>
    public IReadOnlyList<WorldCollectibleKind> Kinds { get; }

    /// <summary>How many collectibles the world holds.</summary>
    public int Count => Rows.Count;

    /// <summary>The bytes that remember this world's collectibles, one bit each.</summary>
    public int StateBytes => (Count + 7) / 8;

    /// <summary>
    /// The RAM bytes a program's collectible bits take: the bytes of the world that holds the most, which
    /// every world shares; 0 for a program that collects but whose worlds hold none.
    /// </summary>
    public static int StateBytesOf(IEnumerable<WorldCollectibles?> worlds) =>
        worlds.Select(world => world?.StateBytes ?? 0).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The name under which a program that collects publishes its collectible bits for tools
    /// (<see cref="SdkPluginLinkedOutput.LibraryStorage"/>, #4308).
    /// </summary>
    public const string PublishedName = "Scene.Collect";

    /// <summary>
    /// The collectible bits as a tool reads them, for a program over <paramref name="scenes"/>, each its id, its
    /// <c>SceneAsset</c>'s name (null for the only scene of a program that activates none) and its collectibles (none in a
    /// program that never collects), published under <see cref="PublishedName"/>: a struct of one field per collectible of
    /// each scene, named by its place in that order, each a <c>Collectible</c> of its <c>scene</c>, a <c>SceneId</c>
    /// constant of the scene's runtime id, the value the active scene's byte holds for it, whose enum member names it (in a
    /// program that activates scenes), its authored <c>column</c> and its <c>row</c> from the scene's first, its
    /// <c>kind</c>, a constant of its code in the game's <c>enum TileKind</c> whose enum member names it,
    /// <c>collected</c>, a <c>TiledGid</c> constant of the global id in the scene's map of the tile a taken one shows,
    /// whose enum member is that tile's Tiled name, and <c>taken</c>, the byte at <paramref name="bitsAddress"/> in <paramref name="region"/> that
    /// holds its bit, with <c>mask</c>, the constant mask of the bit, set once the collectible is taken while its scene is
    /// active (<see cref="WorldStatePublication"/>); the other scenes' bits mean nothing then. Nothing for a program whose
    /// scenes hold no collectibles.
    /// </summary>
    public static IReadOnlyDictionary<string, SdkPluginLinkedStorage> Published(
        SdkPluginMemoryRegion region,
        ushort? bitsAddress,
        IReadOnlyList<(int Id, string? Name, WorldCollectibles? Collectibles)> scenes)
    {
        if (scenes.All(scene => scene.Collectibles is null or { Count: 0 }))
        {
            return new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal);
        }

        var bits = bitsAddress ?? throw new InternalCompilerError("A program that collects tiles publishes its collectible bits, whose RAM no target reserved.");
        var fields = new List<SdkPluginLinkedField>();
        foreach (var (id, name, collectibles) in scenes)
        {
            for (var index = 0; index < (collectibles?.Count ?? 0); index++)
            {
                var kind = collectibles!.Kinds[collectibles.KindIndexes[index]];
                var at = checked((ushort)(bits + (index / 8)));
                List<SdkPluginLinkedField> cell = name is null ? [] : [new("scene", SdkPluginLinkedStorage.Constant("SceneId", id, [new SdkPluginLinkedEnumMember(id, name)]))];
                cell.AddRange(
                [
                    new("column", SdkPluginLinkedStorage.Constant("u8", collectibles.ColumnOf(index))),
                    new("row", SdkPluginLinkedStorage.Constant("u8", collectibles.Rows[index])),
                    new("kind", SdkPluginLinkedStorage.Constant("TileKind", kind.Code, [new SdkPluginLinkedEnumMember(kind.Code, kind.Kind)])),
                    new("collected", SdkPluginLinkedStorage.Constant("TiledGid", checked((int)kind.ReplacementGid), [new SdkPluginLinkedEnumMember(checked((int)kind.ReplacementGid), kind.ReplacementName)])),
                    new("taken", new SdkPluginLinkedStorage(SdkPluginLinkedStorageKind.Scalar, "u8", region, at, 1, wireType: "u8")),
                    new("mask", SdkPluginLinkedStorage.Constant("u8", 1 << (index % 8))),
                ]);
                fields.Add(new(fields.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), new SdkPluginLinkedStorage(
                    SdkPluginLinkedStorageKind.Struct, "Collectible", region, at, 1, fields: cell)));
            }
        }

        return new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal)
        {
            [PublishedName] = new(
                SdkPluginLinkedStorageKind.Struct,
                PublishedName,
                region,
                bits,
                StateBytesOf(scenes.Select(scene => scene.Collectibles)),
                fields: fields),
        };
    }

    /// <summary>
    /// An authored column that holds the most collectibles, and how many it holds, as a crowded-column refusal names
    /// them (#3712).
    /// </summary>
    public (int Column, int Collectibles) FullestColumn => Enumerable.Range(0, Columns)
        .Select(column => (Column: column, Collectibles: ColumnStarts[column + 1] - ColumnStarts[column]))
        .MaxBy(column => column.Collectibles);

    /// <summary>The most collectibles one authored column holds.</summary>
    public int MaxPerColumn => FullestColumn.Collectibles;

    /// <summary>The most 8x8 tiles of collectibles one authored column holds: what a streamed column redraws once every collectible in it is taken.</summary>
    public int MaxColumnTiles => MaxPerColumn * CellHeight;

    /// <summary>The authored column of collectible <paramref name="index"/>.</summary>
    public int ColumnOf(int index)
    {
        var column = 0;
        while (ColumnStarts[column + 1] <= index)
        {
            column++;
        }

        return column;
    }

    /// <summary>
    /// The collectible that covers 8x8 world cell (<paramref name="x"/>, <paramref name="y"/>), with the tile its
    /// replacement (<paramref name="replacements"/>, this world's) shows there once collected, or null for a cell that is
    /// none, outside the world among them.
    /// </summary>
    public Cell? CellAt(WorldCollectibleReplacements replacements, int x, int y)
    {
        var column = x / CellWidth;
        var row = y / CellHeight;
        if (x < 0 || y < 0 || column >= Columns)
        {
            return null;
        }

        for (var index = ColumnStarts[column]; index < ColumnStarts[column + 1]; index++)
        {
            if (Rows[index] == row)
            {
                return new Cell(index, replacements.Tile(this, KindIndexes[index], x % CellWidth, y % CellHeight));
            }
        }

        return null;
    }

    /// <summary>
    /// A world cell that a collectible covers: the collectible's <paramref name="Index"/>, whose bit remembers it, and
    /// the tile <paramref name="ReplacementTile"/> the cell shows once collected.
    /// </summary>
    public sealed record Cell(int Index, byte ReplacementTile)
    {
        /// <summary>The byte of the collectible bits, counted from their first, that holds this collectible's bit.</summary>
        public int StateByte => Index / 8;

        /// <summary>The mask of this collectible's bit in <see cref="StateByte"/>.</summary>
        public byte Mask => (byte)(1 << (Index % 8));
    }

    /// <summary>
    /// The collectibles of <paramref name="map"/> whose kinds the game collects (<paramref name="collectibleCodes"/>,
    /// codes in <paramref name="tileKinds"/>, the members of the game's <c>enum TileKind</c>), or null when it holds
    /// none. Each collectible tile names its replacement with a <c>collected</c> property: the <c>name</c> of another
    /// tile of its tileset, which must have the same collision flags and another kind. The cells must be a power of
    /// two of 8x8 cells each way, and the world holds at most <see cref="MaxCollectibles"/>.
    /// </summary>
    public static WorldCollectibles? Create(LogicalTiledMap map, string displayName, IReadOnlyList<string> tileKinds, IReadOnlyCollection<int> collectibleCodes)
    {
        if (collectibleCodes.Count == 0)
        {
            return null;
        }

        var geometry = map.Geometry;
        var kinds = new SortedDictionary<int, WorldCollectibleKind>();
        var cells = new List<(int Column, int Row, int Code)>();
        for (var column = 0; column < geometry.SourceWidth; column++)
        {
            for (var row = 0; row < geometry.WorldHeight; row++)
            {
                var gid = LogicalTileset.CleanTiledGid(map.WorldGids[(geometry.WorldY + row) * geometry.SourceWidth + column]);
                if (gid == 0 || Tile(map, gid) is not var (tileset, localId) || tileset.KindForTile(localId) is not { } kind)
                {
                    continue;
                }

                var code = Code(tileKinds, kind);
                if (!collectibleCodes.Contains(code))
                {
                    continue;
                }

                var where = $"Tiled map '{displayName}' tileset '{tileset.Name}' tile {localId}";
                if (!kinds.TryGetValue(code, out var collectible))
                {
                    collectible = Kind(tileset, localId, code, kind, where, tileKinds);
                    kinds.Add(code, collectible);
                }
                else if (Kind(tileset, localId, code, kind, where, tileKinds) != collectible)
                {
                    throw new InvalidOperationException(
                        $"{where} is a '{kind}' collectible that shows another tile once collected than the other '{kind}' tiles of the map; the game collects a kind with one replacement tile, so give every '{kind}' tile the same '{CollectedProperty}' name.");
                }

                cells.Add((column, row, code));
            }
        }

        if (cells.Count == 0)
        {
            return null;
        }

        if (!IsCollectibleScale(geometry.TileScaleX) || !IsCollectibleScale(geometry.TileScaleY))
        {
            throw new InvalidOperationException(
                $"Tiled map '{displayName}' has collectibles on {geometry.TileScaleX * 8}x{geometry.TileScaleY * 8} tiles; Scene.Collect takes tiles of 8, 16 or 32 pixels each way.");
        }

        if (cells.Count > MaxCollectibles)
        {
            throw new InvalidOperationException(
                $"Tiled map '{displayName}' holds {cells.Count} collectibles; a scene holds at most {MaxCollectibles}, each remembered with one bit of RAM ({MaxStateBytes} bytes in all).");
        }

        if (geometry.SourceWidth > 255 || geometry.WorldHeight > 255)
        {
            throw new InvalidOperationException(
                $"Tiled map '{displayName}' is {geometry.SourceWidth}x{geometry.WorldHeight} tiles; a scene with collectibles is at most 255 tiles each way.");
        }

        // A collected cell shows the replacement tile as the world shows it elsewhere, so its patterns are
        // in the world's tile set.
        var kindList = kinds.Values.Select(kind => Placed(map, displayName, kind)).ToArray();
        var columnStarts = new byte[geometry.SourceWidth + 1];
        var next = 0;
        for (var column = 0; column <= geometry.SourceWidth; column++)
        {
            columnStarts[column] = checked((byte)next);
            next += cells.Count(cell => cell.Column == column);
        }

        return new WorldCollectibles(
            geometry.TileScaleX,
            geometry.TileScaleY,
            geometry.SourceWidth,
            geometry.WorldHeight,
            columnStarts,
            cells.Select(cell => checked((byte)cell.Row)).ToArray(),
            cells.Select(cell => (byte)Array.FindIndex(kindList, kind => kind.Code == cell.Code)).ToArray(),
            kindList,
            displayName,
            map.WorldLayerAt);
    }

    /// <summary>
    /// The refusal of collectibles of tile kind <paramref name="kind"/> whose replacement a target cannot redraw, with
    /// the target's hardware <paramref name="reason"/>, a clause that goes on from the collectible, placed
    /// <paramref name="at"/> the author's Scene.Collect call.
    /// </summary>
    public static CompilerDiagnosticException UndrawnReplacement(string kind, string reason, SourceSpan at) =>
        Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget, $"A collectible of tile kind {kind} {reason}.");

    /// <summary>
    /// Rejects, <paramref name="at"/> the author's Scene.Collect call, worlds that collect one kind into replacement
    /// tiles of different kinds: a collected cell reads as its replacement's kind, which each target answers from one
    /// table whatever world is active.
    /// </summary>
    public static void RequireOneReplacementKind(IEnumerable<WorldCollectibles> worlds, SourceSpan at)
    {
        foreach (var group in worlds.SelectMany(world => world.Kinds).GroupBy(kind => kind.Code))
        {
            if (group.Select(kind => kind.ReplacementCode).Distinct().Count() > 1)
            {
                throw Diagnostics.Error(
                    at,
                    DiagnosticCodes.SdkOperationTarget,
                    $"The scenes collect tile kind {group.First().Kind} into replacement tiles of different kinds; give the replacement tiles one kind, or none, in every scene.");
            }
        }
    }

    /// <summary>
    /// The replacement collectible tile <paramref name="localId"/> of <paramref name="tileset"/>, of tile kind
    /// <paramref name="kind"/> (<paramref name="code"/>), names, checked: a named tile of the same tileset, with the same
    /// collision flags and another kind; a placed collectible and a tile the game draws in a changed cell (#3710) alike. Its
    /// replacement column and row are not placed yet.
    /// </summary>
    internal static WorldCollectibleKind Kind(LogicalTileset tileset, int localId, int code, string kind, string where, IReadOnlyList<string> tileKinds)
    {
        if (!tileset.CollectedTiles.TryGetValue(localId, out var name))
        {
            throw new InvalidOperationException(
                $"{where} is a '{kind}' tile, which the game collects with Scene.Collect, but names no tile to show once collected; give it a string property '{CollectedProperty}' naming another tile of the tileset, which has that name in its own '{NameProperty}' property.");
        }

        var named = tileset.TileNames.Where(entry => string.Equals(entry.Value, name, StringComparison.Ordinal)).Select(entry => entry.Key).ToArray();
        if (named.Length == 0)
        {
            throw new InvalidOperationException(
                $"{where} shows the tile named '{name}' once collected, but no tile of tileset '{tileset.Name}' has that name; give the replacement tile a string property '{NameProperty}' with the value '{name}'.");
        }

        if (named.Length > 1)
        {
            throw new InvalidOperationException(
                $"{where} shows the tile named '{name}' once collected, and tileset '{tileset.Name}' names tiles {string.Join(" and ", named)} so; give each tile a name of its own.");
        }

        var replacement = named[0];
        if (replacement == localId)
        {
            throw new InvalidOperationException($"{where} names itself as the tile to show once collected; name another tile.");
        }

        if (tileset.FlagsForTile(replacement) != tileset.FlagsForTile(localId))
        {
            throw new InvalidOperationException(
                $"{where} is collected into tile {replacement} ('{name}'), whose collision flags ({tileset.FlagsForTile(replacement)}) differ from its own ({tileset.FlagsForTile(localId)}); collecting changes what a cell shows and its kind, not its collision, so give both tiles the same 'retrosharpCollision'.");
        }

        var replacementCode = tileset.KindForTile(replacement) is { } replacementKind ? Code(tileKinds, replacementKind) : 0;
        if (replacementCode == code)
        {
            throw new InvalidOperationException(
                $"{where} is collected into tile {replacement} ('{name}'), which is a '{kind}' tile too; a collected cell must stop being '{kind}', so give the replacement another kind or none.");
        }

        return new WorldCollectibleKind(code, kind, checked((uint)(tileset.FirstGid + replacement)), name, replacementCode, -1, -1);
    }

    private static WorldCollectibleKind Placed(LogicalTiledMap map, string displayName, WorldCollectibleKind kind)
    {
        var geometry = map.Geometry;
        for (var row = 0; row < geometry.WorldHeight; row++)
        {
            for (var column = 0; column < geometry.SourceWidth; column++)
            {
                // The world import refuses flipped and rotated tiles, so every placement shows the tile as authored.
                if (LogicalTileset.CleanTiledGid(map.WorldGids[(geometry.WorldY + row) * geometry.SourceWidth + column]) == kind.ReplacementGid)
                {
                    return kind with { ReplacementColumn = column, ReplacementRow = row };
                }
            }
        }

        var (tileset, localId) = Tile(map, kind.ReplacementGid)!.Value;
        throw new InvalidOperationException(
            $"Tiled map '{displayName}' shows tile {localId} of tileset '{tileset.Name}' ('{tileset.TileNames[localId]}') where a collectible was collected, but none of its scene cells uses that tile; a collected cell shows the replacement tile as the scene shows it, so place it in the scene layer at least once.");
    }

    private static (LogicalTileset Tileset, int LocalId)? Tile(LogicalTiledMap map, uint gid)
    {
        for (var i = map.Tilesets.Count - 1; i >= 0; i--)
        {
            var tileset = map.Tilesets[i];
            var localId = (long)gid - tileset.FirstGid;
            if (localId >= 0 && localId < tileset.TileCount)
            {
                return (tileset, (int)localId);
            }
        }

        return null;
    }

    private static int Code(IReadOnlyList<string> tileKinds, string kind)
    {
        for (var code = 0; code < tileKinds.Count; code++)
        {
            if (string.Equals(tileKinds[code], kind, StringComparison.Ordinal))
            {
                return code;
            }
        }

        // The import that gives cells their kinds already stopped the build on an undeclared name.
        return 0;
    }

    // Tiles of 8, 16 or 32 pixels: 1, 2 or 4 cells of 8x8 each way, a shift the targets' cell lookups take.
    private static bool IsCollectibleScale(int scale) => scale is 1 or 2 or 4;
}
