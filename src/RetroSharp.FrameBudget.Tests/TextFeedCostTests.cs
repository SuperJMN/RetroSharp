namespace RetroSharp.FrameBudget.Tests;

using Xunit;
using Xunit.Abstractions;

/// <summary>
/// What the frame wait's feed of the run-time prints costs a step on the Z80 family (#4730): a print marks the cells it
/// writes changed, and the feed moves them into the tilemap queue. The feed walks the cells changed since its last
/// walk, not every cell the program keeps: a program that also keeps 64 cells, which it prints on its first step,
/// costs a later step that prints a number no more, within the bound, than one that keeps only those cells, whether the
/// step prints to the playfield, to the HUD the Game Boy keeps in its window map, or to both, the 64 cells lying between
/// them: the HUD's cells are walked apart from the playfield's. On the Master System and the Game Gear the camera stays
/// still for the HUD, which is then the background's last rows, fed as the playfield is.
/// </summary>
public sealed class TextFeedCostTests(ITestOutputHelper output)
{
    // What keeping 64 more cells may add to a step that prints a number: the feed's and the print's work on the ranges
    // of the changed cells, a few dozen T-states. A walk of the 64 cells costs some 7,700 (#4517).
    private const int MaxKeptCells = 300;

    private const string Playfield = "Text.Print(Ui, 1, 2, $\"N{n}\");";

    private const string Hud = "Hud.Print(Ui, 1, 0, $\"HP {n}\");";

    public static TheoryData<string, string, bool> Prints => new()
    {
        { "gb", "hud", true },
        { "gb", "playfield", true },
        { "gb", "both", true },
        { "sms", "playfield", true },
        { "gg", "playfield", true },
        { "sms", "both", false },
        { "gg", "both", false },
    };

    [Theory]
    [MemberData(nameof(Prints))]
    public void A_print_does_not_walk_the_kept_cells_it_leaves_as_they_are(string target, string prints, bool follows)
    {
        var step = prints switch
        {
            "hud" => Hud,
            "playfield" => Playfield,
            _ => Playfield + Hud,
        };
        var name = $"text_feed_{prints}_{(follows ? "follows" : "still")}";
        var few = FrameBudgetBuilds.Program(name, EmberwickWalkProgram.Source(step, follows), target, EmberwickWalkProgram.World).Measure(EmberwickWalkProgram.Idle);
        var many = FrameBudgetBuilds.Program($"{name}_kept", EmberwickWalkProgram.Source(step + KeptCells, follows), target, EmberwickWalkProgram.World).Measure(EmberwickWalkProgram.Idle);
        var added = many.Summary.MeanCycles - few.Summary.MeanCycles;
        output.WriteLine($"{target} {prints}: {few.Summary.MeanCycles:0.#}, keeping 64 more cells {many.Summary.MeanCycles:0.#}, added {added:0.#} {few.Unit}");

        Assert.Equal(EmberwickWalkProgram.Idle.MeasuredSteps, few.Steps.Count);
        Assert.Equal(EmberwickWalkProgram.Idle.MeasuredSteps, many.Steps.Count);
        // The number changes on every step, so every step shows a print of its own.
        Assert.True(few.Steps.Select(step => step.Picture).Distinct().Count() > 1, $"{target}: the printed number does not change.");
        Assert.True(many.Steps.Select(step => step.Picture).Distinct().Count() > 1, $"{target}: the printed number does not change.");
        Assert.True(
            added <= MaxKeptCells,
            $"{target} {prints}: a step that prints a number costs {added:0.#} {few.Unit} more where 64 more cells are kept, over the {MaxKeptCells} of a feed that walks only the changed ones.");
    }

    // 4 rows of 16 cells between the playfield's number and the HUD, printed on the first step, long before the measured
    // steps.
    private const string KeptCells =
        """
        if (spot.x == 161)
                {
                    Text.Print(Ui, 1, 4, "HP10HP10HP10HP10");
                    Text.Print(Ui, 1, 5, "HP10HP10HP10HP10");
                    Text.Print(Ui, 1, 6, "HP10HP10HP10HP10");
                    Text.Print(Ui, 1, 7, "HP10HP10HP10HP10");
                }
        """;
}
