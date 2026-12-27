namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

/// <summary>
/// A world's Scene.Collect replacement tiles (#1444): the 8x8 tiles of each kind's replacement, kind by kind, cell by
/// cell, row by row, as the world shows the replacement tile where it first places it.
/// </summary>
public sealed record WorldCollectibleReplacements(int[] Tiles)
{
    public byte[] Bytes => Tiles.Select(tile => checked((byte)tile)).ToArray();

    /// <summary>
    /// The replacement tiles of <paramref name="collectibles"/>, read through the world's 8x8 tile at an 8x8 column and
    /// row (<c>TileAt(column, row)</c>), however the target stores the world.
    /// </summary>
    public static WorldCollectibleReplacements Of(WorldCollectibles collectibles, Func<int, int, int> tileAt)
    {
        var tiles = collectibles.Kinds
            .SelectMany(kind => Cells(collectibles, kind.ReplacementColumn, kind.ReplacementRow))
            .Select(cell => tileAt(cell.Column, cell.Row))
            .ToArray();
        return new WorldCollectibleReplacements(tiles);
    }

    /// <summary>
    /// The 8x8 tile that the replacement of kind <paramref name="kind"/> (an index into
    /// <see cref="WorldCollectibles.Kinds"/>) shows <paramref name="x"/> tiles across and <paramref name="y"/> down its
    /// cell of <paramref name="collectibles"/>.
    /// </summary>
    public int Tile(WorldCollectibles collectibles, int kind, int x, int y) =>
        Tiles[(kind * collectibles.CellHeight + y) * collectibles.CellWidth + x];

