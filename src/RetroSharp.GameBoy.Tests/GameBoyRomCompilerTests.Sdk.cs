namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoyTestSupport;

public partial class GameBoyRomCompilerTests
{
    [Fact]
    public void Generic_default_registry_is_empty()
    {
        Assert.False(SdkLibraryRegistry.Default.TryResolve("RetroSharp.Portable2D", out _));
    }

    [Fact]
    public void Built_in_portable2d_sdk_is_a_manifest_backed_source_package()
    {
        var packageDirectory = TestRepository.Path("sdk/RetroSharp.Portable2D");
        var manifestPath = Path.Combine(packageDirectory, "retrosharp-library.json");
        var sourceRoot = Path.Combine(packageDirectory, "src");
        var registry = SdkLibraryRegistry.FromDirectories([packageDirectory]);

        Assert.True(File.Exists(manifestPath));
        Assert.True(Directory.Exists(sourceRoot));
        Assert.True(registry.TryResolve("RetroSharp.Portable2D", out var library));
        var sourceSet = library!.SourceSetForTarget(GameBoyTarget.Intrinsics);
        var plugin = Portable2DPlugin.Create();
        var factory = Assert.Single(
            plugin.ResourceDeclarations,
            contract => contract.ResourceId == Portable2DPlugin.SpriteAssetResourceId);
        Assert.Equal(Portable2DPlugin.SpriteAssetResourceId, factory.ResourceId);
        Assert.Equal("Sprite.Asset", factory.Factory);
        Assert.Equal("SpriteAsset", factory.DeclarationType);
        Assert.Equal("RetroSharp.Portable2D", plugin.SourcePackage.ImportPath);
        Assert.DoesNotContain(sourceSet.RequirementEffects, effect => effect.IntrinsicId == "animation_frame");
        var animationFrame = Assert.Single(plugin.Operations, operation => operation.OperationId == Portable2DPlugin.AnimationFrameOperationId);
        Assert.Equal(SdkPluginRequirementEffectKind.ImmutableAffinity, animationFrame.Effect.RequirementEffect!.Kind);
        Assert.Equal(new SdkPluginRequirementBinding("name", Portable2DPlugin.AnimationClipResourceId), Assert.Single(animationFrame.Effect.RequirementEffect.Bindings));
        Assert.Equal([1, 2, 3, 4, 8], factory.Forms.Select(form => form.Operands.Count));
        Assert.Equal(
            [
                (Portable2DPlugin.MusicPlayOperationId, SdkRequirementEffectKind.PersistentStart, "music"),
                (Portable2DPlugin.MusicStopOperationId, SdkRequirementEffectKind.PersistentStop, "music"),
                (Portable2DPlugin.SfxPlayOperationId, SdkRequirementEffectKind.PersistentStart, "sfx.active"),
                (Portable2DPlugin.SfxStopOperationId, SdkRequirementEffectKind.PersistentStop, "sfx.active"),
                (Portable2DPlugin.WorldAdvanceActivationOperationId, SdkRequirementEffectKind.PersistentAdvance, "world"),
                (Portable2DPlugin.WorldBeginActivateOperationId, SdkRequirementEffectKind.PersistentStart, "world"),
                (Portable2DPlugin.WorldIsActiveOperationId, SdkRequirementEffectKind.PersistentActive, "world"),
                (Portable2DPlugin.WorldTileFlagsAtOperationId, SdkRequirementEffectKind.ImmutableAffinity, null),
            ],
            sourceSet.RequirementEffects.Select(effect => (effect.IntrinsicId, effect.Kind, effect.Channel)));
        Assert.All(sourceSet.RequirementEffects, effect =>
        {
            Assert.Equal("RetroSharp.Portable2D", effect.PackageImportPath);
            Assert.NotNull(effect.Bindings);
        });
        var merged = SdkLibrarySource.Merge(
            GameBoyTarget.Intrinsics,
            SdkProjectSources.Plain([new PhysicalNamespaceSourceFile("main.rcs", "import RetroSharp.Portable2D; void Main() { }")]),
            registry);
        Assert.Equal(
            sourceSet.RequirementEffects.Select(effect =>
                (effect.PackageImportPath, effect.IntrinsicId, effect.Kind, effect.Channel,
                    Bindings: string.Join(",", effect.ValidatedBindings.Select(binding => $"{binding.ParameterName}:{binding.ResourceId}")))),
            merged.RequirementEffects.Select(effect =>
                (effect.PackageImportPath, effect.IntrinsicId, effect.Kind, effect.Channel,
                    Bindings: string.Join(",", effect.ValidatedBindings.Select(binding => $"{binding.ParameterName}:{binding.ResourceId}")))));
    }

