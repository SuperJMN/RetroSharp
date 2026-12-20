namespace RetroSharp.Cli.Tests;

using Xunit;

/// <summary>A wrong option ends in one line that says what to write, never in a stack trace.</summary>
public sealed class UnknownOptionTests
{
    [Theory]
    [InlineData("build", "--help")]
    [InlineData("deploy", "--help")]
    [InlineData("--target")]
    [InlineData("x.rcs", "--out", "--help")]
    [InlineData("check", "x.rcs", "--bogus")]
    [InlineData("deps", "add", "--help")]
    [InlineData("deps", "add", "p.json", "id", "1.0.0", "--bogus")]
    [InlineData("lsp", "--help")]
    [InlineData("lsp", "--stdio", "--help")]
    [InlineData("lsp", "--clientProcessId", "--help")]
    [InlineData("lsp", "--clientProcessId")]
    public void An_invalid_command_line_ends_in_one_line_that_names_the_help(params string[] args) =>
        AssertOneLineEndingWith(args, CommandLineParser.HelpPointer);

    [Theory]
    [InlineData("lsp", "--stdio", "--clientProcessId=1", "--bogus")]
    [InlineData("lsp", "--clientProcessId", "1", "--bogus")]
    public void The_lsp_options_editors_add_are_accepted_so_the_error_names_the_word_after_them(params string[] args)
    {
        var stderr = new StringWriter();

        CliRunner.Run(args, new StringWriter(), stderr);

        Assert.StartsWith("Unknown lsp option '--bogus'.", stderr.ToString());
    }

    [Theory]
    [InlineData("deps", "restore", "--offline", "missing.json")]
    public void Dependency_flags_before_the_project_are_not_read_as_the_project(params string[] args)
    {
        var stderr = new StringWriter();

        CliRunner.Run(args, new StringWriter(), stderr);

        Assert.Contains("missing.json' was not found.", stderr.ToString());
    }

    private static void AssertOneLineEndingWith(string[] args, string suffix)
    {
        var stderr = new StringWriter();

        var exitCode = CliRunner.Run(args, new StringWriter(), stderr);

        var line = Assert.Single(stderr.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.NotEqual(0, exitCode);
        Assert.EndsWith(suffix, line);
    }
}
