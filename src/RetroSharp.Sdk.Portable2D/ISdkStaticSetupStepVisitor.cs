namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// Handles each kind of <see cref="SdkStaticSetupStep"/>. <see cref="SdkStaticSetupWalk"/> implements it, so a new
/// step is a compile error there until the walk decides how to check and hand it to the targets, or reject it.
/// </summary>
internal interface ISdkStaticSetupStepVisitor
{
    void Visit(SdkStaticSetupStep.DeferredDiagnostic step);

    void Visit(SdkStaticSetupStep.PluginRawPalette step);

    void Visit(SdkStaticSetupStep.LogicalPalette step);

    void Visit(SdkStaticSetupStep.SetTile step);

    void Visit(SdkStaticSetupStep.FillTiles step);

    void Visit(SdkStaticSetupStep.PrintText step);

    void Visit(SdkStaticSetupStep.WorldColumn step);

    void Visit(SdkStaticSetupStep.WorldFlags step);

    void Visit(SdkStaticSetupStep.WorldMap step);

    void Visit(SdkStaticSetupStep.WorldRepeatVertically step);

    void Visit(SdkStaticSetupStep.WorldRepeatHorizontally step);

    void Visit(SdkStaticSetupStep.WorldLoad step);

    void Visit(SdkStaticSetupStep.WorldStrip step);
}
