namespace RetroSharp.Cli.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// CLI warning formatting for animated tiles that upload slower than their frames last (ADR 0017 D2), and
/// confirmation that the frozen Game Boy benchmark games build through the CLI without that warning.
/// </summary>
public sealed class TileAnimationWarningCliTests
{
    private const string Load = "Scene.Load(\"animated.tmj\")";
    private const string Declaration = $"SceneAsset Stage1 = {Load};";
    private const string Activate = "Scene.BeginActivate(Stage1);\n    while (!Scene.AdvanceActivation()) { }";
    private const string Helper = $$"""
        void LoadScene()
        {
            {{Load}};
        }
        """;

    [Theory]
    [InlineData("gb", Declaration, "", "3:1", "Stage1")]
    [InlineData("gb", Declaration, Activate, "3:1", "Stage1")]
    [InlineData("sms", Declaration, "", "3:1", "Stage1")]
    [InlineData("sms", Declaration, Activate, "3:1", "Stage1")]
    [InlineData("gb", "", Load + ";", "8:5", Load)]
    [InlineData("gb", Helper, "LoadScene();", "5:5", Load)]
    [InlineData("sms", Helper, "LoadScene();", "5:5", "Scene.Load")]
    [InlineData("gg", Helper, "LoadScene();", "5:5", "Scene.Load")]
    [InlineData("md", Helper, "LoadScene();", "5:5", Load)]
    public void The_warning_points_to_the_scene_declaration_or_load_statement(
        string target, string declaration, string setup, string location, string name)
    {
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, lastFrameDurationMs: 16, roots: 13);
        var directory = Path.GetDirectoryName(mapPath)!;
        try
        {
            var source = Path.Combine(directory, "main.rcs");
            File.WriteAllText(source, $$"""
                import RetroSharp.Portable2D;

                {{declaration}}

                void Main()
                {
                    Video.Init();
                    {{setup}}
                    while (true) { Video.WaitVBlank(); }
                }
                """);
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exitCode = RetroSharp.Cli.CliRunner.Run(["--target", target, "--out", Path.Combine(directory, "game.rom"), source], stdout, stderr);

            Assert.True(exitCode == 0, stdout.ToString() + stderr);
            var warning = Assert.Single(stderr.ToString().Split('\n'), line => line.Contains(": warning RS", StringComparison.Ordinal));
            Assert.StartsWith($"{source}:{location}: warning RS2004: Target '{target}' uploads the 13 animated tiles of '{name}' at ", warning, StringComparison.Ordinal);
            Assert.Contains("animate fewer or smaller tiles", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Each scene has its own timers and upload lap, even when the total exceeds one scene's limit (#3702).
    [Theory]
    [InlineData(13, 13)]
    [InlineData(20, 19)]
    public void Each_activated_scene_is_warned_of_by_its_own_name_and_animates_up_to_its_own_limit(int firstCount, int secondCount)
    {
        var first = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, lastFrameDurationMs: 16, roots: firstCount);
        var second = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, lastFrameDurationMs: 16, roots: secondCount);
        var directory = Path.GetDirectoryName(first)!;
        var other = Path.GetDirectoryName(second)!;
        try
        {
            File.Copy(Path.Combine(other, "animated.png"), Path.Combine(directory, "second.png"));
            foreach (var extension in new[] { "tmj", "tsj" })
            {
                File.WriteAllText(
                    Path.Combine(directory, $"second.{extension}"),
                    File.ReadAllText(Path.Combine(other, $"animated.{extension}")).Replace("animated.", "second.", StringComparison.Ordinal));
            }

            var source = Path.Combine(directory, "main.rcs");
            File.WriteAllText(
                source,
                "import RetroSharp.Portable2D;\n\nSceneAsset Stage1 = Scene.Load(\"animated.tmj\");\nSceneAsset Stage2 = Scene.Load(\"second.tmj\");\n\nvoid Main()\n{\n    Video.Init();\n"
                + "    Scene.BeginActivate(Stage1);\n    while (!Scene.AdvanceActivation()) { }\n    Scene.BeginActivate(Stage2);\n    while (!Scene.AdvanceActivation()) { }\n"
                + "    while (true) { Video.WaitVBlank(); }\n}\n");
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exitCode = RetroSharp.Cli.CliRunner.Run(["--target", "gb", "--out", Path.Combine(directory, "game.rom"), source], stdout, stderr);

            Assert.True(exitCode == 0, stdout.ToString() + stderr);
            var warnings = stderr.ToString().Split('\n').Where(line => line.Contains(": warning RS", StringComparison.Ordinal)).ToArray();
            Assert.Equal(2, warnings.Length);
            Assert.StartsWith($"{source}:3:1: warning RS2004: Target 'gb' uploads the {firstCount} animated tiles of 'Stage1' at ", warnings[0], StringComparison.Ordinal);
            Assert.StartsWith($"{source}:4:1: warning RS2004: Target 'gb' uploads the {secondCount} animated tiles of 'Stage2' at ", warnings[1], StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            Directory.Delete(other, recursive: true);
        }
    }

    // The CLI builds the frozen benchmark copies without the warning.
    [Theory]
    [InlineData("runner")]
    [InlineData("runner-lift")]
    public void The_benchmark_games_build_without_the_warning(string sample)
    {
        var project = TestRepository.File($"benchmarks/{sample}/{sample}.retrosharp.json");
        var rom = Path.Combine(TestTemp.NewDirectory("benchmark-game").FullName, $"{sample}.gb");
        try
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exitCode = RetroSharp.Cli.CliRunner.Run(["--target", "gb", "--out", rom, project], stdout, stderr);

            Assert.True(exitCode == 0, stdout.ToString() + stderr);
            Assert.DoesNotContain("tiles per frame", stdout.ToString() + stderr, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(rom))
            {
                File.Delete(rom);
            }
        }
    }
}
