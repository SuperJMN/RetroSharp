namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <c>--inputs-out</c> records every file a ROM's build read (#4382), as gcc's <c>-MD</c> does: the sources and every
/// asset, wherever they lie, each once, relative to the working directory when they lie under it, so that a tool knows
/// which ROMs a changed file can change. A file the build does not read is not in it.
/// </summary>
public sealed class BuildInputsRecordTests : IDisposable
{
    // Under the working directory, so the record names its files relative to it, as build_all.py's records name the
    // checkout's files relative to the checkout it runs in.
    private readonly DirectoryInfo workspace = Directory.CreateDirectory(
        Path.Combine(Environment.CurrentDirectory, "retrosharp-inputs-" + Guid.NewGuid().ToString("N")));

    // Outside the working directory, so the record names its file by its absolute path.
    private readonly DirectoryInfo elsewhere = Directory.CreateTempSubdirectory("retrosharp-inputs-elsewhere-");

    public void Dispose()
    {
        workspace.Delete(recursive: true);
        elsewhere.Delete(recursive: true);
    }

    // Every target reads through the same InputFiles, which BannedSymbols.InputFiles.txt keeps every reader to, so one
    // target's build shows the record.
    [Fact]
    public void A_build_records_the_files_it_read_in_two_directories_and_none_other()
    {
        var source = WriteGame();
        var far = Path.Combine(elsewhere.FullName, "far.png");
        TestPng.Write(far, 8, 8, (x, _) => x < 4 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));
        File.WriteAllText(source, File.ReadAllText(source)
            .Replace("SfxAsset Coin", $"SpriteAsset Far = Sprite.Asset(\"{far}\", 8, 8);\nSfxAsset Coin", StringComparison.Ordinal)
            .Replace("Sprite.Draw(Hero, 0, 0, 0);", "Sprite.Draw(Hero, 0, 0, 0);\n        Sprite.Draw(Far, 16, 0, 0);", StringComparison.Ordinal));
        var record = Path.Combine(workspace.FullName, "out", "game.gb.inputs.json");

        var (exitCode, stderr) = Run("--target", "gb", "--out", Path.Combine(workspace.FullName, "out", "game.gb"),
            "--inputs-out", record, source);

