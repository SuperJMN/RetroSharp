namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The rows the program's Scene.Cover(rows) calls may cover (#4047), as Portable2D's cover analyzer declared them
/// (<see cref="Portable2DIds.CoverRowsFactId"/>): each <paramref name="Covers"/> entry the rows a cover may name, or 0 for
/// rows computed at run time, at the cover's rows argument, where a target's refusal of the box points, and
/// <paramref name="CoversHud"/> whether any cover may take the HUD's rows too (<see cref="Portable2DIds.CoverHudFactId"/>,
/// #4281).
/// </summary>
public sealed record SdkCoverRows(IReadOnlyList<(int Rows, SourceSpan At)> Covers, bool CoversHud)
{
    /// <summary>The covers' rows and whether any may take the HUD's among the program's <paramref name="facts"/>; null without either.</summary>
    internal static SdkCoverRows? Declared(IReadOnlyList<SdkDeclaredFact> facts)
    {
        var covers = facts.Where(fact => fact.Name == Portable2DIds.CoverRowsFactId).Select(fact => (fact.Value, fact.At)).ToArray();
        var coversHud = facts.Any(fact => fact.Name == Portable2DIds.CoverHudFactId);
        return covers.Length == 0 && !coversHud ? null : new(covers, coversHud);
    }

    /// <summary>
    /// The most rows a cover covers as a band of a playfield of <paramref name="playfieldRows"/> rows, and the cover that
    /// names them: rows computed at run time as many as a band can, the playfield's less one, and none of the playfield's
    /// rows or more, which cover the whole page; null when no cover makes a band.
    /// </summary>
    public (int Rows, SourceSpan At)? MostBand(int playfieldRows) =>
        Covers
            .Select(cover => (Rows: cover.Rows == 0 ? playfieldRows - 1 : cover.Rows, cover.At))
            .Where(cover => cover.Rows < playfieldRows)
            .OrderByDescending(cover => cover.Rows)
            .Cast<(int Rows, SourceSpan At)?>()
            .FirstOrDefault();
}
