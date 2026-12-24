namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <c>Scene.TileFlagsAt</c>, which only the Game Boy offers, takes expression operands like the
/// operations of <see cref="InPlaceOperandTests"/>.
/// </summary>
public sealed class GameBoyInPlaceOperandTests : InPlaceOperandTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void A_tile_flags_operand_matches_the_result_of_its_handwritten_local()
    {
        CheckOperands("hits = Scene.TileFlagsAt(px + 8, py * 2);",
            "i16 x = px + 8; i16 y = py * 2; hits = Scene.TileFlagsAt(x, y);");
    }
}
