extern alias targetGameBoy;

namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A ROM table an analyzer names from a resource declaration and its library's machine extension fills from the
/// target's import of that declaration (#4941): the library's generated document reads, through <c>bank_read</c>, the
/// tile numbers the Game Boy's import gave the declared world's animated tiles, which the analyzer cannot know.
/// </summary>
public sealed class GameBoyImportedRomTableTests
{
    private const string Library = "RetroSharp.Test.BankData";

    // The library: bank_read and a point its generated document implements, which the author's program calls.
    private const string LibrarySource = """
        [intrinsic("bank_read")]
        pure extern u8 read_bank(string table, u16 offset);

        [extension] u8 ImportedByte(u8 table, u16 offset) { return 0; }

        u8 ReadImported(u8 table, u16 offset) { return ImportedByte(table, offset); }
        """;

    private static readonly object[] FirstAnimation =
        [new { id = 1, animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 5, duration = 250 } } }];

    private static readonly object[] SecondAnimation =
        [new { id = 2, animation = new[] { new { tileid = 2, duration = 100 }, new { tileid = 6, duration = 100 }, new { tileid = 4, duration = 100 } } }];

    [Fact]
    public void Generated_source_reads_the_tile_numbers_the_import_gave_the_one_declared_world()
    {
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 20, 18, ("one.tmj", Stripes(20, 18, 1, 2, 3, 4), FirstAnimation));
        var plugins = NamingTables(("one_tiles", "One"));
        var expected = TileNumbers(Prepare(Program("SceneAsset One = Scene.Load(\"one.tmj\");", "", 0, 8), directory, plugins).LibraryImage.Map!.Animations);

        var read = Run(Program("SceneAsset One = Scene.Load(\"one.tmj\");", "", 0, expected.Length), directory, plugins, expected.Length);

        Assert.NotEmpty(expected);
        Assert.Equal(expected, read);
    }

    [Fact]
    public void Generated_source_reads_the_tile_numbers_the_import_gave_the_scene_a_statement_loads()
    {
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 20, 18, ("one.tmj", Stripes(20, 18, 1, 2, 3, 4), FirstAnimation));
        var plugins = NamingTables(("one_tiles", "Scene.Load(\"one.tmj\")"));
        var expected = TileNumbers(Prepare(Program("", "Scene.Load(\"one.tmj\");", 0, 8), directory, plugins).LibraryImage.Map!.Animations);

        var read = Run(Program("", "Scene.Load(\"one.tmj\");", 0, expected.Length), directory, plugins, expected.Length);

        Assert.NotEmpty(expected);
        Assert.Equal(expected, read);
    }

    [Fact]
    public void Generated_source_reads_each_activated_scene_s_own_tile_numbers_from_its_own_table()
    {
        var directory = CollectiblePrograms.Worlds(
            "tile-pieces",
            8,
            20,
            18,
            ("one.tmj", Stripes(20, 18, 1, 2, 3, 4), FirstAnimation),
            ("two.tmj", Stripes(20, 18, 3, 5, 6), SecondAnimation));
        var plugins = NamingTables(("one_tiles", "One"), ("two_tiles", "Two"));
        const string declarations = """
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");
            """;
        const string activations = """
            Scene.BeginActivate(One);
            while (!Scene.AdvanceActivation()) { }
            Scene.BeginActivate(Two);
            while (!Scene.AdvanceActivation()) { }
            """;
        var maps = Prepare(Program(declarations, activations, 0, 8), directory, plugins).LibraryImage.Scenes!.Maps;
        var first = TileNumbers(maps.Single(map => map.Name == "One").Animations);
        var second = TileNumbers(maps.Single(map => map.Name == "Two").Animations);

        var readFirst = Run(Program(declarations, activations, 0, first.Length), directory, plugins, first.Length);
        var readSecond = Run(Program(declarations, activations, 1, second.Length), directory, plugins, second.Length);

        Assert.Equal(first, readFirst);
        Assert.Equal(second, readSecond);
        Assert.NotEqual(first, second);
    }

    // A plugin of the library whose analyzer names each table from the world of its declaration, and adds the document
    // that reads table i for ImportedByte(i, offset).
    private static SdkPluginRegistry NamingTables(params (string Table, string World)[] tables) =>
        BankReadTests.PluginWith(
            analysis =>
            {
                foreach (var (table, world) in tables)
                {
                    analysis.DeclareImportedRomTable(table, analysis.View.Declarations.Single(symbol => symbol is { Kind: SdkPluginSymbolKind.Global } && symbol.Name == world));
                }

                analysis.AddSource("read", $$"""
                    u8 ImportedByte(u8 table, u16 offset)
                    {
                        {{string.Concat(tables.Select((table, index) => $"if (table == {index}) {{ return read_bank(\"{table.Table}\", offset); }}\n"))}}
                        return 0;
                    }
                    """);
            },
            LibrarySource);

    // A program that shows its worlds, then stores `count` bytes of table `table` in read0, read1 and so on.
    private static string Program(string declarations, string activations, int table, int count) =>
        $$"""
            import RetroSharp.Portable2D;
            import {{Library}};

            {{declarations}}

            void Main()
            {
                u8 done = 0;
                Video.Init();
                {{activations}}
                {{string.Concat(Enumerable.Range(0, count).Select(index => $"u8 read{index} = ReadImported({table}, {index});\n"))}}
                done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;

    private static byte[] Run(string source, string directory, SdkPluginRegistry plugins, int count)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import, Library],
            sdkPluginRegistry: plugins,
            machineExtensions: [new TileNumberWriter()]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(variables["done"], 1);
        return [.. Enumerable.Range(0, count).Select(index => cpu.Wram(variables[$"read{index}"]))];
    }

    private static targetGameBoy::RetroSharp.GameBoy.GameBoyVideoProgram Prepare(string source, string directory, SdkPluginRegistry plugins) =>
        ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import, Library],
            sdkPluginRegistry: plugins,
            machineExtensions: [new TileNumberWriter()]);

    // Each animation's stable tiles, then each frame's source tiles, as the import numbered them.
    private static byte[] TileNumbers(IReadOnlyList<GameBoyTileAnimation> animations) =>
        [.. animations.SelectMany(definition => definition.StableTileIds.Concat(definition.Frames.SelectMany(frame => frame.SourceTileIds)))];

    private static int[] Stripes(int width, int height, params int[] tiles) =>
        [.. Enumerable.Range(0, width * height).Select(cell => tiles[(cell % width + cell / width) % tiles.Length])];

    // The library's Game Boy extension: it writes each of its tables from the import of the table's declaration.
    private sealed class TileNumberWriter : GameBoyMachineExtension
    {
        public override string Id => Library;

        public override void FillImportedRomTables(GameBoyImportedRomTables tables)
        {
            foreach (var table in tables.Tables)
            {
                var animations = tables.AnimationTilesOf(table.Resource)
                    ?? throw new InvalidOperationException($"The Game Boy imported no animated tiles for '{table.ResourceName}'.");
                tables.Fill(table, [.. animations.SelectMany(animation => animation.StableTileIds.Concat(animation.FrameSourceTileIds.SelectMany(frame => frame)))]);
            }
        }
    }
}
