namespace RetroSharp.FrameBudget.Tests;

using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What the HUD drawn with sprites costs a step on the Master System and the Game Gear (#3241, #4515): under a camera
/// that scrolls the map, the frame wait draws the HUD's row as sprites from its cells, which change only when the
/// game prints to it. Programs walk the camera over <c>samples/shared/emberwick</c>'s world with the same HUD row; one
/// prints it once, the other prints the same text again on every step, and the test holds the first to cost a step
/// less by at least the bound: a step that prints nothing to the HUD does not walk its row. The HUD's cells lie in no
/// tilemap, so a print to them gives the frame wait's feed nothing to move (#4517): a program that also keeps cells
/// outside the HUD, for a print that never runs, costs a step that prints to the HUD no more than one that keeps none;
/// and a print outside the HUD does not walk the HUD's row: a program that prints outside it on every step costs a step
/// less, by at least the bound, than one that also prints the HUD again.
/// </summary>
public sealed class SpriteHudCostTests(ITestOutputHelper output)
{
    // What the program that prints its HUD on every step pays beside the print: the walk of the row's cells, 32 on the
    // Master System and 20 on the Game Gear, and the glyphs it draws, 3,640 and 2,740 T-states when the walk was skipped
    // (#4515). The print of 5 characters costs some 370.
    private const int MinWalk = 1500;

    // What keeping cells outside the HUD may add to a step that prints to the HUD: the feed's test of whether any of
    // them changed and the print's choice of what its cells feed, a few dozen T-states. A walk of the 4 rows of 16
    // cells the program keeps costs some 7,700 (#4517).
    private const int MaxOutsideCells = 300;

    private static readonly InputScript Idle = EmberwickWalkProgram.Idle;

    public static TheoryData<string> Targets => new("sms", "gg");

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_step_that_prints_nothing_to_the_hud_does_not_walk_its_row(string target)
    {
        var still = FrameBudgetBuilds.Program("sprite_hud_still", Source(printsEveryStep: false), target, EmberwickWalkProgram.World).Measure(Idle);
        var printed = FrameBudgetBuilds.Program("sprite_hud_printed", Source(printsEveryStep: true), target, EmberwickWalkProgram.World).Measure(Idle);
        var saved = printed.Summary.MeanCycles - still.Summary.MeanCycles;
        output.WriteLine($"{target}: still {still.Summary.MeanCycles:0.#}, printed every step {printed.Summary.MeanCycles:0.#}, saved {saved:0.#} {still.Unit}");

        Assert.Equal(Idle.MeasuredSteps, still.Steps.Count);
        Assert.Equal(Idle.MeasuredSteps, printed.Steps.Count);
        // Both programs print the same text, so they show the same picture, the camera moving on every step.
        Assert.Equal(still.Steps.Select(step => step.Picture), printed.Steps.Select(step => step.Picture));
        Assert.True(still.Steps.Select(step => step.Picture).Distinct().Count() > 1, $"{target}: the camera does not move, so the HUD may not be drawn with sprites.");
        Assert.True(
            saved >= MinWalk,
            $"{target}: a step that prints nothing to the HUD costs {saved:0.#} {still.Unit} less than one that prints it again, under the {MinWalk} of the row's walk.");
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_step_that_prints_to_the_hud_does_not_walk_the_cells_kept_outside_it(string target)
    {
        var hudOnly = FrameBudgetBuilds.Program("sprite_hud_printed", Source(printsEveryStep: true), target, EmberwickWalkProgram.World).Measure(Idle);
        var keeping = FrameBudgetBuilds.Program("sprite_hud_keeping", Source(printsEveryStep: true, keepsCellsOutside: true), target, EmberwickWalkProgram.World).Measure(Idle);
        var added = keeping.Summary.MeanCycles - hudOnly.Summary.MeanCycles;
        output.WriteLine($"{target}: HUD only {hudOnly.Summary.MeanCycles:0.#}, keeping cells outside it {keeping.Summary.MeanCycles:0.#}, added {added:0.#} {hudOnly.Unit}");

        Assert.Equal(Idle.MeasuredSteps, keeping.Steps.Count);
        // The print outside the HUD never runs, so both show the same picture, the camera moving on every step.
        Assert.Equal(hudOnly.Steps.Select(step => step.Picture), keeping.Steps.Select(step => step.Picture));
        Assert.True(keeping.Steps.Select(step => step.Picture).Distinct().Count() > 1, $"{target}: the camera does not move, so the HUD may not be drawn with sprites.");
        Assert.True(
            added <= MaxOutsideCells,
            $"{target}: a step that prints to the HUD costs {added:0.#} {hudOnly.Unit} more where cells are kept outside it, over the {MaxOutsideCells} of a feed with nothing to move.");
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_step_that_prints_only_outside_the_hud_does_not_walk_its_row(string target)
    {
        var outside = FrameBudgetBuilds.Program("sprite_hud_outside", Source(printsEveryStep: false, printsOutsideEveryStep: true), target, EmberwickWalkProgram.World).Measure(Idle);
        var both = FrameBudgetBuilds.Program("sprite_hud_both", Source(printsEveryStep: true, printsOutsideEveryStep: true), target, EmberwickWalkProgram.World).Measure(Idle);
        var saved = both.Summary.MeanCycles - outside.Summary.MeanCycles;
        output.WriteLine($"{target}: printed outside the HUD {outside.Summary.MeanCycles:0.#}, and to the HUD {both.Summary.MeanCycles:0.#}, saved {saved:0.#} {outside.Unit}");

        Assert.Equal(Idle.MeasuredSteps, outside.Steps.Count);
        Assert.Equal(Idle.MeasuredSteps, both.Steps.Count);
        // Both programs print the same texts, so they show the same picture, the camera moving on every step.
        Assert.Equal(outside.Steps.Select(step => step.Picture), both.Steps.Select(step => step.Picture));
        Assert.True(outside.Steps.Select(step => step.Picture).Distinct().Count() > 1, $"{target}: the camera does not move, so the HUD may not be drawn with sprites.");
        Assert.True(
            saved >= MinWalk,
            $"{target}: a step that prints only outside the HUD costs {saved:0.#} {outside.Unit} less than one that prints the HUD again too, under the {MinWalk} of the row's walk.");
    }

    // The camera follows the spot, so it scrolls the map and the HUD is drawn with sprites; the HUD's row holds HP 10
    // (EmberwickWalkProgram). With keepsCellsOutside, the program keeps 4 rows of 16 cells above the HUD for a print
    // that runs only once the spot is back at the world's left edge, which it never is. With printsOutsideEveryStep, it
    // prints the HUD's text in the playfield's third row on every step.
    private static string Source(bool printsEveryStep, bool keepsCellsOutside = false, bool printsOutsideEveryStep = false) =>
        EmberwickWalkProgram.Source(
            (printsEveryStep ? "Hud.Print(Ui, 1, 0, \"HP 10\");" : "")
            + (keepsCellsOutside ? OutsideHud : "")
            + (printsOutsideEveryStep ? "Text.Print(Ui, 1, 2, \"HP 10\");" : ""));

    private const string OutsideHud =
        """
        if (spot.x == 0)
                {
                    Text.Print(Ui, 1, 2, "HP10HP10HP10HP10");
                    Text.Print(Ui, 1, 3, "HP10HP10HP10HP10");
                    Text.Print(Ui, 1, 4, "HP10HP10HP10HP10");
                    Text.Print(Ui, 1, 5, "HP10HP10HP10HP10");
                }
        """;
}
