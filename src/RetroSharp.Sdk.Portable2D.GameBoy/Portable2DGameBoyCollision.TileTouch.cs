namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The kinds of a box of cells on the Game Boy (#3703), behind Scene.TileKindAt and Scene.TouchTiles: the shared
/// reads (<see cref="Portable2DZ80FamilyTileTouch"/>) over <c>world_kind_rows</c>, the walk of a box that says which of
/// its rows hold a cell with a kind (Portable2DGameBoyCollision.WorldBox.cs).
/// </summary>
internal sealed partial class Portable2DGameBoyCollision
{
    private SdkAabbQueryPlan TouchPlan(SdkWorldTileKindScanCall operation) =>
        WorldCollectiblePlan.TileKindPlan(operation, queryTarget, flagMaps);

    /// <summary>
    /// The read's call: HL = its answer (<see cref="SdkWorldTileKindScanCall"/>), 0 when no world the
    /// program may show, nor any tile SetTile may draw, carries a kind.
    /// </summary>
    internal void EmitScanWorldTileKinds(SdkWorldTileKindScanCall operation, GameBoyLoweringContext context)
    {
        if (TouchPlan(operation).AlwaysMisses)
        {
            context.Builder.LoadHl(0);
            return;
        }

        TileTouch(context).EmitScan(operation);
    }

    /// <summary>The reads' routines, for the boxes of one cell and the others that may find a kind.</summary>
    internal void EmitTileTouchRoutines(GameBoyLoweringContext context)
    {
        if (ReadsOneCellKinds || ReadsKindRows)
        {
            TileTouch(context).EmitRoutines(ReadsOneCellKinds, ReadsKindRows);
        }
    }

    private Portable2DZ80FamilyTileTouch TileTouch(GameBoyLoweringContext context) =>
        new(new GameBoyTileTouchPrimitives(this, context));

    private sealed class GameBoyTileTouchPrimitives(Portable2DGameBoyCollision owner, GameBoyLoweringContext context)
        : IPortable2DZ80FamilyTileTouchPrimitives
    {
        public IZ80FamilyCodeBuilder Builder => context.Builder;

        public bool ReadsChangedCells => owner.tileChanges.ReadsChangedCells;

        public string? KindFixupLabel => owner.tileChanges.KindFixupLabel;

        public ushort CountAddress => owner.ram.TileChanges.Required().Count;

        public ushort XLowAddress => owner.ram.TileTouchXLow;

        public ushort YLowAddress => owner.ram.TileTouchYLow;

        public ushort WidthLess1Address => owner.ram.TileChanges.Required().WidthLess1;

        public ushort HeightLess1Address => owner.ram.TileChanges.Required().HeightLess1;

        public ushort CornerXLowAddress => owner.ram.TileChanges.Required().CornerXLow;

        public ushort CornerYLowAddress => owner.ram.TileChanges.Required().CornerYLow;

        public ushort EndXLowAddress => owner.ram.TileChanges.Required().EndXLow;

        public ushort EndYLowAddress => owner.ram.TileChanges.Required().EndYLow;

        public ushort MaskAddress => owner.ram.TileChanges.Required().Mask;

        public ushort ModeAddress => owner.ram.TileChanges.Required().Mode;

        public void EmitWordToAddress(SdkWordExpression value, ushort address)
        {
            context.Expressions.EmitWordExpressionToHl(value, 0);
            Builder.StoreHlAbsolute(address);
        }

        public void EmitByteToA(SdkByteExpression value) => context.Expressions.EmitByteExpressionToA(value);

        public void EmitJumpUnlessChangeOnRows(int heightLess1, string none) =>
            owner.AttachTileChanges(context).EmitJumpUnlessChangeOnRows(heightLess1, none);

        public void EmitJumpUnlessRangeOverlapsChangeColumns(string none, string overlap) =>
            owner.AttachTileChanges(context).EmitJumpUnlessRangeOverlapsChangeColumns(none, overlap);

        public void EmitLocateAndWorldFlagsRoutines() =>
            owner.AttachTileChanges(context).EmitLocateAndFlagRoutines();

        public void EmitKindRowsRoutine() => owner.EmitWorldKindRows(Builder);

        // No world is active before the program's first activation commits: no cell has a kind (#3475).
        public void EmitJumpWhileNoWorldActive(string none)
        {
            if (SdkAabbActiveWorld.Of(owner.queryTarget, owner.flagMaps).MayBeNone)
            {
                Builder.LoadA(owner.ram.WorldActivation.Required().ActiveWorld);
                Builder.Emit(0xB7); // OR A
                Builder.JumpRelative(0x28, none); // JR Z
            }
        }
    }
}
