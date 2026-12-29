namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

public sealed class SdkLibraryDiagnosticLocationTests
{
    // A library file is checked where it is read, so an error in its declarations is placed in that file.
    [Fact]
    public void A_declaration_error_in_a_library_file_is_placed_in_that_file()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var text = "static class Box { const u8 count = 1; static u8 count; }";
            File.WriteAllText(Path.Combine(directory, "retrosharp-library.json"), """{"import":"Test.Tools","sources":["api.rcs"]}""");
            File.WriteAllText(Path.Combine(directory, "api.rcs"), text);

            var thrown = DiagnosticAssert.Throws(() => SdkLibraryRegistry.FromDirectories([directory]), DiagnosticCodes.DuplicateMember, text, "static u8 count;");

            Assert.Equal(Path.Combine(directory, "api.rcs"), thrown.Diagnostics.Single().Location.Document!.Path);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private const string Factory = """{ "resourceId": "music_asset", "factory": "Music.Load", "declarationType": "Music", "forms": """;
    private const string Effect = """{ "intrinsicId": "music_play", "kind": "frameLocal", "bindings": [] }""";
    private const string Persistent = """{ "intrinsicId": "music_play", "kind": "persistentStart", "bindings": [] }""";

    // An error of a library manifest's author is placed at the value that causes it, a missing or null entry included.
    [Theory]
    [InlineData("""{ "import": " ", "sources": ["src/a.rcs"] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\" \"", "The RetroSharp library manifest must declare an import path.")]
    [InlineData("""{ "importPath": " ", "import": "Acme.Lib", "sources": ["src/a.rcs"] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\" \"", "must declare an import path")]
    [InlineData("null", DiagnosticCodes.SdkLibraryManifestInvalid, "null", "The RetroSharp library manifest is empty.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": "src/a.rcs" }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"src/a.rcs\"", "Check the JSON syntax and value types")]
    [InlineData("""{ "import": "Acme.Lib", "sources": [] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "[]", "The RetroSharp library manifest must list at least one source file.")]
    [InlineData("""{ "import": "Acme.Lib" }""", DiagnosticCodes.SdkLibraryManifestInvalid, "{", "must list at least one source file")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "namespaceMode": "nested" }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"nested\"", "The RetroSharp library manifest declares unsupported namespaceMode 'nested'.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "namespaceMode": "physical", "sourceRoot": "" }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"\"", "The sourceRoot must be a non-empty path.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "namespaceMode": "physical", "rootNamespace": ".." }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"..\"", "rootNamespace")]
    [InlineData("""{ "importPath": ". .", "sources": ["src/a.rcs"], "namespaceMode": "physical" }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\". .\"", "rootNamespace")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["../a.rcs"] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"../a.rcs\"", "The source path '../a.rcs' must stay inside the package directory.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["/a.rcs"] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"/a.rcs\"", "The source path '/a.rcs' must be relative.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs", "src/ma\u0000in.rcs"] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"src/ma\\u0000in.rcs\"", "The source path holds a NUL character, which no path can hold.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs", null] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "null", "The source path must be a non-empty path.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs", "src/missing.rcs"] }""", DiagnosticCodes.SdkFileNotFound, "\"src/missing.rcs\"", "RetroSharp library source 'src/missing.rcs' was not found.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "requirementEffects": [null] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "null", "Package 'Acme.Lib' requirement effect metadata must declare a valid intrinsicId and kind.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "requirementEffects": [{ "intrinsicId": "music_play", "kind": "frameLocal", "bindings": [null] }] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "null", "Package 'Acme.Lib' requirement effect operation 'music_play' has a binding with an empty or invalid parameter or resourceId.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "requirementEffects": [""" + Persistent + "] }", DiagnosticCodes.SdkLibraryManifestInvalid, Persistent, "Package 'Acme.Lib' persistent requirement effect operation 'music_play' must declare a channel.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "requirementEffects": [""" + Effect + ", " + Effect + "] }", DiagnosticCodes.SdkLibraryManifestInvalid, Effect, "Package 'Acme.Lib' declares requirement effect operation 'music_play' more than once.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "resourceFactories": [null] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "null", "The resource factory metadata must declare resourceId, factory, and declarationType.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "resourceFactories": [""" + Factory + """[{}] }, { "resourceId": "other", "factory": "Music\u002eLoad", "declarationType": "Other", "forms": [{}] }] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "\"Music\\u002eLoad\"", "Music.Load")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "resourceFactories": [""" + Factory + """[] }] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "[]", "Resource factory 'Music.Load' must declare at least one form.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "resourceFactories": [""" + Factory + """[{ }, null] }] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "null", "Resource factory 'Music.Load' declares a null form; a form without operands is { }.")]
    [InlineData("""{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "resourceFactories": [""" + Factory + """[{ "operands": [null] }] }] }""", DiagnosticCodes.SdkLibraryManifestInvalid, "null", "Resource factory 'Music.Load' has an operand with an invalid name or role ''.")]
    public void An_error_of_a_library_manifest_is_placed_at_the_value_that_causes_it(string manifest, string code, string located, string message)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        try
        {
            File.WriteAllText(Path.Combine(directory, "retrosharp-library.json"), manifest);
            File.WriteAllText(Path.Combine(directory, "src", "a.rcs"), "u8 A() { return 1; }");

            var error = DiagnosticAssert.ThrowsAt(() => SdkLibraryRegistry.FromDirectories([directory]), code, located);

            Assert.Contains(message, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void A_provider_must_supply_a_library_name_and_source_set()
    {
        Assert.Throws<InternalCompilerError>(() => new SdkLibrary(" ", _ => ""));
        var library = new SdkLibrary("Acme.Invalid", _ => (SdkLibrarySourceSet)null!);
        Assert.Throws<InternalCompilerError>(() => library.SourceSetForTarget(new TargetIntrinsicCatalog("gb", "Game Boy", [])));
    }

    [Fact]
    public void A_missing_import_in_the_second_file_belongs_to_that_file()
    {
        var project = SdkProjectSources.Plain([
            new PhysicalNamespaceSourceFile("main.rcs", "void Main() { }"),
            new PhysicalNamespaceSourceFile("other.rcs", "\n  import Acme.Missing;")
        ]);
        var error = DiagnosticAssert.ThrowsAt(() => SdkLibrarySource.Merge(new TargetIntrinsicCatalog("gb", "Game Boy", []), project),
            DiagnosticCodes.SdkUnknownImport, "import Acme.Missing;");

        Assert.Equal(Path.GetFullPath("other.rcs"), error.Diagnostics[0].Location.Document!.Path);
    }

    [Theory]
    [InlineData("Acme.Unknown", DiagnosticCodes.SdkUnknownImport)]
    [InlineData("Acme.First", DiagnosticCodes.SdkCompositionConflict)]
    public void A_failed_transitive_import_is_placed_in_the_library_that_wrote_it(string dependency, string code)
    {
        var libraries = new SdkLibraryRegistry([
            new SdkLibrary("Acme.First", _ => "import Acme.Second;"),
            new SdkLibrary("Acme.Second", _ => $"import {dependency};")
        ]);

        var error = DiagnosticAssert.ThrowsAt(() => SdkLibrarySource.Merge(new TargetIntrinsicCatalog("gb", "Game Boy", []),
            "import Acme.First; void Main() { }", libraries), code, $"import {dependency};");

        Assert.Equal("<sdk library Acme.Second>", error.Diagnostics[0].Location.Document!.Path);
    }

    [Fact]
    public void A_library_path_that_does_not_exist_is_an_error_of_the_program()
    {
        var missing = Path.Combine(Path.GetTempPath(), "retrosharp-library-" + Guid.NewGuid().ToString("N"));

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkLibraryRegistry.FromDirectories([missing]));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal((DiagnosticCodes.SdkFileNotFound, true, $"Library path '{missing}' does not exist."),
            (diagnostic.Code, diagnostic.Location.IsProgram, diagnostic.Message));
    }

    // A physical library without a sourceRoot takes its files' namespaces from under its src directory.
    [Fact]
    public void A_physical_library_without_a_source_root_reads_its_namespaces_under_src()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        try
        {
            var manifest = Path.Combine(directory, "retrosharp-library.json");
            File.WriteAllText(manifest, """{ "import": "Acme.Lib", "sources": ["src/a.rcs"], "namespaceMode": "physical" }""");

            Assert.Equal(("Acme.Lib", Path.Combine(directory, "src")), SdkLibraryRegistry.ReadLayout(manifest).Physical!.Value);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
