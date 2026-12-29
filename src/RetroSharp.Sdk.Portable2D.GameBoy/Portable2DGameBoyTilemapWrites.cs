namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family;

/// <summary>
/// Portable2D's Game Boy runtime <c>Tilemap.Set</c>, <c>Text.Print</c>, and <c>Hud.Print</c> lowering over the target's
/// hardware cell-write queue (<see cref="Z80FamilyCellWriteQueue"/>).
/// </summary>
internal sealed class Portable2DGameBoyTilemapWrites
{
    private readonly GameBoyCellWriteSetup setup;
    private readonly Portable2DGameBoyRam ram;
    private readonly Portable2DGameBoyScenePage page;
    private readonly Portable2DGameBoyBackgroundSetup background;
    private Z80FamilyTilemapSetEmitter? sets;
    private Z80FamilyTextCells? textCells;

    internal Portable2DGameBoyTilemapWrites(
        GameBoyCellWriteSetup setup,
        Portable2DGameBoyRam ram,
        Portable2DGameBoyScenePage page,
        Portable2DGameBoyBackgroundSetup background)
    {
        this.background = background;
        this.setup = setup;
        this.ram = ram;
        this.page = page;
        ram.ReserveTextCells(setup.Ram, background.KeptCells.Cells.Count);
    }

    internal void AttachLoweringContext(GameBoyLoweringContext context)
    {
        if (sets is not null)
        {
            return;
        }

        var activation = setup.HasMultiMap ? ram.WorldActivation.Required() : null;
        sets = new Z80FamilyTilemapSetEmitter(
            context.Builder,
            context.Intrinsics,
            setup.QueueLayout,
            context.Hardware.EmitCellWriteQueueCellRoutine,
            setup.IsUsed,
            [.. background.Maps.Where(map => map.Tiles is not null).Select(map => (map.RuntimeId, map.Tiles!))],
            setup.MapCount,
            activation?.ActiveWorld,
            setup.WritesCells);
        var secondTileMap = context.Hardware.SecondTileMap;
        var cells = ram.TextCells;
        textCells = new Z80FamilyTextCells(
            context.Builder,
            setup.QueueLayout,
            context.Hardware.EmitDiscardCellWriteQueue,
            context.Hardware.EmitQueueCellAtHlCall,
            new Z80FamilyTextCellLayout(
                cells?.Changed,
                cells?.Cursor,
                cells?.Cells,
                activation?.PendingWorld,
                background.StaticSetup.Hud.Rows != 0 ? secondTileMap : null)
            {
                Page = page.TextPage(setup.QueueLayout.CellZero, secondTileMap),
            },
            background.KeptCells,
            setup.WaitsForFrames,
            new SdkTextPrinting(background.TilemapSets, background.StaticSetup, background.Glyphs, context.Functions, context.ResourceDeclarations));
    }

    internal bool IsUsed => sets?.IsUsed ?? setup.IsUsed;

    internal void EmitTextSinkCall(TextSinkCallSyntax call, Action emit) =>
        RequireTextCells().EmitTextSinkCall(call, emit);

    internal void EmitResourceDeclarationCall(FunctionCall call, Sdk2DCallSite site, GameBoyLoweringContext context) =>
        RequireTextCells().EmitResourceDeclarationCall(RequireSets(), call, site, context.Expressions);

    internal void EmitFrameCellFeed() => RequireTextCells().EmitFeedCall();

    internal void EmitBeforeCellQueueWrite() => RequireTextCells().EmitDropCall();

    internal void EmitRoutines()
    {
        RequireSets().EmitRoutines();
        RequireTextCells().EmitRoutines();
    }

    internal void EmitErasePage() => RequireTextCells().EmitErasePage();

    internal void EmitDropPagePrints() => RequireTextCells().EmitDropPagePrints();

    internal void EmitDiscard() => RequireTextCells().EmitDiscard();

    private Z80FamilyTilemapSetEmitter RequireSets() =>
        sets ?? throw new InternalCompilerError("Portable2DGameBoyTilemapWrites was used before AttachLoweringContext ran.");

    private Z80FamilyTextCells RequireTextCells() =>
        textCells ?? throw new InternalCompilerError("Portable2DGameBoyTilemapWrites was used before AttachLoweringContext ran.");
}
