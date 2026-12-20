namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The sprite budget counts on the Game Boy as on every other target (<see cref="SpriteBudgetConformanceCases"/>).
/// </summary>
public sealed class SpriteBudgetConformanceTests
{
    public static TheoryData<string> Cases => SpriteBudgetConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_sprite_budget_program_has_its_conformant_outcome(string name) =>
        SpriteBudgetConformanceCases.Assert(
            SpriteBudgetConformanceCases.Named(name),
            "Game Boy",
            (source, directory) => ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory));
}
