namespace RetroSharp.Cli.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// CLI warning formatting for animated tiles that upload slower than their frames last (ADR 0017 D2), and
/// confirmation that the frozen Game Boy benchmark games build through the CLI without that warning.
/// </summary>
public sealed class TileAnimationWarningCliTests
{
    // The warning names the world as its author wrote it and lies at its declaration, whether the program activates it or only declares it.
    [Theory]
    [InlineData("gb", false)]
    [InlineData("gb", true)]
    [InlineData("sms", false)]
    [InlineData("sms", true)]
    public void The_warning_names_the_world_as_written_and_lies_at_its_declaration(string target, bool activated)
    {
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, lastFrameDurationMs: 16, roots: 13);
        var directory = Path.GetDirectoryName(mapPath)!;
        try
        {
            var source = Path.Combine(directory, "main.rcs");
            var activation = activated ? "Scene.BeginActivate(Stage1);\n    while (!Scene.AdvanceActivation()) { }\n    " : string.Empty;
            File.WriteAllText(
                source,
                $"import RetroSharp.Portable2D;\n\nSceneAsset Stage1 = Scene.Load(\"animated.tmj\");\n\nvoid Main()\n{{\n    Video.Init();\n    {activation}while (true) {{ Video.WaitVBlank(); }}\n}}\n");
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();

            var exitCode = RetroSharp.Cli.CliRunner.Run(["--target", target, "--out", Path.Combine(directory, "game.rom"), source], stdout, stderr);

            Assert.True(exitCode == 0, stdout.ToString() + stderr);
            var warning = Assert.Single(stderr.ToString().Split('\n'), line => line.Contains(": warning RS", StringComparison.Ordinal));
            Assert.StartsWith($"{source}:3:1: warning {RetroSharp.Core.DiagnosticCodes.TileAnimationTooShort}: Target '{target}' uploads the 13 animated tiles of 'Stage1' at ", warning, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Each scene a program activates has timers of its own (#3702): two scenes of 20 animated tiles each, 40 together,
    // build, and each scene whose frames are too short for a lap of its own uploads is warned of by its name, at its
    // declaration.
    [Fact]
    public void Each_activated_scene_is_warned_of_by_its_own_name_and_animates_up_to_its_own_limit()
    {
        var first = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, lastFrameDurationMs: 16, roots: 20);
        var second = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, lastFrameDurationMs: 16, roots: 20);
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
            Assert.StartsWith($"{source}:3:1: warning {RetroSharp.Core.DiagnosticCodes.TileAnimationTooShort}: Target 'gb' uploads the 20 animated tiles of 'Stage1' at ", warnings[0], StringComparison.Ordinal);
            Assert.StartsWith($"{source}:4:1: warning {RetroSharp.Core.DiagnosticCodes.TileAnimationTooShort}: Target 'gb' uploads the 20 animated tiles of 'Stage2' at ", warnings[1], StringComparison.Ordinal);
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
        var rom = Path.Combine(Path.GetTempPath(), $"retrosharp-{sample}-{Guid.NewGuid():N}.gb");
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
