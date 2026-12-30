namespace RetroSharp.MasterSystem.Tests;

using System.Text;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

public sealed class MasterSystemCollisionTests
{
    private const int Frames = 24;
    private const int Solid = 1;
    private const int Hazard = 2;
    private const int Platform = 4;

    // A 6x4 world: a solid floor on row 3, a solid block at column 0 row 2, a hazard at column 1
    // row 1 and a platform at column 2 row 2. Its scene is MapColumns wide, its other columns blank.
    // As wide as the screen, so the camera starts at X 0, where the queries at camera X 0 expect it (#3524).
    private const int MapColumns = 32;

    private static readonly int[][] FlagColumns =
    [
        [0, 0, Solid, Solid],
        [0, Hazard, 0, Solid],
        [0, 0, Platform, Solid],
        [0, 0, 0, Solid],
        [0, 0, 0, Solid],
        [0, 0, 0, Solid],
    ];

    [Fact]
    public void World_queries_find_solid_hazard_and_platform_tiles_and_nothing_past_the_edges()
    {
        var results = Run(
            [
                ("Scene.AabbTiles(0, 16, 8, 8, 1)", 1),
                ("Scene.AabbTiles(8, 0, 8, 8, 1)", 0),
                ("Scene.AabbTiles(8, 8, 8, 8, 2)", 1),
                ("Scene.AabbTiles(8, 8, 8, 8, 1)", 0),
                ("Scene.AabbTiles(16, 16, 8, 8, 4)", 1),
                ("Scene.AabbTiles(16, 16, 8, 8, 3)", 0),
                ("Scene.AabbTiles(4, 4, 16, 16, 2)", 1),
                ("Scene.AabbTiles(40, 24, 8, 8, 1)", 1),
                ("Scene.AabbTiles(48, 24, 8, 8, 1)", 0),
                ("Scene.AabbTiles(left, 24, 8, 8, 1)", 0),
                ("Scene.AabbTiles(0, 32, 8, 8, 1)", 0),
                ("Scene.AabbTiles(0, above, 8, 8, 1)", 0),
                ("Scene.AabbTiles(0, 0, 0, 8, 1)", 0),
                ("Scene.AabbHitTop(8, 4, 8, 24, 1)", 24),
                ("Scene.AabbHitTop(0, 0, 16, 32, 1)", 16),
                ("Scene.AabbHitTop(8, 0, 8, 8, 1)", -1),
                ("Scene.AabbHitTop(48, 0, 8, 32, 1)", -1),
                ("Scene.AabbHitTop(left, 0, 8, 32, 1)", -1),
                ("Scene.AabbTiles(left, 8, 24, 8, 2)", 1),
                ("Scene.AabbTiles(left, 8, 16, 8, 2)", 0),
                ("Scene.AabbTiles(40, 24, 24, 8, 1)", 1),
                ("Scene.AabbTiles(40, 8, 24, 8, 1)", 0),
                ("Scene.AabbHitTop(0, above, 8, 32, 1)", 16),
                ("Scene.AabbHitTop(0, 16, 8, 32, 1)", 16),
                ("Scene.AabbHitTop(0, 20, 8, 32, 1)", 16),
            ],
            cameraX: null);

        AssertResults(results);
    }

    // A u8 box coordinate is its byte, whatever the bytes beside it in RAM hold (255 here): a box at a u8 X of 40 finds
    // the solid tile there, and 8 pixels further, at 48, the floor (#4131).
    [Fact]
    public void A_u8_box_coordinate_reads_its_byte_alone()
    {
        AssertResults(Run(
            [
                ("Scene.AabbTiles(byteX, 24, 8, 8, 1)", 1),
                ("Scene.AabbTiles(byteX + 8, 24, 8, 8, 1)", 0),
            ],
            cameraX: null));
    }