        Assert.True(exitCode == 0, stderr);
        Assert.Contains($"Wrote build inputs: {record}", stderr, StringComparison.Ordinal);
        var (version, inputs) = Read(record);
        Assert.Equal(1, version);
        Assert.Equal(
            ["game/main.rcs", "shared/coin.vgm", "shared/font.png", "shared/hero.png", "shared/map.tmj", "shared/tiles.png", "shared/tiles.tsj"],
            inputs.Where(path => path.StartsWith(Prefix, StringComparison.Ordinal)).Select(path => path[Prefix.Length..]));
        Assert.DoesNotContain(inputs, path => path.Contains(workspace.Name, StringComparison.Ordinal) && !path.StartsWith(Prefix, StringComparison.Ordinal));
        Assert.Equal([far.Replace(Path.DirectorySeparatorChar, '/')], inputs.Where(path => path.Contains(elsewhere.Name, StringComparison.Ordinal)));
        Assert.Equal(inputs.Order(StringComparer.Ordinal).Distinct(), inputs);
    }

    [Fact]
    public void A_build_that_fails_writes_no_record()
    {
        var source = WriteGame();
        File.AppendAllText(source, "void Broken() { undefined = 1; }\n");
        var record = Path.Combine(workspace.FullName, "game.gb.inputs.json");

        var (exitCode, _) = Run("--target", "gb", "--out", Path.Combine(workspace.FullName, "game.gb"), "--inputs-out", record, source);

        Assert.Equal(1, exitCode);
        Assert.False(File.Exists(record));
    }

    [Fact]
    public void Check_refuses_an_inputs_record_since_it_builds_no_rom()
    {
        var (exitCode, stderr) = Run("check", "--inputs-out", Path.Combine(workspace.FullName, "game.inputs.json"), WriteGame());

        Assert.Equal(1, exitCode);
        Assert.Contains("check writes no outputs or reports; remove the output and report options.", stderr, StringComparison.Ordinal);
    }

    // One record is one ROM's, so a build of several targets refuses it, as a scene inspection that builds no ROM does
    // it and every other output of a ROM's build, before writing anything.
    [Theory]
    [InlineData("--inputs-out")]
    [InlineData("--runtime-abi-out")]
    public void A_build_of_several_targets_or_a_world_budget_report_refuses_an_output_of_one_rom(string option)
    {
        WriteGame();
        var project = Path.Combine(workspace.FullName, "game", "game.retrosharp.json");
        File.WriteAllText(project, """{ "targets": ["gb", "nes"], "sources": ["main.rcs"] }""");
        var output = Path.Combine(workspace.FullName, "game.output.json");

        var several = Run(option, output, project);
        var worldBudget = Run("--target", "gb", "--world-budget-report", option, output, Path.Combine(workspace.FullName, "shared", "map.tmj"));

        Assert.Equal(1, several.ExitCode);
        Assert.Contains($"{option} can only be used with a single target.", several.Stderr, StringComparison.Ordinal);
        Assert.Equal(1, worldBudget.ExitCode);
        Assert.Contains($"--world-budget-report inspects a scene without building and cannot be combined with {option}.", worldBudget.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(output));
        Assert.Empty(Directory.GetFiles(Path.Combine(workspace.FullName, "game"), "*.gb"));
    }

    [Fact]
    public void A_record_that_names_the_rom_fails_before_the_rom_is_written()
    {
        var rom = Path.Combine(workspace.FullName, "game.gb");

        var (exitCode, stderr) = Run("--target", "gb", "--out", rom, "--inputs-out", rom, WriteGame());

        Assert.Equal(1, exitCode);
        Assert.Contains("Multiple outputs resolve to the same path", stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(rom));
    }

    private string Prefix => workspace.Name + "/";

    // A game in game/ whose art, font, map with its tileset, and sound lie in shared/, reached with '../', beside a file
    // of each directory that it does not read.
    private string WriteGame()
    {
        var game = Directory.CreateDirectory(Path.Combine(workspace.FullName, "game")).FullName;
        var shared = Directory.CreateDirectory(Path.Combine(workspace.FullName, "shared")).FullName;
        TestPng.Write(Path.Combine(shared, "hero.png"), 16, 16, (x, y) => (x + y) % 2 == 0 ? ((byte R, byte G, byte B)?)((byte)0, (byte)0, (byte)0) : null);
        TestPng.Write(Path.Combine(shared, "font.png"), 16, 8, (x, y) => (x + y) % 3 == 0 ? ((byte R, byte G, byte B)?)((byte)0, (byte)0, (byte)0) : null);
        TestPng.Write(Path.Combine(shared, "tiles.png"), 16, 8, (x, _) => x < 8 ? ((byte)0, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255));
        TestPng.Write(Path.Combine(game, "unused.png"), 8, 8, (_, _) => ((byte)0, (byte)0, (byte)0));
        File.WriteAllText(Path.Combine(shared, "tiles.tsj"),
            """{ "type": "tileset", "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2, "image": "tiles.png", "imagewidth": 16, "imageheight": 8 }""");
        File.WriteAllText(Path.Combine(shared, "map.tmj"),
            """
            { "type": "map", "orientation": "orthogonal", "infinite": false, "width": 2, "height": 1, "tilewidth": 8, "tileheight": 8,
              "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
              "tilesets": [{ "firstgid": 1, "source": "tiles.tsj" }],
              "layers": [{ "type": "tilelayer", "name": "scene", "width": 2, "height": 1, "data": [1, 2] }] }
            """);
        File.WriteAllText(Path.Combine(shared, "unused.tmj"), "{}");
        File.Copy(TestRepository.File("benchmarks/runner-hud/assets/sfx/coin.vgm"), Path.Combine(shared, "coin.vgm"));

        var source = Path.Combine(game, "main.rcs");
        File.WriteAllText(source, """
            import RetroSharp.Portable2D;

            SceneAsset Stage = Scene.Load("../shared/map.tmj");
            SpriteAsset Hero = Sprite.Asset("../shared/hero.png", 16, 16);
            FontAsset Ui = Font.Asset("../shared/font.png", "AB");
            SfxAsset Coin = Sfx.Asset("../shared/coin.vgm");

            void Main()
            {
                Video.Init();
                Text.Print(Ui, 1, 1, "AB");
                Sfx.Play(Coin);
                while (true)
                {
                    Sprite.Draw(Hero, 0, 0, 0);
                    Video.WaitVBlank();
                }
            }

            """);
        return source;
    }

    private static (int Version, string[] Inputs) Read(string record)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(record));
        return (document.RootElement.GetProperty("version").GetInt32(),
            document.RootElement.GetProperty("inputs").EnumerateArray().Select(input => input.GetString()!).ToArray());
    }

    private static (int ExitCode, string Stderr) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = CliRunner.Run(args, stdout, stderr);
        return (exitCode, stderr.ToString());
    }
}
