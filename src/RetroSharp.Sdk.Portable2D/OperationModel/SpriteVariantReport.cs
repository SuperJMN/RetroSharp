namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>A sprite in the build report's <c>spriteVariants</c> section, with each variant the program puts on it (Sprite.Variant).</summary>
public sealed record BuildReportSpriteVariants(string Name, IReadOnlyList<BuildReportSpriteVariant> Variants)
{
    /// <summary>
    /// The variants of <paramref name="sheet"/> on a target that shows the tiles <paramref name="tilesOf"/> gives in each frame,
    /// each tile by whatever tells it from the others the target stores.
    /// </summary>
    public static BuildReportSpriteVariants Of<T>(SpriteSheet sheet, Func<int, IEnumerable<T>> tilesOf) => new(sheet.Name, [.. sheet.Variants.Select(variant =>
    {
        var frames = Enumerable.Range(0, sheet.Frames.Count).ToLookup(variant.Frames.Contains);
        return new BuildReportSpriteVariant(variant.Name, variant.Frames.Count, frames[true].SelectMany(tilesOf).Except(frames[false].SelectMany(tilesOf)).Count());
    })]);

    /// <summary>The section of <paramref name="sprites"/>, or none in a program that puts no variant on any.</summary>
    public static IEnumerable<BuildReportSection> Section(IEnumerable<BuildReportSpriteVariants> sprites) =>
        sprites.Where(sprite => sprite.Variants.Count > 0).ToArray() is { Length: > 0 } worn ? [new BuildReportSection("spriteVariants", worn)] : [];
}

/// <summary>
/// What a variant adds: the frames that wear it, several variants at once included, and the tiles that only those frames show.
/// </summary>
public sealed record BuildReportSpriteVariant(string Name, int Frames, int Tiles);