    // #1540: an i8 box coordinate is signed, alone or plus a constant, as an i16 one is: a box 8 px left of
    // the world reaches the floor of column 0 when it is 16 px wide or moved 8 px right, where 248 would
    // put it past the world's right end.
    [Fact]
    public void An_i8_box_coordinate_is_signed_alone_or_plus_a_constant()
    {
        AssertResults(Run(
            [
                ("Scene.AabbTiles(byteLeft, 24, 16, 8, 1)", 1),
                ("Scene.AabbTiles(byteLeft + 8, 24, 8, 8, 1)", 1),
                ("Scene.AabbTiles(byteLeft, 24, 8, 8, 1)", 0),
            ],
            cameraX: null));
    }

    // A program that never places its camera keeps it at the scene's origin and reserves no RAM for it (#4869): its
    // camera queries answer as the scene's own at the same place, over a scene that repeats too. A box from screen X 2
    // to 5 stays in column 0.
    [Fact]
    public void Camera_queries_of_a_camera_never_placed_answer_at_the_scenes_origin()
    {
        var results = Run(
            [
                ("Camera.AabbTiles(2, 8, 4, 8, 2)", 0),
                ("Camera.AabbTiles(8, 8, 8, 8, 2)", 1),
                ("Camera.AabbTiles(16, 16, 8, 8, 4)", 1),
                ("Camera.AabbTiles(16, 16, 8, 8, 3)", 0),
                ("Camera.AabbHitTop(8, 4, 8, 24, 1)", 24),
                ("Camera.AabbHitTop(0, 0, 16, 32, 1)", 16),
            ],
            cameraX: null);

        AssertResults(results);

        // Over a scene that repeats across and is as tall as the screen, a box from screen X 5 or 6, 2 pixels wide,
        // stays in column 0, whose row 1 is clear, and one from screen X 8 finds column 1's hazard.
        const string repeating = """
            i16 r0 = 0;
            i16 r1 = 0;
            i16 r2 = 0;
            i16 sx = 5;
            Video.Init();
            Scene.Column(0, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4);
            Scene.Flags(0, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1);
            Scene.Column(1, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4);
            Scene.Flags(1, 0, 2, 0, 1, 0, 2, 0, 1, 0, 2, 0, 1, 0, 2, 0, 1, 0, 2, 0, 1, 0, 2, 0, 1, 0, 2, 0, 1);
            Scene.Map(40, 0, 28);
            Scene.RepeatHorizontally();
            while (true)
            {
                Video.WaitVBlank();
                r0 = Camera.AabbTiles(sx, 8, 2, 8, 2);
                r1 = Camera.AabbTiles(sx + 1, 8, 2, 8, 2);
                r2 = Camera.AabbTiles(sx + 3, 8, 2, 8, 2);
            }
            """;
        Assert.Equal(new[] { 0, 0, 1 }, Words(RunSource(repeating), 3));
    }

    [Fact]
    public void Camera_queries_add_the_camera_x_and_find_nothing_outside_a_narrow_world()
    {
        // The camera ends at X = 16: screen X 0 is world column 2, and screen X 40 is world column
        // 7, past the world of 6 columns, narrower than the screen, which shows the blank tile there and
        // not column 1 again (#3330). A box from screen X 28 covers column 5 and the two past it.
        var results = Run(
            [
                ("Camera.AabbTiles(0, 16, 8, 8, 4)", 1),
                ("Camera.AabbTiles(0, 8, 8, 8, 2)", 0),
                ("Camera.AabbTiles(40, 8, 8, 8, 2)", 0),
                ("Camera.AabbTiles(0, 32, 8, 8, 1)", 0),
                ("Camera.AabbTiles(28, 8, 16, 8, 2)", 0),
                ("Camera.AabbTiles(28, 24, 16, 8, 1)", 1),
                ("Camera.AabbHitTop(0, 0, 8, 32, 4)", 16),
                ("Camera.AabbHitTop(40, 3, 8, 24, 1)", -1),
                ("Camera.AabbHitTop(16, 0, 8, 16, 1)", -1),
            ],
            cameraX: 16);

        AssertResults(results);
    }

