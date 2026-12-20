namespace RetroSharp.Architecture.Tests;

public sealed class Portable2DAnalysisArchitectureTests
{
    private const string Traversal = "src/RetroSharp.Sdk.Portable2D/Portable2DAnalysis.Traversal.cs";

    // The operation streams and the frame budgets once walked the program separately, each with its own reading of
    // the SDK 2D calls, so an operation added to one could be missing from the other. Each spelling below selects
    // an SDK 2D call by what it is; it must appear once, in the traversal both of them run.
    [Theory]
    [InlineData("TargetIntrinsicOperation.WaitVBlank")]
    [InlineData("CameraOperationOf(resolved")]
    [InlineData("IsPluginSpriteDrawDescriptor(resolved.Descriptor)")]
    public void Sdk2d_calls_are_classified_once_in_the_shared_traversal(string selector)
    {
        var root = TestRepository.Root();
        var occurrences = ArchitecturePhysicalAssertions.Portable2DAnalysisFiles()
            .SelectMany(file => File.ReadLines(Path.Combine(root, file))
                .Select((line, index) => (file, line, index))
                .Where(entry => entry.line.Contains(selector, StringComparison.Ordinal)))
            .Select(entry => $"{entry.file}:{entry.index + 1}")
            .ToArray();

        var occurrence = Assert.Single(occurrences);
        Assert.StartsWith(Traversal + ":", occurrence, StringComparison.Ordinal);
    }
}
