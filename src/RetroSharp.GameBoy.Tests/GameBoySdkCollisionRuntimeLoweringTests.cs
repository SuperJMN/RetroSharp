namespace RetroSharp.GameBoy.Tests;

using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoySdkOperationBoundaryTests;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

public sealed class GameBoySdkCollisionRuntimeLoweringTests
{
    // Scene.TileFlagsAt answers the flags of the tile under a world pixel, and 0 past the world's right and bottom
    // edges. The world is 2x2 tiles: column 0 empty over solid, column 1 hazard over solid.
    [Fact]
    public void World_tile_flags_at_reads_world_pixels_and_answers_empty_past_the_world()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Column(1, 3, 5);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Flags(1, 2, 1);
                                  Scene.Map(2, 11, 2);
                                  u8 worldX = 8;
                                  i16 hazard = Scene.TileFlagsAt(worldX, 0);
                                  i16 solid = Scene.TileFlagsAt(0, 8);
                                  i16 empty = Scene.TileFlagsAt(0, 0);
                                  i16 right = Scene.TileFlagsAt(16, 0);
                                  i16 below = Scene.TileFlagsAt(worldX, 16);
                                  u8 done = 1;
                                  while (true) { }
                              }
                              """;

        GameBoyCodegenRun.Run(source).AssertValues("hazard=2 solid=1 empty=0 right=0 below=0");
    }
}