    [Fact]
    public void Supported_external_resource_contract_keeps_its_package_identity()
    {
        var libraryRoot = WriteLibraryPackage(
            "Acme.Resources",
            "resources.rcs",
            "struct Resources { }",
            "gb");
        File.WriteAllText(
            Path.Combine(libraryRoot, "retrosharp-library.json"),
            """
            {
              "import": "Acme.Resources",
              "sources": [ "resources.rcs" ],
              "targets": [ "gb" ],
              "resourceFactories": [
                {
                  "resourceId": "music_asset",
                  "factory": "Resources.Asset",
                  "declarationType": "AcmeResource",
                  "forms": [
                    {
                      "operands": [ { "name": "path", "role": "assetPath" } ]
                    }
                  ]
                }
              ]
            }
            """);

        var registry = SdkLibraryRegistry.FromDirectories([libraryRoot]);

        Assert.True(registry.TryResolve("Acme.Resources", out var library));
        var contract = Assert.Single(library!.SourceSetForTarget(GameBoyTarget.Intrinsics).ResourceFactoryContracts);
        Assert.Equal("Acme.Resources", contract.PackageImportPath);
        Assert.Equal("music_asset", contract.ResourceId);
    }

    // A package declares factories for resources a loaded plugin declares; a resource none declares is refused where the
    // package names it.
    [Fact]
    public void A_package_resource_no_loaded_plugin_declares_is_refused_at_its_resource_function()
    {
        var package = WriteResourceFactoryPackage(
            "Acme.Gadgets",
            "static class Gadgets { static inline [resource(\"acme_gadget\")] void Load(string path) { } }",
            "acme_gadget",
            "Gadgets.Load");

        var error = DiagnosticAssert.ThrowsAt(
            () => PrepareWithPortable2D("import Acme.Gadgets; void Main() { }", package),
            DiagnosticCodes.ResourceDeclaration,
            "\"acme_gadget\"");

        Assert.Equal(
            "Unknown SDK resource declaration 'acme_gadget'. Use the id of a resource declaration the SDK or a loaded plugin provides.",
            error.Message);
    }

    // Another package's factory for a resource Portable2D declares and consumes (a print's font) stays its own: the
    // consumer binds the factory of its own package.
    [Fact]
    public void A_package_factory_for_a_resource_portable2d_consumes_leaves_the_consumer_its_own()
    {
        var package = WriteResourceFactoryPackage(
            "Acme.Fonts",
            "struct AcmeFonts { }",
            Portable2DPlugin.FontAssetResourceId,
            "AcmeFonts.Load");

        var prepared = PrepareWithPortable2D("import RetroSharp.Portable2D; import Acme.Fonts; void Main() { }", package);

        Assert.Empty(prepared.ResourceHandles);
    }

    private static string WriteResourceFactoryPackage(string importPath, string source, string resourceId, string factory)
    {
        var package = WriteLibraryPackage(importPath, "package.rcs", source, "gb");
        File.WriteAllText(
            Path.Combine(package, "retrosharp-library.json"),
            $$"""
            {
              "import": "{{importPath}}",
              "sources": [ "package.rcs" ],
              "targets": [ "gb" ],
              "resourceFactories": [
                {
                  "resourceId": "{{resourceId}}",
                  "factory": "{{factory}}",
                  "declarationType": "AcmeResource",
                  "forms": [ { "operands": [ { "name": "path", "role": "assetPath" } ] } ]
                }
              ]
            }
            """);
        return package;
    }

