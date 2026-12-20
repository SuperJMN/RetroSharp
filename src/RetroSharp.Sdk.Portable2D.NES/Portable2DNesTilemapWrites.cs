namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's NES run-time <c>Tilemap.Set</c>, <c>Text.Print</c> and <c>Hud.Print</c> (#1806, #3263) over the target's
/// hardware cell-write queue (<see cref="NesCellWriteQueue"/>): a set with an argument that is not a constant, or outside
/// setup position, queues the cells of its tile, one for each subtile of the tile in the active scene (#2373), x and y
/// counting tiles of the scene's tileset, and a print keeps its cells (<see cref="Portable2DNesTextCells"/>), which the
/// frame boundary feeds into the queue. A set to a kept cell drops what a print left pending there. One of constants in
/// setup position, and any other resource declaration, is static setup, which the boot image draws.
/// </summary>
internal sealed class Portable2DNesTilemapWrites
{
    private const string SetLabel = "nes_tilemap_set";

    private readonly Sdk2DCallReader calls;
    private readonly NesCellWriteSetup setup;
    private readonly Portable2DNesScenes scenes;
    private readonly Portable2DNesCamera camera;
    private Portable2DNesTextCells? textCells;
    private SdkTextPrintEmission? prints;

    internal Portable2DNesTilemapWrites(NesCellWriteSetup setup, Sdk2DCallReader calls, Portable2DNesScenes scenes, Portable2DNesCamera camera)
    {
        this.calls = calls;
        this.setup = setup;
        this.scenes = scenes;
        this.camera = camera;
    }

    private bool IsUsed => camera.Background.TilemapSets.IsUsed;

    // The kept cells of the prints, made once the builder is known.
    internal Portable2DNesTextCells TextCells(NesLoweringContext context) =>
        textCells ??= new Portable2DNesTextCells(setup, scenes.Glyphs, camera, context.Builder);

    internal void EmitTextSinkCall(TextSinkCallSyntax call, Action<BlockSyntax> emit, NesLoweringContext context) =>
        Prints(context).Emit(call, emit);

    /// <summary>A call of Tilemap.Set or of a print's resource: its prints', numbers' and sets' run-time work.</summary>
    internal void EmitResourceDeclarationCall(FunctionCall call, NesLoweringContext context)
    {
        var expressions = context.Expressions;
        var site = calls.Site(call);
        Prints(context).Read(call, out var print, out var digit, out var hud);
        if (print is not null && camera.Background.TilemapSets.IsRuntimePrint(print, site, expressions.IsSetupPosition))
        {
            TextCells(context).EmitTextPrint(
                camera.Background.StaticSetupPlan.RuntimePrint(print),
                hud,
                expressions.StorageRecorder,
                offset => EmitTextPosition(context, print.Begin, offset, cell: null));
        }

        // A digit goes through the placement, which the build has when it keeps a cell: the kept cells cover every
        // cell of every run-time print that may show, numbers included, so with none no digit can show.
        if (digit is { } number && camera.Background.KeptCells.Cells.Count != 0)
        {
            // The code, kept on the stack while the position is worked out.
            expressions.EmitExpressionToA(call.Parameters.ElementAt(1));
            expressions.PushTemporaryA();
            EmitTextPosition(context, number.Begin, number.Offset, call.Parameters.ElementAt(0));
            TextCells(context).EmitTextDigit(camera.Background.StaticSetupPlan.PrintFont(number.Begin), number.IsAscii, hud, expressions.PopTemporaryA);
        }

        // A print's calls are no set.
        foreach (var set in camera.Background.TilemapSets.RuntimeSets(call, site, context.Functions, context.ResourceDeclarations, expressions.IsSetupPosition))
        {
            EmitQueuedSet(context, set);
        }
    }

    internal void EmitFrameCellFeed(NesLoweringContext context) => TextCells(context).EmitTextFeedCall();

    internal void EmitBeforeCellQueueWrite(NesLoweringContext context) => TextCells(context).EmitTextDropCall();

