namespace RetroSharp.Sdk.Plugin.Abstractions.Tests;

using RetroSharp.Sdk.Plugin;
using Xunit;

public sealed class SdkPluginAuthorContractTests
{
    [Fact]
    public void Metadata_only_asset_importer_descriptor_remains_supported()
    {
        var importer = new SdkPluginAssetImporterDescriptor("RetroSharp.Platformer2D.Levels");

        Assert.Equal("RetroSharp.Platformer2D.Levels", importer.ResourceId);
        Assert.Null(importer.Import);
    }

    [Fact]
    public void Plugin_descriptor_rejects_duplicate_asset_importers()
    {
        var exception = Assert.Throws<SdkPluginContractException>(() => PlatformerPlugin(
        [
            new SdkPluginAssetImporterDescriptor("RetroSharp.Platformer2D.Levels"),
            new SdkPluginAssetImporterDescriptor("RetroSharp.Platformer2D.Levels", _ =>
                new SdkPluginAssetImportResult(string.Empty, [])),
        ]));

        Assert.Equal(
            "SDK plugin asset importer 'RetroSharp.Platformer2D.Levels' is declared more than once in plugin 'RetroSharp.Platformer2D'.",
            exception.Message);
    }

    [Fact]
    public void Plugin_descriptor_ids_must_be_namespaced_by_plugin_id()
    {
        var exception = Assert.Throws<SdkPluginContractException>(() =>
            new SdkPluginDescriptor(
                Id: "RetroSharp.Platformer2D",
                Version: "0.1.0",
                RequiredCompilerAbi: "sdk-plugin-static-v2",
                SourcePackage: SourcePackage(),
                ResourceDeclarations: [],
                Operations:
                [
                    new SdkPluginOperationDescriptor(
                        OperationId: "TouchProbe",
                        ReturnKind: SdkPluginReturnKind.Void,
                        RuntimeArity: 0,
                        CallKind: SdkPluginOperationCallKind.Statement,
                        CompileTimeOperands: [],
                        RequiredCapabilities: []),
                ],
                Capabilities:
                [
                    new SdkPluginCapabilityDescriptor("CollisionProbe"),
                ],
                Validators: [],
                TargetLoweringHooks: [],
                Compatibility: SdkPluginCompatibilityDescriptor.Unspecified));

        Assert.Equal("SDK plugin descriptor id 'TouchProbe' must be namespaced under plugin id 'RetroSharp.Platformer2D'.", exception.Message);
    }

    // A resource's id is the name its library's source gives it ([resource("collision_profile")]), which the plugin binds
    // and does not choose; every other descriptor id is the plugin's own, under its id.
    [Fact]
    public void A_plugin_declares_a_resource_under_the_id_its_library_gives_it()
    {
        var plugin = PlatformerPlugin(resourceId: "collision_profile");

        Assert.Equal("collision_profile", Assert.Single(plugin.ResourceDeclarations).ResourceId);
    }

    [Theory]
    [InlineData("operation")]
    [InlineData("required-capability")]
    [InlineData("capability")]
    [InlineData("asset-importer")]
    [InlineData("validator")]
    [InlineData("target-hook")]
    public void Portable2D_rejects_world_load_outside_resource_declarations(string descriptorKind)
    {
        var exception = Assert.Throws<SdkPluginContractException>(() => Portable2DPluginWithWorldLoad(descriptorKind));

        Assert.Equal(
            "SDK plugin descriptor id 'world_load' must be namespaced under plugin id 'RetroSharp.Portable2D'.",
            exception.Message);
    }

    [Fact]
    public void Plugin_descriptor_rejects_required_capability_that_is_not_declared()
    {
        var exception = Assert.Throws<SdkPluginContractException>(() =>
            new SdkPluginDescriptor(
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
                Capabilities: [],
                Validators: [],
                TargetLoweringHooks: [],
                Compatibility: SdkPluginCompatibilityDescriptor.Unspecified));

        Assert.Equal(
            "SDK plugin operation 'RetroSharp.Platformer2D.TouchProbe' requires capability 'RetroSharp.Platformer2D.CollisionProbe', which plugin 'RetroSharp.Platformer2D' does not declare.",
            exception.Message);
    }

    [Fact]
    public void Asset_import_contract_defensively_copies_input_and_output_bytes()
    {
        var contextBytes = new byte[] { 3, 4 };
        var context = new SdkPluginAssetImportContext(
            "RetroSharp.Platformer2D.Levels",
            "levels",
            "assets/levels.sok",
            "/project/assets/levels.sok",
            contextBytes);
        contextBytes[0] = 9;
        var contextCopy = context.Bytes;
        contextCopy[1] = 9;

        var tableBytes = new byte[] { 5, 6 };
        var table = new SdkPluginAssetImportTable("lookup", tableBytes);
        tableBytes[0] = 9;
        var tableCopy = table.Bytes;
        tableCopy[1] = 9;

        Assert.Equal([3, 4], context.Bytes);
        Assert.Equal([5, 6], table.Bytes);
    }

