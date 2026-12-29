namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The sprite budget counts on the NES as on every other target (<see cref="SpriteBudgetConformanceCases"/>).
/// The NES is the target with optional pieces, so each case first checks the art still gives it one.
/// </summary>
public sealed class SpriteBudgetConformanceTests
{
    public static TheoryData<string> Cases => SpriteBudgetConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_sprite_budget_program_has_its_conformant_outcome(string name)
    {
        RequireOverlayPiece();
        SpriteBudgetConformanceCases.Assert(
            SpriteBudgetConformanceCases.Named(name),
            "NES",
            (source, directory) => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
    }

    // Both forms of the art take eight base pieces and one optional overlay piece on the same rows.
    private static void RequireOverlayPiece()
    {
        var path = Path.Combine(SpriteBudgetConformanceCases.WriteArt(), SpriteBudgetConformanceCases.ArtFile);
        var sheet = SpriteSheet.Read("art", "Art", path, 64, 8);
        var forms = new[]
        {
            NesSpriteAssetCompiler.Compile(sheet),
            NesSpriteAssetCompiler.Compile(sheet with { Box = new SpriteSheetBox(8, 8, 0, 0), HasExplicitLayout = true }),
        };
        foreach (var asset in forms)
        {
            var pieces = asset.Frames.Single().Pieces;
            Assert.True(
                pieces.Count(piece => !piece.Optional) == 8 && pieces.Count(piece => piece.Optional) == 1 && pieces.All(piece => piece.YOffset == 0),
                "The art no longer gives the NES eight base pieces and one optional overlay piece on one line, so these cases no longer exercise optional pieces.");
        }
    }
}
