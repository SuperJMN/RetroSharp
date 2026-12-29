namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// What a target redraws of a world whose tiles change at run time, the facts <see cref="WorldTileChangePlan"/> and
/// <see cref="WorldCollectiblePlan"/> check a program against (#1620, #1647): the name diagnostics give the target, the
/// 8x8 tiles its queue redraws in one vertical blank, what a streamed column and a streamed row redraw beside their own
/// writes, and the tallest world it redraws. Each target states them from its hardware and its runtime; the checks and
/// their texts are the plans'.
/// </summary>
/// <param name="Name">The target as diagnostics name it, such as <c>Game Boy</c>.</param>
/// <param name="QueueCapacity">The 8x8 tiles the queue redraws in one vertical blank.</param>
/// <param name="ColumnCollectedTiles">
/// The collected 8x8 tiles a streamed column redraws beside its own writes; none when it redraws every one it shows, as
/// a column staged with its cells does.
/// </param>
public sealed record WorldRedrawTarget(string Name, int QueueCapacity, int? ColumnCollectedTiles)
{
    /// <summary>
    /// The refusal of the redraws of a program that collects (<paramref name="collects"/>) or changes tiles
    /// (<paramref name="changes"/>), which the target's frame does not fit, with the target's <paramref name="reason"/>,
    /// a clause that goes on from what the program does, placed <paramref name="at"/> the author's call.
    /// </summary>
    public static CompilerDiagnosticException Unfitted(bool collects, bool changes, string reason, SourceSpan at) =>
        Diagnostics.Error(
            at,
            DiagnosticCodes.SdkOperationTarget,
            $"{(collects ? changes ? "Collecting and changing tiles" : "Collecting tiles" : $"Changing tiles with {WorldTileChanges.Call}")} {reason}.");

    /// <summary>
    /// The author's first collect call in <paramref name="operations"/>, or <c>null</c> when the program makes none:
    /// the one place a whole-program collect refusal stands.
    /// </summary>
    internal static SourceSpan? FirstCollect(IEnumerable<SdkTileChangeOperation> operations) =>
        operations.OfType<SdkCollectWorldTilesCall>().FirstOrDefault()?.Span;

    /// <summary>Both ways of changing tiles need a scene, even in a program with no other art.</summary>
    internal static void RequireScene(IEnumerable<SdkTileChangeOperation> operations, bool showsScene)
    {
        if (showsScene) return;
        foreach (var operation in operations)
        {
            if (operation is SdkCollectWorldTilesCall collect) throw WorldTileChanges.Worldless("Scene.Collect", collect.Span);
            if (operation is SdkSetWorldTileCall edit) throw WorldTileChanges.Worldless(WorldTileChanges.Call, edit.Span);
        }
    }

    /// <summary>The author's first collect call in <paramref name="operations"/>, or <c>default</c>.</summary>
    public static SourceSpan CollectCall(IEnumerable<SdkTileChangeOperation> operations) =>
        FirstCollect(operations) ?? default;

    /// <summary>
    /// The first SetTile call that can draw in <paramref name="scene"/> (any scene if omitted), falling back
    /// to a bound tile name when the compiler folded the call away.
    /// </summary>
    public static SourceSpan SetTileCall(IEnumerable<SdkTileChangeOperation> operations, IReadOnlyList<WorldSetTileName> names, WorldTileChanges? scene = null)
    {
        bool Present(int index) => scene is null || scene.Tiles[index] is not null;
        return operations.OfType<SdkSetWorldTileCall>().FirstOrDefault(call => call.RuntimeTile is not null || Present(call.TileIndex))?.Span
            ?? names.Where((_, index) => Present(index)).FirstOrDefault()?.Use
            ?? default;
    }

    /// <summary>
    /// The author's first redraw call (collect or SetTile) in <paramref name="operations"/>, falling back to
    /// <paramref name="names"/> when no compiled operation stands.
    /// </summary>
    public static SourceSpan RedrawCall(IEnumerable<SdkTileChangeOperation> operations, IReadOnlyList<WorldSetTileName> names) =>
        operations.FirstOrDefault(operation => operation is SdkCollectWorldTilesCall or SdkSetWorldTileCall)?.Span
        ?? (names.Count > 0 ? names[0].Use : default);

    /// <summary>The author's first tile-kind scan call in <paramref name="operations"/>, or <c>default</c>.</summary>
    public static SourceSpan TileKindCall(IEnumerable<SdkCollisionOperation> operations) =>
        operations.OfType<SdkWorldTileKindScanCall>().FirstOrDefault()?.Span ?? default;

    /// <summary>Whether the program's world repeats vertically, where a changed or collected cell would show in every repeat.</summary>
    public bool RepeatsVertically { get; init; }

    /// <summary>
    /// The changed 8x8 tiles a streamed column redraws, so a changed cell is at most that tall; null when no column
    /// streams, or when the target fits the column to the cell.
    /// </summary>
    public int? ColumnChangedTiles { get; init; }

    /// <summary>
    /// What a streamed row redraws beside its own writes, when the camera streams rows over a world taller than the
    /// screen; a streamed column then holds the rows of such a world, which diagnostics say. Null when no row redraws
    /// changed or collected cells.
    /// </summary>
    public WorldRedrawRow? Row { get; init; }