    [Fact]
    public void Flags_in_a_data_bank_answer_like_fixed_ones()
    {
        var queries = new[]
        {
            ("Scene.AabbTiles(8, 8, 8, 8, 2)", 1),
            ("Scene.AabbHitTop(8, 4, 8, 24, 1)", 24),
            ("Camera.AabbTiles(0, 16, 8, 8, 4)", 1),
        };
        var build = MasterSystemBankCrossing.Compile(Program(queries, cameraX: 16, cameraY: null));
        MasterSystemBankCrossing.AssertMainInCodeBank(build);

        AssertResults(Execute(build.Rom, queries));
    }

    [Fact]
    public void World_hit_tops_below_row_31_keep_their_high_byte_and_runtime_offsets_fold()
    {
        // One column of 40 rows, solid at rows 2 and 38.
        var flags = string.Join(", ", Enumerable.Range(0, 40).Select(row => row is 2 or 38 ? Solid : 0));
        var machine = RunSource($$"""
            i16 r0 = 0;
            i16 r1 = 0;
            i16 r2 = 0;
            i16 footY = 24;
            Video.Init();
            Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(1, 40))}});
            Scene.Flags(0, {{flags}});
            Scene.Map(1, 0, 40);
            while (true)
            {
                Video.WaitVBlank();
                r0 = Scene.AabbHitTop(0, 296, 8, 16, 1);
                r1 = Scene.AabbTiles(0, footY - 8, 8, 8, 1);
                r2 = Scene.AabbHitTop(0, footY - 24, 8, 24, 1);
            }
            """);

        Assert.Equal(new[] { 304, 1, 16 }, Words(machine, 3));
    }

    [Fact]
    public void Byte_destinations_and_sprite_width_boxes_answer_like_words()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-collision-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.Copy(TestRepository.Path("samples/sprite-draw/assets/sprites/hero.aseprite"), Path.Combine(directory, "hero.aseprite"));
        var machine = RunSource($$"""
            u8 b0 = 0;
            u8 b1 = 0;
            u8 b2 = 0;
            u8 b3 = 0;
            Video.Init();
            {{WorldDeclarations()}}
            Camera.Init(6, 0, 4);
            while (true)
            {
                Camera.SetPosition(16, 0);
                Video.WaitVBlank();
                Camera.Apply();
                b0 = (u8)Camera.AabbHitTop(16, 0, 8, 8, 1);
                b1 = Scene.AabbTiles(0, 16, 8, 8, 1);
                b2 = Scene.AabbTiles(4, 8, Sprite.Width(Hero), 8, 2);
                b3 = (u8)Scene.AabbHitTop(8, 0, 8, 8, 1);
            }
            """,
            prelude: "SpriteAsset Hero = Sprite.Asset(\"hero.aseprite\");",
            directory: directory);

