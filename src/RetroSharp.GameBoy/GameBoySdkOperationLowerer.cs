namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;

internal sealed partial class GameBoySdkOperationLowerer
{
    private readonly GbBuilder builder;
    private readonly GameBoyVideoProgram program;
    private readonly GameBoyFramePlan framePlan;

    internal GameBoySdkOperationLowerer(GbBuilder builder, GameBoyVideoProgram program, GameBoyFramePlan framePlan)
    {
        this.builder = builder;
        this.program = program;
        this.framePlan = framePlan;
        MapPublication = new GameBoyMapPublication(builder, framePlan, program.BackgroundImage.WindowRows);
    }

    internal GameBoyTileUploads? TileUploads { get; init; }
    internal GameBoyMapPublication MapPublication { get; }
    internal GameBoyLoweringContext? ExtensionContext { get; set; }
    private GameBoyLoweringContext Context => ExtensionContext
        ?? throw new InternalCompilerError("Game Boy transfer registered without a lowering context.");
}
