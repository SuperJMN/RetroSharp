namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using Xunit;

public sealed class TemplateCommandsTests
{
    [Theory]
    [InlineData("platformer")]
    [InlineData("basic")]
    [InlineData("minimal")]
    public void Cli_creates_the_official_template_content_with_its_product_sdk_version(string templateName)
    {
        using var workspace = new TemporaryDirectory();
        var destination = Path.Combine(workspace.Path, "ChosenGame");
        if (templateName == "minimal") Directory.CreateDirectory(destination); // an existing empty directory is accepted too
        var original = Path.Combine(TestRepository.Root(), "templates", "RetroSharp.Templates", "content", templateName);
        var result = Run("templates", "create", templateName, "--name", "ChosenGame", "--output", destination);
        Assert.Equal(0, result.ExitCode);

        var expectedFiles = Directory.EnumerateFiles(original, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(original, path))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Contains(".template.config"))
            .Order(StringComparer.Ordinal).ToArray();
        var actualFiles = Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(destination, path))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedFiles, actualFiles);
        Assert.DoesNotContain(Directory.EnumerateDirectories(destination), path => System.IO.Path.GetFileName(path).StartsWith(".retrosharp-template-"));
        foreach (var relative in expectedFiles.Where(path => path != "game.retrosharp.json"))
            Assert.Equal(File.ReadAllBytes(Path.Combine(original, relative)), File.ReadAllBytes(Path.Combine(destination, relative)));

        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(destination, "game.retrosharp.json")));
        Assert.Equal(new[] { "gb", "nes" }, manifest.RootElement.GetProperty("targets").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.Equal(ProductVersion.Current, manifest.RootElement.GetProperty("sdkDependencies").GetProperty("RetroSharp.Portable2D").GetString());
        Assert.Equal("https://api.nuget.org/v3/index.json", manifest.RootElement.GetProperty("packageSources")[0].GetString());
    }

    [Fact]
    public void List_show_version_and_invalid_create_have_clear_results_without_partial_project()
    {
        using var workspace = new TemporaryDirectory();
        Assert.Contains("minimal", Run("templates", "list").Output);
        Assert.Contains("platformer", Run("templates", "list").Output);
        Assert.Contains("RetroSharp.Portable2D " + ProductVersion.Current, Run("templates", "show", "minimal").Output);
        Assert.Contains("RetroSharp.Portable2D " + ProductVersion.Current, Run("templates", "show", "platformer").Output);
        Assert.Equal(ProductVersion.Current, Run("--version").Output.Trim());

        var destination = Path.Combine(workspace.Path, "game");
        var badName = Run("templates", "create", "platformer", "--name", "../bad", "--output", destination);
        Assert.Equal(1, badName.ExitCode);
        Assert.Contains("Project name", badName.Error);
        Assert.False(Directory.Exists(destination));
        var unknown = Run("templates", "create", "not-a-template", "--name", "Game", "--output", destination);
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("Unknown RetroSharp template", unknown.Error);
        Assert.False(Directory.Exists(destination));
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "keep.txt"), "keep");
        var occupied = Run("templates", "create", "platformer", "--name", "Game", "--output", destination);
        Assert.Equal(1, occupied.ExitCode);
        Assert.Contains("is not empty", occupied.Error);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(destination, "keep.txt")));
        Assert.Single(Directory.EnumerateFileSystemEntries(destination));
        var hidden = Path.Combine(workspace.Path, "hidden");
        Directory.CreateDirectory(Path.Combine(hidden, ".git"));
        Assert.Equal(1, Run("templates", "create", "platformer", "--name", "Game", "--output", hidden).ExitCode);
        var file = Path.Combine(workspace.Path, "file");
        File.WriteAllText(file, "x");
        Assert.Contains("is a file", Run("templates", "create", "platformer", "--name", "Game", "--output", file).Error);
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = RetroSharp.Cli.CliRunner.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "retrosharp-template-tests-" + Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