    /// <summary>The set routine, with the plain cell's of vblank_cell_write, the queue's, then the prints'.</summary>
    internal bool TryEmitRoutines(NesLoweringContext context, Action emitQueueRoutines)
    {
        if (!IsUsed)
        {
            return false;
        }

        var builder = context.Builder;
        builder.MeasureResidentRoutines("tilemap write routines", () =>
        {
            EmitSetRoutine(builder);
            emitQueueRoutines();
        });
        builder.MeasureResidentRoutines("text routines", TextCells(context).EmitTextCellRoutines);
        return true;
    }

    /// <summary>A world activation: the queue's writes, and the kept cells' changes outside the HUD, were for the world it replaces.</summary>
    internal void EmitDiscard(NesLoweringContext context)
    {
        if (IsUsed)
        {
            NesCellWriteQueue.EmitDiscard(context.Builder);
            TextCells(context).EmitClearTextCells();
        }
    }

    internal void EmitBootState(NesLoweringContext context) => TextCells(context).EmitHudTextCellsStart();

    private SdkTextPrintEmission Prints(NesLoweringContext context) =>
        prints ??= new(context.Functions, context.ResourceDeclarations);

    private void EmitQueuedSet(NesLoweringContext context, FunctionCall call)
    {
        if (!IsUsed)
        {
            throw new InternalCompilerError($"A NES run-time {SdkRuntimeTilemapSets.Call} was not found before emission.");
        }

        SdkRuntimeTilemapSets.Validate(call, rows: 30, "NES", SceneTileTable.SmallestScale(scenes.TileTables.Select(scene => scene.Table), setup.MapCount));
        NesCellWriteQueue.EmitStackCellCall(context.Builder, context.Expressions, call, SetLabel);
    }

    // The column and row, each a word of its own type, of a print begin starts, for a run offset cells into it or a cell
    // of a number there, for a print whose column or row is not a constant (#3264) or a number's cell (#3235): X = the
    // column's low byte and Y its high, the row in the word scratch.
    private static void EmitTextPosition(NesLoweringContext context, FunctionCall begin, int offset, ExpressionSyntax? cell)
    {
        var builder = context.Builder;
        var expressions = context.Expressions;
        var low = NesLoweringMemory.Runtime.IndexScratch;
        var high = NesLoweringMemory.Runtime.ExpressionScratch;
        var arguments = begin.Parameters.ToList();
        if (cell is not null)
        {
            expressions.EmitExpressionToA(cell);
            expressions.PushTemporaryA();
        }

        expressions.EmitWordExpressionToZeroPage(arguments[1], low);
        builder.ClearCarry();
        builder.LoadAZeroPage(low);
        builder.AddImmediate(offset & 0xFF);
        builder.StoreAZeroPage(low);
        builder.LoadAZeroPage(high);
        builder.AddImmediate(offset >> 8);
        builder.StoreAZeroPage(high);
        if (cell is not null)
        {
            expressions.PopTemporaryA();
            builder.ClearCarry();
            builder.AddZeroPage(low);
            builder.StoreAZeroPage(low);
            builder.LoadAZeroPage(high);
            builder.AddImmediate(0);
            builder.StoreAZeroPage(high);
        }

        builder.LoadAZeroPage(low);
        expressions.PushTemporaryA();
        builder.LoadAZeroPage(high);
        expressions.PushTemporaryA();
        expressions.EmitWordExpressionToZeroPage(arguments[2], low);
        expressions.PopTemporaryA();
        builder.TransferAToY();
        expressions.PopTemporaryA();
        builder.TransferAToX();
    }

