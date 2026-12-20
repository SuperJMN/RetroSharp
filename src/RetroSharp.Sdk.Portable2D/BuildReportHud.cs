using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The program's HUD (#3236): its <paramref name="Rows"/>, how the target shows them, <paramref name="Shown"/>, and why,
/// <paramref name="Why"/>.
/// </summary>
public sealed record BuildReportHud(int Rows, string Shown, string Why)
{
    /// <summary>The build report's section of the HUD, <c>hud</c>.</summary>
    public BuildReportSection ToSection() => new("hud", this);
}
