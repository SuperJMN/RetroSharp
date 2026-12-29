namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Unit tests for <see cref="ProjectBuildInputResolver"/> in isolation. This resolution logic
/// used to be a set of static local functions nested inside <c>CliRunner.Run</c> and could only
/// be reached by driving the whole CLI end-to-end.
/// </summary>
public sealed class ProjectBuildInputResolverTests
{
    [Fact]
    public void Resolve_throws_when_the_input_path_is_missing()
    {
        var options = new CliOptions(
            InputPath: null,
            OutputPath: null,
            RuntimeAbiOutputPath: null,
            SymbolsOutputPath: null,
            Target: "gb",
            LibraryPaths: [],
            PluginPaths: [],
            WorldBudgetReport: false,
            CapacityReport: false);

        var error = Assert.Throws<ArgumentException>(() => ProjectBuildInputResolver.Resolve(options));

        Assert.Equal("No source file has been specified", error.Message);
    }

    [Fact]
    public void Resolve_of_a_plain_source_file_without_a_target_reports_the_missing_target_message()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        File.WriteAllText(source, "void Main() { }");
        var options = new CliOptions(
            InputPath: source,
            OutputPath: null,
            RuntimeAbiOutputPath: null,
            SymbolsOutputPath: null,
            Target: null,
            LibraryPaths: [],
            PluginPaths: [],
            WorldBudgetReport: false,
            CapacityReport: false);

        var error = Assert.Throws<ArgumentException>(() => ProjectBuildInputResolver.Resolve(options));

