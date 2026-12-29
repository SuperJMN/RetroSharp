namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using Xunit;

/// <summary>
/// The SDK products a build composes from the packages a restore left, local overrides and the command line: products
/// that disagree name both origins and point at the conflicting product.
/// </summary>
public sealed class SdkPackageCompositionTests : IDisposable
{
    private static readonly RestoredSourceLibraries NothingRestored = new([], []);
    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-composition-tests-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void A_plugin_path_that_does_not_exist_is_reported()
    {
        var missing = Path.Combine(directory, "missing.dll");

        RejectsFile($"SDK plugin path '{missing}' does not exist.", missing);
    }

    [Fact]
    public void A_plugin_path_that_is_a_directory_is_reported()
    {
        RejectsFile($"SDK plugin path '{directory}' is a directory; expected a managed assembly file.", directory);
    }

    [Fact]
    public void A_plugin_without_package_metadata_is_reported()
    {
        var bare = Path.Combine(directory, "bare.dll");
        File.WriteAllBytes(bare, []);

        RejectsFile($"SDK plugin path '{bare}' requires declarative metadata.", bare);
    }

    [Fact]
    public void A_local_source_without_its_plugin_cannot_replace_a_restored_sdk()
    {
        var restored = Product("restored", "1.0.0", "Acme.P");
        var local = Product("local", "1.0.0", "Acme.P");

        Rejects($"SDK 'Acme.P 1.0.0' from '{restored.Package}' has a partial local override.",
            Restored(restored), [local.Library], [], local.Library, "\"Acme.P\"");
    }

    [Fact]
    public void A_local_plugin_of_another_version_cannot_replace_a_restored_sdk()
    {
        var restored = Product("restored", "1.0.0", "Acme.P");
        var local = Product("local", "2.0.0", "Acme.P");

        Rejects($"SDK 'Acme.P' local plugin '{local.Assembly}' has version '2.0.0', but restored source",
            Restored(restored), [local.Library], [local.Assembly], local.Package, "\"2.0.0\"");
    }

    [Fact]
    public void A_local_source_and_plugin_of_different_packages_cannot_replace_a_restored_sdk()
    {
        var restored = Product("restored", "1.0.0", "Acme.P");
        var source = Product("source", "1.0.0", "Acme.P");
        var plugin = Product("plugin", "1.0.0", "Acme.P");

        Rejects($"belong to different package manifests '{source.Package}' and '{plugin.Package}'",
            Restored(restored), [source.Library], [plugin.Assembly], plugin.Package, "\"Acme.P\"");
    }

    [Fact]
    public void A_library_path_does_not_auto_import_a_passive_sdk()
    {
        var sdk = Product("passive", "1.0.0", "Acme.P");
        var restored = Restored(sdk, activated: false);

        var composition = SdkPackageComposition.Compose(restored, [sdk.Library], [], noDefaultLibraries: true);

        Assert.Empty(composition.Imports);
        Assert.Empty(composition.PluginManifestPaths);
    }

    [Fact]
    public void One_import_from_two_libraries_names_both()
    {
        var first = Product("first", "1.0.0", "Acme.P");
        var second = Product("second", "1.0.0", "Acme.P");

        Rejects($"Library import 'Acme.P' is supplied by both '{first.Library}' and '{second.Library}'.",
            NothingRestored, [first.Library, first.Library, second.Library], [], second.Library, "\"Acme.P\"");
    }

    [Fact]
    public void A_local_portable2d_source_without_its_plugin_is_a_partial_override_of_the_bundle()
    {
        var local = Product("local", "1.0.0", "RetroSharp.Portable2D");

        Rejects("Bundled SDK 'RetroSharp.Portable2D' has a partial local override.",
            NothingRestored, [local.Library], [], local.Library, "\"RetroSharp.Portable2D\"");
    }

    private void RejectsFile(string message, string path)
    {
        var error = DiagnosticAssert.ThrowsInFile(() =>
            SdkPackageComposition.Compose(NothingRestored, [], [path], noDefaultLibraries: false),
            DiagnosticCodes.SdkFileNotFound, path);
        Assert.Contains(message, error.Message);
    }

    private void Rejects(string message, RestoredSourceLibraries restored, string[] libraries, string[] plugins, string file, string value)
    {
        var error = DiagnosticAssert.ThrowsAt(() =>
            SdkPackageComposition.Compose(restored, libraries, plugins, noDefaultLibraries: false),
            DiagnosticCodes.SdkCompositionConflict, value);

        Assert.Equal(file, error.Diagnostics[0].Location.Document!.Path);
        Assert.Contains(message, error.Message);
    }

    private static RestoredSourceLibraries Restored((string Package, string Library, string Assembly) product, bool activated = true)
    {
        var import = RetroSharp.Sdk.SdkLibraryRegistry.ReadImport(product.Library);
        return new([import], [new RestoredSdkPackage("Acme.P", "1.0.0", product.Package, import, Activated: activated)]);
    }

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
