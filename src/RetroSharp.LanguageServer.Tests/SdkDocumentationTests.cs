using Xunit;

namespace RetroSharp.LanguageServer.Tests;

/// <summary>
/// Hover and completion show the comments above a declaration, so every declaration the SDK sources offer a game carries
/// one: a library without them leaves an editor listing names with nothing to say what they do.
/// </summary>
public sealed class SdkDocumentationTests
{
    [Fact]
    public void Every_declaration_of_the_sdk_sources_has_documentation()
    {
        var sdk = Path.Combine(TestRepository.Root(), "sdk");
        var sources = Directory.GetFiles(sdk, "*.rcs", SearchOption.AllDirectories)
            .Where(path => path.Split(Path.DirectorySeparatorChar).Contains("src"))
            .Order(StringComparer.Ordinal)
            .ToArray();

        var undocumented = sources
            .Select(path => SourceDocument.Parse(path, File.ReadAllText(path)))
            .SelectMany(document => document.Declarations)
            .Where(declaration => !declaration.IsLocal && declaration.Documentation is null)
            .Select(declaration => $"{Path.GetRelativePath(sdk, declaration.Path)}:{declaration.NameRange.Start.Line + 1} " +
                $"{(declaration.Container is null ? "" : declaration.Container + ".")}{declaration.Name}");

        Assert.NotEmpty(sources);
        Assert.Empty(undocumented);
    }
}
