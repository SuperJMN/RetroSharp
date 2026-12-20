using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>The sections the library adds to a target's build report, which the target lists without reading them.</summary>
public static class BuildReportSections
{
    /// <summary>The sections of <paramref name="hud"/> and of <paramref name="sprites"/>, in the report's order, each if any.</summary>
    public static IEnumerable<BuildReportSection> Of(BuildReportHud? hud, BuildReportSprites? sprites) =>
    [
        .. hud is null ? Array.Empty<BuildReportSection>() : [hud.ToSection()],
        .. sprites is null ? Array.Empty<BuildReportSection>() : [sprites.ToSection()],
    ];
}