        // A 16-pixel-wide box from x 4 reaches the hazard in column 1.
        Assert.Equal([255, 1, 1, 255], Enumerable.Range(0, 4).Select(index => (int)machine.Peek((ushort)(Layout.UserLocals.Start + index))));
    }

    // Over a scene that repeats horizontally (Scene.RepeatHorizontally) a camera query reads the column the screen shows,
    // however far the camera went; over one that shows once it finds nothing outside the scene (#3900).
    [Theory]
    [InlineData("Scene.RepeatHorizontally();", 1, 1)]
    [InlineData("", 0, 0)]
    public void Camera_queries_past_the_scene_read_its_columns_again_only_where_it_repeats(string declaration, int pastTheEnd, int beforeTheStart)
    {
        // A 40-column world: a hazard at column 10 row 1, a solid tile at column 39 row 2.
        string Source(int cameraX) => $$"""
            i16 r0 = 0;
            i16 r1 = 0;
            i16 cameraX = {{cameraX}};
            Video.Init();
            {{declaration}}
            {{string.Join("\n", Enumerable.Range(0, 40).Select(column => $"Scene.Column({column}, 1, 2, 3, 4);"))}}
            Scene.Flags(10, 0, 2, 0, 0);
            Scene.Flags(39, 0, 0, 1, 0);
            Scene.Map(40, 0, 4);
            Camera.Init(40, 0, 4);
            while (true)
            {
                Camera.SetPosition(cameraX, 0);
                Video.WaitVBlank();
                Camera.Apply();
                r0 = Camera.AabbTiles(0, 8, 8, 8, 2);
                r1 = Camera.AabbTiles(0, 16, 8, 8, 1);
            }
            """;

        // X = 400 shows world column 50, which is column 10 again where the scene repeats.
        Assert.Equal(new[] { pastTheEnd, 0 }, Words(RunSource(Source(400), frames: 80), 2));

        // X = -8 shows column 39 at the left edge where the scene repeats.
        Assert.Equal(new[] { 0, beforeTheStart }, Words(RunSource(Source(-8)), 2));

        // X = 312 shows column 39 at screen X 0, inside the scene either way.
        Assert.Equal(new[] { 0, 1 }, Words(RunSource(Source(312), frames: 80), 2));
    }

    private static IReadOnlyList<(string Query, int Expected, int Actual)> Run(
        IReadOnlyList<(string Query, int Expected)> queries,
        int? cameraX,
        int? cameraY = null) =>
        Execute(Compile(Program(queries, cameraX, cameraY)), queries);

    // Every query result is an i16 local, in declaration order from the start of RAM.
    private static IReadOnlyList<(string Query, int Expected, int Actual)> Execute(byte[] rom, IReadOnlyList<(string Query, int Expected)> queries)
    {
        var machine = new MasterSystemTestMachine(rom);
        machine.RunFrames(Frames);
        Assert.Equal(0, machine.ResetCount);
        return queries
            .Select((query, index) =>
            {
                var address = (ushort)(Layout.UserLocals.Start + (index * 2));
                var word = machine.Peek(address) | (machine.Peek((ushort)(address + 1)) << 8);
                return (query.Query, query.Expected, (int)(short)word);
            })
            .ToArray();
    }

    private static void AssertResults(IReadOnlyList<(string Query, int Expected, int Actual)> results) =>
        Assert.All(results, result => Assert.True(result.Expected == result.Actual, $"{result.Query} answered {result.Actual}, expected {result.Expected}"));

    private static string Program(IReadOnlyList<(string Query, int Expected)> queries, int? cameraX, int? cameraY)
    {
        var source = new StringBuilder();
        source.AppendLine("import RetroSharp.Portable2D;");
        source.AppendLine("void Main()");
        source.AppendLine("{");
        for (var index = 0; index < queries.Count; index++)
        {
            source.AppendLine($"    i16 r{index} = 0;");
        }

        source.AppendLine("    i16 left = -8;");
        source.AppendLine("    i16 above = -8;");
        source.AppendLine("    i8 byteLeft = -8;");
        source.AppendLine("    u8 byteBefore = 255;");
        source.AppendLine("    u8 byteX = 40;");
        source.AppendLine("    u8 byteAfter = 255;");
        source.AppendLine("    Video.Init();");
        for (var column = 0; column < FlagColumns.Length; column++)
        {
            source.AppendLine($"    Scene.Column({column}, 1, 2, 3, 4);");
            source.AppendLine($"    Scene.Flags({column}, {string.Join(", ", FlagColumns[column])});");
        }

        source.AppendLine($"    Scene.Map({MapColumns}, 0, 4);");
        if (cameraX is not null)
        {
            source.AppendLine($"    Camera.Init({MapColumns}, 0, 4);");
        }

        source.AppendLine("    while (true)");
        source.AppendLine("    {");
        if (cameraX is not null)
        {
            source.AppendLine($"        Camera.SetPosition({cameraX}, {cameraY ?? 0});");
        }

        source.AppendLine("        Video.WaitVBlank();");
        if (cameraX is not null)
        {
            source.AppendLine("        Camera.Apply();");
        }

        for (var index = 0; index < queries.Count; index++)
        {
            source.AppendLine($"        r{index} = {queries[index].Query};");
        }

        source.AppendLine("    }");
        source.AppendLine("}");
        return source.ToString();
    }

    [Fact]
    public void A_4096_tile_wide_scene_queries_its_first_and_last_columns()
    {
        var machine = RunSource(
            """
            i16 first = 0;
            i16 last = 0;
            i16 beforeLast = 0;
            i16 beforeWorld = 0;
            i16 negative = -8;
            Video.Init();
            Scene.Column(0, 1, 2, 3, 4);
            Scene.Flags(0, 0, 0, 0, 1);
            Scene.Column(4095, 1, 2, 3, 4);
            Scene.Flags(4095, 0, 0, 0, 1);
            Scene.Map(4096, 0, 4);
            while (true)
            {
                Video.WaitVBlank();
                first = Scene.AabbTiles(0, 24, 8, 8, 1);
                last = Scene.AabbTiles(32760, 24, 8, 8, 1);
                beforeLast = Scene.AabbTiles(32752, 24, 8, 8, 1);
                beforeWorld = Scene.AabbTiles(negative, 24, 8, 8, 1);
            }
            """);

        Assert.Equal(new[] { 1, 1, 0, 0 }, Words(machine, 4));
    }

    // A Tiled scene wider than 4096 8x8 tiles (2100 cells of 16x16 = 4200 tiles) compiles and answers Camera.AabbTiles
    // inside the scene and clipped left of column 0.
    [Fact]
    public void A_camera_box_over_a_4200_tile_wide_scene_queries_its_columns()
    {
        var directory = CollectiblePrograms.Worlds(
            "collectibles",
            16,
            2100,
            2,
            ("wide.tmj", Enumerable.Range(0, 2100 * 2).Select(cell => cell / 2100 == 1 ? 2 : 1).ToArray(),
                [new { id = 1, properties = new[] { new { name = "retrosharpCollision", type = "string", value = "Solid" } } }]));
        var machine = RunSource(
            """
            i16 hit0 = 0;
            i16 missLeft = 0;
            i16 overlapLeft = 0;
            i16 sx0 = 0;
            i16 sxNeg = -8;
            i16 sxOverlap = -4;
            Video.Init();
            Scene.Load("wide.tmj");
            while (true)
            {
                Video.WaitVBlank();
                hit0 = Camera.AabbTiles(sx0, 16, 8, 8, CollisionFlag.Solid);
                missLeft = Camera.AabbTiles(sxNeg, 16, 8, 8, CollisionFlag.Solid);
                overlapLeft = Camera.AabbTiles(sxOverlap, 16, 8, 8, CollisionFlag.Solid);
            }
            """,
            directory: directory);

        Assert.Equal(new[] { 1, 0, 1 }, Words(machine, 3));
    }

    private static MasterSystemTestMachine RunSource(string body, int frames = Frames, string prelude = "", string? directory = null)
    {
        var indented = string.Join("\n", body.Split('\n').Select(line => "    " + line));
        var rom = MasterSystemRomCompiler.CompileSource(
            $"import RetroSharp.Portable2D;\n{prelude}\nvoid Main()\n{{\n{indented}\n}}\n",
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var machine = new MasterSystemTestMachine(rom);
        machine.RunFrames(frames);
        Assert.Equal(0, machine.ResetCount);
        return machine;
    }

    private static int[] Words(MasterSystemTestMachine machine, int count) =>
        Enumerable.Range(0, count)
            .Select(index => (int)(short)(machine.Peek((ushort)(Layout.UserLocals.Start + (index * 2)))
                | (machine.Peek((ushort)(Layout.UserLocals.Start + (index * 2) + 1)) << 8)))
            .ToArray();

    private static string WorldDeclarations() =>
        string.Join("\n", FlagColumns.Select((flags, column) => $"Scene.Column({column}, 1, 2, 3, 4);\nScene.Flags({column}, {string.Join(", ", flags)});"))
        + $"\nScene.Map({FlagColumns.Length}, 0, 4);";

    private static byte[] Compile(string source) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
