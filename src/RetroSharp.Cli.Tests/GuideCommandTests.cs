namespace RetroSharp.Cli.Tests;

using System.Text.RegularExpressions;
using Xunit;

public sealed partial class GuideCommandTests
{
    public static TheoryData<string> TopicNames() => new(GuideCommand.Topics.Select(topic => topic.Name));

    [Theory]
    [MemberData(nameof(TopicNames))]
    public void A_topic_prints_the_headings_of_its_docs_file_and_names_no_file_the_cli_does_not_ship(string name)
    {
        var sourceFile = GuideCommand.Topics.Single(topic => topic.Name == name).SourceFile;
        var source = File.ReadAllText(Path.Combine(TestRepository.Root(), "docs", sourceFile));
        var headings = Headings().Matches(source).Select(match => match.Value).ToArray();
        var references = UnshippedReferences(source);

        var result = Run("guide", name);

        Assert.Equal(0, result.ExitCode);
        Assert.NotEmpty(headings);
        Assert.All(headings, heading => Assert.Contains(heading, result.Output));
        Assert.DoesNotMatch(RelativeLink(), result.Output);
        Assert.DoesNotContain("github.com/SuperJMN", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.True(references.Length == 0, $"{name} names documents or repository paths the CLI does not ship: {string.Join(", ", references)}");
    }

    [Fact]
    public void The_package_readme_the_csproj_packs_has_no_relative_link_and_names_no_file_the_cli_does_not_ship()
    {
        var project = Path.Combine(TestRepository.Root(), "src", "RetroSharp.Cli", "RetroSharp.Cli.csproj");
        var xml = System.Xml.Linq.XDocument.Load(project);
        var readmeName = xml.Descendants("PackageReadmeFile").Single().Value;
        var packed = xml.Descendants("None").Single(item => Path.GetFileName(item.Attribute("Include")!.Value.Replace('\\', '/')) == readmeName);
        var readme = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, packed.Attribute("Include")!.Value.Replace('\\', '/'))));

        Assert.DoesNotMatch(RelativeLink(), readme);
        Assert.DoesNotContain("github.com/SuperJMN", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(UnshippedReferences(readme));
        Assert.Contains("Master System", (string)xml.Descendants("Description").Single());
        Assert.Contains("Game Gear", (string)xml.Descendants("Description").Single());
    }

    private static string[] UnshippedReferences(string source)
    {
        var shippedLink = string.Join('|', GuideCommand.Topics.Select(topic => Regex.Escape(topic.SourceFile)));
        var withoutTopicLinks = Regex.Replace(source, $@"\]\(({shippedLink})(#[^)\s]*)?\)", "](#");
        var withoutUrls = Regex.Replace(withoutTopicLinks, @"https?://[^\s)>]+", "");
        return ReferenceLike().Matches(withoutUrls).Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Value)
            .Distinct().Except(AllowedReferences).Order().ToArray();
    }

    [Fact]
    public void A_link_to_another_topics_source_names_its_guide_command()
    {
        Assert.Contains("`retrosharp guide language`", Run("guide", "start").Output);
    }

    [Fact]
    public void The_sdk_topic_names_the_command_of_each_of_its_topics()
    {
        var output = Run("guide", "sdk").Output;

        Assert.All(GuideCommand.Topics.Where(topic => topic.SourceFile.StartsWith("Portable2D", StringComparison.Ordinal) && topic.Name != "sdk"),
            topic => Assert.Contains($"(`retrosharp guide {topic.Name}`)", output));
    }

    [Fact]
    public void A_link_to_a_section_of_another_topic_names_the_section()
    {
        Assert.Contains("(`retrosharp guide camera`, section \"background color\")", Run("guide", "start").Output);
    }

    [Fact]
    public void Examples_print_the_art_free_samples_with_their_source()
    {
        var output = Run("guide", "examples").Output;

        Assert.NotEmpty(EmbeddedSamples);
        Assert.All(EmbeddedSamples, sample => Assert.Contains($"## {sample.Name}: {sample.File}", output));
        Assert.DoesNotContain("dotnet run", output);
        Assert.DoesNotContain("Sample Layer", output);
        Assert.DoesNotContain(".png", output, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_index_names_every_topic()
    {
        var result = Run("guide");

        Assert.Equal(0, result.ExitCode);
        Assert.All(GuideCommand.Topics, topic => Assert.Contains(topic.Name, result.Output));
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Help_flags_print_the_index(string flag)
    {
        var result = Run("guide", flag);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        Assert.All(GuideCommand.Topics, topic => Assert.Contains(topic.Name, result.Output));
    }

    [Fact]
    public void An_unknown_topic_fails_and_names_the_topics()
    {
        var result = Run("guide", "nothing");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.All(GuideCommand.Topics, topic => Assert.Contains(topic.Name, result.Error));
    }

    [Fact]
    public void Help_ends_with_the_line_for_agents()
    {
        var output = Run("--help").Output;
        var lines = output.TrimEnd().Split('\n');

        Assert.Equal("If you are an AI agent, start with `retrosharp guide`.", lines[^1].Trim());
        Assert.Contains(lines, line => line.StartsWith("retrosharp guide [topic]", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("retrosharp guide debug", StringComparison.Ordinal));
        Assert.Contains("retrodebug --help", output);
        Assert.DoesNotContain("debug install", output);
        Assert.DoesNotContain("deploy", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RETROSHARP_AI", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void A_successful_build_points_to_the_debug_topic_only_when_stderr_is_not_a_terminal(bool terminal, bool expected)
    {
        using var workspace = new TempDirectory();
        var source = Path.Combine(workspace.Path, "game.rcs");
        File.WriteAllText(source, "void Main() { }\n");
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = CliRunner.Run(["--target", "gb", "--out", Path.Combine(workspace.Path, "game.gb"), source], output, error, terminal);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, error.ToString().Contains("retrosharp guide debug", StringComparison.Ordinal));
    }

    [Fact]
    public void The_build_hint_opens_the_written_cartridge_with_its_symbols()
    {
        using var workspace = new TempDirectory();
        var source = Path.Combine(workspace.Path, "test.rcs");
        var rom = Path.Combine(workspace.Path, "custom name.bin");
        var symbols = Path.Combine(workspace.Path, "my game.sym");
        File.WriteAllText(source, "void Main() { }");
        using var error = new StringWriter();

        var exit = CliRunner.Run(["--target", "md", "--out", rom, "--symbols-out", symbols, source],
            TextWriter.Null, error, stderrIsTerminal: false);

        Assert.Equal(0, exit);
        Assert.Contains($"retrodebug open '{rom}' --symbols '{symbols}' --system md", error.ToString());
    }

    [Fact]
    public void Each_cartridge_has_its_own_final_path_and_only_requested_symbols()
    {
        using var workspace = new TempDirectory();
        var project = Path.Combine(workspace.Path, "game.retrosharp.json");
        File.WriteAllText(Path.Combine(workspace.Path, "game.rcs"), "void Main() { }");
        File.WriteAllText(project, """{"targets":["gb","nes"],"sources":["game.rcs"]}""");
        using var error = new StringWriter();

        var exit = CliRunner.Run([project], TextWriter.Null, error, stderrIsTerminal: false);

        Assert.Equal(0, exit);
        var hints = error.ToString().Split(Environment.NewLine).Where(line => line.Contains("retrodebug open")).ToArray();
        Assert.Equal(2, hints.Length);
        Assert.Contains(hints, line => line.Contains(".gb' --system gb"));
        Assert.Contains(hints, line => line.Contains(".nes' --system nes"));
        Assert.All(hints, line => Assert.DoesNotContain("--symbols", line));
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("retrosharp-guide-");
        public string Path => directory.FullName;
        public void Dispose() => directory.Delete(recursive: true);
    }

    // The samples the CLI embeds for the examples topic (GuideCommand.SamplesPrefix), with the file of each.
    private static readonly (string Name, string File)[] EmbeddedSamples = typeof(GuideCommand).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(GuideCommand.SamplesPrefix, StringComparison.Ordinal))
        .Select(name => name[GuideCommand.SamplesPrefix.Length..].Split('/'))
        .Select(parts => (parts[0], parts[1]))
        .ToArray();

    // Files a created project carries and the printed samples.
    private static readonly string[] AllowedReferences =
    [
        "AGENTS.md", "CLAUDE.md", "src/main.rcs", "src/player.rcs", "src/player/Rules.rcs", "src/player/State.rcs",
        .. EmbeddedSamples.Select(sample => "samples/" + sample.Name).Distinct(),
    ];

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = CliRunner.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    [GeneratedRegex(@"^##+ .*$", RegexOptions.Multiline)]
    private static partial Regex Headings();

    // Every relative link target, document name, ADR number and path through a repository top-level directory in a topic's source must be in AllowedReferences.
    [GeneratedRegex(@"\]\((?!#)([^)]+)\)|[\w./-]+\.md\b|(?<![\w.-])(?:[\w.-]+/)*(?:samples|games|benchmarks|docs|sdk|src|tools|validation|templates|tests)(?:/[\w.*-]+)+|ADR[- ]?\d+")]
    private static partial Regex ReferenceLike();

    [GeneratedRegex(@"\]\((?!https?://)")]
    private static partial Regex RelativeLink();
}
