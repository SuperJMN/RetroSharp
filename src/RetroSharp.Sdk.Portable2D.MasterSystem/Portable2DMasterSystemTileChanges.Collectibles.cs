namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Scene.Collect on the Master System and the Game Gear (#1444): the Z80-family cells (<see cref="Z80FamilyCollectibles"/>)
/// over this target's primitives, and what redraws a collected cell here. Each world's tables live in the fixed region;
/// a collectible's bit lives in a RAM block it reserves (<see cref="Portable2DMasterSystemRam.CollectiblesBlock"/>).
/// </summary>
/// <remarks>
/// <para>
/// A collect call probes its box one 8x8 cell at a time through the shared cell routines:
/// a cell of the kind whose collectible is still there gets its bit set, and each of its cells the name table
/// holds that no queued edge's list takes joins the family's redraw queue (<see cref="Z80FamilyRedrawQueue"/>), which the next frame wait writes in the VBlank, after the camera's commit when there is a camera,
/// if the VBlank has a job left, else in a later one. A
/// camera route that writes a name-table place again takes that place's writes out of the queue first, since it
/// writes the place's current tile itself, collected cells and all (#3389).
/// </para>
/// <para>
/// A column the camera queues is staged in RAM and takes its edge list (<see cref="Z80FamilyColumnLists"/>), whose
/// fill writes the replacement tiles of its collected cells into the staged column, as a write to that column does
/// instead of joining the queue; the camera's commit copies the staged column in the VBlank, so a collected cell never
/// comes back as the camera scrolls away and back. A world activation clears every bit.
/// </para>
/// </remarks>
internal sealed partial class Portable2DMasterSystemTileChanges
{
    private const string ResidentLabel = "collect_resident";
    private const string ResidentNextLabel = "collect_resident_next";

    private readonly Portable2DMasterSystemBackgroundSetup background;
    private readonly Portable2DMasterSystemRam ram;
    private readonly Portable2DMasterSystemCamera camera;
    private readonly MasterSystemWorld? singleOrFirstMap;
    private readonly WorldRedrawCopies? columnCopies;
    private readonly WorldCollectiblePlan collectPlan;
    private readonly IReadOnlyCollection<int> collectibleCodes;
    private readonly WorldRedrawTarget redrawTarget;
    private readonly bool stagesColumns;

    private MasterSystemLoweringContext? loweringContext;
    private Z80FamilyCollectibles? collectibleEmitter;
    private Z80FamilyColumnLists? columnLists;

    internal Portable2DMasterSystemTileChanges(
        IZ80FamilyRamAllocator allocator,
        SdkTileChangeProgram tileChangeProgram,
        Portable2DMasterSystemBackgroundSetup background,
        Portable2DMasterSystemCamera camera,
        Portable2DMasterSystemCollision collision,
        Portable2DMasterSystemRam ram)
    {
        this.background = background;
        this.camera = camera;
        this.collision = collision;
        this.ram = ram;
        singleOrFirstMap = background.Maps.Count != 0 ? background.Maps[0].Map : null;
        collectibleCodes = background.Video.CollectibleCodes;
        setTileNames = background.SetTileNames;
        ReadsTileChanges = tileChangeProgram.ReadsTileChanges;

        IsUsed = background.Video.Collects;
        StreamsRows = StreamsRowsOf(background, camera.Features, IsUsed);
        stagesColumns = camera.Features.UsesCamera && camera.Features.StreamsColumns && (IsUsed || setTileNames.Count != 0);

        columnCopies = StreamsColumns && singleOrFirstMap is not null
            ? WorldRedrawCopies.Of(background.Maps.Select(map => (map.Map.Width, map.Map.RepeatsHorizontally)), camera.ResidentColumns)
            : null;
        redrawTarget = new WorldRedrawTarget(background.Profile.DisplayName, Portable2DMasterSystemRam.RedrawQueueBlock.Capacity, ColumnCollectedTiles: null)
        {
            RepeatsVertically = singleOrFirstMap?.RepeatsVertically ?? false,
            Row = StreamsRows ? new WorldRedrawRow(Portable2DMasterSystemRam.CollectibleRowsBlock.Entries) : null,
            ActivatesWorlds = background.Video.ActivatesWorlds,
            ColumnCopies = columnCopies,
        };
        var tileChangeOps = tileChangeProgram.EachOnce();
        collectPlan = WorldCollectiblePlan.Create(
            background.Maps
                .Where(map => map.Items is not null)
                .Select(map => new WorldCollectibleSource(map.Id, map.Items!, map.Map.TileAt)),
            redrawTarget,
            tileChangeOps);
        if (SetsTiles)
        {
            setTileFlags = WorldTileChanges.ProgramFlags(
                setTileNames,
                background.Maps.Select(map => (map.Symbol ?? "scene", map.TileChanges)),
                tileChangeOps);
            changePlan = WorldTileChangePlan.Create(
                background.Maps
                    .Where(map => map.TileChanges is not null)
                    .Select(map => new WorldTileChangeSource(map.Id, map.TileChanges!, map.Map.SetTilePictures)),
                redrawTarget,
                tileChangeOps,
                setTileNames);
        }
        else
        {
            setTileFlags = [];
            changePlan = WorldTileChangePlan.Empty;
        }

        ram.ReserveTileChanges(allocator, IsUsed, SetsTiles, HasRowLists);
    }

    /// <summary>The byte that counts the queued redraws, which a world activation empties.</summary>
    internal ushort QueueCount => Queue.Count;

    // The redraw queue's RAM, which a program that collects or sets tiles reserves.
    private Portable2DMasterSystemRam.RedrawQueueBlock Queue => ram.RedrawQueue.Required();

    /// <summary>
    /// The limits of the program's collectibles and changes, with what it uses of them, for the capacity report: the bits
    /// of the kinds it collects, and the tiles it names in its changes.
    /// </summary>
    internal IReadOnlyList<(CapacityLimit Limit, int Used)> CapacityLimits =>
    [
        .. collectibleCodes.Count != 0
            ? [(WorldCollectibles.Reserve, WorldCollectibles.StateBytesOf(background.Maps.Select(map => map.Items)))]
            : Array.Empty<(CapacityLimit, int)>(),
        .. SetsTiles ? [(TileChangesLimit(), setTileNames.Count)] : Array.Empty<(CapacityLimit, int)>(),
    ];

    /// <summary>What the capacity report says of the program's collectibles, changes and the rows that redraw them.</summary>
    internal IReadOnlyList<string> CapacityNotes =>
    [
        .. collectibleCodes.Count != 0 ? [WorldCollectibles.Reserve.Note] : Array.Empty<string>(),
        .. SetsTiles ? [TileChangesLimit().Note] : Array.Empty<string>(),
        .. StreamsRows && ram.CollectibleRows is { } rows
            ? [$"collectible rows: the camera streams rows over a scene whose tiles change, which takes {rows.Length} bytes " +
                $"of RAM from ${rows.Start:X4}: the scratch of the routines that fill the edge list of the row the camera queues " +
                "and that list; the build checks how many collected tiles a streamed column redraws."]
            : Array.Empty<string>(),
    ];

    // The tile-changes limit, with what the change list takes of the RAM its blocks hold and costs a box query.
    private CapacityLimit TileChangesLimit()
    {
        var changes = ram.TileChanges.Required();
        var scratch = ram.TileChangeScratch.Required();
        var queue = ram.RedrawQueue.Required();
        var list = ram.ColumnList.Required();
        return WorldTileChanges.Limit(
            changes.Start,
            changes.Length,
            "with the pixel bounds of the changed cells",
            $"beside the {scratch.Length} bytes of its routines' scratch from ${scratch.Start:X4}, the {queue.Length} bytes of the redraw queue it shares with Scene.Collect from ${queue.Start:X4}, and the {list.Length} bytes from ${list.Start:X4} of the edge list of the column a camera that streams columns queues",
            "With no change kept a box query tests the count, about 30 T-states; while one is kept it tests the rows the changes cover, about 150 T-states more, and only when one lies on its rows looks for a change under its box, passing the changes of the rows above it, about 70 T-states each, in the list's order of row and column, and reads a box over a change one tile at a time, about 750 T-states a tile, each tile's search starting at the first change of its row.");
    }

    /// <summary>The name-table column of the column the camera queued, or of the cell a write redraws.</summary>
    internal ushort ColumnTargetColumn => ram.ColumnList.Required().TargetColumn;

    /// <summary>The span of the row the camera queued: its first local column (a word), that column's name-table column and how many columns it holds.</summary>
    internal ushort RowSpan => ram.CollectibleRows.Required().Span;

    // The shared routines' RAM: what the program reserved for its paths, and nothing for the others, which read none.
    private Z80FamilyTileChangeLayout TileChangeLayout()
    {
        var scratch = ram.TileChangeScratch.Required();
        return new(
            ram.TileChanges?.Count,
            ram.TileChanges?.Entries,
            scratch.Tile,
            scratch.Column,
            scratch.Row,
            scratch.BoxLeft,
            scratch.BoxRight,
            scratch.BoxTop,
            scratch.BoxBottom,
            scratch.WidthLess1,
            scratch.HeightLess1,
            scratch.Mask,
            scratch.Mode,
            scratch.TilesLow,
            scratch.XLow,
            scratch.YLow,
            scratch.CornerXLow,
            scratch.CornerYLow,
            ram.TileChanges?.ChangeTopLow,
            scratch.LocatedColumnLow,
            scratch.LocatedRow,
            scratch.Parts,
            ram.RedrawQueue is not null ? QueueState(ColumnCopies) : null,
            ram.WorldActivation?.ActiveWorld,
            ram.WorldActivation?.PendingWorld);
    }

    // The collectibles' RAM, whose bits do not cross a page.
    private Z80FamilyCollectibleLayout CollectibleLayout
    {
        get
        {
            var collectibles = ram.Collectibles.Required();
            return new(
                collectibles.XLow,
                collectibles.YLow,
                collectibles.KindBits,
                collectibles.Count,
                collectibles.Index,
                collectibles.End,
                collectibles.Bits,
                Portable2DMasterSystemRam.CollectiblesBlock.BitBytes);
        }
    }

    // The redraw queue's RAM: each entry a name-table place and a tile, with no stamp, since every route that writes a
    // place again takes its writes out of the queue first (EmitDropColumn, EmitDropRow, EmitDropAll).
    private Z80FamilyRedrawQueueLayout QueueLayout => QueueState(1);

    private Z80FamilyRedrawQueueLayout QueueState(int writesPerTile) =>
        new(
            Queue.Count,
            Queue.Entries,
            Portable2DMasterSystemRam.RedrawQueueBlock.EntryBytes,
            Portable2DMasterSystemRam.RedrawQueueBlock.Capacity,
            writesPerTile);

    internal void AttachLoweringContext(MasterSystemLoweringContext context) => loweringContext = context;

    private MasterSystemLoweringContext Context =>
        loweringContext ?? throw new InternalCompilerError("Portable2DMasterSystemTileChanges was asked to emit before a lowering context was attached.");

    private IZ80FamilyCodeBuilder Builder => Context.Builder;

    /// <summary>
    /// Whether the program collects tiles some world holds, so the collectible runtime is emitted; a Scene.Collect
    /// call over worlds without collectibles answers 0.
    /// </summary>
    internal bool IsUsed { get; }

    // The shared emission of Scene.Collect's cells, up to the redraw's enqueue (#1669).
    private Z80FamilyCollectibles CollectibleEmitter =>
        collectibleEmitter ??= new Z80FamilyCollectibles(TileChangeEmitter, collectPlan, collectibleCodes);

    /// <summary>
    /// The edge list of the column the camera queues and its next frame wait commits (ADR 0016 D3.2), whose fill writes
    /// the column's collected and changed cells into the staged column when the camera queues it; none for a program
    /// that redraws no cell under a camera that streams columns.
    /// </summary>
    internal Z80FamilyColumnLists? ColumnLists => stagesColumns
        ? columnLists ??= new Z80FamilyColumnLists(new MasterSystemTileChangePrimitives(this), TileChangeEmitter, IsUsed ? CollectibleEmitter : null, SetsTiles)
        : null;

    internal bool HasColumnLists => stagesColumns;

    internal bool HasRowLists => StreamsRows || (camera.StagesSceneRows && UsesQueue);

    // Whether the camera streams columns, so the cursors say which world columns the name table holds.
    private bool StreamsColumns => camera.IsUsed && camera.Features.StreamsColumns;

    // Whether the name table may hold a column of an active scene at more than one place: a camera that streams
    // columns over a repeating scene narrower than ResidentColumns (20 columns on the Game Gear, whose name table
    // holds 21; on the Master System a repeating scene has at least the 32 columns held, #3812).
    private bool HoldsColumnCopies => columnCopies is not null;

    // The places the name table holds a world column at most: more than one only for a repeating scene narrower than it.
    private int ColumnCopies => columnCopies?.Places ?? 1;

    // The world rows the name table holds, from its stream row. Worlds of different sizes share one stream row, and every
    // row asked about lies in the active world, so the largest world's count answers for it.
    private int Rows => singleOrFirstMap is null ? 0 : (background.PlannedWorld ?? singleOrFirstMap).BandRows;

    /// <summary>Scene.Collect: the shared probes over the box's cells; A = how many it took.</summary>
    internal void EmitCollect(SdkCollectWorldTilesCall operation) => CollectibleEmitter.EmitCollect(operation);

    // A program with a camera drains the queue after the camera's commit, whose edges and redraws come first in the
    // VBlank's budget.
    private bool DrainsAfterCamera => camera.IsUsed;

    /// <summary>
    /// The frame wait's drain, in a program whose frame boundary drains the queue
    /// (<see cref="SdkFrameBoundaryJob.TileChangeDrain"/>) and has no camera: the queued writes go to the name table.
    /// </summary>
    internal void EmitFrameWork()
    {
        if (!DrainsAfterCamera)
        {
            Z80FamilyRedrawQueue.EmitDrainCall(Builder);
        }
    }

    /// <summary>
    /// The part after the camera's commit, after its column or its row: the queued writes
    /// go to the name table if the VBlank has a job left, else they wait for the next one.
    /// </summary>
    internal void EmitDrainAfterCamera()
    {
        if (UsesQueue && DrainsAfterCamera)
        {
            Z80FamilyRedrawQueue.EmitDrainCall(Builder);
        }
    }

    /// <summary>
    /// The drain with the display and interrupts off (such as <c>vblank_cell_flush</c> or the page's turn): every queued
    /// redraw, written now. The vertical blank's budget is owed nothing then, so a camera's drain finds its jobs free,
    /// however many drains a frame holds.
    /// </summary>
    internal void EmitDrainWhole()
    {
        if (UsesQueue)
        {
            if (DrainsAfterCamera)
            {
                Context.Hardware.EmitFreeVBlankJobs();
            }

            Z80FamilyRedrawQueue.EmitDrainCall(Builder);
        }
    }

    // The shared queue of the redraws no edge list takes, and its drain (#1698).
    private Z80FamilyRedrawQueue RedrawQueue => new(new MasterSystemTileChangePrimitives(this), collectPlan);

    /// <summary>
    /// A = the name-table column a camera step queued: the queued writes of that column leave the queue, since the
    /// column's commit writes each of its cells' current tile (#3389). Clobbers every register.
    /// </summary>
    internal void EmitDropColumn()
    {
        Builder.AddAFromA(); // the column's byte in a name-table row
        EmitDropPlaces(0x003E);
    }

    /// <summary>
    /// <paramref name="slot"/> holds the name-table row a camera step queued: the queued writes of that row leave the
    /// queue, since the row's commit writes each of its cells' current tile, or the blank tile outside the scene
    /// (#3389). Clobbers every register.
    /// </summary>
    internal void EmitDropRow(ushort slot)
    {
        Builder.LoadA(slot);
        Builder.Emit(0x0F); // RRCA
        Builder.Emit(0x0F); // RRCA: the row's 64 bytes, its high bits in the low byte and its low bits in the high byte
        EmitDropPlaces(0x07C0);
    }

    /// <summary>
    /// The camera writes every place of the name table again, as the restart does: every queued write leaves the queue,
    /// since the camera writes each cell's current tile itself (#3389).
    /// </summary>
    internal void EmitDropAll()
    {
        Builder.XorA();
        Builder.StoreA(QueueCount);
    }

    // A = both bytes of the places' value, which the mask picks apart: the writes whose place AND mask equals it leave
    // the queue.
    private void EmitDropPlaces(ushort mask)
    {
        var queue = ram.RedrawQueue.Required();
        Builder.StoreA(queue.DropValue);
        Builder.StoreA((ushort)(queue.DropValue + 1));
        Builder.LoadAImmediate(checked((byte)(mask & 0xFF)));
        Builder.StoreA(queue.DropMask);
        Builder.LoadAImmediate(checked((byte)(mask >> 8)));
        Builder.StoreA((ushort)(queue.DropMask + 1));
        Z80FamilyRedrawQueue.EmitDropCall(Builder);
    }

    /// <summary>
    /// A world activation, and boot, empty the queue and the change list and put back every collectible, in a program
    /// that collects or changes tiles.
    /// </summary>
    internal void EmitClear()
    {
        if (UsesQueue)
        {
            Z80FamilyRedrawQueue.EmitClear(
                Builder,
                QueueLayout,
                ram.TileChanges?.Count,
                IsUsed ? CollectibleLayout : null);
        }
    }

    /// <summary>The collectible routines and tables, in the fixed region.</summary>
    internal void EmitRoutines()
    {
        if (!UsesQueue)
        {
            return;
        }

        // A program that only sets tiles (#1502) keeps the queue and its drain, not the collectibles' own parts.
        if (IsUsed)
        {
            CollectibleEmitter.EmitRoutines();
        }

        // The redraw of a collected or changed cell is the last write to its place: a print the scene made there is
        // under it, and does not come back with the scene (#3971). A write joins the list of a row the camera streams; a
        // band's list never waits.
        RedrawQueue.EmitEnqueueRoutine(
            ColumnLists,
            StreamsRows ? RowLists : null,
            tilemapWrites is { HoldsScenePrints: true } prints ? prints.DropCall : null);
        new MasterSystemTileChangePrimitives(this).EmitResidentRoutine();
        RedrawQueue.EmitDrainRoutine();
        if (camera.IsUsed && camera.WritesEdges)
        {
            RedrawQueue.EmitDropRoutine(Queue.DropMask, Queue.DropValue);
        }

        if (SetsTiles)
        {
            TileChangeEmitter.EmitRoutines(IsUsed ? CollectibleEmitter.KindFixup : null);
        }

        // The edge list of the column the camera queues: its fills and the routines that find and take it, and the
        // write of a tile into the staged column.
        if (ColumnLists is { } lists)
        {
            lists.EmitCollectFillRoutines();
            lists.EmitListRoutines(redrawsColumns: false);
            lists.EmitChangeFillRoutines();
        }

        RowLists?.EmitRoutines(stagesRows: false);
    }

    // Whether the name table holds a column, which the shared enqueue asks before it queues a write.
    private sealed partial class MasterSystemTileChangePrimitives
    {
        // HL = a world column: carry set when the name table does not hold it, else A = its first name-table column
        // and L = its distance from the first held column (Portable2DMasterSystemCamera.EmitHeldColumnToA). Keeps BC and DE.
        // When the name table can hold a column at more than one place (#3812), also emits collect_resident_next, which
        // steps L by the active scene's width to each further place.
        internal void EmitResidentRoutine()
        {
            var builder = owner.Builder;
            var outside = builder.CreateLabel("collect_resident_outside");
            builder.Label(ResidentLabel);
            builder.PushDe();
            builder.Emit(0xEB); // EX DE,HL: DE = the world column
            owner.camera.EmitHeldColumnToA(outside);
            builder.PopDe();
            builder.Emit(0xC9); // RET: the column's AND left carry clear, L = distance
            builder.Label(outside);
            builder.PopDe();
            builder.Emit(0x37); // SCF
            builder.Emit(0xC9); // RET

            if (owner.HoldsColumnCopies)
            {
                builder.Label(ResidentNextLabel);
                owner.camera.EmitNextHeldColumnToA();
            }
        }
    }
}
