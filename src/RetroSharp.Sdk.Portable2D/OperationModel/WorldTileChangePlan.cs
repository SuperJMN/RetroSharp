using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// A world's SetTile table (#1502): for each tile number, 1 when the world has the tile, then each tile's
/// picture, cell by cell, row by row, as the world's tileset draws the tile, then, for a target that gives them,
/// each tile's attribute (<see cref="WorldTileChangeSource.Attributes"/>), 0 for a tile the world lacks, then, in a
/// program where a changed cell may be a collectible (<see cref="WorldTileChangePlan.CollectsChanges"/>, #3710), the
/// number of the tile a changed cell that shows each tile shows once Scene.Collect takes it in this world, the tile's own
/// number for a tile of no kind the game collects (<see cref="WorldTileChangePlan.CollectedOffset"/>).
/// </summary>
public sealed record WorldTileChangeTable(byte[] Bytes);

/// <summary>
/// A world whose tilesets name tiles SetTile draws, as a target hands it to <see cref="WorldTileChangePlan"/>:
/// its id, its changes and the target's tiles that show each of their gids, one per 8x8 cell, row by row
/// (<see cref="WorldTileChanges.Pictures"/>), however the target stores the world.
/// </summary>
public sealed record WorldTileChangeSource(int Id, WorldTileChanges Changes, IReadOnlyDictionary<uint, IReadOnlyList<int>> Pictures)
{
    /// <summary>
    /// The byte a changed cell's attribute takes for each gid of <see cref="Pictures"/>, such as the NES's background
    /// palette (#3709), which the table holds after the pictures; null for a target whose cells have no attribute
    /// a change writes.
    /// </summary>
    public IReadOnlyDictionary<uint, byte>? Attributes { get; init; }
}

/// <summary>
/// The operations a machine lends <see cref="WorldTileChangePlan.EmitSet"/>, on the cell under the pixel in its scratch.
/// The cursor is a place in the change list, held in registers: a lookup sets it, and only the operations that say so
/// keep it.
/// </summary>
public interface IWorldTileChangePort
{
    /// <summary>Jumps unless the active world has the cell and the tile and, where the plan refuses it, no activation is pending.</summary>
    void EmitJumpUnlessDrawable(string refused);

    /// <summary>Jumps unless the redraw of every 8x8 tile of the cell has room this frame.</summary>
    void EmitJumpUnlessRedrawFits(string refused);

    /// <summary>The cursor = the cell's change, going on at <paramref name="found"/>, or else the place one of the cell takes.</summary>
    void EmitLookup(string? found = null);

    /// <summary>Jumps when the list holds at least <paramref name="count"/> changes. Keeps the cursor.</summary>
    void EmitJumpIfCountAtLeast(int count, string label);

    /// <summary>The bounds of the changed cells take in the cell: its own when the list is empty.</summary>
    void EmitWidenBounds();

    /// <summary>The changes from the cursor on move one place, the cell's takes the cursor's and counts, and the code goes on at <paramref name="next"/>.</summary>
    void EmitInsert(string next);

    /// <summary>The change at the cursor takes the tile.</summary>
    void EmitReplace();

    /// <summary>Queues the redraw of the 8x8 tile at a column and row of the cell; the last one ends the cell's redraw.</summary>
    void EmitRedraw(int x, int y);

    /// <summary>Returns 1 when the cell changed, else 0.</summary>
    void EmitReturn(bool changed);
}

/// <summary>
/// The SetTile plan of a program (#1620): each world's table, the changed cell's size, the same in every world
/// (<see cref="WorldTileChanges.ProgramFlags"/>), and the refusals of what the target does not redraw. Targets emit
/// from it and keep their labels; they compute none of it.
/// </summary>
public sealed class WorldTileChangePlan
{
    private WorldTileChangePlan(IReadOnlyList<World> worlds, bool refusedWhileActivating)
    {
        Worlds = worlds;
        RefusedWhileActivating = refusedWhileActivating;
    }

    /// <summary>A world of the plan: its id, its changes and its table.</summary>
    public sealed record World(int Id, WorldTileChanges Changes, WorldTileChangeTable Table);

    /// <summary>The worlds with tiles SetTile draws, in the order the target gave them.</summary>
    public IReadOnlyList<World> Worlds { get; }

    /// <summary>
    /// Whether a change asked for while a world activation is pending is refused, the call answering false and the
    /// world left as it is (#1694): the change would belong to the world being replaced, whose changes the activation
    /// drops, and a target that copies the new world over several frames would draw it into the new one. True when
    /// the program activates worlds (<see cref="WorldRedrawTarget.ActivatesWorlds"/>), so that targets emit the check
    /// only then.
    /// </summary>
    public bool RefusedWhileActivating { get; }

    /// <summary>8x8 cells across one changed cell; 1 without a world.</summary>
    public int CellWidth => Worlds.Count == 0 ? 1 : Worlds[0].Changes.CellWidth;

