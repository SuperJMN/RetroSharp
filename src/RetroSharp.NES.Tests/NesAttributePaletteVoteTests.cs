namespace RetroSharp.NES.Tests;

using Xunit;
using RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// The palette slot an attribute quadrant takes, which the initial nametable, the streamed
/// columns and the WorldPack attribute tables all decide with the one heuristic (#1399).
/// </summary>
public sealed class NesAttributePaletteVoteTests
{
    // A quadrant's four tiles, upper row first; W marks a world-layer tile, B a backdrop tile. In
    // each tie case the rules after the one named would pick another slot.
    [Theory]
    [InlineData("the most common slot", "1B 1B", "2W 0B", 1)]
    [InlineData("more world-layer tiles on a count tie", "2B 1B", "2W 1B", 2)]
    [InlineData("more upper world-layer tiles on a count and scene tie", "1B 2W", "1W 2B", 2)]
    [InlineData("more lower-row tiles on every other tie", "1B 1B", "2B 2B", 2)]
    [InlineData("the lowest slot on a full tie", "3B 1B", "3B 1B", 1)]
    public void A_quadrant_takes(string rule, string upperRow, string lowerRow, int expectedSlot)
    {
        var cells = new[] { Row(upperRow), Row(lowerRow) };

        var slot = NesAttributePaletteVote.MostCommonSlot(4, 6, (x, y) => cells[y - 6][x - 4]);

        Assert.True(expectedSlot == slot, $"Expected {rule} to give slot {expectedSlot}, not {slot}.");
    }

    private static NesPaletteCell[] Row(string row) =>
        row.Split(' ')
            .Select(cell => new NesPaletteCell(cell[0] - '0', cell[1] == 'W'))
            .ToArray();
}
