namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json;
using RetroSharp.TestSupport;
using Xunit;

public sealed partial class ChangedCellQueryCostTests
{
    // One authored corner becomes the only solid tile and the only tile with a kind, then loses both.
    // The camera wraps past that corner's opposite edge. The two Scene queries must still clip there.
    private const int MapWidth = 384;
    private const int MapHeight = 128;

    public static TheoryData<string, int, int, bool> GeometryCases()
    {
        var cases = new TheoryData<string, int, int, bool>();
        foreach (var target in FrameBudgetBuilds.TilemapTargets)
        foreach (var width in new[] { 8, 16 })
        foreach (var height in new[] { 8, 16 })
        {
            cases.Add(target, width, height, false);
            cases.Add(target, width, height, true);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(GeometryCases))]
    public void Changed_cell_geometry_clips_world_boxes_and_wraps_camera_boxes(string target, int width, int height, bool last)
    {
        var left = last ? MapWidth - width : 0;
        var top = last ? MapHeight - height : 0;
        var right = left + width;
        var bottom = top + height;
        (int X, int Y)[] boxes =
        [
            (left, top), (right - 1, bottom - 1), (left - 7, top - 7),
            (left - 8, top), (right, top), (left, top - 8), (left, bottom),
            (last ? -8 : MapWidth, top),
            (short.MinValue, top), (short.MaxValue, top), (left, short.MinValue), (left, short.MaxValue),
        ];

        var name = $"geometry_{width}_{height}_{last}";
        var build = GeometryBuild(target, name, width, height, GeometrySource(left, top, last, boxes));
        var script = InputScript.Parse("""{ "warmupSteps": 90, "measuredSteps": 42, "hold": [] }""", name);
        // A streaming column can leave the NES redraw queue full and SetTile must then refuse
        // the change. Let the camera settle and check it before the first write and at every insertion.
        List<(int Camera, int Writes, int Count)> setup = [];
        var answers = new List<object>();
        var report = Observe(build, script, (_, read) =>
        {
            var writes = read("writes");
            var count = read("tile changes.Count");
            var camera = (short)(read("camera") + 256 * read("camera", 1));
            if (read("frame") is >= 64 and <= 89)
            {
                setup.Add((camera, writes, count));
            }

            var number = read("number");
            if (number == 0 || number == answers.Count)
            {
                return;
            }

            Assert.Equal(answers.Count + 1, number);
            var (x, y) = boxes[(number - 1) % boxes.Length];
            var pass = (number - 1) / boxes.Length;
            var marked = pass != 1;
            var expected = marked && x < right && x + 8 > left && y < bottom && y + 8 > top;
            var aabb = read("aabb");
            var touches = read("touches");
            var wrapped = read("wrapped");
            answers.Add(new { x, y, marked, expected, count, writes, camera, aabb, touches, wrapped });
            Assert.Equal(last ? -8 : MapWidth - 8, (int)camera);
            Assert.Equal(25, count);
            Assert.Equal(25 + pass, writes);
            Assert.Equal(expected ? 1 : 0, aabb);
            Assert.Equal(expected ? 1 : 0, touches);
            Assert.Equal(marked ? 1 : 0, wrapped);
        });
        Assert.Equal(Enumerable.Range(0, 26).Select(n => (last ? -8 : MapWidth - 8, n, n)), setup);
        Assert.Equal(boxes.Length * 3, answers.Count);
        Assert.Equal(0, report.Safety.Resets);
        Assert.Equal(0, report.Safety.UnsafeVideoWrites);
        Save($"{name}_{target}", new { target, width, height, left, top, setup = setup.Select(s => new { s.Camera, s.Writes, s.Count }), answers });
    }

    private static string GeometrySource(int left, int top, bool last, (int X, int Y)[] boxes) =>
        $$"""
        import RetroSharp.Portable2D;

        enum TileKind { None, Gem }

        void Main()
        {
            Video.Init();
            Scene.Load("geometry.tmj");
            Scene.RepeatHorizontally();
            u8 frame = 0;
            u8 writes = 0;
            u8 number = 0;
            u8 aabb = 0;
            u8 touches = 0;
            i16 camera = 0;
            u8 wrapped = 0;
            while (true)
            {
                Camera.SetX({{(last ? -8 : MapWidth - 8)}});
                Video.WaitVBlank();
                Camera.Apply();
                camera = Camera.X();
                if (frame >= 64 && frame < 88 && Scene.SetTile(((i16)frame - 64) * 16, 64, "filler")) { writes += 1; }
                if (frame == 88 && Scene.SetTile({{left}}, {{top}}, "gem")) { writes += 1; }
                if (frame == {{90 + boxes.Length}} && Scene.SetTile({{left}}, {{top}}, "empty")) { writes += 1; }
                if (frame == {{90 + boxes.Length * 2}} && Scene.SetTile({{left}}, {{top}}, "gem")) { writes += 1; }
                if (frame >= 90 && number < {{boxes.Length * 3}})
                {
                    u8 index = number % {{boxes.Length}};
                    i16 x = 0;
                    i16 y = 0;
                    {{string.Join(Environment.NewLine, boxes.Select((box, i) => $"if (index == {i}) {{ x = {box.X}; y = {box.Y}; }}"))}}
                    aabb = Scene.AabbTiles(x, y, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    touches = 0;
                    TileTouch walk = Scene.TouchTiles(x, y, 8, 8);
                    while (walk.Next()) { touches += 1; }
                    wrapped = Camera.AabbTiles({{(last ? 0 : 8)}}, {{top}}, 8, 8, CollisionFlag.Solid);
                    number += 1;
                }
                frame += 1;
            }
        }
        """;

    private static FrameBudgetBuilds.Build GeometryBuild(string target, string name, int width, int height, string source)
    {
        var directory = Directory.CreateTempSubdirectory("geometry-");
        try
        {
            string FileName(string file) => Path.Combine(directory.FullName, file);
            TestPng.Write(FileName("tiles.png"), width * 3, height, (x, _) =>
                ((byte)(x / width * 100), (byte)0, (byte)0, (byte)255));
            object Tile(int id, params (string Name, string Value)[] properties) =>
                new { id, properties = properties.Select(pair => new { name = pair.Name, type = "string", value = pair.Value }) };
            var tiles = new[]
            {
                Tile(0, ("name", "empty")), Tile(1, ("name", "filler")),
                Tile(2, ("name", "gem"), ("kind", "Gem"), ("retrosharpCollision", "Solid")),
            };
            var columns = MapWidth / width;
            var rows = MapHeight / height;
            File.WriteAllText(FileName("geometry.tmj"), JsonSerializer.Serialize(new
            {
                type = "map", orientation = "orthogonal", width = columns, height = rows, tilewidth = width, tileheight = height,
                properties = new[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
                tilesets = new[] { new { firstgid = 1, name = "tiles", tilewidth = width, tileheight = height, tilecount = 3,
                    columns = 3, image = "tiles.png", imagewidth = width * 3, imageheight = height, tiles } },
                layers = new[] { new { name = "scene", type = "tilelayer", width = columns, height = rows, data = Enumerable.Repeat(1, columns * rows) } },
            }));
            var program = FileName("geometry.rcs");
            File.WriteAllText(program, source);
            return FrameBudgetBuilds.Written(name, program, target);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
