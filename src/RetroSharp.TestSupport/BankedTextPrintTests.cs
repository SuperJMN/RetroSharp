namespace RetroSharp.TestSupport;

using System.Text;
using Xunit;

/// <summary>
/// A run-time print of constant text shows its text wherever the banks of the program's code end (#4312). Each target
/// project derives a sealed class that names its <see cref="ITargetUnderTest"/> and builds the program in its test
/// banks of a few hundred bytes, so its prints span many banks and a bank ends inside the code of several of them.
/// </summary>
public abstract class BankedTextPrintTests
{
    private const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?";
    private const int Columns = 20;
    private const int FirstRow = 2;
    private const int Rows = 8;

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>
    /// <paramref name="source"/> built from <paramref name="directory"/> in the target's test banks; it asserts that the
    /// program's code spans at least <paramref name="banks"/> switchable banks.
    /// </summary>
    internal abstract TargetBuild BuildInSmallBanks(string source, string directory, int banks);

    // A print of one cell at each cell of Rows rows, each its own run of constant text, every other one at a column the
    // program computes: about 15 to 30 bytes of code a print, so the banks end inside a print's code at many places of
    // it, for both the copy to a cell the build knows and the one that finds the cell, as a large game's banks end
    // anywhere in its code.
    [Fact]
    public void Run_time_prints_whose_code_banks_end_inside_show_their_text()
    {
        var build = BuildInSmallBanks(Program(), TestRepository.Path("samples/text-print"), banks: 8);
        var run = Target.Run(build);
        run.RunFrames(60);

        var lines = Enumerable.Range(0, Rows).Select(row => (0, FirstRow + row, Line(row))).ToArray();
        var mismatch = RuntimeTilemapSetCases.TextMismatch(run.ScreenPixel, run.ScreenRgb, lines, blank: (0, 0), Columns);
        Assert.True(mismatch is null, mismatch);
    }

    private static string Line(int row) =>
        new([.. Enumerable.Range(0, Columns).Select(column => Characters[((row * Columns) + column) % Characters.Length])]);

    private static string Program()
    {
        var prints = new StringBuilder();
        for (var row = 0; row < Rows; row++)
        {
            for (var column = 0; column < Columns; column++)
            {
                var x = column % 2 == 0 ? $"{column}" : $"Origin.x + {column}";
                prints.AppendLine($"        Text.Print(Ui, {x}, {FirstRow + row}, \"{Line(row)[column]}\");");
            }
        }

        return $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("assets/fonts/font.png", "{{Characters}}");

            static class Origin { static u8 x; }

            void Main()
            {
                Video.Init();
                while (true)
                {
            {{prints}}
                    Video.WaitVBlank();
                }
            }
            """;
    }
}
