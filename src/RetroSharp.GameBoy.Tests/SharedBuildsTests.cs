namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.Z80Family;
using Xunit;
using Compiler = RetroSharp.TestSupport.ExplicitPortable2DTestHost.GameBoy;

/// <summary>
/// The build a test takes from another one of its project (<see cref="SharedBuilds{T}"/>, #457) is the build it would have
/// compiled: any input that differs gives another. A shared build shows by its report, which its callers have in common.
/// </summary>
public sealed class SharedBuildsTests
{
    private const string Source = """
        SpriteAsset Hero = Sprite.Asset("art/hero.png");

        void Main()
        {
            Video.Init();
            while (true) { Video.WaitVBlank(); Sprite.Draw(Hero, 8, 8, 0); }
        }
        """;

    private static readonly string[] Hero = [.. Enumerable.Repeat("33333333", 8)];

    private readonly string directory = Game();

    [Fact]
    public void The_same_inputs_share_a_build_and_each_caller_owns_its_rom()
    {
        var first = Compiler.CompileSourceWithReport(Source, directory);
        var rom = first.Rom.ToArray();
        first.Rom[0x150] ^= 0xFF;

        var second = Compiler.CompileSourceWithReport(Source, directory);

        Assert.Same(first.Report, second.Report);
        Assert.Equal(rom, second.Rom);
    }

    [Fact]
    public void Any_other_input_is_another_build()
    {
        var other = Game();
        var plugins = Portable2DTestLibrary.WithPortable2D(null);
        var table = new ProjectImmutableDataTable("Data", "data.json", [1, 2]);
        var asset = new SdkPluginAssetImportRequest("Resource", "Asset", "a.bin", Path.Combine(directory, "a.bin"), [1, 2]);
        string[] imports = [Portable2DTestLibrary.Import];

        string[] keys =
        [
            Key(Source, directory),
            Key(Source + " ", directory),
            Key(Source, other),
            Key(Source, directory, libraries: Portable2DTestLibrary.Registry),
            Key(Source, directory, libraries: SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D")])),
            Key(Source, directory, imports: imports),
            Key(Source, directory, plugins: plugins),
            Key(Source, directory, plugins: new([Portable2DPlugin.Create() with { }])),
            Key(Source, directory, assets: [asset]),
            Key(Source, directory, assets: [new("Resource", "Asset", "a.bin", asset.ResolvedPath, [1, 3])]),
            Key(Source, directory, tables: [table]),
            Key(Source, directory, tables: [new("Data", "data.json", [1, 3])]),
            Key(Source, directory, options: [new Z80FamilyProgramCapacity { UserLocalsBytes = 64 }]),
            Key(Source, directory, options: [new Z80FamilyProgramCapacity { UserLocalsBytes = 65 }]),
            Key(Source, directory, options: [new byte[] { 1, 2 }]),
            Key(Source, directory, options: [new byte[] { 1, 3 }]),
        ];

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(Key(Source, directory, plugins: plugins, assets: [asset]), Key(Source, directory, plugins: Portable2DTestLibrary.WithPortable2D(null), assets: [asset with { }]));
    }

    [Fact]
    public void A_build_with_another_capacity_payload_or_extension_is_another_build()
    {
        var reports = new[]
        {
            Compiler.CompileSourceWithReport(Source, directory),
            Compiler.CompileSourceWithReport(Source, directory, programCapacity: GameBoyBankCrossing.SmallBanks),
            Compiler.CompileSourceWithReport(Source, directory, generatedRomTablesOverride: new Dictionary<string, CompilerGeneratedRomTable>()),
            Compiler.CompileSourceWithReport(Source, directory, machineExtensions: []),
        };

        Assert.Equal(reports.Length, reports.Select(build => build.Report).Distinct(ReferenceEqualityComparer.Instance).Count());
    }

    /// <summary>
    /// The second capacity's build takes the prepared program of the first, so it read no file itself: a file changed, or a
    /// variant that appears beside it, reaches both.
    /// </summary>
    [Theory]
    [InlineData("hero.png")]
    [InlineData("hero.gb.png")]
    public void A_file_changed_or_added_beside_the_assets_is_another_build(string written)
    {
        byte[][] Roms() =>
        [
            Compiler.CompileSource(Source, directory),
            Compiler.CompileSourceWithReport(Source, directory, programCapacity: GameBoyBankCrossing.SmallBanks).Rom,
        ];
        var before = Roms();

        GameBoyTestSupport.WriteSpriteFile(Path.Combine(directory, "art", written), [.. Hero.Take(7), "11111111"]);
        var after = Roms();

        Assert.NotEqual(before[0], after[0]);
        Assert.NotEqual(before[1], after[1]);
    }

    [Fact]
    public void A_file_that_appears_in_the_directory_of_a_build_that_read_none_builds_again()
    {
        var builds = new SharedBuilds<int>();
        int Build() => builds.Get("listing", directory, () => Directory.GetFiles(directory).Length);
        Assert.Equal(0, Build());

        File.WriteAllText(Path.Combine(directory, "theme.gb.vgm"), "");

        Assert.Equal(1, Build());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_build_over_a_shared_one_builds_again_when_a_file_of_that_one_changes(bool sharedBefore)
    {
        var art = Path.Combine(directory, "art", "hero.png");
        var (programs, roms) = (new SharedBuilds<int>(), new SharedBuilds<int>());
        int Program() => programs.Get("program", directory, () => InputFiles.ReadAllBytes(art).Length);
        var before = sharedBefore ? Program() : new FileInfo(art).Length;
        Assert.Equal(before, roms.Get("rom", directory, Program));

        File.WriteAllBytes(art, [1, 2, 3]);

        Assert.Equal(3, roms.Get("rom", directory, Program));
    }

    [Fact]
    public void A_build_that_fails_is_tried_again_and_the_oldest_beyond_the_capacity_is_dropped()
    {
        var builds = new SharedBuilds<string>(capacity: 1);
        var compiled = 0;
        string Build(string key) => builds.Get(key, directory, () => $"{key}{++compiled}");
        Assert.Throws<InvalidOperationException>(() => builds.Get("a", directory, () => throw new InvalidOperationException()));

        Assert.Equal(["a1", "a1", "b2", "b2", "a3"], new[] { "a", "a", "b", "b", "a" }.Select(Build));
    }

    // A directory of its own with the program's art.
    private static string Game()
    {
        var directory = TestTemp.NewDirectory("shared-builds");
        GameBoyTestSupport.WriteSpriteFile(Path.Combine(directory.CreateSubdirectory("art").FullName, "hero.png"), Hero);
        return directory.FullName;
    }

    private static string Key(
        string source,
        string baseDirectory,
        SdkLibraryRegistry? libraries = null,
        string[]? imports = null,
        SdkPluginRegistry? plugins = null,
        SdkPluginAssetImportRequest[]? assets = null,
        ProjectImmutableDataTable[]? tables = null,
        object?[]? options = null) =>
        SharedFrontend.Key(source, baseDirectory, libraries, imports, plugins, assets, tables, options ?? []);
}
