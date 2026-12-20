namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// The SDK products a build composes from the packages a restore left, local overrides and the command line: products
/// that disagree are an error of the composition, placed on the program, which names them and says what to select.
/// </summary>
public sealed class SdkPackageCompositionTests : IDisposable
{
    private static readonly RestoredSourceLibraries NothingRestored = new([], [], []);
    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-composition-tests-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string ProjectPath => Path.Combine(directory, "game.retrosharp.json");

    [Fact]
    public void A_plugin_path_that_does_not_exist_is_reported()
    {
        var missing = Path.Combine(directory, "missing.dll");

        Rejects(DiagnosticCodes.SdkFileNotFound, $"SDK plugin path '{missing}' does not exist.", NothingRestored, [], [missing]);
    }

    [Fact]
    public void A_plugin_path_that_is_a_directory_is_reported()
    {
        Rejects(DiagnosticCodes.SdkFileNotFound, $"SDK plugin path '{directory}' is a directory; expected a managed assembly file.", NothingRestored, [], [directory]);
    }

    [Fact]
    public void A_plugin_without_package_metadata_is_reported()
    {
        var bare = Path.Combine(directory, "bare.dll");
        File.WriteAllBytes(bare, []);

        Rejects(DiagnosticCodes.SdkFileNotFound, $"SDK plugin path '{bare}' requires retrosharp-package.json metadata.", NothingRestored, [], [bare]);
    }

    [Fact]
    public void A_local_source_without_its_plugin_cannot_replace_a_restored_sdk()
    {
        var restored = Product("restored", "1.0.0", "Acme.P");
        var local = Product("local", "1.0.0", "Acme.P");

        Rejects(DiagnosticCodes.SdkCompositionConflict, $"SDK 'Acme.P 1.0.0' from '{restored.Package}' has a partial local override.",
            Restored(restored), [local.Library], []);
    }

    [Fact]
    public void A_local_plugin_of_another_version_cannot_replace_a_restored_sdk()
    {
        var restored = Product("restored", "1.0.0", "Acme.P");
        var local = Product("local", "2.0.0", "Acme.P");

        Rejects(DiagnosticCodes.SdkCompositionConflict, $"SDK 'Acme.P' local plugin '{local.Assembly}' has version '2.0.0', but restored source",
            Restored(restored), [local.Library], [local.Assembly]);
    }

    [Fact]
    public void A_local_source_and_plugin_of_different_packages_cannot_replace_a_restored_sdk()
    {
        var restored = Product("restored", "1.0.0", "Acme.P");
        var source = Product("source", "1.0.0", "Acme.P");
        var plugin = Product("plugin", "1.0.0", "Acme.P");

        Rejects(DiagnosticCodes.SdkCompositionConflict,
            $"belong to different package manifests '{source.Package}' and '{plugin.Package}'",
            Restored(restored), [source.Library], [plugin.Assembly]);
    }

    [Fact]
    public void One_import_from_two_libraries_names_both()
    {
        var first = Product("first", "1.0.0", "Acme.P");
        var second = Product("second", "1.0.0", "Acme.P");

        Rejects(DiagnosticCodes.SdkCompositionConflict, $"Library import 'Acme.P' is supplied by both '{first.Library}' and '{second.Library}'.",
            NothingRestored, [first.Library, second.Library], []);
    }

    [Fact]
    public void A_local_portable2d_source_without_its_plugin_is_a_partial_override_of_the_bundle()
    {
        var local = Product("local", "1.0.0", "RetroSharp.Portable2D");

        Rejects(DiagnosticCodes.SdkCompositionConflict, "Bundled SDK 'RetroSharp.Portable2D' has a partial local override.",
            NothingRestored, [local.Library], []);
    }

    private void Rejects(string code, string message, RestoredSourceLibraries restored, string[] libraries, string[] plugins)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkPackageComposition.Compose(ProjectPath, restored, libraries, plugins, noDefaultLibraries: false));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal((code, true), (diagnostic.Code, diagnostic.Location.IsProgram));
        Assert.Contains(message, diagnostic.Message, StringComparison.Ordinal);
    }

    private static RestoredSourceLibraries Restored((string Package, string Library, string Assembly) product) =>
        new([product.Library], ["Acme.P"], [new RestoredSdkPackage("Acme.P", "1.0.0", product.Package, product.Library, "Acme.P", Activated: true)]);

    /// <summary>An SDK product in its packed layout: its metadata, its library of the import given and its plugin assembly.</summary>
    private (string Package, string Library, string Assembly) Product(string name, string version, string import)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, name)).FullName;
        var package = Path.Combine(root, "retrosharp-package.json");
        File.WriteAllText(package, $$"""
            { "schemaVersion": 1, "packageId": "{{import}}", "version": "{{version}}", "kind": "sdk-plugin",
              "libraryManifest": "retrosharp/retrosharp-library.json",
              "plugin": { "assembly": "plugin/net10.0/p.dll", "requiredContractVersion": "1.0.0", "requiredCompilerAbi": "abi",
                          "targetFramework": "net10.0", "entryPoint": "Entry", "dependencies": [] } }
            """);
        var library = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "retrosharp")).FullName, "retrosharp-library.json");
        File.WriteAllText(library, $$"""{ "import": "{{import}}", "sources": ["src/a.rcs"] }""");
        var assembly = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "plugin", "net10.0")).FullName, "p.dll");
        File.WriteAllBytes(assembly, []);
        return (package, library, assembly);
    }
}
