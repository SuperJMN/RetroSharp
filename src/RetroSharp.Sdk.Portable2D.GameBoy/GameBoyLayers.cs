namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Sdk.Portable2D.Z80Family;

/// <summary>
/// What the Game Boy shows of a map's layers: bands across the one background, each with its own SCX from a line on
/// (<see cref="Portable2DGameBoyPicture"/>).
/// </summary>
internal sealed class GameBoyLayers : BandConsole
{
    // The T-cycles of a frame, those a step of the camera takes of it in a scene without bands, and those of each tile of
    // a column or a row that it decodes from the map, where no plane holds the program's scenes.
    private const int FrameCycles = 70_224, StepAcrossCycles = 9_300, StepBothCycles = 17_600, DecodedTileCycles = 2_000;

    // The page of a box lies on the second tile map.
    protected override bool BoxesLieApart => true;

    protected override LayerAnswer Take(LayerGroup group, LayerShow how, IReadOnlyList<LayerGroup> shown, LayerView view)
    {
        var down = view.Moves.HasFlag(ScrollAxes.Vertical);
        var tallest = view.Scenes.Max(scene => scene.Height);
        var plane = GameBoyWorldPackRuntimePlan.PlaneHolds(view.Scenes) && tallest <= byte.MaxValue
            && GameBoyWorldPackVisualLookupEmitter.ColumnPlaneHoldsColumnEdge(view.Scene.Height, tallest, blanksRowsPastScene: down);
        var decoded = plane ? 0 : DecodedTileCycles * GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles;
        var before = new GameBoyBandWork([.. shown], decoded);
        var after = new GameBoyBandWork([.. shown, group], decoded);
        return after.Cycles > FrameCycles - (down ? StepBothCycles + (2 * decoded) : StepAcrossCycles + decoded)
            ? LayerAnswer.Refuses(NoTime)
            : LayerAnswer.Takes(new(after.RamBytes - before.RamBytes, after.Cycles - before.Cycles));
    }
}

/// <summary>
/// What the bands of a scene take of the CPU's frame, of its vertical blank and of RAM, where decoding a column of the map
/// takes <paramref name="DecodedCycles"/>.
/// </summary>
internal sealed record GameBoyBandWork(IReadOnlyList<LayerGroup> Bands, int DecodedCycles = 0) : Portable2DZ80FamilyBandWork(
    Bands, new(Walk: 10_400, Place: 1_850, Split: 600, Column: 5_900 + DecodedCycles, Cell: 370),
    GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles, EarlyRows: 1)
{
    /// <summary>The blocks the first band brings, or a further band makes larger, and the picture's two lists.</summary>
    internal int RamBytes
    {
        get
        {
            if (Splits == 0)
            {
                return 0;
            }

            var fields = new RamBlockFields(Portable2DGameBoyRam.BandsBlock.Name);
            _ = new Portable2DGameBoyRam.BandsBlock(fields, Bands.Count, Cells);
            var rows = new RamBlockFields(Portable2DGameBoyRam.BandRowsBlock.Name);
            _ = new Portable2DGameBoyRam.BandRowsBlock(rows);
            return fields.Bytes + rows.Bytes
                + GameBoyPackedCameraRuntime.SlotMetadataBytes + GameBoyWorldPackRuntimeEmitter.RowPayloadTiles
                + Portable2DGameBoyExtension.PictureBytes(Splits + 1);
        }
    }
}