    /// <summary>
    /// The first kind of <paramref name="collectibles"/> whose replacement tile is drawn with another palette than one of
    /// its collectibles (#4002), read through the world's 8x8 tile and the palette the target shows at an 8x8 column and
    /// row (<c>TileAt(column, row)</c>, <c>PaletteAt(column, row)</c>): a blank 8x8 (tile 0) shows the backdrop in any
    /// palette, so it takes none. Null when every replacement keeps its collectibles' palette.
    /// </summary>
    public static WorldCollectibleRecolor? Recolored(WorldCollectibles collectibles, Func<int, int, int> tileAt, Func<int, int, int> paletteAt)
    {
        for (var kind = 0; kind < collectibles.Kinds.Count; kind++)
        {
            var collected = Enumerable.Range(0, collectibles.Count)
                .Where(index => collectibles.KindIndexes[index] == kind)
                .SelectMany(index => Cells(collectibles, collectibles.ColumnOf(index), collectibles.Rows[index]))
                .Where(cell => tileAt(cell.Column, cell.Row) != 0)
                .Select(cell => paletteAt(cell.Column, cell.Row))
                .Distinct()
                .Order()
                .ToArray();
            var replacement = collectibles.Kinds[kind];
            var drawn = Cells(collectibles, replacement.ReplacementColumn, replacement.ReplacementRow).Where(cell => tileAt(cell.Column, cell.Row) != 0);
            foreach (var palette in drawn.Select(cell => paletteAt(cell.Column, cell.Row)))
            {
                if (collected.Any(slot => slot != palette))
                {
                    return new WorldCollectibleRecolor(replacement.Kind, collected, palette);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The palette each kind's replacement tile of <paramref name="collectibles"/> shows, which a collected cell takes
    /// where the target writes it (#4002): the target's palette at the replacement's first 8x8 cell
    /// (<c>PaletteAt(column, row)</c>), which a target that gives one palette to a whole cell answers for the cell.
    /// </summary>
    public static byte[] Palettes(WorldCollectibles collectibles, Func<int, int, int> paletteAt) =>
        collectibles.Kinds
            .Select(kind => checked((byte)paletteAt(kind.ReplacementColumn * collectibles.CellWidth, kind.ReplacementRow * collectibles.CellHeight)))
            .ToArray();

    // The byte-wide targets enqueue the same parts, in the same order.
    public IEnumerable<(int X, int Y, byte Tile)> Parts(WorldCollectibles collectibles, int kind) =>
        Cells(collectibles, 0, 0).Select(cell => (cell.Column, cell.Row,
            checked((byte)Tile(collectibles, kind, cell.Column, cell.Row))));

    // The 8x8 cells of an authored cell, row by row.
    private static IEnumerable<(int Column, int Row)> Cells(WorldCollectibles collectibles, int column, int row) =>
        Enumerable.Range(0, collectibles.CellWidth * collectibles.CellHeight)
            .Select(offset => ((column * collectibles.CellWidth) + (offset % collectibles.CellWidth), (row * collectibles.CellHeight) + (offset / collectibles.CellWidth)));
}

/// <summary>
/// A kind whose replacement tile is drawn with another palette than its collectibles (#4002): the palettes its
/// collectibles are drawn with, and the replacement's that differs.
/// </summary>
public sealed record WorldCollectibleRecolor(string Kind, IReadOnlyList<int> Collectibles, int Replacement);

/// <summary>
/// A world with collectibles, as a target hands it to <see cref="WorldCollectiblePlan"/>: its id, its collectibles and
/// the world's 8x8 tile at an 8x8 column and row (<c>TileAt(column, row)</c>), however the target stores the world.
/// </summary>
public sealed record WorldCollectibleSource(int Id, WorldCollectibles Collectibles, Func<int, int, int> TileAt)
{
    /// <summary>
    /// The world's palette at an 8x8 column and row, where a collected cell writes its replacement's palette (#4002),
    /// or null where it writes none.
    /// </summary>
    public Func<int, int, int>? PaletteAt { get; init; }
}

/// <summary>
/// The Scene.Collect plan of a program (#1620): each world's replacement tiles and the refusals of what the target
/// does not redraw. Targets emit from it and keep their labels; they compute none of it.
/// </summary>
public sealed class WorldCollectiblePlan
{
    private readonly bool patchesQueuedColumns;

    private WorldCollectiblePlan(IReadOnlyList<World> worlds, WorldRedrawTarget target)
    {
        Worlds = worlds;
        RefusedWhileActivating = target.ActivatesWorlds;
        patchesQueuedColumns = target.PatchesQueuedColumns;
        ColumnStaleness = WorldRedrawStaleness.Of(target.ColumnRing);
        RowStaleness = WorldRedrawStaleness.Of(target.RowRing);
    }

    /// <summary>
    /// A world of the plan: its id, its collectibles, its replacement tiles and, where a collected cell writes its
    /// palette, each kind's replacement palette (<see cref="WorldCollectibleReplacements.Palettes"/>).
    /// </summary>
    public sealed record World(int Id, WorldCollectibles Collectibles, WorldCollectibleReplacements Replacements)
    {
        public IReadOnlyList<byte>? Palettes { get; init; }
    }

    /// <summary>The worlds with collectibles, in the order the target gave them.</summary>
    public IReadOnlyList<World> Worlds { get; }

    // Create checks that a kind has one replacement across all worlds.
    public IEnumerable<(int Code, int Replacement)> ReplacementKinds =>
        Worlds.SelectMany(world => world.Collectibles.Kinds)
            .Select(kind => (kind.Code, kind.ReplacementCode)).Distinct();

    /// <summary>
    /// Whether a collection asked for while a world activation is pending takes nothing, answering 0 (#1694): the
    /// collectible would belong to the world being replaced, whose collected cells the activation drops, and a
    /// target that copies the new world over several frames would draw it into the new one. True when the program
    /// activates worlds (<see cref="WorldRedrawTarget.ActivatesWorlds"/>), so that targets emit the check only then.
    /// </summary>
    public bool RefusedWhileActivating { get; }

    /// <summary>
    /// When the redraw queue, which holds the collected cells and SetTile's changed ones alike, drops a write whose
    /// column the camera has scrolled out of the tilemap since it was queued (<see cref="WorldRedrawTarget.ColumnRing"/>);
    /// null when the target streams no columns.
    /// </summary>
    public WorldRedrawStaleness? ColumnStaleness { get; }

    /// <summary>
    /// When the redraw queue drops a write whose row the camera has scrolled out of the tilemap since it was queued
    /// (<see cref="WorldRedrawTarget.RowRing"/>); null when the target streams no rows.
    /// </summary>
    public WorldRedrawStaleness? RowStaleness { get; }

    /// <summary>
    /// Whether the machine's packed camera patches the edge lists it keeps for queued edges (columns, and rows where
    /// the machine patches them) into what it prepares (<see cref="WorldRedrawTarget.PatchesQueuedColumns"/>), so a
    /// write to an edge it has confirmed but not committed joins its list instead of the queue. The caller passes
    /// whether the program changes tiles (<paramref name="changesTiles"/>), since SetTile is not this plan's.
    /// </summary>
    public bool PatchesQueuedColumnsFor(bool changesTiles) => changesTiles && patchesQueuedColumns;

    /// <summary>
    /// The step, in pixels across and down, between the probes of a Scene.Collect box: the smallest cell a collectible
    /// covers, one a world places or a changed cell of <paramref name="changes"/> that may be one (#3710), so each probe
    /// meets each cell the box covers; 8 with neither.
    /// </summary>
    private (int Width, int Height) ProbeStep(WorldTileChangePlan changes)
    {
        var drawn = changes.CollectsChanges ? [(changes.CellWidth, changes.CellHeight)] : Array.Empty<(int, int)>();
        var cells = Worlds.Select(world => (world.Collectibles.CellWidth, world.Collectibles.CellHeight)).Concat(drawn).ToArray();
        return cells.Length == 0 ? (8, 8) : (8 * cells.Min(cell => cell.Item1), 8 * cells.Min(cell => cell.Item2));
    }

    public IEnumerable<(int X, int Y)> Probes(SdkCollectWorldTilesCall call, WorldTileChangePlan changes)
    {
        var step = ProbeStep(changes);
        var columns = SdkCollectWorldTilesCall.ProbeOffsets(call.Width, step.Width);
        foreach (var y in SdkCollectWorldTilesCall.ProbeOffsets(call.Height, step.Height))
        foreach (var x in columns)
            yield return (x, y);
    }

    /// <summary>The most collected 8x8 tiles one streamed column of the program's worlds redraws; 0 without a world.</summary>
    public int MaxColumnTiles => Worlds.Select(world => world.Collectibles.MaxColumnTiles).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The plan of <paramref name="worlds"/>, each with the collectibles of a world that has some, on
    /// <paramref name="target"/>, with the redraw queue's drop rule of each streamed axis, which holds whether or not the
    /// program collects. Stops the build on a ring whose stamp cannot tell a write's cell
    /// (<see cref="WorldRedrawStaleness"/>) and on what the target does not redraw: a world that repeats vertically,
    /// a world of more rows than a cell's row counts (<see cref="CellRows"/>), a world taller than the camera redraws,
    /// a column or a row with more collected tiles than a streamed column or row redraws, a collectible with more tiles than the queue redraws in one vertical blank, and one kind collected into
    /// replacements of different kinds (<see cref="WorldCollectibles.RequireOneReplacementKind"/>). Refusals about the
    /// program's calls are placed at the first Scene.Collect operation in <paramref name="operations"/>.
    /// </summary>
    public static WorldCollectiblePlan Create(IEnumerable<WorldCollectibleSource> worlds, WorldRedrawTarget target, IEnumerable<SdkTileChangeOperation> operations)
    {
        var plan = new WorldCollectiblePlan(
            worlds.Select(world => new World(world.Id, world.Collectibles, WorldCollectibleReplacements.Of(world.Collectibles, world.TileAt))
            {
                Palettes = world.PaletteAt is { } paletteAt ? WorldCollectibleReplacements.Palettes(world.Collectibles, paletteAt) : null,
            }).ToArray(),
            target);
        if (plan.Worlds.Count == 0)
        {
            return plan;
        }

        var at = WorldRedrawTarget.CollectCall(operations);

        if (target.RepeatsVertically)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                "Scene.Collect collects tiles of a scene that repeats vertically (Scene.RepeatVertically), where each collectible would show in every repeat; collect in a scene that does not repeat.");
        }

        foreach (var collectibles in plan.Worlds.Select(world => world.Collectibles))
        {
            RequireCellRows("Scene.Collect", collectibles.Map, collectibles.Height, collectibles.SceneLayerAt);
            if (target.TallestWorld is { } tallest && collectibles.Height > tallest)
            {
                var wider = target.TallestWorldUpToWidth is { } width ? $" or wider than {width} tiles" : "";
                throw Diagnostics.Error(
                    at,
                    DiagnosticCodes.SdkOperationTarget,
                    $"Scene.Collect collects tiles of a scene {collectibles.Height} tiles tall; the {target.Name} camera redraws collected tiles in a scene at most {tallest} tiles tall{wider}, so make the scene at most {tallest} tiles tall{wider}.");
            }

            if (target.ColumnCollectedTiles is { } most && collectibles.MaxColumnTiles > most)
            {
                var (column, count) = collectibles.FullestColumn;
                throw Diagnostics.Error(collectibles.SceneLayerAt, DiagnosticCodes.ResourceLimitExceeded,
                    $"Tiled map '{collectibles.Map}' holds {DiagnosticText.Count(count, "collectible")} of {DiagnosticText.Count(collectibles.CellHeight, "tile")} in column {column}, {collectibles.MaxColumnTiles} tiles a streamed column may redraw; a streamed {target.Name} column redraws at most {most} beside it in one vertical blank, so spread the collectibles over more columns.");
            }

            // A collect queues the redraws of its whole cell at once, or waits for a later call.
            if (target.Overruns(collectibles.CellWidth * collectibles.CellHeight))
            {
                throw WorldTileChangePlan.CellsOverQueue(
                    "Scene.Collect collects", collectibles.CellWidth, collectibles.CellHeight, target, at);
            }
        }

        // A collected cell reads as its replacement's kind, which Scene.TileKindAt answers whatever the world.
        WorldCollectibles.RequireOneReplacementKind(plan.Worlds.Select(world => world.Collectibles), at);
        return plan;
    }

    /// <summary>
    /// The row of a collected or changed cell, a byte on every target (#1691): a world whose tiles a program collects
    /// or changes is at most 256 tiles tall, and a taller one stops the build (<see cref="RequireCellRows"/>).
    /// </summary>
    public static SdkAabbWorldTiles CellRows { get; } = new(256);

    /// <summary>
    /// Stops the build, at the scene layer of Tiled map <paramref name="map"/> (<paramref name="at"/>), on a world
    /// <paramref name="height"/> tiles of 8x8 tall whose cells <paramref name="call"/>, Scene.Collect or
    /// <see cref="WorldTileChanges.Call"/>, finds by a row it does not count (<see cref="CellRows"/>, #1691): the check of the rows of both calls, which
    /// <see cref="Create"/> and <see cref="WorldTileChangePlan.Create"/> run over the worlds they redraw.
    /// </summary>
    public static void RequireCellRows(string call, string map, int height, SourceSpan at)
    {
        if (!CellRows.Reaches(height))
        {
            var rows = CellRows.Limit;
            throw Diagnostics.Error(at, DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled map '{map}' is {height} tiles of 8x8 tall, and {call} finds a cell in the first {rows} rows of a scene; make the scene at most {rows} tiles of 8x8 tall.");
        }
    }

    /// <summary>
    /// The plan of a Scene.TileKindAt: the box query's, whose limit of 256 tiles per axis keeps the byte column the
    /// narrow worlds read, until a world is wider than that, whose columns read as words (#1504) under a row that stays
    /// a byte (<see cref="CellRows"/>): the plan then has no tile limit, and a taller world stops the build.
    /// </summary>
    public static SdkAabbQueryPlan TileKindPlan(SdkCollisionOperation operation, SdkAabbQueryTarget target, IReadOnlyList<SdkCollisionWorld> worlds)
    {
        if (worlds.Any(world => world.Width > CellRows.Limit!.Value))
        {
            if (worlds.FirstOrDefault(world => !CellRows.Reaches(world.Height)) is { } tall)
            {
                var query = SdkAabbQuery.Of(operation);
                throw Diagnostics.Error(
                    query.At,
                    DiagnosticCodes.SdkOperationTarget,
                    $"Target '{target.Id}' {query.Call} needs scenes no taller than {CellRows.Limit} tiles; {(tall.Name is { } name ? $"SceneAsset '{name}'" : "the scene")} is {tall.Width}x{tall.Height} tiles.");
            }

            return SdkAabbQueryPlan.Create(operation, target with { WorldTileLimit = null }, worlds);
        }

        return SdkAabbQueryPlan.Create(operation, target, worlds);
    }

    /// <summary>
    /// Stops the build, at the first Scene.Collect in <paramref name="operations"/>, on a Scene.Collect in a program
    /// that shows no scene (<paramref name="showsScene"/>), whose tiles it would take, alike on every target.
    /// </summary>
    internal static void RequireScene(IEnumerable<SdkTileChangeOperation> operations, bool showsScene)
    {
        if (!showsScene && WorldRedrawTarget.FirstCollect(operations) is { } at)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget, WorldTileChanges.WorldlessRefusal("Scene.Collect"));
        }
    }

    /// <summary>Invariant: every emitted Scene.Collect kind code was collected by the frontend binder (<paramref name="collected"/>).</summary>
    public static void RequireCollected(int kindCode, IReadOnlyCollection<int> collected)
    {
        if (!collected.Contains(kindCode))
        {
            throw new InternalCompilerError($"Scene.Collect collects tile kind code {kindCode}, which the program does not collect.");
        }
    }
}