        Assert.Equal(ProjectBuildInputResolver.MissingTargetMessage, error.Message);
    }

    [Fact]
    public void Resolve_of_a_plain_source_file_reads_the_file_and_carries_the_options_through()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        File.WriteAllText(source, "void Main() { }");
        var libraryManifest = Path.Combine(workspace.Path, "libs", "retrosharp-library.json");
        Directory.CreateDirectory(Path.GetDirectoryName(libraryManifest)!);
        File.WriteAllText(libraryManifest, "{ \"importPath\": \"Acme.Lib\", \"sources\": [\"lib.rcs\"] }");
        var options = new CliOptions(
            InputPath: source,
            OutputPath: "out.gb",
            RuntimeAbiOutputPath: null,
            SymbolsOutputPath: null,
            Target: "gb",
            LibraryPaths: [Path.Combine(workspace.Path, "libs")],
            PluginPaths: [],
            WorldBudgetReport: false,
            CapacityReport: false,
            NoDefaultLibraries: true);

        var buildInputs = ProjectBuildInputResolver.Resolve(options);

        var buildInput = Assert.Single(buildInputs);
        var file = Assert.Single(buildInput.Sources.Files);
        Assert.Equal((source, "void Main() { }"), (file.Path, file.Source));
        Assert.Equal(workspace.Path, buildInput.BaseDirectory);
        Assert.Equal("gb", buildInput.Target);
        Assert.Equal("out.gb", buildInput.OutputPath);
        // A single source is composed like a project: the library path becomes its manifest.
        Assert.Equal([libraryManifest], buildInput.LibraryPaths);
        Assert.Equal(source, buildInput.PrimaryPath);
    }

    [Fact]
    public void Resolve_of_a_multi_target_project_rejects_out_with_more_than_one_target()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllText(
            project,
            """
            {
              "targets": [ "gb", "nes" ],
              "sources": [ "probe.rcs" ]
            }
            """);
        var options = new CliOptions(
            InputPath: project,
            OutputPath: "probe.gb",
            RuntimeAbiOutputPath: null,
            SymbolsOutputPath: null,
            Target: null,
            LibraryPaths: [],
            PluginPaths: [],
            WorldBudgetReport: false,
            CapacityReport: false);

        var error = Assert.Throws<InvalidOperationException>(() => ProjectBuildInputResolver.Resolve(options));

        Assert.Equal(
            "--out can only be used with a single target. Use project outputs for multi-target builds.",
            error.Message);
    }

    [Fact]
    public void Resolve_of_a_multi_target_project_reads_relative_resources_once_and_shares_the_resolved_requests()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var resourceDirectory = Path.Combine(workspace.Path, "assets");
        var resource = Path.Combine(resourceDirectory, "levels.sok");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        Directory.CreateDirectory(resourceDirectory);
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllBytes(resource, [0x10, 0x20, 0x30]);
        File.WriteAllText(
            project,
            """
            {
              "targets": [ "gb", "nes" ],
              "sources": [ "probe.rcs" ],
              "resources": [
                {
                  "name": "levels",
                  "importer": "RetroSharp.PushBox.Levels",
                  "path": "assets/levels.sok"
                }
              ]
            }
            """);

        var buildInputs = ProjectBuildInputResolver.Resolve(OptionsForProject(project));
        File.WriteAllBytes(resource, [0xFF]);

        Assert.Equal(2, buildInputs.Count);
        Assert.Equal(["gb", "nes"], buildInputs.Select(input => input.Target));
        Assert.Same(buildInputs[0].AssetImports, buildInputs[1].AssetImports);
        var assetImport = Assert.Single(buildInputs[0].AssetImports);
        Assert.Same(assetImport, Assert.Single(buildInputs[1].AssetImports));
        Assert.Equal("RetroSharp.PushBox.Levels", assetImport.ResourceId);
        Assert.Equal("levels", assetImport.AssetId);
        Assert.Equal("assets/levels.sok", assetImport.DeclaredPath);
        Assert.Equal(Path.GetFullPath(resource), assetImport.ResolvedPath);
        Assert.Equal([0x10, 0x20, 0x30], assetImport.Bytes);
    }

    [Theory]
    [InlineData("name", "Resource declares an empty name.")]
    [InlineData("importer", "Resource 'levels' declares an empty importer.")]
    [InlineData("path", "Resource 'levels' declares an empty path.")]
    public void Resolve_rejects_empty_project_resource_fields(string field, string expectedMessage)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(source, "void Main() { }");
        var name = field == "name" ? " " : "levels";
        var importer = field == "importer" ? " " : "RetroSharp.PushBox.Levels";
        var path = field == "path" ? " " : "assets/levels.sok";
        File.WriteAllText(
            project,
            $$"""
            {
              "target": "gb",
              "sources": [ "probe.rcs" ],
              "resources": [
                {
                  "name": "{{name}}",
                  "importer": "{{importer}}",
                  "path": "{{path}}"
                }
              ]
            }
            """);

        var error = DiagnosticAssert.Throws(
            () => ProjectBuildInputResolver.Resolve(OptionsForProject(project)), "RS3001", File.ReadAllText(project), "\" \"");

        Assert.Equal(expectedMessage, error.Message);
    }

    [Fact]
    public void Resolve_rejects_duplicate_project_resource_identity_before_reading_files()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllText(
            project,
            """
            {
              "target": "gb",
              "sources": [ "probe.rcs" ],
              "resources": [
                { "name": "levels", "importer": "RetroSharp.PushBox.Levels", "path": "missing-a.sok" },
                { "name": "levels", "importer": "RetroSharp.PushBox.Levels", "path": "missing-b.sok" }
              ]
            }
            """);

        var error = DiagnosticAssert.Throws(
            () => ProjectBuildInputResolver.Resolve(OptionsForProject(project)), "RS3003", File.ReadAllText(project),
            "{ \"name\": \"levels\", \"importer\": \"RetroSharp.PushBox.Levels\", \"path\": \"missing-b.sok\" }");

        Assert.Equal("Resource identity 'RetroSharp.PushBox.Levels:levels' is declared more than once.", error.Message);
    }

    [Fact]
    public void Resolve_reports_missing_project_resource_with_project_resource_and_declared_path()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllText(
            project,
            """
            {
              "target": "gb",
              "sources": [ "probe.rcs" ],
              "resources": [
                { "name": "levels", "importer": "RetroSharp.PushBox.Levels", "path": "assets/missing.sok" }
              ]
            }
            """);

        var error = DiagnosticAssert.Throws(
            () => ProjectBuildInputResolver.Resolve(OptionsForProject(project)), "RS3002", File.ReadAllText(project), "\"assets/missing.sok\"");

        Assert.Equal("Resource 'levels' path 'assets/missing.sok' was not found.", error.Message);
    }

    [Fact]
    public void Resolve_reads_project_owned_immutable_tables_for_each_target_without_a_plugin()
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var data = Path.Combine(workspace.Path, "numbers.json");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(source, "void Main() { u8 value = neutral_numbers(1); }");
        File.WriteAllText(data, """{ "tables": [{ "name": "numbers", "values": [3, 5, 8] }] }""");
        File.WriteAllText(
            project,
            """
            {
              "targets": ["gb", "nes"],
              "sources": ["probe.rcs"],
              "immutableData": [{ "name": "neutral", "path": "numbers.json" }]
            }
            """);

        var inputs = ProjectBuildInputResolver.Resolve(OptionsForProject(project));

        Assert.Equal(2, inputs.Count);
        Assert.All(inputs, input =>
        {
            var table = Assert.Single(input.ProjectImmutableData!);
            Assert.Equal("neutral_numbers", table.FunctionName);
            Assert.Equal("numbers.json", table.DeclaredPath);
            Assert.Equal([3, 5, 8], table.Data);
            Assert.Empty(input.PluginPaths);
        });
    }

    [Theory]
    [InlineData("{ }")]
    [InlineData("{ \"tables\": [] }")]
    [InlineData("{ \"tables\": [{ \"name\": \"bad-name\", \"values\": [1] }] }")]
    [InlineData("{ \"tables\": [{ \"name\": \"values\", \"values\": [256] }] }")]
    [InlineData("{ \"tables\": [{ \"name\": \"values\", \"values\": [] }] }")]
    public void Resolve_rejects_malformed_project_immutable_data_with_the_declared_path(string dataSource)
    {
        using var workspace = TemporaryWorkspace();
        var source = Path.Combine(workspace.Path, "probe.rcs");
        var data = Path.Combine(workspace.Path, "data.json");
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(source, "void Main() { }");
        File.WriteAllText(data, dataSource);
        File.WriteAllText(
            project,
            """
            { "target": "gb", "sources": ["probe.rcs"], "immutableData": [{ "name": "neutral", "path": "data.json" }] }
            """);

        var error = DiagnosticAssert.ThrowsInDocument(() => ProjectBuildInputResolver.Resolve(OptionsForProject(project)),
            DiagnosticCodes.ProjectFieldInvalid, data);

        Assert.True(error.Diagnostics[0].Location.Length > 0);
        Assert.Contains("data.json", error.Message);
    }

    [Theory]
    [InlineData("", "data.json", "empty name", "\"\"")]
    [InlineData("bad-name", "data.json", "valid RetroSharp identifier", "\"bad-name\"")]
    [InlineData("data", "", "empty path", "\"\"")]
    public void Immutable_data_field_errors_name_the_artifact_kind(string name, string path, string detail, string located)
    {
        using var workspace = TemporaryWorkspace();
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(project, System.Text.Json.JsonSerializer.Serialize(new
        {
            target = "gb",
            sources = new[] { "main.rcs" },
            immutableData = new[] { new { name, path } },
        }));
        var error = DiagnosticAssert.Throws(() => ProjectBuildInputResolver.Resolve(OptionsForProject(project)), "RS3001", File.ReadAllText(project), located);
        Assert.Contains("immutable data", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("resource", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(detail, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("data", "x", "data", "y", "Immutable data 'data'")]
    [InlineData("data", "x_y", "data_x", "y", "table 'data_x_y'")]
    public void Immutable_data_identity_collisions_are_reported_as_declared_more_than_once(string first, string firstTable, string second, string secondTable, string detail)
    {
        using var workspace = TemporaryWorkspace();
        var project = Path.Combine(workspace.Path, "probe.retrosharp.json");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(Path.Combine(workspace.Path, "a.json"), System.Text.Json.JsonSerializer.Serialize(new { tables = new[] { new { name = firstTable, values = new[] { 1 } } } }));
        File.WriteAllText(Path.Combine(workspace.Path, "b.json"), System.Text.Json.JsonSerializer.Serialize(new { tables = new[] { new { name = secondTable, values = new[] { 2 } } } }));
        File.WriteAllText(project, System.Text.Json.JsonSerializer.Serialize(new
        {
            target = "gb",
            sources = new[] { "main.rcs" },
            immutableData = new[] { new { name = first, path = "a.json" }, new { name = second, path = "b.json" } },
        }));
        var error = DiagnosticAssert.ThrowsCode(() => ProjectBuildInputResolver.Resolve(OptionsForProject(project)), "RS3003");
        Assert.Contains(detail, error.Message, StringComparison.Ordinal);
        Assert.Contains("declared more than once", error.Message, StringComparison.Ordinal);
    }

    private const string Override = """{ "target": "gb", "sources": ["main.rcs"], "packageDependencies": { "Acme.Local": "1.0.0" }, "localOverrides": { "Acme.Local": "local" } }""";
    private const string PluginOverride = """{ "target": "gb", "sources": ["main.rcs"], "sdkDependencies": { "Acme.Local": "1.0.0" }, "localOverrides": { "Acme.Local": "local" } }""";
    private const string Library = """{ "import": "Acme.Local", "sources": ["src/a.rcs"] }""";
    private const string Source = """{ "packageId": "Acme.Local", "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json", """;
    private const string Plugin = """{ "schemaVersion": 1, "packageId": "Acme.Local", "version": "1.0.0", "kind": "sdk-plugin", "libraryManifest": "retrosharp/retrosharp-library.json", "plugin": """;
    private const string PluginFields = """ "requiredContractVersion": "1.0.0", "requiredCompilerAbi": "abi", "targetFramework": "net10.0", "entryPoint": "Entry", "dependencies": [] } }""";

    // The SDK products a project composes are read where the build reads them, and an error of their author's is placed at
    // the value that causes it, in the project or in the product's retrosharp-package.json.
    [Theory]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "localOverrides": { "Acme.Local": "local" } }""", null, Library,
        DiagnosticCodes.ProjectDependencyRejected, "\"local\"", "must name a direct packageDependencies or sdkDependencies product")]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "libraries": ["Acme.Local", null] }""", null, Library,
        DiagnosticCodes.ProjectFieldInvalid, "null", "empty library import")]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "resources": [{ "name": "a", "importer": "b" }, null] }""", null, Library,
        DiagnosticCodes.ProjectFieldInvalid, "null", "Resource declaration must be an object")]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "packageDependencies": { "A": "1.0.0" }, "LocalOverrides": { "A": "missing", "a": "another" } }""", null, Library,
        DiagnosticCodes.ProjectFileNotFound, "\"missing\"", "needs retrosharp-package.json")]
    [InlineData(Override, null, Library,
        DiagnosticCodes.ProjectFileNotFound, "\"local\"", "needs retrosharp-package.json")]
    [InlineData(Override, Source + """ "schemaVersion": "1", "version": "1.0.0" }""", Library,
        DiagnosticCodes.SdkPackageMetadataInvalid, "\"1\"", "Local override 'Acme.Local' has invalid metadata: Required 'schemaVersion' must be an integer.")]
    [InlineData(Override, Source + """ "schemaVersion": 2, "version": "1.0.0" }""", Library,
        DiagnosticCodes.SdkPackageMetadataInvalid, "2", "Required schemaVersion is 1.")]
    [InlineData(Override, """{ "schemaVersion": 1, "packageId": "Acme.Local", "version": "1.0.0", "kind": "source-library", "libraryManifest": "lib.json" }""", Library,
        DiagnosticCodes.SdkPackageMetadataInvalid, "\"lib.json\"", "Required libraryManifest is the standard 'retrosharp/retrosharp-library.json' source layout.")]
    [InlineData(Override, """{ "schemaVersion": 1, "packageId": "Acme.Other", "version": "1.0.0", "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json" }""", Library,
        DiagnosticCodes.ProjectDependencyRejected, "\"local\"", "declares packageId 'Acme.Other'")]
    [InlineData(Override, Source + """ "schemaVersion": 1, "version": "2.0.0" }""", Library,
        DiagnosticCodes.ProjectDependencyRejected, "\"local\"", "declares version '2.0.0' while the project pins '1.0.0'")]
    [InlineData(Override, Source + """ "schemaVersion": 1, "version": "1.0.0" }""", null,
        DiagnosticCodes.SdkFileNotFound, "\"retrosharp/retrosharp-library.json\"", "has no library manifest")]
    [InlineData(PluginOverride, Source + """ "schemaVersion": 1, "version": "1.0.0" }""", Library,
        DiagnosticCodes.ProjectDependencyRejected, "\"local\"", "is source-only; sdkDependencies requires a source+plugin product")]
    [InlineData(Override, Plugin + """{ "assembly": "plugin/a.dll" } }""", Library,
        DiagnosticCodes.ProjectDependencyRejected, "\"local\"", "is an SDK plugin; declare it in sdkDependencies")]
    [InlineData(PluginOverride, Plugin + """{ "assembly": 7 } }""", Library,
        DiagnosticCodes.SdkPackageMetadataInvalid, "7", "Required 'plugin.assembly' must be a non-empty string.")]
    [InlineData(PluginOverride, Plugin + """{ "assembly": "plugin/a\u0000.dll" } }""", Library,
        DiagnosticCodes.SdkPackageMetadataInvalid, "\"plugin/a\\u0000.dll\"", "A payload path holds a NUL character")]
    [InlineData(PluginOverride, Plugin + """{ "assembly": "plugin/net10.0/a.dll",""" + PluginFields, Library,
        DiagnosticCodes.SdkFileNotFound, "\"plugin/net10.0/a.dll\"", "is missing plugin")]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs", "ma\u0000in.rcs"] }""", null, Library,
        DiagnosticCodes.ProjectFieldInvalid, "\"ma\\u0000in.rcs\"", "The project's source path holds a NUL character")]
    [InlineData("""{ "target": "gb", "sources": ["main.rcs"], "namespaceMode": "physical", "rootNamespace": ".." }""", null, Library,
        DiagnosticCodes.ProjectFieldInvalid, "\"..\"", "rootNamespace")]
    public void Resolve_places_an_error_of_an_sdk_product_at_the_value_that_causes_it(
        string project, string? package, string? library, string code, string located, string message)
    {
        using var workspace = TemporaryWorkspace();
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var projectPath = Path.Combine(workspace.Path, "game.retrosharp.json");
        File.WriteAllText(projectPath, project);
        Directory.CreateDirectory(Path.Combine(workspace.Path, "local", "retrosharp", "src"));
        if (package is not null)
        {
            File.WriteAllText(Path.Combine(workspace.Path, "local", "retrosharp-package.json"), package);
        }

        if (library is not null)
        {
            File.WriteAllText(Path.Combine(workspace.Path, "local", "retrosharp", "retrosharp-library.json"), library);
        }

        File.WriteAllText(Path.Combine(workspace.Path, "local", "retrosharp", "src", "a.rcs"), "u8 A() { return 1; }");

        var error = DiagnosticAssert.ThrowsAt(() => ProjectBuildInputResolver.Resolve(OptionsForProject(projectPath)), code, located);

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private static CliOptions OptionsForProject(string projectPath)
    {
        return new CliOptions(
            InputPath: projectPath,
            OutputPath: null,
            RuntimeAbiOutputPath: null,
            SymbolsOutputPath: null,
            Target: null,
            LibraryPaths: [],
            PluginPaths: [],
            WorldBudgetReport: false,
            CapacityReport: false);
    }

    private static TemporaryDirectory TemporaryWorkspace()
    {
        var path = Path.Combine(Path.GetTempPath(), "retrosharp-cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return new TemporaryDirectory(path);
    }

    private sealed class TemporaryDirectory(string path) : IDisposable
    {
        public string Path { get; } = path;

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
