namespace RetroSharp.Cli.Tests;

using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class FrozenSdkConsumerSnapshotTests
{
    private const string Edit = "// Edited during the run.";

    private static readonly string[] ProductionDirectories =
    [
        "src/RetroSharp.Sdk.Plugins.Portable2D",
        "sdk/RetroSharp.Portable2D",
    ];

    [Fact]
    public void Sources_edited_in_the_checkout_during_the_run_reach_no_fixture_of_the_process()
    {
        var repository = TestRepository.Root(new DirectoryInfo(AppContext.BaseDirectory));
        var checkout = Directory.CreateTempSubdirectory("retrosharp-frozen-checkout-");
        try
        {
            CompilerOnlyBuildFixture.StageCompilerSources(repository, checkout.FullName);
            foreach (var directory in ProductionDirectories)
            {
                CopySources(Path.Combine(repository, directory), Path.Combine(checkout.FullName, directory));
            }

            using var first = FrozenSdkConsumerFixture.CreateFromCheckout(checkout.FullName);
            foreach (var edited in new[]
                     {
                         "src/RetroSharp.Sdk.Plugins.Portable2D/Portable2DPlugin.cs",
                         "sdk/RetroSharp.Portable2D/src/camera.rcs",
                     }.Concat(FrozenSdkConsumerFixture.PluginContractSourcePaths))
            {
                File.AppendAllText(Path.Combine(checkout.FullName, edited), "\n" + Edit + "\n");
            }

            first.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
            using var second = FrozenSdkConsumerFixture.CreateFromCheckout(checkout.FullName);
            second.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);

            Assert.True(File.Exists(first.AuthorPluginPath));
            Assert.True(File.Exists(second.AuthorPluginPath));
            Assert.DoesNotContain(Edit, File.ReadAllText(Path.Combine(second.AuthorSourcePath, "Portable2DPlugin.cs")), StringComparison.Ordinal);
            Assert.DoesNotContain(Edit, File.ReadAllText(Path.Combine(second.ExternalLibraryPath, "RetroSharp.Portable2D", "src", "camera.rcs")), StringComparison.Ordinal);
        }
        finally
        {
            checkout.Delete(recursive: true);
        }
    }

    private static void CopySources(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source).Where(directory => Path.GetFileName(directory) is not ("bin" or "obj")))
        {
            CopySources(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
