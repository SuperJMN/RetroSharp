namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// How an SDK plugin package's <c>retrosharp-package.json</c> is read: an error of its author's is placed at the value
/// that causes it, and says what to repair.
/// </summary>
public sealed class SdkPluginPackageTests : IDisposable
{
    private const string Valid = """
        { "schemaVersion": 1, "packageId": "Acme.P", "version": "1.0.0", "kind": "sdk-plugin",
          "libraryManifest": "retrosharp/retrosharp-library.json",
          "plugin": { "assembly": "plugin/p.dll", "requiredContractVersion": "1.0.0", "requiredCompilerAbi": "abi",
                      "targetFramework": "net10.0", "entryPoint": "Entry", "dependencies": [] } }
        """;

    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-package-tests-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string ManifestPath => Path.Combine(directory, "retrosharp-package.json");

    [Theory]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 0, \"SchemaVersion\": 1", "0", "Required schemaVersion is 1")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2", "2", "Required schemaVersion is 1")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": \"1\"", "\"1\"", "Required 'schemaVersion' must be an integer.")]
    [InlineData("\"kind\": \"sdk-plugin\"", "\"kind\": \"source-library\"", "\"source-library\"", "Required kind is 'sdk-plugin'")]
    [InlineData("\"kind\": \"sdk-plugin\"", "\"kind\": \"sdk-plugin\", \"kind\": \"sdk-plugin\"", "\"sdk-plugin\"", "Duplicate metadata property 'kind'.")]
    [InlineData("\"packageId\": \"Acme.P\"", "\"packageId\": \" \"", "\" \"", "Required 'packageId' must be a non-empty string.")]
    [InlineData("\"version\": \"1.0.0\"", "\"version\": \"one\"", "\"one\"", "must be a semantic version")]
    [InlineData("\"retrosharp/retrosharp-library.json\"", "\"../lib.json\"", "\"../lib.json\"", "Payload path '../lib.json' must be a package-relative path without traversal.")]
    [InlineData("\"plugin/p.dll\"", "\"/p.dll\"", "\"/p.dll\"", "must be a package-relative path without traversal")]
    [InlineData("\"plugin/p.dll\"", "\"plugin\\\\p.dll\"", "\"plugin\\\\p.dll\"", "must be a package-relative path without traversal")]
    [InlineData("\"plugin/p.dll\"", "\"c:p.dll\"", "\"c:p.dll\"", "must be a package-relative path without traversal")]
    [InlineData("\"plugin/p.dll\"", "\"plugin/./p.dll\"", "\"plugin/./p.dll\"", "must be a package-relative path without traversal")]
    [InlineData("\"plugin/p.dll\"", "\"plugin//p.dll\"", "\"plugin//p.dll\"", "must be a package-relative path without traversal")]
    [InlineData("\"entryPoint\": \"Entry\"", "\"entryPoint\": \"\"", "\"\"", "Required 'plugin.entryPoint' must be a non-empty string.")]
    [InlineData("\"targetFramework\": \"net10.0\"", "\"targetFramework\": \"net10.0\", \"minimumCompilerVersion\": 5", "5", "Required 'plugin.minimumCompilerVersion' must be a non-empty string.")]
    [InlineData(", \"dependencies\": []", "", "{", "Required 'plugin.dependencies' is missing.")]
    [InlineData("\"dependencies\": []", "\"dependencies\": \"p.dll\"", "\"p.dll\"", "Required plugin.dependencies is an array")]
    [InlineData("\"dependencies\": []", "\"dependencies\": [\"plugin/d.dll\", 7]", "7", "Each plugin.dependencies entry must be a package-relative DLL path.")]
    [InlineData("\"dependencies\": []", "\"dependencies\": [\"plugin/d\\u0000.dll\"]", "\"plugin/d\\u0000.dll\"", "A payload path holds a NUL character")]
    [InlineData("\"dependencies\": []", "\"dependencies\": [\"plugin/d.dll\", \"plugin/d.dll\"]", "\"plugin/d.dll\"", "must list each private DLL exactly once")]
    [InlineData("\"dependencies\": []", "\"dependencies\": [\"plugin/p.dll\"]", "\"plugin/p.dll\"", "exclude the entry assembly")]
    [InlineData("\"dependencies\": []", "\"dependencies\": [{ \"a\": 1 }, { \"a\": 2, \"a\": 3 }]", "3", "Duplicate metadata property 'a'.")]
    public void An_error_of_the_metadata_is_placed_at_the_value_that_causes_it(string old, string replacement, string located, string message)
    {
        File.WriteAllText(ManifestPath, Valid.Replace(old, replacement, StringComparison.Ordinal));

        var error = DiagnosticAssert.ThrowsAt(() => SdkPluginPackage.Read(ManifestPath), DiagnosticCodes.SdkPackageMetadataInvalid, located);

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_names_the_metadata_and_the_host_contract_and_says_how_to_repair_it()
    {
        File.WriteAllText(ManifestPath, Valid.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2", StringComparison.Ordinal));

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkPluginPackage.Read(ManifestPath));

        Assert.Equal(
            $"SDK plugin package metadata '{ManifestPath}' is invalid or unavailable: Required schemaVersion is 1; the declared format is unsupported. " +
            $"Host contract is '{SdkPluginPackage.HostContractVersion}'. Repair the schemaVersion 1 manifest and select or rebuild a compatible package.",
            error.Message);
    }

    [Fact]
    public void An_assembly_other_than_the_one_requested_is_placed_at_the_declared_assembly()
    {
        File.WriteAllText(ManifestPath, Valid);

        var error = DiagnosticAssert.ThrowsAt(() => SdkPluginPackage.Read(ManifestPath, Path.Combine(directory, "plugin", "other.dll")),
            DiagnosticCodes.SdkPackageMetadataInvalid, "\"plugin/p.dll\"");

        Assert.Contains("differs from requested", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_payload_through_a_symbolic_link_is_placed_at_its_path()
    {
        File.WriteAllText(ManifestPath, Valid);
        Directory.CreateSymbolicLink(Path.Combine(directory, "plugin"), Directory.CreateDirectory(Path.Combine(directory, "outside")).FullName);

        var error = DiagnosticAssert.ThrowsAt(() => SdkPluginPackage.Read(ManifestPath), DiagnosticCodes.SdkPackageMetadataInvalid, "\"plugin/p.dll\"");

        Assert.Contains("uses a symbolic link outside the declared package closure", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Metadata_that_is_not_json_is_an_error_of_the_file()
    {
        File.WriteAllText(ManifestPath, "{ \"schemaVersion\": ");

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkPluginPackage.Read(ManifestPath));

        Assert.Equal((DiagnosticCodes.SdkPackageMetadataInvalid, ManifestPath), (error.Diagnostics[0].Code, error.Diagnostics[0].Location.Document!.Path));
    }

    // A file that cannot be read is an error of the whole file: missing, or unreadable, such as a directory standing there.
    [Fact]
    public void Metadata_that_cannot_be_read_is_an_error_of_the_whole_file()
    {
        Directory.CreateDirectory(ManifestPath);

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkPluginPackage.Read(ManifestPath));

        Assert.Equal((DiagnosticCodes.SdkPackageMetadataInvalid, ManifestPath, true),
            (error.Diagnostics[0].Code, error.Diagnostics[0].Location.Document!.Path, error.Diagnostics[0].Location.IsWholeFile));
    }
}