    /// <summary>8x8 cells down one changed cell; 1 without a world.</summary>
    public int CellHeight => Worlds.Count == 0 ? 1 : Worlds[0].Changes.CellHeight;

    /// <summary>Shift from a world cell column to its authored column.</summary>
    public int ShiftX => Worlds.Count == 0 ? 0 : Worlds[0].Changes.ShiftX;

    /// <summary>Shift from a world cell row to its authored row.</summary>
    public int ShiftY => Worlds.Count == 0 ? 0 : Worlds[0].Changes.ShiftY;

    /// <summary>The 8x8 tiles one change redraws.</summary>
    public int Cells => CellWidth * CellHeight;

    /// <summary>Whether a changed cell may be a collectible: some world draws a tile of a kind the game collects (#3710).</summary>
    public bool CollectsChanges => Worlds.Any(world => world.Changes.DrawsCollectibles);

    /// <summary>
    /// Where, from its first byte, each world's table gives the number of the tile a changed cell that shows a tile shows
    /// once Scene.Collect takes it, by the tile's number (<see cref="WorldTileChangeTable"/>); meaningful only where
    /// <see cref="CollectsChanges"/>.
    /// </summary>
    public int CollectedOffset { get; private init; }

    /// <summary>The plan of a program that changes no tile: no world, and 8x8 cells.</summary>
    public static WorldTileChangePlan Empty { get; } = new([], refusedWhileActivating: false);

