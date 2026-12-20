namespace RetroSharp.Sdk.Portable2D;

public sealed class Portable2DFrontend : ITargetFrontend
{
    public static Portable2DFrontend Instance { get; } = new();

    private Portable2DFrontend() { }

    public IFrontendProgram Prepare(FrontendRequest request) => TargetFrontendPreparation.Prepare(request);
}
