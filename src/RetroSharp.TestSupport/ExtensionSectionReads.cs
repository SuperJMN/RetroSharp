using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

namespace RetroSharp.TestSupport;

/// <summary>
/// Reads Portable2D's sections among those the machine extensions add to a build's report, which a target carries
/// without their types.
/// </summary>
internal static class ExtensionSectionReads
{
    /// <summary>The <c>hud</c> section of a program with a HUD.</summary>
    internal static BuildReportHud Hud(this IReadOnlyList<BuildReportSection> sections) => Content<BuildReportHud>(sections, "hud");

    /// <summary>The <c>sprites</c> section of a program that draws sprites.</summary>
    internal static BuildReportSprites Sprites(this IReadOnlyList<BuildReportSection> sections) => Content<BuildReportSprites>(sections, "sprites");

    private static T Content<T>(IReadOnlyList<BuildReportSection> sections, string name) =>
        Assert.IsType<T>(Assert.Single(sections, section => section.Name == name).Content);
}
