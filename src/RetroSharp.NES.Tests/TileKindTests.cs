namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>Game-defined tile kinds on the NES as on every other target (<see cref="TileKindPrograms"/>).</summary>
public sealed class TileKindTests
{
    public static TheoryData<string> Cases => TileKindPrograms.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_tile_kind_program_leaves_its_values(string name) =>
        TileKindPrograms.Assert(TileKindPrograms.Named(name), (source, directory) => NesCodegenRun.Run(Compile(source, directory)));

    [Fact]
    public void A_world_read_through_the_world_pack_keeps_its_kinds()
    {
        var build = Compile(TileKindPrograms.TallWorldGame, TileKindPrograms.TallWorldDirectory);
        Assert.True(build.Report.FixedSymbols.ContainsKey(TileKindPrograms.PackedCollisionLookup),
            "The tall scene is no longer read through the scene pack's collision lookup, so the test does not exercise it.");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(30);

        TileKindPrograms.AssertWorldValues("NES", name => (short)(cpu.Ram(variables[name]) | cpu.Ram((ushort)(variables[name] + 1)) << 8));
    }

    // A world wider than 256 columns is read as a word column: the kinds at the columns from the 256th are the world's,
    // not those of the columns a byte would name, and the cell past the last column has none.
    [Fact]
    public void A_world_wider_than_256_columns_keeps_its_kinds_past_the_256th()
    {
        var build = Compile(TileKindPrograms.WideWorldGame, TileKindPrograms.WideWorldDirectory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(30);

        TileKindPrograms.AssertWorldValues("NES", name => (short)(cpu.Ram(variables[name]) | cpu.Ram((ushort)(variables[name] + 1)) << 8), TileKindPrograms.WideWorldValues);
    }

    // The scene of samples/shared/emberwick, whose pack the NES reads a box's rows of in place (#3925), its 80x58 cells of 8
    // pixels in chunks of 16 columns, with a Bush added at map tile (2, 10) (EdgeBushWorld). Each box's walk meets the
    // tiles of the things listed, four cells of each of the map's 16-pixel tiles, and the rows around them hold no kind:
    // - columns 68..69, rows 8..11: the Chest at map tile (34, 5), below two rows without one;
    // - columns 64..69, rows 10..11: the same Chest, two metatiles right of the box's first column;
    // - columns 48..69, rows 10..11: the same Chest, in the chunk after the box's first;
    // - columns 60..67, rows 14..17: the Bushes at (30, 7) and (31, 7), and at (32, 8) and (33, 8) after a chunk's
    //   edge;
    // - columns -2..63, rows 12..13: the Bushes at (30, 6) and (31, 6), the box starting left of the scene;
    // - columns 52..53, rows -2..5: the Bush at (26, 2), the box starting above the scene;
    // - columns -2..5, rows 20..21: the added Bush, in the box's seventh and eighth columns, the box starting left of
    //   the scene (#4773).
    [Fact]
    public void A_walk_over_a_scene_read_in_place_meets_the_kinds_of_its_box()
    {
        (int X, int Y, int Width, int Height, int Touched, int Kinds, int Rows)[] boxes =
        [
            (544, 64, 16, 32, 4, 4, 42),
            (512, 80, 48, 16, 4, 4, 42),
            (384, 80, 176, 16, 4, 4, 42),
            (480, 112, 64, 32, 16, 32, 248),
            (-16, 96, 528, 16, 8, 16, 100),
            (416, -16, 16, 64, 4, 8, 18),
            (-16, 160, 64, 16, 4, 8, 82),
        ];
        var fields = string.Concat(boxes.Select((_, index) => $"    i16 touched{index};\n    i16 kinds{index};\n    i16 rows{index};\n"));
        var walks = string.Concat(boxes.Select((box, index) => $$"""
                {
                    i16 walked = 0;
                    i16 kindSum = 0;
                    i16 rowSum = 0;
                    TileTouch touch = Scene.TouchTiles({{box.X}}, {{box.Y}}, {{box.Width}}, {{box.Height}});
                    while (touch.Next())
                    {
                        walked += 1;
                        kindSum += touch.kind;
                        rowSum += touch.contact.row;
                    }
                    touched{{index}} = walked;
                    kinds{{index}} = kindSum;
                    rows{{index}} = rowSum;
                }

            """));
        var build = Compile(
            $$"""
            import RetroSharp.Portable2D;

            SceneAsset World = Scene.Load("assets/maps/world.tmj");

            enum TileKind { None, Chest, Bush, Lock }

            struct Spot : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct WalkGame : IGame
            {
                Spot spot;
            {{fields}}
                void Start()
                {
                    spot.x = 288;
                    spot.y = 256;
                    Camera.Follow(spot);
                }

                void Update()
                {
            {{walks}}
                }

                void Draw() { }
            }

            void Main()
            {
                WalkGame game;
                Game.Run(ref game);
            }
            """,
            EdgeBushWorld.Value);
        Assert.True(build.Report.CodeSymbols.ContainsKey("worldpack_collision_rows"),
            "The scene's pack is no longer read in place, so the test does not exercise that read.");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        // The walk from left of the scene crosses 66 columns, so the first update, which sets every result, takes more
        // than 30 frames.
        cpu.RunFrames(60);
        int Word(string name) => (short)(cpu.Ram(variables[name]) | cpu.Ram((ushort)(variables[name] + 1)) << 8);

        var expected = boxes.Select(box => $"({box.X}, {box.Y}, {box.Width}, {box.Height}): {box.Touched} {box.Kinds} {box.Rows}");
        var actual = boxes.Select((box, index) =>
            $"({box.X}, {box.Y}, {box.Width}, {box.Height}): {Word($"game.touched{index}")} {Word($"game.kinds{index}")} {Word($"game.rows{index}")}");
        Assert.Equal(expected, actual);
    }

    // A copy of samples/shared/emberwick whose world has a Bush at map tile (2, 10), beside its left wall, where the
    // sample has none.
    private static readonly Lazy<string> EdgeBushWorld = new(() =>
    {
        var sample = TestRepository.Directory("samples/shared/emberwick");
        var copy = TestTemp.Directory("emberwick-edge-bush");
        foreach (var file in System.IO.Directory.GetFiles(sample, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(sample, file));
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        var map = Path.Combine(copy, "assets", "maps", "world.tmj");
        var world = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(map))!;
        var scene = world["layers"]!.AsArray().Single(layer => (string?)layer!["name"] == "scene")!;
        scene["data"]![10 * (int)world["width"]! + 2] = 5; // the tileset's Bush
        File.WriteAllText(map, world.ToJsonString());
        return copy;
    });

    private static NesRomBuildResult Compile(string source, string directory) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
}
