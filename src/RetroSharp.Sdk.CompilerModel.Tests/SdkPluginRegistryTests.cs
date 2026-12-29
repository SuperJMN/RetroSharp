namespace RetroSharp.Sdk.CompilerModel.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginRegistryTests
{
    private const string ExternDeclaration = "extern void platformer_touch_probe();";

    // The extern function the author's program declares, where the catalog reports what it cannot resolve.
    private static readonly SourceSpan Extern = new(new SourceFile("game.rcs", ExternDeclaration), 0, ExternDeclaration.Length);

    [Fact]
    public void Registry_registers_static_plugin_descriptors_in_process()
    {
        var plugin = PlatformerPlugin();

        var registry = SdkPluginRegistry.Empty.Register(plugin);

        Assert.True(registry.TryResolve("RetroSharp.Platformer2D", out var resolved));
        Assert.Same(plugin, resolved);
        Assert.Equal("0.1.0", resolved.Version);
        Assert.Equal("sdk-plugin-static-v2", resolved.RequiredCompilerAbi);
        Assert.Equal("RetroSharp.Platformer2D", resolved.SourcePackage.ImportPath);
        Assert.Contains(resolved.ResourceDeclarations, descriptor => descriptor.ResourceId == "RetroSharp.Platformer2D.CollisionProfile");
        Assert.Contains(resolved.Operations, descriptor => descriptor.OperationId == "RetroSharp.Platformer2D.TouchProbe");
        Assert.Contains(resolved.Capabilities, descriptor => descriptor.CapabilityId == "RetroSharp.Platformer2D.CollisionProbe");
        Assert.Empty(resolved.AssetImporters);
        Assert.Contains(resolved.Validators, descriptor => descriptor.FeatureId == "RetroSharp.Platformer2D.TouchProbe");
        Assert.Contains(resolved.TargetLoweringHooks, descriptor => descriptor.TargetId == "gb");
    }

    [Fact]
    public void Resource_declaration_registry_resolves_a_plugin_resource_with_its_plugin()
    {
        var registry = SdkResourceDeclarationRegistry.Default.Register(PlatformerPlugin());

        Assert.True(registry.TryResolve("RetroSharp.Platformer2D.CollisionProfile", out var resource));
        Assert.Equal("RetroSharp.Platformer2D", resource.PluginId);
        Assert.Equal("RetroSharp.Platformer2D.CollisionProfile", resource.Declaration.ResourceId);
    }

    [Fact]
    public void Resource_declaration_registry_rejects_a_duplicate_product_raw_palette_registration()
    {
        var product = new SdkPluginDescriptor(
            "RetroSharp.Portable2D",
            "1.0",
            SdkPluginDescriptor.StaticCompilerAbi,
            new("RetroSharp.Portable2D", string.Empty),
            [new SdkPluginResourceDeclarationDescriptor("palette_set")],
            [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified);
        var registry = SdkResourceDeclarationRegistry.Default.Register(product);

        var exception = Assert.Throws<InternalCompilerError>(() => registry.Register(product));

        Assert.Equal("SDK plugin 'RetroSharp.Portable2D' declares the resource declaration 'palette_set' more than once.", exception.Message);
    }

    [Fact]
    public void Resource_declaration_registry_names_both_plugins_that_declare_the_same_resource()
    {
        SdkPluginDescriptor Plugin(string id) => new(
            id,
            "1.0",
            SdkPluginDescriptor.StaticCompilerAbi,
            new(id, string.Empty),
            [new SdkPluginResourceDeclarationDescriptor("Test.First.Resource")],
            [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified);
        var registry = SdkResourceDeclarationRegistry.Default.Register(Plugin("Test"));

        var exception = Assert.Throws<InternalCompilerError>(() => registry.Register(Plugin("Test.First")));

        Assert.Equal("SDK plugins 'Test' and 'Test.First' both declare the resource declaration 'Test.First.Resource'.", exception.Message);
    }

    [Fact]
    public void Duplicate_asset_importers_name_both_plugins()
    {
        SdkPluginDescriptor Plugin(string id) => new(
            id, "1.0", SdkPluginDescriptor.StaticCompilerAbi, new(id, string.Empty),
            [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified,
            AssetImporters: [new SdkPluginAssetImporterDescriptor("Test.First.Levels")]);
        var registry = SdkPluginRegistry.Empty.Register(Plugin("Test"));

        var exception = Assert.Throws<InternalCompilerError>(() => registry.Register(Plugin("Test.First")));

        Assert.Equal("SDK plugins 'Test' and 'Test.First' both declare the asset importer 'Test.First.Levels'.", exception.Message);
    }

    [Fact]
    public void Target_intrinsic_catalog_can_expose_plugin_operations_without_core_enum_cases()
    {
        var registry = SdkPluginRegistry.Empty.Register(PlatformerPlugin());
        var catalog = new TargetIntrinsicCatalog("gb", "Game Boy", [])
            .WithSdkPlugins(registry);

        var descriptor = catalog.Resolve("RetroSharp.Platformer2D.TouchProbe", "platformer_touch_probe", default);

        Assert.True(descriptor.IsPluginOperation);
        Assert.Equal("RetroSharp.Platformer2D.TouchProbe", descriptor.PluginOperation.OperationId);
        Assert.Null(descriptor.BuiltInOperation);
        Assert.Equal(TargetIntrinsicReturnKind.Void, descriptor.ReturnKind);
        Assert.Equal(0, descriptor.RuntimeArity);
        Assert.Contains("RetroSharp.Platformer2D.CollisionProbe", descriptor.RequiredPluginCapabilities);
    }

    [Fact]
    public void Target_intrinsic_catalog_reports_plugin_operations_missing_target_opt_in()
    {
        var registry = SdkPluginRegistry.Empty.Register(PlatformerPlugin());
        var catalog = new TargetIntrinsicCatalog("nes", "NES", [])
            .WithSdkPlugins(registry);

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            catalog.Resolve("RetroSharp.Platformer2D.TouchProbe", "platformer_touch_probe", Extern));

        Assert.Equal((DiagnosticCodes.ExternIntrinsicDeclaration, Extern), (exception.Diagnostics[0].Code, exception.Diagnostics[0].Location));

        Assert.Equal("Target 'nes' does not support SDK plugin feature 'RetroSharp.Platformer2D.TouchProbe' on extern function 'platformer_touch_probe'.", exception.Message);
    }

    [Fact]
    public void Target_intrinsic_catalog_reports_plugin_operation_missing_target_capability()
    {
        var registry = SdkPluginRegistry.Empty.Register(new SdkPluginDescriptor(
            Id: "RetroSharp.Platformer2D",
            Version: "0.1.0",
            RequiredCompilerAbi: "sdk-plugin-static-v2",
            SourcePackage: SourcePackage(),
            ResourceDeclarations: [],
            Operations:
            [
                new SdkPluginOperationDescriptor(
                    OperationId: "RetroSharp.Platformer2D.TouchProbe",
                    ReturnKind: SdkPluginReturnKind.Void,
                    RuntimeArity: 0,
                    CallKind: SdkPluginOperationCallKind.Statement,
                    CompileTimeOperands: [],
                    RequiredCapabilities: ["RetroSharp.Platformer2D.CollisionProbe"]),
            ],
            Capabilities:
            [
                new SdkPluginCapabilityDescriptor("RetroSharp.Platformer2D.CollisionProbe"),
            ],
            Validators: [],
            TargetLoweringHooks:
            [
                new SdkPluginTargetLoweringDescriptor("gb", "RetroSharp.Platformer2D.TouchProbe", _ => { }),
            ],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified));
        var catalog = new TargetIntrinsicCatalog("gb", "Game Boy", [])
            .WithSdkPlugins(registry);

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            catalog.Resolve("RetroSharp.Platformer2D.TouchProbe", "platformer_touch_probe", Extern));

        Assert.Equal((DiagnosticCodes.ExternIntrinsicDeclaration, Extern), (exception.Diagnostics[0].Code, exception.Diagnostics[0].Location));

        Assert.Equal(
            "Target 'gb' does not provide SDK plugin capability 'RetroSharp.Platformer2D.CollisionProbe' required by feature 'RetroSharp.Platformer2D.TouchProbe' on extern function 'platformer_touch_probe'.",
            exception.Message);
    }

    [Fact]
    public void Host_asset_request_defensively_copies_input_and_output_bytes()
    {
        var requestBytes = new byte[] { 1, 2 };
        var request = new SdkPluginAssetImportRequest(
            "RetroSharp.Platformer2D.Levels",
            "levels",
            "assets/levels.sok",
            "/project/assets/levels.sok",
            requestBytes);
        requestBytes[0] = 9;
        var requestCopy = request.Bytes;
        requestCopy[1] = 9;

        Assert.Equal([1, 2], request.Bytes);
    }

    [Fact]
    public void Registry_rejects_duplicate_plugin_ids()
    {
        var plugin = PlatformerPlugin();

        var exception = Assert.Throws<InternalCompilerError>(() => new SdkPluginRegistry([plugin, plugin]));

        Assert.Equal("SDK plugin 'RetroSharp.Platformer2D' is registered more than once.", exception.Message);
    }

    [Fact]
    public void Registry_rejects_incompatible_compiler_abi()
    {
        var plugin = new SdkPluginDescriptor(
            "Test.Plugin", "1.0", "unsupported", new("Test.Plugin", ""),
            [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified);

        var exception = Assert.Throws<InternalCompilerError>(() => new SdkPluginRegistry([plugin]));

        Assert.Equal(
            "SDK plugin 'Test.Plugin' requires compiler ABI 'unsupported', but this compiler supports 'sdk-plugin-static-v2'.",
            exception.Message);
    }

    [Fact]
    public void Registry_gives_each_type_the_storage_group_its_plugin_declares()
    {
        var registry = new SdkPluginRegistry(
        [
            DeclaringStorage("Test.First", new("Game.Shots.Pool", "bullet pool", SlotsField: "items")),
            DeclaringStorage("Test.Second", new("Game.Paths.Cache", "path cache")),
        ]);

        Assert.Equal(new UserStorageGroup("bullet pool", "items"), registry.StorageGroups["Game.Shots.Pool"]);
        Assert.Equal(new UserStorageGroup("path cache", null), registry.StorageGroups["Game.Paths.Cache"]);
    }

    [Fact]
    public void Registry_rejects_a_type_two_plugins_put_in_a_storage_group()
    {
        var exception = Assert.Throws<InternalCompilerError>(() => new SdkPluginRegistry(
        [
            DeclaringStorage("Test.First", new("Game.Actors.Pool", "pool", SlotsField: "slots")),
            DeclaringStorage("Test.Second", new("Game.Actors.Pool", "state")),
        ]));

        Assert.Equal("SDK plugins 'Test.First' and 'Test.Second' both declare the storage group of the type 'Game.Actors.Pool'.", exception.Message);
    }

    private static SdkPluginDescriptor DeclaringStorage(string id, SdkPluginStorageGroupDescriptor group) => new(
        id, "1.0", SdkPluginDescriptor.StaticCompilerAbi, new(id, ""),
        [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified,
        StorageGroups: [group]);

    private static SdkPluginDescriptor PlatformerPlugin(
        IReadOnlyList<SdkPluginAssetImporterDescriptor>? assetImporters = null,
        string resourceId = "RetroSharp.Platformer2D.CollisionProfile")
    {
        return new SdkPluginDescriptor(
            Id: "RetroSharp.Platformer2D",
            Version: "0.1.0",
            RequiredCompilerAbi: "sdk-plugin-static-v2",
            SourcePackage: SourcePackage(),
            ResourceDeclarations:
            [
                new SdkPluginResourceDeclarationDescriptor(resourceId),
            ],
            Operations:
            [
                new SdkPluginOperationDescriptor(
                    OperationId: "RetroSharp.Platformer2D.TouchProbe",
                    ReturnKind: SdkPluginReturnKind.Void,
                    RuntimeArity: 0,
                    CallKind: SdkPluginOperationCallKind.Statement,
                    CompileTimeOperands: [],
                    RequiredCapabilities: ["RetroSharp.Platformer2D.CollisionProbe"]),
            ],
            Capabilities:
            [
                new SdkPluginCapabilityDescriptor("RetroSharp.Platformer2D.CollisionProbe"),
            ],
            Validators:
            [
                new SdkPluginValidatorDescriptor("RetroSharp.Platformer2D.TouchProbe", _ => { }),
            ],
            TargetLoweringHooks:
            [
                new SdkPluginTargetLoweringDescriptor(
                    "gb",
                    "RetroSharp.Platformer2D.TouchProbe",
                    _ => { },
                    ProvidedCapabilities: ["RetroSharp.Platformer2D.CollisionProbe"]),
            ],
            Compatibility: new SdkPluginCompatibilityDescriptor(
                MinimumCompilerVersion: "0.0.0",
                MaximumCompilerVersion: null),
            AssetImporters: assetImporters);
    }

    private static SdkPluginSourcePackageDescriptor SourcePackage()
    {
        return new SdkPluginSourcePackageDescriptor(
            ImportPath: "RetroSharp.Platformer2D",
            Source: "const __retrosharp_platformer2d = 1;\n");
    }
}
