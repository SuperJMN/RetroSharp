namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;

internal readonly record struct PhysicalFileContract(
    string RelativePath,
    string Invariant,
    IReadOnlyCollection<Type> DeclaredOwners);

internal static class ArchitecturePhysicalAssertions
{
    public static void AssertModuleOwnership(
        string nonOwnerRelativePath,
        params PhysicalFileContract[] contracts)
    {
        var root = TestRepository.Root();
        var nonOwnerSource = RequiredSource(root, nonOwnerRelativePath, "ROM builder non-owner module");
        Assert.All(contracts, contract =>
        {
            Assert.False(string.IsNullOrWhiteSpace(contract.Invariant));
            Assert.NotEmpty(contract.DeclaredOwners);
            var ownerSource = RequiredSource(root, contract.RelativePath, contract.Invariant);
            Assert.All(contract.DeclaredOwners, owner =>
                AssertTypeDeclarationOwnership(owner, ownerSource, nonOwnerSource));
        });
    }

    public static void AssertTypeDeclarationOwnership(
        Type owner,
        string ownerSource,
        string nonOwnerSource)
    {
        var declaration = DeclarationPattern(owner);
        Assert.Matches(declaration, ownerSource);
        Assert.DoesNotMatch(declaration, nonOwnerSource);
    }

    // Every file of the partial Portable2DAnalysis, relative to the repository root, so a check over the
    // collector keeps covering the code wherever it is split. It requires the entry points, the traversal that reads
    // every SDK 2D call and the operation table, so a check over it never passes on a list that misses them.
    public static IReadOnlyList<string> Portable2DAnalysisFiles()
    {
        const string directory = "src/RetroSharp.Sdk.Portable2D";
        var root = TestRepository.Root();
        var files = Directory.EnumerateFiles(Path.Combine(root, directory), "Portable2DAnalysis*.cs")
            .Select(file => $"{directory}/{Path.GetFileName(file)}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Contains($"{directory}/Portable2DAnalysis.cs", files);
        Assert.Contains($"{directory}/Portable2DAnalysis.Traversal.cs", files);
        Assert.Contains($"{directory}/Portable2DAnalysis.PluginOperations.cs", files);
        return files;
    }

    // The source of every Portable2DAnalysis file, one after another.
    public static string Portable2DAnalysisSource() =>
        string.Concat(Portable2DAnalysisFiles().Select(file => File.ReadAllText(Path.Combine(TestRepository.Root(), file))));

    private static string RequiredSource(string root, string relativePath, string invariant)
    {
        var path = Path.Combine(root, relativePath);
        Assert.True(File.Exists(path), $"Physical architecture contract failed for '{relativePath}': {invariant}");
        return File.ReadAllText(path);
    }

    private static Regex DeclarationPattern(Type owner) => new(
        $@"\b(?:class|record(?:\s+class|\s+struct)?|struct|interface|enum)\s+{Regex.Escape(owner.Name)}\b",
        RegexOptions.CultureInvariant);
}