    /// <summary>
    /// The plan of <paramref name="worlds"/>, each with the changes of a world that has some, on
    /// <paramref name="target"/>. Stops the build on what the
    /// target does not redraw: a world that repeats vertically, a world of more rows than a cell's row counts
    /// (<see cref="WorldCollectiblePlan.CellRows"/>, #1691), a world taller than the camera redraws, a cell its
    /// queue, a streamed column or a streamed row does not hold. Refusals about the program's calls are placed at the
    /// first SetTile call in <paramref name="operations"/> (or <paramref name="names"/>).
    /// </summary>
    public static WorldTileChangePlan Create(
        IEnumerable<WorldTileChangeSource> worlds,
        WorldRedrawTarget target,
        IEnumerable<SdkTileChangeOperation> operations,
        IReadOnlyList<WorldSetTileName> names)
    {
        var sources = worlds.ToArray();
        var collects = sources.Any(world => world.Changes.DrawsCollectibles);
        var plan = new WorldTileChangePlan(
            sources.Select(world => new World(world.Id, world.Changes, Table(world.Changes, world.Pictures, world.Attributes, collects))).ToArray(),
            target.ActivatesWorlds)
        {
            CollectedOffset = sources.Length == 0 ? 0 : CollectedStart(sources[0].Changes, sources[0].Attributes is not null),
        };
        if (plan.Worlds.Count == 0)
        {
            return plan;
        }

        var at = WorldRedrawTarget.SetTileCall(operations, names);

        if (target.RepeatsVertically)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"{WorldTileChanges.Call} changes tiles of a scene that repeats vertically (Scene.RepeatVertically), where each change would show in every repeat; change tiles in a scene that does not repeat.");
        }

        foreach (var changes in plan.Worlds.Select(world => world.Changes))
        {
            WorldCollectiblePlan.RequireCellRows(WorldTileChanges.Call, changes.Map, changes.Height, changes.SceneLayerAt);
        }

        if (target.TallestWorld is { } tallest && plan.Worlds.Select(world => world.Changes.Height).Max() is var height && height > tallest)
        {
            var wider = target.TallestWorldUpToWidth is { } width ? $" or wider than {width} tiles" : "";
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"{WorldTileChanges.Call} changes tiles of a scene {height} tiles tall; the {target.Name} camera redraws changed tiles in a scene at most {tallest} tiles tall{wider}, so make the scene at most {tallest} tiles tall{wider}.");
        }

        if (target.Overruns(plan.Cells))
        {
            throw CellsOverQueue($"{WorldTileChanges.Call} draws", plan.CellWidth, plan.CellHeight, target, at);
        }

        if (target.ColumnChangedTiles is { } columnTiles && plan.CellHeight > columnTiles)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"{WorldTileChanges.Call} draws tiles {plan.CellHeight * 8} pixels tall; a streamed {target.Name} column redraws at most {DiagnosticText.Count(columnTiles, "changed tile")} in its vertical blank, so draw the scene with tiles of at most {columnTiles * 8} pixels tall.");
        }

        if (target.Row is { } row && plan.CellWidth > row.ChangedTiles)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"{WorldTileChanges.Call} draws tiles {plan.CellWidth * 8} pixels wide; a streamed {target.Name} row redraws at most {DiagnosticText.Count(row.ChangedTiles, "changed tile")} in its vertical blank, so draw the scene with tiles of at most {row.ChangedTiles * 8} pixels wide.");
        }

        return plan;
    }

    /// <summary>
    /// The routine at <paramref name="label"/>: the cell under a pixel takes a tile. The list keeps one change a cell, in
    /// order of row, then column (#4071), so a cell that has one takes the tile in place, also when the list is full. A
    /// refused change leaves the list, its bounds and the picture as they were.
    /// </summary>
    public void EmitSet(string label, ICodeLabels code, IWorldTileChangePort port)
    {
        var refused = code.CreateLabel("settile_set_refused");
        var found = code.CreateLabel("settile_set_found");
        var draw = code.CreateLabel("settile_set_draw");
        code.Label(label);
        port.EmitJumpUnlessDrawable(refused);
        port.EmitJumpUnlessRedrawFits(refused);
        port.EmitLookup(found);
        port.EmitJumpIfCountAtLeast(WorldTileChanges.Capacity, refused);
        port.EmitWidenBounds();
        port.EmitLookup(); // widening the bounds lost the cursor
        port.EmitInsert(next: draw);
        code.Label(found);
        port.EmitReplace();
        code.Label(draw);
        for (var cell = 0; cell < Cells; cell++)
        {
            port.EmitRedraw(cell % CellWidth, cell / CellWidth);
        }

        port.EmitReturn(changed: true);
        code.Label(refused);
        port.EmitReturn(changed: false);
    }

    /// <summary>Invariant: every emitted constant SetTile index was numbered by the tile-name binder (<paramref name="names"/>).</summary>
    public static void RequireNamedTile(int tileIndex, int names)
    {
        if (tileIndex < 0 || tileIndex >= names)
        {
            throw new InternalCompilerError($"{WorldTileChanges.Call} draws tile number {tileIndex}, which the program does not name.");
        }
    }

    // The start, in a world's table, of the tiles a collected changed cell shows: past the presence bytes, the pictures
    // and the attributes a target gives.
    private static int CollectedStart(WorldTileChanges changes, bool attributes) =>
        changes.Tiles.Count * (1 + (changes.CellWidth * changes.CellHeight) + (attributes ? 1 : 0));

    private static WorldTileChangeTable Table(WorldTileChanges changes, IReadOnlyDictionary<uint, IReadOnlyList<int>> pictures, IReadOnlyDictionary<uint, byte>? attributes, bool collects)
    {
        var cells = changes.CellWidth * changes.CellHeight;
        var count = changes.Tiles.Count;
        var collected = CollectedStart(changes, attributes is not null);
        var table = new byte[collected + (collects ? count : 0)];
        for (var index = 0; index < count; index++)
        {
            if (collects)
            {
                table[collected + index] = checked((byte)(changes.Tiles[index]?.Collected ?? index));
            }

            if (changes.Tiles[index] is not { } tile)
            {
                continue;
            }

            table[index] = 1;
            var picture = pictures[tile.Gid];
            for (var cell = 0; cell < cells; cell++)
            {
                table[count + index * cells + cell] = checked((byte)picture[cell]);
            }

            if (attributes is not null)
            {
                table[count + count * cells + index] = attributes[tile.Gid];
            }
        }

        return new WorldTileChangeTable(table);
    }

    // The refusal of cells of `width`x`height` 8x8 tiles, which a call (`calls`, its name and verb) queues at once,
    // larger than the target's queue redraws; it names the largest cells the queue redraws, or, where the screen shows
    // a column at several places, the narrowest world whose places the queue holds, and the largest cells whose
    // redraws at every place fit one vertical blank, when there are such smaller cells.
    internal static CompilerDiagnosticException CellsOverQueue(string calls, int width, int height, WorldRedrawTarget target, SourceSpan at)
    {
        var tiles = width * height;
        if (target.ColumnCopies is { } copies && tiles <= target.QueueCapacity)
        {
            var wide = copies.NarrowestShownAtMost(target.QueueCapacity / tiles, width);
            var smaller = target.QueueCapacity / copies.Places is var fits and >= 1
                ? $", or draw the scene with tiles of at most {LargestCell(fits)} pixels"
                : "";
            return Diagnostics.Error(
                at,
                DiagnosticCodes.SdkOperationTarget,
                $"{calls} tiles of {width * 8}x{height * 8} pixels in a scene {copies.WorldTiles * 8} pixels wide, which "
                + $"the {target.Name} screen shows up to {copies.Places} times: {target.Redraws(tiles)} tiles to redraw"
                + $" in one vertical blank; it redraws at most {target.QueueCapacity}, so make every scene at least {wide * 8} pixels wide{smaller}.");
        }

        return Diagnostics.Error(
            at,
            DiagnosticCodes.SdkOperationTarget,
            $"{calls} tiles of {width * 8}x{height * 8} pixels, {tiles} {target.Name} tiles to redraw in one "
            + $"vertical blank; it redraws at most {target.QueueCapacity}, so draw the scene with tiles of at most "
            + $"{LargestCell(target.QueueCapacity)} pixels.");
    }

    // The largest cells of at most `tiles` 8x8 tiles, as diagnostics name them.
    private static string LargestCell(int tiles) => tiles switch
    {
        >= 8 => "16x32 or 32x16",
        >= 4 => "16x16",
        >= 2 => "8x16 or 16x8",
        _ => "8x8",
    };
}