    // A = a tile number, the stack holding y above x (pushed by the caller): the tile's cells join the queue, one for
    // each subtile of the tile in the active scene (#2373). While no scene with a tileset is active, a tile is one cell,
    // and the plain cell of vblank_cell_write (NesCellWriteQueue.CellLabel) shares that path. Clobbers A, X and Y.
    private void EmitSetRoutine(INesCodeBuilder builder)
    {
        var tileTables = scenes.TileTables;
        var writesCells = camera.Background.TilemapSets.WritesCells;
        var done = builder.CreateLabel("nes_tilemap_set_done");

        // The plain cell's path of a program of several scenes, where its cell writes join it.
        string? plain = null;
        builder.Label(SetLabel);
        if (tileTables.Count == 0 && writesCells)
        {
            builder.Label(NesCellWriteQueue.CellLabel); // with no scene with a tileset, the plain cell's routine
        }

        builder.PushA();
        if (tileTables.Count == 0)
        {
            EmitSceneCells(builder, null, string.Empty, done);
        }
        else if (tileTables is [{ Index: < 0 } only])
        {
            EmitSceneCells(builder, only.Table, TileTableLabel(only.Index), done);
        }
        else
        {
            builder.LoadAAbsolute(camera.Activation.ActiveWorld);
            foreach (var scene in tileTables)
            {
                var mine = builder.CreateLabel("nes_tilemap_set_mine");
                var other = builder.CreateLabel("nes_tilemap_set_other");
                builder.CompareImmediate(scene.Index);
                builder.BranchRelative(0xF0, mine); // BEQ
                builder.JumpAbsolute(other);
                builder.Label(mine);
                EmitSceneCells(builder, scene.Table, TileTableLabel(scene.Index), done);
                builder.JumpAbsolute(done);
                builder.Label(other);
            }

            if (writesCells)
            {
                plain = builder.CreateLabel("nes_tilemap_plain");
                builder.Label(plain);
            }

            EmitSceneCells(builder, null, string.Empty, done); // no scene with a tileset is active
        }

        builder.Label(done);
        builder.PullA();
        builder.Return();
        foreach (var scene in tileTables)
        {
            builder.Label(TileTableLabel(scene.Index));
            builder.Emit(scene.Table.Tiles);
        }

        // A program with scenes writes a plain cell with the tile pushed as the routine pushes it: on the plain path of a
        // program of several scenes, and on one of its own in a program of one scene, which has none.
        if (tileTables.Count != 0 && writesCells)
        {
            builder.Label(NesCellWriteQueue.CellLabel);
            builder.PushA();
            if (plain is not null)
            {
                builder.JumpAbsolute(plain);
            }
            else
            {
                EmitSceneCells(builder, null, string.Empty, done);
                builder.PullA();
                builder.Return();
            }
        }
    }

    // The queue writes of one tile in a scene whose tiles table holds: one per subtile.
    private static void EmitSceneCells(INesCodeBuilder builder, SceneTileTable? table, string label, string done)
    {
        var scale = SceneTileTable.ScaleOf(table);
        var shift = scale switch
        {
            1 => 0,
            2 => 1,
            4 => 2,
            _ => throw new InternalCompilerError($"A tile scale of {scale}."),
        };
        if (table is { Scale: > 1 })
        {
            // A row past the scene's grid is dropped before any shifting, so no row wraps in 8 bits.
            NesCellWriteQueue.EmitDropStackRowAtOrPast(builder, table.GridRows(30), done);
        }

        for (var cell = 0; cell < scale * scale; cell++)
        {
            var subtile = cell;
            NesCellWriteQueue.EmitQueueStackCell(
                builder,
                shift,
                cell % scale,
                cell / scale,
                table is null ? null : () => EmitSubtile(builder, table, label, subtile));
        }
    }

    // A = a tile number: A = the subtile of the number, tile 0 past the scene's table.
    private static void EmitSubtile(INesCodeBuilder builder, SceneTileTable table, string label, int cell)
    {
        var inside = builder.CreateLabel("nes_tilemap_set_inside");
        var go = builder.CreateLabel("nes_tilemap_set_go");
        builder.TransferAToX();
        if (table.Count < 256)
        {
            builder.CompareXImmediate(table.Count);
            builder.BranchRelative(0x90, inside); // BCC
            builder.LoadAImmediate(0);
            builder.BranchRelative(0xF0, go); // BEQ
        }

        builder.Label(inside);
        builder.LdaAbsoluteX(label, cell * table.Count);
        builder.Label(go);
    }

    private static string TileTableLabel(int index) => index < 0 ? "nes_tilemap_tile_scene" : $"nes_tilemap_tile_scene{index}";
}