    [Fact]
    public void Linked_output_defensively_copies_regions_and_symbols_and_validates_inputs()
    {
        var wram = new SdkPluginMemoryRegion("WRAM", 0xC000, 0x2000);
        var regions = new List<SdkPluginMemoryRegion> { wram };
        var symbols = new Dictionary<string, ushort> { ["hero.hp"] = 0xC000 };
        var linked = new SdkPluginLinkedOutput("gb", "game.gb", regions, symbols);
        regions.Clear();
        symbols["hero.hp"] = 0xC100;
        symbols["extra"] = 0xC200;

        Assert.Equal("gb", linked.TargetId);
        Assert.Equal("game.gb", linked.RomFileName);
        Assert.Equal([wram], linked.Regions);
        Assert.True(wram.Contains(0xC000));
        Assert.True(wram.Contains(0xDFFF));
        Assert.False(wram.Contains(0xBFFF));
        Assert.False(wram.Contains(0xE000));
        Assert.Single(linked.Symbols);
        Assert.Equal((ushort)0xC000, linked.Symbols["hero.hp"]);

        Assert.Throws<ArgumentException>(() => new SdkPluginMemoryRegion(" ", 0xC000, 0x2000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SdkPluginMemoryRegion("WRAM", 0xC000, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SdkPluginMemoryRegion("WRAM", 0xF000, 0x2000));
        Assert.Throws<ArgumentException>(() => new SdkPluginLinkedOutput(" ", "game.gb", [wram], symbols));
        Assert.Throws<ArgumentException>(() => new SdkPluginLinkedOutput("gb", " ", [wram], symbols));
        Assert.Throws<ArgumentNullException>(() => new SdkPluginLinkedOutput("gb", "game.gb", null!, symbols));
        Assert.Throws<ArgumentNullException>(() => new SdkPluginLinkedOutput("gb", "game.gb", [wram], null!));

        var foreign = new SdkPluginTrackedStorage(new SdkPluginFieldPath(
            new SdkPluginSymbol(SdkPluginSymbolKind.Field, "hp", "", () => throw new NotSupportedException()),
            [],
            false));
        Assert.Throws<ArgumentNullException>(() => linked.Resolve(null!));
        Assert.Throws<SdkPluginContractException>(() => linked.Resolve(foreign));
    }

    [Theory]
    [InlineData(".meta.json")]
    [InlineData(".info.txt")]
    [InlineData(".v2_map.json")]
    public void Program_analysis_accepts_safe_sidecar_suffixes(string suffix)
    {
        string? recorded = null;
        var analysis = EmptyAnalysis((declaredSuffix, _) => recorded = declaredSuffix);

        analysis.DeclareSidecar(suffix, _ => SdkPluginSidecar.OfText("{}"));

        Assert.Equal(suffix, recorded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" .json")]
    [InlineData(".json ")]
    [InlineData("meta.json")]
    [InlineData("-info.txt")]
    [InlineData("../escape.json")]
    [InlineData(".sub/file.json")]
    [InlineData(".sub\\file.json")]
    [InlineData(".a..b.json")]
    [InlineData(".")]
    [InlineData(".json.")]
    [InlineData(".:stream")]
    [InlineData(".bad*name.json")]
    [InlineData(".bad?name.json")]
    [InlineData(".bad\0name.json")]
    public void Program_analysis_rejects_unsafe_sidecar_suffixes(string suffix)
    {
        var analysis = EmptyAnalysis((_, _) => { });

        Assert.Throws<SdkPluginContractException>(() => analysis.DeclareSidecar(suffix, _ => SdkPluginSidecar.OfText("{}")));
    }

    [Fact]
    public void Integer_result_target_port_restricts_bool_operations_to_byte_emission()
    {
        byte? emitted = null;
        var port = new SdkPluginIntegerResultTargetPort(value => emitted = value, _ => { });

        var narrowed = port.For(SdkPluginReturnKind.Bool);

        Assert.True(narrowed.SupportsByte);
        Assert.False(narrowed.SupportsWord);
        narrowed.EmitByte(1);
        Assert.Equal((byte)1, emitted);
        Assert.Throws<NotSupportedException>(() => new SdkPluginIntegerResultTargetPort().Require(SdkPluginReturnKind.Bool));
    }

    [Fact]
    public void Program_analysis_rejects_null_sidecar_renderer()
    {
        var analysis = EmptyAnalysis((_, _) => { });

        Assert.Throws<SdkPluginContractException>(() => analysis.DeclareSidecar(".meta.json", null!));
    }

    [Fact]
    public void Program_analysis_rejects_null_tracked_storage_place()
    {
        var analysis = EmptyAnalysis((_, _) => { });
        var dummySymbol = new SdkPluginSymbol(SdkPluginSymbolKind.Field, "hp", "", () => throw new NotSupportedException());

        Assert.Throws<SdkPluginContractException>(() => analysis.TrackStorage(null!));
        Assert.Throws<SdkPluginContractException>(() => analysis.TrackStorage(new SdkPluginFieldPath(null!, [], false)));
        Assert.Throws<SdkPluginContractException>(() => analysis.TrackStorage(new SdkPluginFieldPath(dummySymbol, null!, false)));
    }

    private static SdkPluginProgramAnalysis EmptyAnalysis(Action<string, Func<SdkPluginLinkedOutput, SdkPluginSidecar>> declareSidecar) => new(
        () => throw new NotSupportedException(),
        (_, _) => { },
        (_, _) => { },
        (_, _, _, _) => { },
        (_, _) => 0,
        (_, _, _, _) => { },
        (_, _) => { },
        _ => throw new NotSupportedException(),
        _ => 0,
        (_, _) => { },
        (_, _) => { },
        (_, _) => { },
        place => new SdkPluginTrackedStorage(place),
        declareSidecar,
        (_, _, _) => { },
        _ => null);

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

    private static SdkPluginDescriptor Portable2DPlugin(
        IReadOnlyList<SdkPluginResourceDeclarationDescriptor>? resourceDeclarations = null,
        IReadOnlyList<SdkPluginOperationDescriptor>? operations = null,
        IReadOnlyList<SdkPluginCapabilityDescriptor>? capabilities = null,
        IReadOnlyList<SdkPluginAssetImporterDescriptor>? assetImporters = null,
        IReadOnlyList<SdkPluginValidatorDescriptor>? validators = null,
        IReadOnlyList<SdkPluginTargetLoweringDescriptor>? targetLoweringHooks = null)
    {
        return new SdkPluginDescriptor(
            Id: "RetroSharp.Portable2D",
            Version: "0.1.0",
            RequiredCompilerAbi: "sdk-plugin-static-v2",
            SourcePackage: new SdkPluginSourcePackageDescriptor("RetroSharp.Portable2D", "const __retrosharp_portable2d = 1;\n"),
            ResourceDeclarations: resourceDeclarations ?? [],
            Operations: operations ?? [],
            Capabilities: capabilities ?? [],
            Validators: validators ?? [],
            TargetLoweringHooks: targetLoweringHooks ?? [],
            Compatibility: SdkPluginCompatibilityDescriptor.Unspecified,
            AssetImporters: assetImporters);
    }

    private static SdkPluginDescriptor Portable2DPluginWithWorldLoad(string descriptorKind)
    {
        return descriptorKind switch
        {
            "operation" => Portable2DPlugin(operations: [Operation("world_load")]),
            "required-capability" => Portable2DPlugin(operations: [Operation("RetroSharp.Portable2D.Operation", ["world_load"])]),
            "capability" => Portable2DPlugin(capabilities: [new SdkPluginCapabilityDescriptor("world_load")]),
            "asset-importer" => Portable2DPlugin(assetImporters: [new SdkPluginAssetImporterDescriptor("world_load")]),
            "validator" => Portable2DPlugin(validators: [new SdkPluginValidatorDescriptor("world_load", _ => { })]),
            "target-hook" => Portable2DPlugin(
                operations: [Operation("RetroSharp.Portable2D.Operation")],
                targetLoweringHooks: [new SdkPluginTargetLoweringDescriptor("gb", "world_load", _ => { })]),
            _ => throw new ArgumentOutOfRangeException(nameof(descriptorKind)),
        };
    }

    private static SdkPluginOperationDescriptor Operation(string operationId, IReadOnlyList<string>? requiredCapabilities = null)
    {
        return new SdkPluginOperationDescriptor(
            operationId,
            SdkPluginReturnKind.Void,
            RuntimeArity: 0,
            SdkPluginOperationCallKind.Statement,
            CompileTimeOperands: [],
            RequiredCapabilities: requiredCapabilities ?? []);
    }

    private static SdkPluginSourcePackageDescriptor SourcePackage()
    {
        return new SdkPluginSourcePackageDescriptor(
            ImportPath: "RetroSharp.Platformer2D",
            Source: "const __retrosharp_platformer2d = 1;\n");
    }
}
