namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginPreflightTests
{
    [Theory]
    [InlineData("requiredCompilerAbi", "future-abi", "Requires compiler ABI")]
    [InlineData("requiredContractVersion", "9.0.0", "Exact contract mismatch")]
    [InlineData("targetFramework", "net11.0", "Runtime mismatch")]
    [InlineData("minimumCompilerVersion", "99.0.0", "Requires compiler in inclusive range")]
    [InlineData("maximumCompilerVersion", "0.0.1", "Requires compiler in inclusive range")]
    [InlineData("minimumCompilerVersion", "not-a-version", "Invalid compiler version range")]
    [InlineData("entryPoint", "Acme.Missing", "Entry point requires exactly one")]
    public void Incompatible_metadata_never_loads_or_executes_the_plugin(string field, string value, string diagnostic)
    {
        using var fixture = new PluginFixture();
        fixture.Plugin[field] = value;
        fixture.Save();

        var error = RejectBeforeExecution(fixture, diagnostic);

        DiagnosticAssert.Located(error, DiagnosticCodes.SdkPackageMetadataInvalid, File.ReadAllText(fixture.ManifestPath), JsonSerializer.Serialize(value));
    }

    [Fact]
    public void Equal_nominal_abi_cannot_hide_a_different_PE_contract_version()
    {
        using var fixture = new PluginFixture(wrongContract: true);

        var error = RejectBeforeExecution(fixture, "Exact contract mismatch");

        Assert.Contains("Version=9.0.0.0", error.Message);
        Assert.Contains(SdkPluginPackage.HostContractVersion, error.Message);
    }

    [Theory]
    [InlineData("RetroSharp.Parser")]
    [InlineData("RetroSharp.Sdk.CompilerModel")]
    [InlineData("RetroSharp.Cli")]
    [InlineData("RetroSharp.Core")]
    [InlineData("RetroSharp.Sdk.Frontend")]
    [InlineData("RetroSharp.Language.Frontend")]
    [InlineData("RetroSharp.GameBoy")]
    [InlineData("RetroSharp.NES")]
    [InlineData("RetroSharp.Z80Family")]
    [InlineData("RetroSharp.MasterSystem")]
    public void Compiler_implementation_references_are_rejected_before_loading(string assemblyName)
    {
        using var fixture = new PluginFixture(extraReference: assemblyName);

        var error = RejectBeforeExecution(fixture, "Forbidden compiler reference");

        Assert.Contains(assemblyName, error.Message);
    }

    [Theory]
    [InlineData("Acme.PrivateHelper")]
    [InlineData("System.NotAFrameworkAssembly")]
    public void Undeclared_private_PE_dependencies_are_not_resolved_from_the_host(string assemblyName)
    {
        using var fixture = new PluginFixture(extraReference: assemblyName);

        RejectBeforeExecution(fixture, "Missing private dependency");
    }

    [Theory]
    [InlineData("RetroSharp.Sdk.Plugin.Abstractions.dll")]
    [InlineData("renamed-contract.dll")]
    public void A_packaged_contract_copy_is_rejected_even_when_renamed(string filename)
    {
        using var fixture = new PluginFixture();
        File.Copy(typeof(ISdkPluginEntryPoint).Assembly.Location, Path.Combine(fixture.Root, filename));

        RejectBeforeExecution(fixture, "Packaged private copy");
    }

    [Fact]
    public void Declared_private_dependency_must_exist_in_the_package()
    {
        using var fixture = new PluginFixture();
        fixture.Plugin["dependencies"] = new JsonArray("plugin/net10.0/Acme.PrivateHelper.dll");
        fixture.Save();

        var error = RejectBeforeExecution(fixture, "Declared private dependency");

        DiagnosticAssert.Located(error, DiagnosticCodes.SdkFileNotFound, File.ReadAllText(fixture.ManifestPath), "\"plugin/net10.0/Acme.PrivateHelper.dll\"");
    }

    [Fact]
    public void Two_plugins_use_incompatible_private_versions_in_separate_contexts()
    {
        using var first = new PluginFixture(extraReference: "Acme.PrivateHelper", privateVersion: "1.0.0.0");
        using var second = new PluginFixture(extraReference: "Acme.PrivateHelper", privateVersion: "2.0.0.0");

        Assert.Equal("Acme.Probe", Assert.Single(SdkRegistryResolver.ResolvePlugins([first.ManifestPath]).Plugins).Id);
        Assert.Equal("Acme.Probe", Assert.Single(SdkRegistryResolver.ResolvePlugins([second.ManifestPath]).Plugins).Id);
        Assert.Contains("1.0.0.0", File.ReadAllLines(first.Marker));
        Assert.Contains("2.0.0.0", File.ReadAllLines(second.Marker));
        Assert.DoesNotContain("2.0.0.0", File.ReadAllLines(first.Marker));
    }

    [Fact]
    public void A_host_homonym_does_not_satisfy_a_private_dependency()
    {
        using var fixture = new PluginFixture(extraReference: "Acme.HostHomonym", privateVersion: "1.0.0.0");
        fixture.LoadHostHomonym("9.0.0.0");

        Assert.Equal("Acme.Probe", Assert.Single(SdkRegistryResolver.ResolvePlugins([fixture.ManifestPath]).Plugins).Id);
        Assert.Contains("1.0.0.0", File.ReadAllLines(fixture.Marker));

        using var undeclared = new PluginFixture(extraReference: "Acme.HostHomonym");
        RejectBeforeExecution(undeclared, "Missing private dependency");
    }

    [Fact]
    public void Declared_private_identity_must_match_the_PE_reference()
    {
        using var fixture = new PluginFixture(extraReference: "Acme.PrivateHelper", privateVersion: "1.0.0.0");
        fixture.ReplacePrivateDependency("Acme.PrivateHelper", "2.0.0.0");

        var error = RejectBeforeExecution(fixture, "Private dependency identity mismatch");

        DiagnosticAssert.Located(error, DiagnosticCodes.SdkPackageContentRejected, File.ReadAllText(fixture.ManifestPath), "\"plugin/net10.0/Acme.PrivateHelper.dll\"");
    }

    [Fact]
    public void Fresh_process_loads_private_closure_from_foreign_directory_without_restore()
    {
        using var fixture = new PluginFixture(extraReference: "Acme.FreshPrivate", privateVersion: "1.0.0.0");
        var source = Path.Combine(fixture.Root, "main.rcs");
        File.WriteAllText(source, "void Main() { while (true) { } }");
        var isolatedCache = Path.Combine(fixture.Root, "empty-cache");
        Directory.CreateDirectory(isolatedCache);
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = fixture.Root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(typeof(CliRunner).Assembly.Location);
        foreach (var argument in new[] { "--target", "gb", "--no-default-libraries", "--sdk-plugin-path", fixture.ManifestPath, source })
            process.StartInfo.ArgumentList.Add(argument);
        process.StartInfo.Environment["NUGET_PACKAGES"] = isolatedCache;
        process.StartInfo.Environment["NUGET_HTTP_CACHE_PATH"] = Path.Combine(fixture.Root, "http-cache");
        process.StartInfo.Environment["DOTNET_CLI_HOME"] = Path.Combine(fixture.Root, "dotnet-home");
        process.StartInfo.Environment["http_proxy"] = "http://127.0.0.1:1";
        process.StartInfo.Environment["https_proxy"] = "http://127.0.0.1:1";

        process.Start();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"Compiler exited {process.ExitCode}: {stderr}\n{stdout}");
        Assert.Contains("1.0.0.0", File.ReadAllLines(fixture.Marker));
        Assert.Empty(Directory.EnumerateFileSystemEntries(isolatedCache));
    }

    [Fact]
    public void Private_DLL_outside_the_declared_closure_is_rejected()
    {
        using var fixture = new PluginFixture();
        File.WriteAllBytes(Path.Combine(fixture.Root, "plugin", "net10.0", "unused.dll"),
            File.ReadAllBytes(fixture.AssemblyPath));

        RejectBeforeExecution(fixture, "outside the declared private closure");
    }

    [Fact]
    public void Native_asset_is_rejected_before_plugin_execution()
    {
        using var fixture = new PluginFixture();
        File.WriteAllText(Path.Combine(fixture.Root, "plugin", "net10.0", "native.so"), "native");

        var error = RejectBeforeExecution(fixture, "Native asset");

        DiagnosticAssert.InFile(error, DiagnosticCodes.SdkPackageContentRejected, Path.Combine(fixture.Root, "plugin", "net10.0", "native.so"));
    }

    [Fact]
    public void Transitive_private_dependency_is_required_and_loaded()
    {
        using var fixture = new PluginFixture(extraReference: "Acme.PrivateHelper", privateVersion: "1.0.0.0", transitive: true);

        Assert.Equal("Acme.Probe", Assert.Single(SdkRegistryResolver.ResolvePlugins([fixture.ManifestPath]).Plugins).Id);
        Assert.Contains("transitive-1.0.0.0", File.ReadAllLines(fixture.Marker));
    }

    [Fact]
    public void Missing_transitive_dependency_fails_before_plugin_execution()
    {
        using var fixture = new PluginFixture(extraReference: "Acme.PrivateHelper", privateVersion: "1.0.0.0", transitive: true);
        ((JsonArray)fixture.Plugin["dependencies"]!).RemoveAt(1);
        File.Delete(Path.Combine(fixture.Root, "plugin", "net10.0", "Acme.Transitive.dll"));
        fixture.Save();

        RejectBeforeExecution(fixture, "Missing private dependency");
    }

    [Fact]
    public void PInvoke_is_rejected_before_plugin_execution()
    {
        using var fixture = new PluginFixture(nativeImport: true);

        RejectBeforeExecution(fixture, "Native import");
    }

    [Fact]
    public void Future_PE_runtime_is_rejected_even_when_metadata_claims_host_runtime()
    {
        using var fixture = new PluginFixture(framework: ".NETCoreApp,Version=v11.0");

        var error = RejectBeforeExecution(fixture, "Runtime mismatch");

        Assert.Contains("v11.0", error.Message);
        Assert.Contains("v10.0", error.Message);
    }

    [Fact]
    public void An_ambiguous_entry_point_is_rejected_before_any_module_initializer()
    {
        using var fixture = new PluginFixture(ambiguous: true);

        RejectBeforeExecution(fixture, "found 2");
    }

    [Fact]
    public void A_struct_entry_point_is_rejected_before_loading_or_executing_code()
    {
        using var fixture = new PluginFixture(valueTypeEntry: true);

        RejectBeforeExecution(fixture, "found 0");
    }

    [Fact]
    public void A_class_entry_point_with_an_auxiliary_struct_is_not_ambiguous()
    {
        using var fixture = new PluginFixture(auxiliaryValueType: true);

        var descriptor = Assert.Single(SdkRegistryResolver.ResolvePlugins([fixture.ManifestPath]).Plugins);

        Assert.Equal("Acme.Probe", descriptor.Id);
        Assert.Equal(new[] { "module", "static", "constructor", "factory" }, File.ReadAllLines(fixture.Marker));
    }

    [Fact]
    public void A_nonmanaged_assembly_has_an_actionable_error_without_runtime_details()
    {
        using var fixture = new PluginFixture();
        File.WriteAllText(fixture.AssemblyPath, "not a managed PE");

        var error = RejectBeforeExecution(fixture, "valid managed assembly");

        Assert.DoesNotContain("BadImageFormatException", error.Message);
        Assert.Contains("BadImageFormatException", error.ToString());
    }

    [Theory]
    [InlineData("schemaVersion", DiagnosticCodes.SdkPackageMetadataInvalid)]
    [InlineData("missing-dependencies", DiagnosticCodes.SdkPackageMetadataInvalid)]
    [InlineData("duplicate-property", DiagnosticCodes.SdkPackageMetadataInvalid)]
    [InlineData("traversal", DiagnosticCodes.SdkPackageMetadataInvalid)]
    [InlineData("missing-metadata", DiagnosticCodes.SdkFileNotFound)]
    public void Packaged_format_errors_fail_without_execution(string mode, string code)
    {
        using var fixture = new PluginFixture();
        switch (mode)
        {
            case "schemaVersion": fixture.Manifest["schemaVersion"] = 2; break;
            case "missing-dependencies": fixture.Plugin.Remove("dependencies"); break;
            case "traversal": fixture.Plugin["assembly"] = "../outside.dll"; break;
        }
        fixture.Save();
        if (mode == "duplicate-property")
            File.WriteAllText(fixture.ManifestPath, File.ReadAllText(fixture.ManifestPath).Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1, \"schemaVersion\": 1"));
        if (mode == "missing-metadata") File.Delete(fixture.ManifestPath);

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkRegistryResolver.ResolvePlugins([fixture.AssemblyPath]));

        Assert.Equal((code, fixture.ManifestPath), (Assert.Single(error.Diagnostics).Code, error.Diagnostics[0].Location.Document!.Path));
        Assert.Contains(SdkPluginPackage.HostContractVersion, error.Message);
        Assert.False(File.Exists(fixture.Marker));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compatible_package_runs_all_markers_and_returns_a_descriptor(bool useAssemblyPath)
    {
        using var fixture = new PluginFixture(bounds: true);

        var descriptor = Assert.Single(SdkRegistryResolver.ResolvePlugins([useAssemblyPath ? fixture.AssemblyPath : fixture.ManifestPath]).Plugins);

        Assert.Equal("Acme.Probe", descriptor.Id);
        Assert.Equal(new[] { "module", "static", "constructor", "factory" }, File.ReadAllLines(fixture.Marker));
    }

    [Theory]
    [InlineData("2.0.0", "Acme.Probe", null, "2.0.0")]
    [InlineData("1.0.0", "Acme.Other", null, "Acme.Other")]
    [InlineData("1.0.0", "Acme.Probe", "0.0.0", "0.0.0")]
    public void Descriptor_disagreement_is_identified_as_a_post_execution_failure(
        string version, string id, string? minimum, string expected)
    {
        using var fixture = new PluginFixture(minimumCompilerVersion: minimum);
        fixture.Manifest["version"] = version;
        fixture.Manifest["packageId"] = id;
        fixture.Save();

        var error = DiagnosticAssert.ThrowsAt(() => SdkRegistryResolver.ResolvePlugins([fixture.ManifestPath]),
            DiagnosticCodes.SdkPackageMetadataInvalid, JsonSerializer.Serialize(expected));

        Assert.Contains("Descriptor/metadata mismatch", error.Message);
        Assert.Contains("Descriptor code has executed", error.Message);
        Assert.Contains("factory", File.ReadAllLines(fixture.Marker));
    }

    [Fact]
    public void A_bare_DLL_without_metadata_is_rejected_without_execution()
    {
        using var fixture = new PluginFixture();
        var barePath = Path.Combine(fixture.Root, "bare.dll");
        File.Move(fixture.AssemblyPath, barePath);
        File.Delete(fixture.ManifestPath);
        var error = DiagnosticAssert.ThrowsInFile(() => SdkRegistryResolver.ResolvePlugins([barePath]), DiagnosticCodes.SdkFileNotFound, barePath);

        Assert.Contains("requires declarative metadata", error.Message);
        Assert.False(File.Exists(fixture.Marker));
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == fixture.AssemblyName);
    }

    [Theory]
    [InlineData("""[], [], AssetImporters: [new("Acme.Probe.Levels")]""", "the asset importer 'Acme.Probe.Levels'")]
    [InlineData("""[], [], StorageGroups: [new("Game.Pool", "slots")]""", "the storage group of the type 'Game.Pool'")]
    [InlineData("""[new("sprite")], []""", "the resource declaration 'sprite'")]
    [InlineData("""[], [new("Acme.Probe.Run", SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement, [], [])]""",
        "the operation 'Acme.Probe.Run'")]
    [InlineData("[], []", "the import 'Acme'", "Acme")]
    public void CLI_locates_conflicting_plugins_at_the_second_assembly(string declarations, string conflict, string? import = null)
    {
        using var first = new PluginFixture(id: "Acme", declarations: declarations);
        using var second = new PluginFixture(import: import, declarations: declarations);
        var source = Path.Combine(first.Root, "main.rcs");
        File.WriteAllText(source, "void Main() { while (true) { } }");
        using var error = new StringWriter();

        Assert.Equal(1, CliRunner.Run(["--target", "gb", "--no-default-libraries",
            "--sdk-plugin-path", first.ManifestPath, "--sdk-plugin-path", second.AssemblyPath, source], TextWriter.Null, error));

        Assert.Contains($"{second.ManifestPath}:8:17: error RS3404: SDK plugins 'Acme' and 'Acme.Probe' both declare {conflict}. Select one",
            error.ToString());
    }

    [Fact]
    public void A_plugin_repeating_its_own_declaration_breaks_the_contract()
    {
        using var fixture = new PluginFixture(declarations: """[new("sprite"), new("sprite")], []""");

        var error = Assert.Throws<InternalCompilerError>(() => SdkRegistryResolver.ResolvePlugins([fixture.ManifestPath]));

        Assert.Contains("SDK plugin 'Acme.Probe' declares the resource declaration 'sprite' more than once.", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CLI_runtime_details_require_the_explicit_diagnostics_flag(bool verbose)
    {
        using var fixture = new PluginFixture();
        File.WriteAllText(fixture.AssemblyPath, "bad image");
        var source = Path.Combine(fixture.Root, "main.rcs");
        File.WriteAllText(source, "void main() { while (true) { } }");
        using var output = new StringWriter();
        using var error = new StringWriter();
        string[] args = ["--target", "gb", "--no-default-libraries", "--sdk-plugin-path", fixture.ManifestPath, source];
        if (verbose) args = [.. args, "--sdk-plugin-diagnostics"];

        Assert.Equal(1, CliRunner.Run(args, output, error));

        Assert.Equal(verbose, error.ToString().Contains("BadImageFormatException", StringComparison.Ordinal));
        Assert.Contains($"{fixture.ManifestPath}:8:", error.ToString());
        Assert.Contains("error RS3407:", error.ToString());
        Assert.False(File.Exists(fixture.Marker));
    }

    [Theory]
    [InlineData("1.0.0-alpha.2", "1.0.0-alpha.10", -1)]
    [InlineData("1.0.0-alpha", "1.0.0", -1)]
    [InlineData("1.0.0+build", "1.0.0", 0)]
    [InlineData("1.1.0", "1.0.99", 1)]
    public void Compiler_bounds_use_semantic_version_precedence(string left, string right, int comparison)
    {
        Assert.Equal(comparison, Math.Sign(SdkPluginVersion.Parse(left).CompareTo(SdkPluginVersion.Parse(right))));
    }

    private static CompilerDiagnosticException RejectBeforeExecution(PluginFixture fixture, string diagnostic, bool useAssemblyPath = false)
    {
        var error = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkRegistryResolver.ResolvePlugins([useAssemblyPath ? fixture.AssemblyPath : fixture.ManifestPath]));
        Assert.Contains(diagnostic, error.Message);
        Assert.Contains(fixture.ManifestPath, error.Message);
        Assert.Contains(SdkPluginPackage.HostContractVersion, error.Message);
        Assert.Contains("compatible", error.Message);
        Assert.False(File.Exists(fixture.Marker));
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == fixture.AssemblyName);
        return error;
    }

    private sealed class PluginFixture : IDisposable
    {
        private static readonly Lazy<MetadataReference[]> FrameworkReferences = new(() =>
            FrozenSdkConsumerFixture.FrameworkReferencePaths.Select(path => MetadataReference.CreateFromFile(path)).ToArray());

        internal PluginFixture(string? extraReference = null, string? privateVersion = null, bool transitive = false,
            bool nativeImport = false, bool wrongContract = false,
            string framework = ".NETCoreApp,Version=v10.0", bool ambiguous = false, bool bounds = false,
            bool valueTypeEntry = false, bool auxiliaryValueType = false, string? minimumCompilerVersion = null,
            string id = "Acme.Probe", string? import = null, string declarations = "[], []")
        {
            Root = Path.Combine(Path.GetTempPath(), "retrosharp-preflight", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Root, "plugin", "net10.0"));
            AssemblyName = "AcmeProbe" + Guid.NewGuid().ToString("N");
            AssemblyPath = Path.Combine(Root, "plugin", "net10.0", AssemblyName + ".dll");
            ManifestPath = Path.Combine(Root, "retrosharp-package.json");
            Marker = Path.Combine(Root, "executed.txt");
            var references = FrameworkReferences.Value.ToList();
            references.Add(wrongContract ? MetadataReference.CreateFromImage(Compile("RetroSharp.Sdk.Plugin.Abstractions", """
                [assembly: System.Reflection.AssemblyVersion("9.0.0.0")]
                namespace RetroSharp.Sdk.Plugin {
                    public class SdkPluginDescriptor { }
                    public interface ISdkPluginEntryPoint { SdkPluginDescriptor CreateDescriptor(); }
                }
                """, FrameworkReferences.Value)) : MetadataReference.CreateFromFile(typeof(ISdkPluginEntryPoint).Assembly.Location));
            if (extraReference is not null)
            {
                var dependencyReferences = FrameworkReferences.Value.ToList();
                if (transitive)
                {
                    var transitiveBytes = Compile("Acme.Transitive", "public static class Transitive { public static string Value => \"transitive-\"; }", FrameworkReferences.Value);
                    File.WriteAllBytes(Path.Combine(Root, "plugin", "net10.0", "Acme.Transitive.dll"), transitiveBytes);
                    dependencyReferences.Add(MetadataReference.CreateFromImage(transitiveBytes));
                }
                var dependencySource = privateVersion is null ? "public class Dependency { }" :
                    $"[assembly: System.Reflection.AssemblyVersion(\"{privateVersion}\")] public class Dependency {{ public static string Value => {(transitive ? "Transitive.Value + " : "") }\"{privateVersion}\"; }}";
                var dependency = Compile(extraReference, dependencySource, dependencyReferences);
                references.Add(MetadataReference.CreateFromImage(dependency));
                if (privateVersion is not null)
                    File.WriteAllBytes(Path.Combine(Root, "plugin", "net10.0", extraReference + ".dll"), dependency);
            }
            var bound = bounds ? JsonSerializer.Serialize(SdkPluginPackage.HostCompilerVersion) : "null";
            var descriptor = wrongContract ? "return null!;" : $$"""
                return new SdkPluginDescriptor("{{id}}", "1.0.0", SdkPluginDescriptor.StaticCompilerAbi,
                    new SdkPluginSourcePackageDescriptor("{{import ?? id}}", "void probe() { }"), {{declarations}},
                    Capabilities: [], Validators: [], TargetLoweringHooks: [],
                    Compatibility: new SdkPluginCompatibilityDescriptor({{bound}}, {{bound}}));
                """;
            var source = $$"""
                using System.IO;
                using RetroSharp.Sdk.Plugin;
                [assembly: System.Runtime.Versioning.TargetFramework({{JsonSerializer.Serialize(framework)}})]
                namespace Acme {
                    public static class Sentinel {
                        public static void Mark(string value) => File.AppendAllText({{JsonSerializer.Serialize(Marker)}}, value + "\n");
                        [System.Runtime.CompilerServices.ModuleInitializer]
                        public static void Initialize() => Mark("module");
                    }
                    {{(nativeImport ? "public static class NativeCall { [System.Runtime.InteropServices.DllImport(\"missing-native\")] public static extern int Invoke(); }" : "")}}
                    public {{(valueTypeEntry ? "struct" : "class")}} Entry : ISdkPluginEntryPoint {
                        static Entry() => Sentinel.Mark("static");
                        public Entry() => Sentinel.Mark("constructor");
                        {{(extraReference is null ? "" : "public Dependency? ReferencedDependency { get; }")}}
                        public SdkPluginDescriptor CreateDescriptor() {
                            Sentinel.Mark("factory");
                            {{(privateVersion is null ? "" : "Sentinel.Mark(Dependency.Value);")}}
                            {{descriptor}}
                        }
                    }
                    {{(ambiguous ? "public class Second : Entry { }" : "")}}
                    {{(auxiliaryValueType ? """
                    public struct AuxiliaryEntry : ISdkPluginEntryPoint {
                        static AuxiliaryEntry() => Sentinel.Mark("auxiliary-static");
                        public AuxiliaryEntry() => Sentinel.Mark("auxiliary-constructor");
                        public SdkPluginDescriptor CreateDescriptor() {
                            Sentinel.Mark("auxiliary-factory");
                            return null!;
                        }
                    }
                    """ : "")}}
                }
                """;
            File.WriteAllBytes(AssemblyPath, Compile(AssemblyName, source, references));
            Plugin = new JsonObject
            {
                ["assembly"] = $"plugin/net10.0/{AssemblyName}.dll",
                ["requiredContractVersion"] = SdkPluginPackage.HostContractVersion,
                ["requiredCompilerAbi"] = SdkPluginDescriptor.StaticCompilerAbi,
                ["targetFramework"] = "net10.0",
                ["entryPoint"] = "Acme.Entry",
                ["dependencies"] = new JsonArray(),
            };
            if (privateVersion is not null)
                ((JsonArray)Plugin["dependencies"]!).Add($"plugin/net10.0/{extraReference}.dll");
            if (transitive)
                ((JsonArray)Plugin["dependencies"]!).Add("plugin/net10.0/Acme.Transitive.dll");
            if (minimumCompilerVersion is not null)
                Plugin["minimumCompilerVersion"] = minimumCompilerVersion;
            if (bounds)
            {
                Plugin["minimumCompilerVersion"] = SdkPluginPackage.HostCompilerVersion;
                Plugin["maximumCompilerVersion"] = SdkPluginPackage.HostCompilerVersion;
            }
            Manifest = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["packageId"] = id,
                ["version"] = "1.0.0",
                ["kind"] = "sdk-plugin",
                ["libraryManifest"] = "retrosharp/retrosharp-library.json",
                ["plugin"] = Plugin,
            };
            Save();
        }

        internal string Root { get; }
        internal string AssemblyName { get; }
        internal string AssemblyPath { get; }
        internal string ManifestPath { get; }
        internal string Marker { get; }
        internal JsonObject Manifest { get; }
        internal JsonObject Plugin { get; }
        internal void Save() => File.WriteAllText(ManifestPath, Manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        internal void LoadHostHomonym(string version)
        {
            var source = $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")] public class Dependency {{ public static string Value => \"host\"; }}";
            var bytes = Compile("Acme.HostHomonym", source, FrameworkReferences.Value);
            using var stream = new MemoryStream(bytes, writable: false);
            AssemblyLoadContext.Default.LoadFromStream(stream);
        }
        internal void ReplacePrivateDependency(string name, string version)
        {
            var source = $"[assembly: System.Reflection.AssemblyVersion(\"{version}\")] public class Dependency {{ public static string Value => \"{version}\"; }}";
            File.WriteAllBytes(Path.Combine(Root, "plugin", "net10.0", name + ".dll"),
                Compile(name, source, FrameworkReferences.Value));
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);

        private static byte[] Compile(string name, string source, IEnumerable<MetadataReference> references)
        {
            var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return stream.ToArray();
        }
    }
}
