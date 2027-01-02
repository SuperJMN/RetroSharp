namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;

internal sealed partial class GameBoySdkOperationLowerer
{
    private readonly GbBuilder builder;
    private readonly GameBoyVideoProgram program;
    private readonly GameBoyFramePlan framePlan;

    internal GameBoySdkOperationLowerer(GbBuilder builder, GameBoyVideoProgram program, GameBoyFramePlan framePlan, GameBoyRaster raster)
    {
        this.builder = builder;
        this.program = program;
        this.framePlan = framePlan;
        Raster = raster;
    }

    internal GameBoyTileUploads? TileUploads { get; init; }
    internal GameBoyRaster Raster { get; }
    internal GameBoyLoweringContext? ExtensionContext { get; set; }
    private GameBoyLoweringContext Context => ExtensionContext
        ?? throw new InternalCompilerError("Game Boy transfer registered without a lowering context.");
}
