namespace RetroSharp.Cli.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugin.TestFixture;
using RetroSharp.Sdk.Plugin.TestFixture.Multiple;
using RetroSharp.Sdk.Plugins.Platformer2D;
using Xunit;

public sealed class SdkPluginAssemblyLoaderTests : IDisposable
{
    private readonly TemporaryDirectory fixtureWorkspace = TemporaryWorkspace();
    private string? fixturePath;

    public void Dispose() => fixtureWorkspace.Dispose();

    [Fact]
    public void Loader_resolves_a_relative_path_and_returns_the_fixture_descriptor()
    {
        var relativePath = Path.GetRelativePath(Environment.CurrentDirectory, FixturePath);

        var descriptor = SdkPluginAssemblyLoader.LoadDescriptor(relativePath);

        Assert.Equal(TestSdkPluginEntryPoint.PluginId, descriptor.Id);
    }

    [Fact]
    public void Loader_reports_a_missing_path()
    {
        var suppliedPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.dll");

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkPluginAssemblyLoader.LoadDescriptor(suppliedPath));

        Assert.Equal($"SDK plugin path '{suppliedPath}' does not exist.", error.Message);
    }

    [Fact]
    public void Loader_reports_a_path_no_file_can_have()
    {
        var suppliedPath = "plugin\0.dll";

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkPluginAssemblyLoader.LoadDescriptor(suppliedPath));

        Assert.Equal($"SDK plugin path '{suppliedPath}' is invalid.", error.Message);
    }

    [Fact]
    public void Loader_rejects_a_directory_passed_as_an_assembly()
    {
        using var workspace = TemporaryWorkspace();

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkPluginAssemblyLoader.LoadDescriptor(workspace.Path));

        Assert.Equal(
            $"SDK plugin path '{workspace.Path}' is a directory; expected a managed assembly file.",
            error.Message);
    }

    [Fact]
    public void Loader_reports_an_unreadable_file()
    {
        using var workspace = TemporaryWorkspace();
        var pluginPath = Path.Combine(workspace.Path, "locked.dll");
        File.Copy(FixturePath, pluginPath);
        using var locked = new FileStream(pluginPath, FileMode.Open, FileAccess.Read, FileShare.None);

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkPluginAssemblyLoader.LoadDescriptor(pluginPath));

        Assert.Equal($"SDK plugin path '{pluginPath}' could not be read.", error.Message);
    }

    [Fact]
    public void Loader_rejects_an_invalid_managed_assembly()
    {
        using var workspace = TemporaryWorkspace();
        var pluginPath = SdkPluginPackageFixture.Stage(workspace.Path, typeof(TestSdkPluginEntryPoint).Assembly.Location,
            TestSdkPluginEntryPoint.PluginId, "1.0.0-test", typeof(TestSdkPluginEntryPoint).FullName!);
        File.WriteAllText(pluginPath, "not a managed assembly");

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkPluginAssemblyLoader.LoadDescriptor(pluginPath));

        Assert.Contains("valid managed assembly", error.Message);
    }

    [Fact]
    public void Loader_requires_metadata_for_an_external_assembly()
    {
        var pluginPath = typeof(RetroSharp.Cli.CliRunner).Assembly.Location;

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkPluginAssemblyLoader.LoadDescriptor(pluginPath));

        Assert.Contains($"SDK plugin path '{pluginPath}' requires declarative metadata", error.Message);
    }

    [Fact]
    public void Loader_rejects_multiple_entry_points()
    {
        using var workspace = TemporaryWorkspace();
        var pluginPath = SdkPluginPackageFixture.Stage(workspace.Path, typeof(FirstSdkPluginEntryPoint).Assembly.Location,
            "Acme.Multiple", "1.0.0", typeof(FirstSdkPluginEntryPoint).FullName!);

        var error = Assert.Throws<InvalidOperationException>(() =>
            SdkPluginAssemblyLoader.LoadDescriptor(pluginPath));

        Assert.Contains("requires exactly one", error.Message);
        Assert.Contains("found 2", error.Message);
    }

    [Fact]
    public void Loader_hides_entry_point_construction_failures()
    {
        WithFixtureMode(TestSdkPluginMode.ConstructionFailure, () =>
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                SdkPluginAssemblyLoader.LoadDescriptor(FixturePath));

            Assert.Contains($"from path '{FixturePath}' could not be constructed.", error.Message);
            Assert.DoesNotContain("Deliberate", error.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Loader_hides_descriptor_creation_failures()
    {
        WithFixtureMode(TestSdkPluginMode.DescriptorFailure, () =>
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                SdkPluginAssemblyLoader.LoadDescriptor(FixturePath));

            Assert.Contains($"from path '{FixturePath}' failed to create a descriptor.", error.Message);
            Assert.DoesNotContain("Deliberate", error.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Loader_presents_a_descriptor_that_breaks_the_plugin_contract_as_an_internal_error()
    {
        WithFixtureMode(TestSdkPluginMode.DescriptorContractViolation, () =>
        {
            var error = Assert.Throws<InternalCompilerError>(() =>
                SdkPluginAssemblyLoader.LoadDescriptor(FixturePath));

            Assert.Contains($"from path '{FixturePath}' broke", error.Message);
            Assert.Contains("broke the plugin API's contract: Deliberate contract violation.", error.Message);
        });
    }

    [Fact]
    public void Loader_rejects_a_descriptor_abi_that_disagrees_with_metadata_before_registration()
    {
        WithFixtureMode(TestSdkPluginMode.IncompatibleCompilerAbi, () =>
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                SdkPluginAssemblyLoader.LoadDescriptor(FixturePath));

            Assert.Contains("SDK plugin 'RetroSharp.TestPlugin'", error.Message);
            Assert.Contains("Descriptor/metadata mismatch", error.Message);
            Assert.Contains("unsupported-test-abi", error.Message);
            Assert.Contains("sdk-plugin-static-v2", error.Message);
            Assert.Contains(FixturePath, error.Message);
        });
    }

    [Fact]
    public void Platformer2D_entry_point_returns_the_established_descriptor()
    {
        ISdkPluginEntryPoint entryPoint = new Platformer2DPluginEntryPoint();

        var descriptor = entryPoint.CreateDescriptor();

        Assert.Equal(Platformer2DPlugin.PluginId, descriptor.Id);
        Assert.Equal(SdkPluginDescriptor.StaticCompilerAbi, descriptor.RequiredCompilerAbi);
        Assert.Equal(Platformer2DPlugin.PluginId, descriptor.SourcePackage.ImportPath);
        Assert.Contains(
            descriptor.Operations,
            operation => operation.OperationId == Platformer2DPlugin.GroundProbeOperationId);
        Assert.Contains(
            descriptor.Capabilities,
            capability => capability.CapabilityId == Platformer2DPlugin.CollisionProbeCapabilityId);
    }

    [Fact]
    public void Resolver_inspects_every_path_before_constructing_the_merged_registry()
    {
        using var workspace = TemporaryWorkspace();
        var missingPath = Path.Combine(workspace.Path, "missing.dll");

        WithFixtureMode(TestSdkPluginMode.Success, () =>
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                SdkRegistryResolver.ResolvePlugins(
                [FixturePath, missingPath]));

            Assert.Equal($"SDK plugin path '{missingPath}' does not exist.", error.Message);
        });
    }

    [Fact]
    public void Production_cli_has_no_compiled_reference_to_the_fixture_plugin()
    {
        var fixtureAssemblyName = typeof(TestSdkPluginEntryPoint).Assembly.GetName().Name;
        var cliReferences = typeof(RetroSharp.Cli.CliRunner).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.DoesNotContain(fixtureAssemblyName, cliReferences);
    }

    private string FixturePath => fixturePath ??= SdkPluginPackageFixture.Stage(fixtureWorkspace.Path,
        typeof(TestSdkPluginEntryPoint).Assembly.Location, TestSdkPluginEntryPoint.PluginId,
        "1.0.0-test", typeof(TestSdkPluginEntryPoint).FullName!);

    private static void WithFixtureMode(TestSdkPluginMode mode, Action action)
    {
        TestSdkPluginFixture.Mode = mode;
        try
        {
            action();
        }
        finally
        {
            TestSdkPluginFixture.Mode = TestSdkPluginMode.Success;
        }
    }

    private static TemporaryDirectory TemporaryWorkspace()
    {
        var path = Path.Combine(Path.GetTempPath(), "retrosharp-plugin-loader-tests", Guid.NewGuid().ToString("N"));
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
