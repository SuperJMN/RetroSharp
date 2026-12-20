namespace RetroSharp.TestSupport;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.GameBoy.Testing;
using Xunit;
using RetroSharp.Sdk.Portable2D.GameBoy;

/// <summary>Shared Game Boy tile-VRAM checks used by both <c>RetroSharp.GameBoy.Tests</c> and <c>RetroSharp.Cli.Tests</c>.</summary>
internal static class GameBoyTileVramAssert
{
    // The world-activation stage that the declaration fixtures load is the program's only tile
    // declaration, and it imports no patterns (its one tile is blank): the whole tile VRAM stays
    // zero, with nothing the program did not declare.
    public static void AssertStage1IsTheOnlyTileData(GameBoyTestCpu cpu)
    {
        var mapPath = Path.Combine(
            TestRepository.Root(),
            "validation/fixtures/requirement-lifetimes-nes-capability-v1/assets/world-activation/stage1.tmj");
        var patterns = GameBoyTiledMapImporter.Load(mapPath, GameBoyBackgroundImage.FirstTile).GeneratedTileData;
        AssertTileVramHoldsOnly(cpu, patterns);
    }

    // Tile VRAM ($8000-$97FF) holds a blank tile 0, then the given generated background patterns, and
    // zeros everywhere else.
    public static void AssertTileVramHoldsOnly(GameBoyTestCpu cpu, byte[] generatedPatterns)
    {
        var expected = new byte[0x1800];
        generatedPatterns.CopyTo(expected, GameBoyBackgroundImage.FirstTile * 16);
        var actual = Enumerable.Range(0x8000, 0x1800).Select(address => cpu.Vram((ushort)address)).ToArray();
        Assert.Equal(expected, actual);
    }
}