    /// <summary>
    /// The tallest world, in 8x8 tiles, whose changed and collected cells the camera redraws; null when it redraws them
    /// in a world of any height.
    /// </summary>
    public int? TallestWorld { get; init; }

    /// <summary>
    /// Whether the program activates worlds at run time, so that a change or a collection asked for while an
    /// activation is pending is refused (<see cref="WorldTileChangePlan.RefusedWhileActivating"/>,
    /// <see cref="WorldCollectiblePlan.RefusedWhileActivating"/>); false when the program shows one world.
    /// </summary>
    public bool ActivatesWorlds { get; init; }

    /// <summary>
    /// Whether the machine's packed camera patches the edge lists it keeps for queued edges (columns, and rows where
    /// the machine patches them) into what it prepares, so a write to an edge it has confirmed but not committed joins
    /// its list instead of the queue, or none where the prepared edge reads the cell's state itself, as the NES's
    /// columns read their changed cells (<see cref="WorldCollectiblePlan.PatchesQueuedColumnsFor"/>).
    /// </summary>
    public bool PatchesQueuedColumns { get; init; }

    /// <summary>
    /// The width, in 8x8 tiles, of the widest world <see cref="TallestWorld"/> holds for, so that a refusal suggests a
    /// wider world; null when no width lifts it.
    /// </summary>
    public int? TallestWorldUpToWidth { get; init; }

    /// <summary>
    /// The tilemap ring the camera streams world columns through, which the queue's drop rule reads
    /// (<see cref="WorldCollectiblePlan.ColumnStaleness"/>); null when no stamp rule of the plan decides which queued
    /// writes are dropped, as under a column lead, whose stage drops them instead.
    /// </summary>
    public WorldRedrawRing? ColumnRing { get; init; }

    /// <summary>
    /// The tilemap ring the camera streams world rows through, which the queue's drop rule reads
    /// (<see cref="WorldCollectiblePlan.RowStaleness"/>); null when no stamp rule of the plan decides which queued
    /// writes are dropped.
    /// </summary>
    public WorldRedrawRing? RowRing { get; init; }

    /// <summary>
    /// How often the screen shows a column of the narrowest world, when more than once, each place taking a cell's
    /// redraw; null when it shows each once.
    /// </summary>
    public WorldRedrawCopies? ColumnCopies { get; init; }

    // The redraws of a cell of `tiles` 8x8 tiles: one for each place the screen shows it.
    internal int Redraws(int tiles) => tiles * (ColumnCopies?.Places ?? 1);

    // Whether a cell of `tiles` 8x8 tiles overruns the queue: more redraws than one vertical blank redraws, one at
    // each place the screen shows it.
    internal bool Overruns(int tiles) => Redraws(tiles) > QueueCapacity;
}

/// <summary>
/// The places the screen shows a world column at most, more than one where the active world is narrower than the
/// screen and the camera counts its columns round it (#1786).
/// </summary>
/// <param name="Places">The places the screen shows a column of the narrowest world at most.</param>
/// <param name="WorldTiles">The narrowest world's width, in 8x8 tiles.</param>
/// <param name="ScreenTiles">The 8x8 columns the screen shows, which a world that wide shows once.</param>
public sealed record WorldRedrawCopies(int Places, int WorldTiles, int ScreenTiles)
{
    /// <summary>
    /// The places <paramref name="spanColumns"/> columns show a column of the narrowest horizontally repeating world
    /// among <paramref name="worlds"/> at most, or null when every repeating world is at least
    /// <paramref name="spanColumns"/> columns wide (one place).
    /// </summary>
    public static WorldRedrawCopies? Of(IEnumerable<(int Width, bool RepeatsHorizontally)> worlds, int spanColumns)
    {
        var narrowest = worlds
            .Where(world => world.RepeatsHorizontally)
            .Select(world => world.Width)
            .DefaultIfEmpty(spanColumns)
            .Min();
        return narrowest < spanColumns
            ? new WorldRedrawCopies((spanColumns + narrowest - 1) / narrowest, narrowest, spanColumns)
            : null;
    }

    /// <summary>
    /// The narrowest world, in 8x8 tiles, whose columns the screen shows at most <paramref name="places"/> times, a
    /// whole number of cells <paramref name="cellTiles"/> tiles wide, as a world of those cells is.
    /// </summary>
    public int NarrowestShownAtMost(int places, int cellTiles) =>
        ((ScreenTiles + places - 1) / places + cellTiles - 1) / cellTiles * cellTiles;
}

/// <summary>
/// The tilemap ring along one axis that a camera streams world columns or rows through, along which a write queued to
/// redraw a collected or changed cell carries the camera's position when it was queued, a byte, so the drain tells
/// whether the ring still holds its cell: the write keeps its ring cell while the camera moves less than the ring's
/// spare cells (ADR 0016 D2.2, D2.6).
/// </summary>
/// <param name="Cells">The tilemap columns or rows of the ring, such as the Game Boy's 32 or the NES's 64 columns.</param>
/// <param name="ResidentCells">
/// The world columns or rows the camera holds in the ring at once, a queued write's cell among them.
/// </param>
public sealed record WorldRedrawRing(int Cells, int ResidentCells);

/// <summary>
/// What a streamed row redraws beside its own writes.
/// </summary>
/// <param name="ChangedTiles">The changed 8x8 tiles a streamed row redraws, so a changed cell is at most that wide.</param>
public sealed record WorldRedrawRow(int ChangedTiles);
