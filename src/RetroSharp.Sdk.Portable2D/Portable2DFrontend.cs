namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>Portable2D's frontend for a console that shows a map's layers as <paramref name="layers"/> says.</summary>
public sealed class Portable2DFrontend(LayerConsole layers) : ITargetFrontend
{
    /// <summary>The frontend of a console that gives no layer a speed of its own.</summary>
    public static Portable2DFrontend Instance { get; } = new(LayerConsole.None);

    public IFrontendProgram Prepare(FrontendRequest request) => TargetFrontendPreparation.Prepare(request, layers);
}
