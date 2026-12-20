namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Z80Family;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoySdkOperationBoundaryTests;

public sealed class GameBoySdkCollisionLoweringTests
{
    [Theory]
    [InlineData(32)]
    [InlineData(30)]
    public void Runtime_map_flag_addressing_preserves_zero_first_and_high_rows(int width)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(MapFlagLookupProgram(width));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"].Address, 1);

        Assert.Equal(1, Word("rowZero"));
        Assert.Equal(2, Word("rowOne"));
        Assert.Equal(4, Word("rowHigh"));
        Assert.Equal(0, cpu.ResetCount);

        ushort Word(string name)
        {
            var address = variables[name].Address;
            return (ushort)(cpu.Wram(address) | cpu.Wram((ushort)(address + 1)) << 8);
        }
    }

    [Fact]
    public void Collects_world_tile_flags_query_with_byte_backed_coordinates()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 11, 2);
                                  i16 worldX = 0;
                                  i16 flags = Scene.TileFlagsAt(worldX, 8);
                              }
                              """;

        var operation = Assert.Single(CollectCollisionOperations(source, WriteSpriteAsset()));
        var flags = Assert.IsType<SdkWorldTileFlagsCall>(operation);

        Assert.Equal("default", flags.WorldId);
        Assert.Equal(Local("worldX"), flags.WorldX);
        Assert.Equal(new SdkByteExpression.Constant(8), flags.WorldY);
    }

    [Fact]
    public void Collects_camera_aabb_tiles_query_with_byte_backed_world_y()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 11, 2);
                                  Camera.Init(1, 11, 2);
                                  i16 footY = 16;
                                  i16 hit = Camera.AabbTiles(72, footY, 16, 8, 1);
                              }
                              """;

        var operation = Assert.Single(CollectCollisionOperations(source, WriteSpriteAsset()));
        var query = Assert.IsType<SdkCameraAabbCall>(operation);
        Assert.False(query.HitTop);

        Assert.Equal("default", query.WorldId);
        Assert.Equal(new SdkWordExpression.Constant(72), query.ScreenX);
        Assert.Equal(WordLocal("footY"), query.WorldY);
        Assert.Equal(0, query.WorldYOffset);
        Assert.Equal(new SdkAabbExtent.Constant(16), query.Width);
        Assert.Equal(8, query.Height);
        Assert.Equal(WorldTileFlags.Solid, query.Flags);
    }

    [Fact]
    public void Collects_camera_aabb_tiles_query_with_sprite_width_extent()
    {
        const string source = """
                              SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 11, 2);
                                  Camera.Init(1, 11, 2);
                                  i16 footY = 16;
                                  i16 hit = Camera.AabbTiles(72, footY, Sprite.Width(PlayerRun), 8, 1);
                              }
                              """;

        var operation = Assert.Single(CollectCollisionOperations(source, WriteSpriteAsset()));
        var query = Assert.IsType<SdkCameraAabbCall>(operation);
        Assert.False(query.HitTop);

        Assert.Equal(new SdkAabbExtent.SpriteWidth("PlayerRun"), query.Width);
    }

    // Only Sprite.Width reads as a sprite's width: another value, here the camera's built-in X, is no constant extent.
    [Fact]
    public void An_aabb_extent_from_another_value_is_not_a_sprite_width()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 11, 2);
                                  Camera.Init(1, 11, 2);
                                  i16 footY = 16;
                                  i16 hit = Camera.AabbTiles(72, footY, Camera.X(), 8, 1);
                              }
                              """;

        DiagnosticAssert.ThrowsCode(() => GameBoyRomCompiler.CollectSdkOperations(source), DiagnosticCodes.SdkArgumentNotConstant);
    }

    [Fact]
    public void Collects_camera_aabb_tiles_query_with_constant_world_y_offset()
    {
        const string source = """
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 11, 2);
                                  Camera.Init(1, 11, 2);
                                  i16 footY = 16;
                                  i16 hit = Camera.AabbTiles(72, footY - 8, 16, 8, 1);
                              }
                              """;

        var operation = Assert.Single(CollectCollisionOperations(source));
        var query = Assert.IsType<SdkCameraAabbCall>(operation);
        Assert.False(query.HitTop);

        Assert.Equal(WordLocal("footY"), query.WorldY);
        Assert.Equal(-8, query.WorldYOffset);
    }

    [Fact]
    public void Collects_camera_aabb_hit_top_query_with_sprite_width_and_search_offset()
    {
        const string source = """
                              SpriteAsset PlayerRun = Sprite.Asset("player.sprite.png");
                              void Main() {
                                  Scene.Column(0, 0, 4);
                                  Scene.Flags(0, 0, 1);
                                  Scene.Map(1, 11, 2);
                                  Camera.Init(1, 11, 2);
                                  i16 footY = 40;
                                  i16 hitTop = Camera.AabbHitTop(72, footY - 32, Sprite.Width(PlayerRun), 40, 1);
                              }
                              """;

        var operation = Assert.Single(CollectCollisionOperations(source, WriteSpriteAsset()));
        var query = Assert.IsType<SdkCameraAabbCall>(operation);
        Assert.True(query.HitTop);

        Assert.Equal("default", query.WorldId);
        Assert.Equal(new SdkWordExpression.Constant(72), query.ScreenX);
        Assert.Equal(WordLocal("footY"), query.WorldY);
        Assert.Equal(-32, query.WorldYOffset);
        Assert.Equal(new SdkAabbExtent.SpriteWidth("PlayerRun"), query.Width);
        Assert.Equal(40, query.Height);
        Assert.Equal(WorldTileFlags.Solid, query.Flags);
    }

    private static IReadOnlyList<SdkCollisionOperation> CollectCollisionOperations(string source, string? baseDirectory = null)
    {
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, baseDirectory, null, null, null);
        return SdkResourcePresentation.WithDisplayNames(Portable2DGameBoyLowering.OperationsOf(program.MachineExtensions).CollisionProgram.InCallOrder(), program.ResourceDeclarations);
    }

    private static string MapFlagLookupProgram(int width)
    {
        const int height = 30;
        var columns = Enumerable.Range(0, width)
            .Select(column => $"Scene.Column({column}, {string.Join(", ", Enumerable.Repeat("0", height))});");
        var flags = Enumerable.Range(0, width).Select(column =>
        {
            var values = Enumerable.Range(0, height)
                .Select(row => column == 0 ? row switch { 0 => "1", 1 => "2", height - 1 => "4", _ => "0" } : "0");
            return $"Scene.Flags({column}, {string.Join(", ", values)});";
        });
        return $$"""
            void Main() {
                Video.Init();
                {{string.Join(Environment.NewLine, columns)}}
                {{string.Join(Environment.NewLine, flags)}}
                Scene.Map({{width}}, 0, {{height}});
                i16 rowZero = Scene.TileFlagsAt(0, 0);
                i16 rowOne = Scene.TileFlagsAt(0, 8);
                i16 rowHigh = Scene.TileFlagsAt(0, 232);
                u8 done = 1;
                while (true) {
                    Video.WaitVBlank();
                }
            }
            """;
    }
}