    private static PreparedTargetProgram PrepareWithPortable2D(string source, string package) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities)
        {
            BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories([TestRepository.Directory("sdk/RetroSharp.Portable2D"), package]),
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    [Fact]
    public void A_factory_already_provided_by_the_package_plugin_is_refused_at_the_manifest_name()
    {
        var package = WriteResourceFactoryPackage("RetroSharp.Portable2D", "struct Example { }",
            Portable2DPlugin.SpriteAssetResourceId, "Sprite.Asset");
        var error = DiagnosticAssert.ThrowsAt(() => TargetFrontendPreparation.Prepare(new FrontendRequest(
            "import RetroSharp.Portable2D; void Main() { }", GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities)
        {
            BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories([package]),
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        }), DiagnosticCodes.SdkLibraryManifestInvalid, "\"Sprite.Asset\"");

        Assert.Equal(Path.Combine(package, "retrosharp-library.json"), error.Diagnostics[0].Location.Document!.Path);
    }

    [Fact]
    public void An_import_two_library_manifests_declare_is_reported_at_the_second()
    {
        var first = WriteLibraryPackage("Acme.Twice", "first.rcs", "u8 First() { return 1; }");
        var second = WriteLibraryPackage("Acme.Twice", "second.rcs", "u8 Second() { return 2; }");

        var exception = DiagnosticAssert.ThrowsAt(() =>
            SdkLibraryRegistry.FromDirectories([first, second]), DiagnosticCodes.SdkCompositionConflict, "\"Acme.Twice\"");

        Assert.Equal(Path.Combine(second, "retrosharp-library.json"), exception.Diagnostics[0].Location.Document!.Path);
        Assert.Equal($"Library import 'Acme.Twice' is also declared by '{Path.Combine(first, "retrosharp-library.json")}'. Select one SDK product.",
            exception.Message);
    }

    [Fact]
    public void Requirement_effect_manifest_distinguishes_missing_bindings_from_an_explicit_empty_list()
    {
        const string effect = "{ \"intrinsicId\": \"music_play\", \"kind\": \"frameLocal\" }";
        var missing = WriteRequirementEffectPackage("Acme.Missing", effect);
        var missingException = DiagnosticAssert.ThrowsAt(() =>
            SdkLibraryRegistry.FromDirectories([missing]), DiagnosticCodes.SdkLibraryManifestInvalid, effect);
        Assert.Contains("Package 'Acme.Missing'", missingException.Message, StringComparison.Ordinal);
        Assert.Contains("must declare bindings", missingException.Message, StringComparison.Ordinal);

        var empty = WriteRequirementEffectPackage(
            "Acme.EmptyBindings",
            "{ \"intrinsicId\": \"music_play\", \"kind\": \"frameLocal\", \"bindings\": [] }");
        var registry = SdkLibraryRegistry.FromDirectories([empty]);
        Assert.True(registry.TryResolve("Acme.EmptyBindings", out var library));
        Assert.Empty(Assert.Single(library!.SourceSetForTarget(GameBoyTarget.Intrinsics).RequirementEffects).ValidatedBindings);
    }

    [Theory]
    [InlineData(
        "{ \"intrinsicId\": \"music_play\", \"kind\": \"frameLocal\", \"bindings\": [ { \"parameter\": \"\", \"resourceId\": \"music_asset\" } ] }",
        "empty or invalid", "{ \"parameter\": \"\", \"resourceId\": \"music_asset\" }")]
    [InlineData(
        "{ \"intrinsicId\": \"music_play\", \"kind\": \"frameLocal\", \"bindings\": [ { \"parameter\": \"resource\", \"resourceId\": \"music_asset\" }, { \"parameter\": \"resource\", \"resourceId\": \"other_asset\" } ] }",
        "more than once", "{ \"parameter\": \"resource\", \"resourceId\": \"other_asset\" }")]
    public void Requirement_effect_manifest_rejects_invalid_and_duplicate_bindings(
        string effect,
        string expected,
        string binding)
    {
        var package = WriteRequirementEffectPackage("Acme.InvalidBindings", effect);

        var exception = DiagnosticAssert.ThrowsAt(() =>
            SdkLibraryRegistry.FromDirectories([package]), DiagnosticCodes.SdkLibraryManifestInvalid, binding);

        Assert.Contains("Package 'Acme.InvalidBindings'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("operation 'music_play'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    // A binding names a factory of its own package, which the package's manifest or a loaded plugin of the package
    // declares; any other, an id a plugin declares for another package among them, is refused at the binding.
    [Theory]
    [InlineData("other_asset")]
    [InlineData("world_load")]
    public void A_requirement_binding_no_factory_of_its_package_declares_is_refused_at_the_binding(string resourceId)
    {
        var binding = $"{{ \"parameter\": \"resource\", \"resourceId\": \"{resourceId}\" }}";
        var package = WriteRequirementEffectPackage(
            "Acme.InvalidBindings",
            $"{{ \"intrinsicId\": \"music_play\", \"kind\": \"frameLocal\", \"bindings\": [ {binding} ] }}");

        var error = DiagnosticAssert.ThrowsAt(
            () => PrepareWithPortable2D("import Acme.InvalidBindings; void Main() { }", package),
            DiagnosticCodes.SdkLibraryManifestInvalid,
            binding);

        Assert.Equal(
            $"Package 'Acme.InvalidBindings' requirement effect operation 'music_play' parameter 'resource' binds resourceId '{resourceId}', "
            + "for which neither the package's manifest nor a loaded plugin of the package declares a factory. "
            + "Bind the resourceId of one of the package's factories.",
            error.Message);
    }

    [Theory]
    [InlineData("missing", "vblank_wait", """{ "parameter": "missing", "resourceId": "music_asset" }""", "binds unknown source parameter 'missing'")]
    [InlineData("resource", "unknown_intrinsic", "\"unknown_intrinsic\"", "operation 'unknown_intrinsic' is unknown")]
    public void Requirement_effect_package_boundary_rejects_unknown_parameter_and_intrinsic(
        string parameter,
        string intrinsicId,
        string located,
        string expected)
    {
        var package = WriteRequirementEffectPackage(
            "Acme.UnknownContract",
            $"{{ \"intrinsicId\": \"{intrinsicId}\", \"kind\": \"frameLocal\", \"bindings\": [ {{ \"parameter\": \"{parameter}\", \"resourceId\": \"music_asset\" }} ] }}",
            sourceIntrinsicId: "vblank_wait");

        var exception = DiagnosticAssert.ThrowsAt(() =>
            SdkLibraryRegistry.FromDirectories([package]), DiagnosticCodes.SdkLibraryManifestInvalid, located);

        Assert.Equal(Path.Combine(package, "retrosharp-library.json"), exception.Diagnostics[0].Location.Document!.Path);
        Assert.Contains("Package 'Acme.UnknownContract'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Requirement_effect_package_boundary_requires_exactly_one_extern_declaration()
    {
        var package = WriteRequirementEffectPackage(
            "Acme.DuplicateExtern",
            "{ \"intrinsicId\": \"music_play\", \"kind\": \"frameLocal\", \"bindings\": [] }");
        File.AppendAllText(
            Path.Combine(package, "package.rcs"),
            "[target(\"gb\")] [intrinsic(\"music_play\")] extern void duplicate(u8 resource);\n");

        var exception = DiagnosticAssert.ThrowsAt(() =>
            SdkLibraryRegistry.FromDirectories([package]), DiagnosticCodes.SdkLibraryManifestInvalid, "\"music_play\"");

        Assert.Contains("Package 'Acme.DuplicateExtern'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("exactly one source extern declaration; found 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_requirement_effect_provided_by_a_plugin_conflicts_at_the_manifest_operation()
    {
        const string operation = Portable2DPlugin.SpriteWidthOperationId;
        var package = WriteRequirementEffectPackage("Acme.Probe",
            $$"""{ "intrinsicId": "{{operation}}", "kind": "frameLocal", "bindings": [] }""", operation);
        var error = DiagnosticAssert.ThrowsAt(() => PrepareWithPortable2D("import Acme.Probe; void Main() { }", package),
            DiagnosticCodes.SdkCompositionConflict, $"\"{operation}\"");

        Assert.Equal(Path.Combine(package, "retrosharp-library.json"), error.Diagnostics[0].Location.Document!.Path);
    }

    [Theory]
    [InlineData("import RetroSharp.Portable2D;", "spriteId", "Remove the extra extern")]
    [InlineData("", "other", "spriteId")]
    public void An_extern_conflicting_with_a_plugin_effect_is_reported_at_the_written_declaration(
        string import, string parameter, string repair)
    {
        var declaration = $"[intrinsic(\"{Portable2DPlugin.SpriteWidthOperationId}\")] extern u8 Width(i16 {parameter});";
        var source = $"{import}\n{declaration}\nvoid Main() {{ }}";
        var error = DiagnosticAssert.Throws(() => TargetFrontendPreparation.Prepare(new FrontendRequest(
            source, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities)
        {
            BaseLibraryRegistry = Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        }), DiagnosticCodes.ExternIntrinsicDeclaration, source, declaration);

        Assert.Contains(repair, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_conflicting_requirement_effect_is_reported_in_the_second_manifest()
    {
        const string effect = """{ "intrinsicId": "music_play", "kind": "frameLocal", "bindings": [] }""";
        var first = WriteRequirementEffectPackage("Acme.One", effect);
        var second = WriteRequirementEffectPackage("Acme.Two", effect);
        var registry = SdkLibraryRegistry.FromDirectories([first, second]);

        var error = DiagnosticAssert.ThrowsAt(() => SdkLibrarySource.Merge(GameBoyTarget.Intrinsics,
            "import Acme.One; import Acme.Two; void Main() { }", registry),
            DiagnosticCodes.SdkCompositionConflict, "\"music_play\"");

        Assert.Equal(Path.Combine(second, "retrosharp-library.json"), error.Diagnostics[0].Location.Document!.Path);
        Assert.Contains("Acme.One", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Programmatic_library_rejects_contract_and_effect_package_identity_mismatches()
    {
        var contract = new SdkResourceFactoryContract(
            "music_asset",
            "Asset.Load",
            "MusicAsset",
            [new SdkResourceFactoryForm([new SdkResourceFactoryOperandContract("path", SdkResourceFactoryOperandRole.AssetPath)])],
            "Acme.Other");
        var contractLibrary = new SdkLibrary(
            "Acme.Programmatic",
            _ => SdkLibrarySourceSet.FromSource("Acme.Programmatic", "void Main() { }") with { ResourceFactoryContracts = [contract] });
        var contractException = Assert.Throws<InternalCompilerError>(() =>
            contractLibrary.SourceSetForTarget(GameBoyTarget.Intrinsics));
        Assert.Contains("mismatched package importPath 'Acme.Other'", contractException.Message, StringComparison.Ordinal);

        var effect = new SdkRequirementEffectMetadata(
            "music_play",
            SdkRequirementEffectKind.FrameLocal,
            "Acme.Other",
            []);
        var effectLibrary = new SdkLibrary(
            "Acme.Programmatic",
            _ => SdkLibrarySourceSet.FromSource("Acme.Programmatic", "void Main() { }") with { RequirementEffects = [effect] });
        var effectException = Assert.Throws<InternalCompilerError>(() =>
            effectLibrary.SourceSetForTarget(GameBoyTarget.Intrinsics));
        Assert.Contains("mismatched package importPath 'Acme.Other'", effectException.Message, StringComparison.Ordinal);
    }

    // A package's operation binds the resources of its own factory: another package's resource of the same id is refused.
    [Fact]
    public void A_resource_of_another_package_is_refused_by_an_operation_bound_to_its_own()
    {
        var left = WriteIdentityPackage("Acme.Left.Shared", Portable2DPlugin.WorldBeginActivateOperationId, "use_resource(scene);");
        var right = WriteIdentityPackage("Acme.Right.Shared", Portable2DPlugin.WorldIsActiveOperationId, "bool active = use_resource(scene);");

        var error = DiagnosticAssert.ThrowsAt(
            () => TargetFrontendPreparation.Prepare(new FrontendRequest(
                """
                import Acme.Left.Shared;
                import Acme.Right.Shared;
                SceneAsset Second = Acme.Right.Shared.Shared.Asset("shared.tmj");
                void Main() { Acme.Left.Shared.Shared.Use(Second); }
                """,
                GameBoyTarget.Intrinsics,
                GameBoyTarget.Capabilities)
            {
                BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories([left, right]),
                PluginRegistry = new SdkPluginRegistry([WorldLoadDeclaration()]),
            }),
            DiagnosticCodes.ResourceSymbolUse,
            "Second");

        Assert.Equal("Unknown SceneAsset resource 'Second'.", error.Message);
    }

    [Fact]
    public void A_parameter_forwarded_to_incompatible_consumers_is_reported_at_the_conflicting_argument()
    {
        var left = WriteIdentityPackage("Acme.Left.Shared", Portable2DPlugin.WorldBeginActivateOperationId, "use_resource(scene);");
        var right = WriteIdentityPackage("Acme.Right.Shared", Portable2DPlugin.WorldIsActiveOperationId, "bool active = use_resource(scene);");
        const string source = """
            import Acme.Left.Shared;
            import Acme.Right.Shared;
            void UseBoth(i16 level) { Acme.Left.Shared.Shared.Use(level); Acme.Right.Shared.Shared.Use(level); }
            void Main() { UseBoth(1); }
            """;

        var error = DiagnosticAssert.Throws(() => TargetFrontendPreparation.Prepare(new FrontendRequest(
            source, GameBoyTarget.Intrinsics, GameBoyTarget.Capabilities)
        {
            BaseLibraryRegistry = SdkLibraryRegistry.FromDirectories([left, right]),
            PluginRegistry = new SdkPluginRegistry([WorldLoadDeclaration()]),
        }), DiagnosticCodes.ResourceSymbolUse, source, "level");

        Assert.Equal(source.LastIndexOf("level", StringComparison.Ordinal), error.Diagnostics[0].Location.Start);
        Assert.Contains("separate parameters", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Package_identity_survives_manifests_imports_registry_and_binder_with_shared_basenames()
    {
        var left = WriteIdentityPackage(
            "Acme.Left.Shared",
            Portable2DPlugin.WorldBeginActivateOperationId,
            "use_resource(scene);");
        var right = WriteIdentityPackage(
            "Acme.Right.Shared",
            Portable2DPlugin.WorldIsActiveOperationId,
            "bool active = use_resource(scene);");
        var registry = SdkLibraryRegistry.FromDirectories([left, right]);
        Assert.True(registry.TryResolve("Acme.Left.Shared", out var leftLibrary));
        Assert.True(registry.TryResolve("Acme.Right.Shared", out var rightLibrary));
        var leftContract = Assert.Single(leftLibrary!.SourceSetForTarget(GameBoyTarget.Intrinsics).ResourceFactoryContracts);
        var rightContract = Assert.Single(rightLibrary!.SourceSetForTarget(GameBoyTarget.Intrinsics).ResourceFactoryContracts);
        Assert.Equal(leftContract.Factory, rightContract.Factory);
        Assert.Equal(leftContract.DeclarationType, rightContract.DeclarationType);
        Assert.Equal(leftContract.ResourceId, rightContract.ResourceId);

        // The program's camera description reads the sizes of its scenes (#3603), so the scene they name exists.
        var scenes = Directory.CreateTempSubdirectory("RetroSharp.GameBoy.Tests-").FullName;
        GameBoySceneTilesTests.WriteEmptyMap(scenes, "shared");
        var prepared = TargetFrontendPreparation.Prepare(new FrontendRequest(
            """
            import Acme.Left.Shared;
            import Acme.Right.Shared;
            SceneAsset First = Acme.Left.Shared.Shared.Asset("shared.tmj");
            SceneAsset Second = Acme.Right.Shared.Shared.Asset("shared.tmj");
            void Main() { Acme.Left.Shared.Shared.Use(First); Acme.Right.Shared.Shared.Use(Second); }
            """,
            GameBoyTarget.Intrinsics,
            GameBoyTarget.Capabilities)
        {
            BaseLibraryRegistry = registry,
            PluginRegistry = new SdkPluginRegistry([WorldLoadDeclaration()]),
            BaseDirectory = scenes,
        });

        Assert.Equal(
            ["Acme.Left.Shared", "Acme.Right.Shared"],
            prepared.ResourceHandles.Select(handle => handle.PackageImportPath).Order());
        Assert.Equal(2, prepared.ResourceHandles.Select(handle => handle.Symbol).Distinct().Count());
        Assert.All(prepared.ResourceHandles, handle => Assert.Equal("world_load", handle.ResourceId));
    }

    // world_load is Portable2D's resource: its plugin's declaration of it alone, without the analyzers that keep the
    // active-scene query the SDK's own, which the packages above call. Each package's factory for it stays its own.
    private static SdkPluginDescriptor WorldLoadDeclaration()
    {
        var product = Portable2DPlugin.Create();
        return new SdkPluginDescriptor(product.Id, product.Version, product.RequiredCompilerAbi, product.SourcePackage,
            product.ResourceDeclarations.Where(resource => resource.ResourceId == Portable2DPlugin.WorldAssetResourceId).ToArray(),
            product.Operations.Where(operation => operation.OperationId is Portable2DPlugin.WorldBeginActivateOperationId or Portable2DPlugin.WorldIsActiveOperationId).ToArray(),
            [], [],
            product.TargetLoweringHooks.Where(hook => hook.OperationId is Portable2DPlugin.WorldBeginActivateOperationId or Portable2DPlugin.WorldIsActiveOperationId).ToArray(),
            product.Compatibility);
    }

    private static string WriteIdentityPackage(
        string importPath,
        string intrinsicId,
        string intrinsicCall)
    {
        var externDeclaration = intrinsicId == Portable2DPlugin.WorldIsActiveOperationId ? "pure extern bool" : "extern void";
        var package = WriteLibraryPackage(
            importPath,
            "shared.rcs",
            $$"""
            [target("gb")]
            [intrinsic("{{intrinsicId}}")]
            {{externDeclaration}} use_resource(i16 scene);

            struct Shared
            {
                static inline [resource("world_load")] void Asset(string path) { }
                static inline void Use(i16 scene) { {{intrinsicCall}} }
            }
            """,
            "gb");
        File.WriteAllText(
            Path.Combine(package, "retrosharp-library.json"),
            $$"""
            {
              "importPath": "{{importPath}}",
              "targets": [ "gb" ],
              "namespaceMode": "physical",
              "rootNamespace": "{{importPath}}",
              "sourceRoot": ".",
              "sources": [ "shared.rcs" ],
              "resourceFactories": [
                {
                  "resourceId": "world_load",
                  "factory": "Shared.Asset",
                  "declarationType": "SceneAsset",
                  "forms": [
                    { "operands": [ { "name": "path", "role": "assetPath" } ] },
                    {
                      "operands": [
                        { "name": "path", "role": "assetPath" },
                        { "name": "maxPaletteSlots", "role": "paletteLimit", "default": 2, "min": 1, "max": 2 }
                      ]
                    }
                  ]
                }
              ],
              "requirementEffects": [
                {
                  "intrinsicId": "{{intrinsicId}}",
                  "kind": "frameLocal",
                  "bindings": [ { "parameter": "scene", "resourceId": "world_load" } ]
                }
              ]
            }
            """);
        return package;
    }

    private static string WriteRequirementEffectPackage(
        string importPath,
        string effect,
        string sourceIntrinsicId = "music_play",
        string sourceParameters = "u8 x, u8 resource, u8 y")
    {
        var package = WriteLibraryPackage(
            importPath,
            "package.rcs",
            $$"""
            [target("gb")]
            [intrinsic("{{sourceIntrinsicId}}")]
            extern void consume({{sourceParameters}});
            """,
            "gb");
        File.WriteAllText(
            Path.Combine(package, "retrosharp-library.json"),
            $$"""
            {
              "importPath": "{{importPath}}",
              "targets": [ "gb" ],
              "sources": [ "package.rcs" ],
              "resourceFactories": [
                {
                  "resourceId": "music_asset",
                  "factory": "Asset.Load",
                  "declarationType": "MusicAsset",
                  "forms": [ { "operands": [ { "name": "path", "role": "assetPath" } ] } ]
                }
              ],
              "requirementEffects": [ {{effect}} ]
            }
            """);
        return package;
    }

    [Fact]
    public void Built_in_portable2d_sdk_declares_resource_facades_as_package_contracts()
    {
        var plugin = Portable2DPlugin.Create();
        Assert.True(Portable2DRegistry.TryResolve(Portable2DTestLibrary.Import, out var library));
        var source = string.Concat(library!.SourceSetForTarget(GameBoyTarget.Intrinsics).Files.Select(file => file.Source));

        Assert.Contains(plugin.ResourceDeclarations, declaration => declaration.ResourceId == Portable2DPlugin.SpriteAssetResourceId);
        Assert.Contains(plugin.ResourceDeclarations, declaration => declaration.ResourceId == Portable2DPlugin.AnimationClipResourceId);
        Assert.Contains("[resource(\"world_load\")]", source, StringComparison.Ordinal);
        Assert.Contains("[resource(\"music_asset\")]", source, StringComparison.Ordinal);
        Assert.Contains("[resource(\"palette_background\")]", source, StringComparison.Ordinal);
        Assert.Contains("[resource(\"palette_sprite\")]", source, StringComparison.Ordinal);
        Assert.Contains("[resource(\"RetroSharp.Portable2D.AnimationClip\")]", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Imported_sdk_library_can_come_from_a_custom_registry()
    {
        var registry = new SdkLibraryRegistry(
        [
            new SdkLibrary(
                "Acme.Empty",
                _ => """
                     static class Video
                     {
                         static inline void WaitVBlank()
                         {
                         }
                     }

                     """)
        ]);
        const string source = """
                              import Acme.Empty;

                              void Main() {
                                  Video.WaitVBlank();
                              }
                              """;

        _ = ExplicitPortable2DTestHost.GameBoy.CompileSource(
            source,
            sdkLibraryRegistry: registry);
    }

    [Fact]
    public void Imported_sdk_library_can_come_from_a_local_manifest_directory()
    {
        var libraryRoot = WriteLibraryPackage(
            "Acme.Wait",
            "wait.rcs",
            """
            [target("gb")]
            [intrinsic("vblank_wait")]
            extern void acme_vblank_wait();

            static class AcmeWait
            {
                static inline void Tick()
                {
                    acme_vblank_wait();
                }
            }
            """,
            "gb");
        var registry = SdkLibraryRegistry.FromDirectories([libraryRoot]);
        const string imported = """
                                import Acme.Wait;

                                void Main() {
                                    AcmeWait.Tick();
                                }
                                """;
        const string direct = """
                              void Main() {
                                  Video.WaitVBlank();
                              }
                              """;

        Assert.False(registry.TryResolve("RetroSharp.Portable2D", out _));
        Assert.True(registry.TryResolve("Acme.Wait", out _));
        Assert.Equal(
            GameBoyRomCompiler.CompileSource(direct),
            GameBoyRomCompiler.CompileSource(
                imported,
                sdkLibraryRegistry: registry));
    }

    [Fact]
    public void Imported_sdk_library_manifest_rejects_unsupported_targets()
    {
        var libraryRoot = WriteLibraryPackage(
            "Acme.NesOnly",
            "nes-only.rcs",
            """
            static class NesOnly
            {
                static inline void Touch()
                {
                }
            }
            """,
            "nes");
        var registry = SdkLibraryRegistry.FromDirectories([libraryRoot]);
        const string source = """
                              import Acme.NesOnly;

                              void Main() {
                                  NesOnly.Touch();
                              }
                              """;

        var exception = DiagnosticAssert.Throws(
            () => GameBoyRomCompiler.CompileSource(source, sdkLibraryRegistry: registry),
            DiagnosticCodes.SdkTargetUnsupported,
            source,
            "import Acme.NesOnly;");

        Assert.Contains("Library 'Acme.NesOnly' does not support target 'gb'.", exception.Message, StringComparison.Ordinal);
        Assert.Contains("nes", exception.Message, StringComparison.Ordinal);
    }

}
