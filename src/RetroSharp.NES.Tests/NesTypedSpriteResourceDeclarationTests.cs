namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;
using static NesTestAssets;

public sealed class NesTypedSpriteResourceDeclarationTests
{
    [Fact]
    public void Typed_sprite_resource_declaration_materializes_on_nes()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        const string source = """
                              import RetroSharp.Portable2D;

                              SpriteAsset PlayerRun = Sprite.Asset("marker.png");

                              void Main()
                              {
                                  Video.Init();
                                  i16 width = Sprite.Width(PlayerRun);
                                  Sprite.Draw(PlayerRun, width, 16, 0);
                              }
                              """;

        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, baseDirectory, null, null, null).VideoProgram;
        var canonical = Assert.Single(Portable2DNesSpritePatterns.Of(program.ObjectPatterns).Assets);
        Assert.Same(canonical.Value, Portable2DNesSpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName["PlayerRun"]);
    }

    [Fact]
    public void Post_bind_guard_rejects_noncanonical_references_and_reintroduced_factories()
    {
        var handle = new SdkResourceHandle(
            "theme",
            "music_asset",
            "MusicAsset",
            "RetroSharp.Portable2D",
            "function:Main/block");
        var factory = new SdkResourceFactoryContract(
            "music_asset",
            "Music.Asset",
            "MusicAsset",
            [new SdkResourceFactoryForm([])],
            "RetroSharp.Portable2D");
        var registry = SdkResourceDeclarationRegistry.Default
            .RegisterFactories([factory])
            .WithResourceHandles([handle]);
        var intrinsics = NesTarget.Intrinsics.WithSdkPlugins(new SdkPluginRegistry([Portable2DPlugin.Create()]));

        var rawReference = ParseProgram("void Main() { i16 value = theme; }");
        var rawException = Assert.Throws<CompilerDiagnosticException>(() => SdkCanonicalResourceGuard.Validate(
            rawReference,
            registry,
            intrinsics,
            validateTargetIntrinsicCalls: false));
        Assert.Equal(DiagnosticCodes.ResourceSymbolUse, rawException.Diagnostics[0].Code);
        Assert.Equal(
            "Post-bind resource guard found non-canonical reference to resource 'theme'.",
            rawException.Message);
        var rawSpan = rawException.Diagnostics[0].Location;
        Assert.Equal("theme", "void Main() { i16 value = theme; }".Substring(rawSpan.Start, rawSpan.Length));

        var canonicalReference = ParseProgram($"void Main() {{ i16 value = {handle.Symbol}; }}");
        var canonicalStorageException = Assert.Throws<InternalCompilerError>(() => SdkCanonicalResourceGuard.Validate(
            canonicalReference,
            registry,
            intrinsics,
            validateTargetIntrinsicCalls: false));
        Assert.Equal(
            "Post-bind resource guard found compile-time resource 'theme' outside a canonical AssetRef consumer.",
            canonicalStorageException.Message);

        var canonicalConsumer = ParseProgram($$"""
                                             [intrinsic("RetroSharp.Portable2D.MusicPlay")]
                                             extern void injected(i16 music);

                                             void Main()
                                             {
                                                 injected({{handle.Symbol}});
                                             }
                                             """);
        SdkCanonicalResourceGuard.Validate(
            canonicalConsumer,
            registry,
            intrinsics,
            validateTargetIntrinsicCalls: true);

        var reintroducedFactory = ParseProgram(
            "void Main() { MusicAsset late = Music.Asset(\"theme.vgm\"); }");
        var factoryException = Assert.Throws<InternalCompilerError>(() => SdkCanonicalResourceGuard.Validate(
            reintroducedFactory,
            registry,
            intrinsics,
            validateTargetIntrinsicCalls: false));
        Assert.Equal(
            "Post-bind resource guard found non-erased compile-time declaration 'late' from 'Music.Asset'.",
            factoryException.Message);

        var reintroducedQualifiedFactory = ParseProgram(
            "void Main() { Music.Asset(\"theme.vgm\"); }");
        var qualifiedFactoryException = Assert.Throws<InternalCompilerError>(() => SdkCanonicalResourceGuard.Validate(
            reintroducedQualifiedFactory,
            registry,
            intrinsics,
            validateTargetIntrinsicCalls: false));
        Assert.Equal(
            "Post-bind resource guard found reintroduced resource factory call 'Music.Asset'.",
            qualifiedFactoryException.Message);

        var reintroducedCall = ParseProgram(
            "[resource(\"music_asset\")] void Load(string path) { } void Main() { Load(\"theme.vgm\"); }");
        Assert.Throws<InternalCompilerError>(() => SdkCanonicalResourceGuard.Validate(
            reintroducedCall,
            SdkResourceDeclarationRegistry.Default.Register(Portable2DPlugin.Create()),
            intrinsics,
            validateTargetIntrinsicCalls: false));

        const string targetIntrinsic = """
                                       [intrinsic("RetroSharp.Portable2D.MusicPlay")]
                                       extern void injected(i16 music);

                                       void Main()
                                       {
                                           i16 late = 0;
                                           injected(late);
                                       }
                                       """;
        var targetException = Assert.Throws<CompilerDiagnosticException>(() => SdkCanonicalResourceGuard.Validate(
            ParseProgram(targetIntrinsic),
            registry,
            intrinsics,
            validateTargetIntrinsicCalls: true));
        Assert.Equal(DiagnosticCodes.ResourceSymbolUse, targetException.Diagnostics[0].Code);
        Assert.Equal(
            "Post-bind resource guard requires intrinsic 'RetroSharp.Portable2D.MusicPlay' AssetRef operands to use a canonical resource symbol; found runtime identifier 'late'.",
            targetException.Message);
        var targetSpan = targetException.Diagnostics[0].Location;
        Assert.Equal("late", targetIntrinsic.Substring(targetSpan.Start, targetSpan.Length));

        // A facade the factory's package writes over the intrinsic passes its parameter on.
        var packageFacade = new SourceFile("<sdk library RetroSharp.Portable2D>", """
                                     [intrinsic("RetroSharp.Portable2D.MusicPlay")]
                                     extern void injected(i16 music);

                                     void PlayFacade(i16 music)
                                     {
                                         injected(music);
                                     }

                                     void Main() { }
                                     """);
        SdkCanonicalResourceGuard.Validate(
            new RetroSharpParser().Parse(packageFacade).Value,
            SdkResourceDeclarationRegistry.Default
                .RegisterFactories([factory], new Dictionary<string, IReadOnlyCollection<SourceFile>> { ["RetroSharp.Portable2D"] = [packageFacade] })
                .WithResourceHandles([handle]),
            intrinsics,
            validateTargetIntrinsicCalls: true);

        var captureSource = ParseProgram("void Main() { i16 value = 0; }");
        var captureMain = Assert.Single(captureSource.Functions);
        var captured = new DeclarationSyntax(
            "i16",
            "captured",
            CSharpFunctionalExtensions.Maybe.From<ExpressionSyntax>(new IdentifierSyntax(handle.Symbol)));
        var capture = new TransientCaptureExpressionSyntax([captured], new ConstantSyntax("0"));
        var captureDeclaration = new DeclarationSyntax(
            "i16",
            "value",
            CSharpFunctionalExtensions.Maybe.From<ExpressionSyntax>(capture));
        var captureProgram = captureSource.With(functions:
        [
            new FunctionSyntax(
                captureMain.Type,
                captureMain.Name,
                captureMain.Parameters,
                new BlockSyntax([captureDeclaration])),
        ]);
        var captureException = Assert.Throws<InternalCompilerError>(() => SdkCanonicalResourceGuard.Validate(
            captureProgram,
            registry,
            intrinsics,
            validateTargetIntrinsicCalls: true));
        Assert.Equal(
            "Post-bind resource guard found compile-time resource 'theme' in transient capture 'captured'.",
            captureException.Message);
    }

    [Fact]
    public void Typed_sprite_resource_declaration_binding_uses_metadata_forms_roles_and_ranges()
    {
        var source = new RetroSharpParser().Parse(
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\", 8, 8, 2); void Main() { }");
        Assert.True(source.IsSuccess, source.IsFailure ? source.Error.Message : string.Empty);
        var bound = SdkResourceBinder.Bind(
            source.Value,
            SdkResourceDeclarationRegistry.Default.Register(Portable2DPlugin.Create()),
            Portable2DResources.Binders,
            LanguageFrontend.Bind(source.Value),
            baseDirectory: null, targetId: "nes");

        Assert.Equal(2, Assert.Single(bound.Resources.OfType<SdkPluginSpriteAssetResourceDeclaration>()).Descriptor.MaxPaletteSlots);
    }

    [Fact]
    public void Typed_sprite_resource_declaration_binding_uses_metadata_defaults_when_operand_is_omitted()
    {
        var source = new RetroSharpParser().Parse(
            "SpriteAsset PlayerRun = Sprite.Asset(\"marker.png\"); void Main() { }");
        Assert.True(source.IsSuccess, source.IsFailure ? source.Error.Message : string.Empty);
        var bound = SdkResourceBinder.Bind(
            source.Value,
            SdkResourceDeclarationRegistry.Default.Register(Portable2DPlugin.Create()),
            Portable2DResources.Binders,
            LanguageFrontend.Bind(source.Value),
            baseDirectory: null, targetId: "nes");

        Assert.Equal(2, Assert.Single(bound.Resources.OfType<SdkPluginSpriteAssetResourceDeclaration>()).Descriptor.MaxPaletteSlots);
    }

    public static TheoryData<string> ResourceNamespaceCollisions => new()
    {
        "SpriteAsset Shared = Sprite.Asset(\"marker.png\"); MusicAsset Shared = Music.Asset(\"theme.vgm\"); void Main() { }",
        "SpriteAsset Shared = Sprite.Asset(\"marker.png\"); AnimationClip Shared = Animation.Clip(0, 1); void Main() { }",
        "const Shared = 1; SpriteAsset Shared = Sprite.Asset(\"marker.png\"); void Main() { }",
    };

    [Theory]
    [MemberData(nameof(ResourceNamespaceCollisions))]
    public void Typed_sprite_resource_declaration_uses_one_global_resource_and_constant_namespace(string body)
    {
        var source = "import RetroSharp.Portable2D; " + body;

        var exception = DiagnosticAssert.ThrowsCode(
            () => Prepare(source, baseDirectory: null, NesTarget.Intrinsics, NesTarget.Capabilities),
            DiagnosticCodes.ResourceDeclaration);

        Assert.Equal("Resource symbol 'Shared' is declared more than once.", exception.Message);
    }

    // The binder's errors are born where the author wrote the construct that causes them, marked here with « »: a
    // declaration that repeats a name at the second declaration, an argument the factory cannot take at the argument,
    // a resource read as a value, or an identifier that takes the prefix of resource symbols, at the identifier.
    [Theory]
    [InlineData("SpriteAsset A = Sprite.Asset(\"m.png\");\n«SpriteAsset A = Sprite.Asset(\"m.png\");»\nvoid Main() { }", DiagnosticCodes.ResourceDeclaration)]
    [InlineData("MusicAsset Theme = Music.Asset(«7»);\nvoid Main() { }", DiagnosticCodes.SdkArgumentNotConstant)]
    [InlineData("SpriteAsset A = Sprite.Asset(\"m.png\");\nvoid Main() { u8 x = «A»; }", DiagnosticCodes.ResourceSymbolUse)]
    [InlineData("void Main() { u8 x = «__rs_resource_x»; }", DiagnosticCodes.ResourceSymbolUse)]
    public void A_resource_error_is_placed_on_the_construct_that_causes_it(string marked, string code)
    {
        var text = marked.Replace("«", "").Replace("»", "");
        var program = new RetroSharpParser().Parse(new SourceFile("game.rcs", text)).Value;
        var registry = SdkResourceDeclarationRegistry.Default.Register(Portable2DPlugin.Create());

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkResourceBinder.Bind(program, registry, Portable2DResources.Binders, LanguageFrontend.Bind(program), baseDirectory: null, targetId: "nes"));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(code, diagnostic.Code);
        Assert.Equal(marked.IndexOf('«'), diagnostic.Location.Start);
        Assert.Equal(marked.IndexOf('»') - marked.IndexOf('«') - 1, diagnostic.Location.Length);
    }

    // With no resource a block of Main may declare, a factory in a block names only the top-level declaration.
    [Fact]
    public void A_factory_in_a_block_names_no_block_local_type_when_no_resource_has_one()
    {
        var program = new RetroSharpParser().Parse("void Main() { AnimationClip run = Animation.Clip(0, 1); }").Value;
        var product = Portable2DPlugin.Create();
        var withoutBlockLocal = new SdkPluginDescriptor(product.Id, product.Version, product.RequiredCompilerAbi, product.SourcePackage,
            product.ResourceDeclarations.Select(resource => new SdkPluginResourceDeclarationDescriptor(resource.ResourceId, resource.Factory,
                resource.DeclarationType, resource.Forms, ConsumedResources: resource.ConsumedResources, Statement: resource.Statement)).ToArray(),
            product.Operations, product.Capabilities, product.Validators, product.TargetLoweringHooks, product.Compatibility);
        var registry = SdkResourceDeclarationRegistry.Default.Register(withoutBlockLocal);

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkResourceBinder.Bind(program, registry, Portable2DResources.Binders, LanguageFrontend.Bind(program), baseDirectory: null, targetId: "nes"));

        Assert.Equal(
            "Animation.Clip may only initialize a top-level AnimationClip resource declaration.",
            Assert.Single(error.Diagnostics).Message);
    }

    // A plugin declares the resource, but no compile-time library binds it: the declaration is refused at its factory.
    [Fact]
    public void A_resource_no_library_binds_is_refused_at_its_factory()
    {
        const string marked = "MusicAsset Theme = «Music.Asset(\"theme.vgz\")»;\nvoid Main() { }";
        var program = new RetroSharpParser().Parse(new SourceFile("game.rcs", marked.Replace("«", "").Replace("»", ""))).Value;
        var registry = SdkResourceDeclarationRegistry.Default.Register(Portable2DPlugin.Create());
        var binders = Portable2DResources.Binders
            .Where(binder => binder.Key != Portable2DPlugin.MusicAssetResourceId)
            .ToDictionary(binder => binder.Key, binder => binder.Value);

        var error = Assert.Throws<CompilerDiagnosticException>(() => SdkResourceBinder.Bind(program, registry, binders, LanguageFrontend.Bind(program), baseDirectory: null, targetId: "nes"));

        var diagnostic = Assert.Single(error.Diagnostics);
        Assert.Equal(DiagnosticCodes.ResourceDeclaration, diagnostic.Code);
        Assert.Equal(
            "Music.Asset declares resource 'music_asset', which no compile-time library binds: a plugin may declare a named resource only for a library that binds it.",
            diagnostic.Message);
        Assert.Equal(marked.IndexOf('«'), diagnostic.Location.Start);
        Assert.Equal(marked.IndexOf('»') - marked.IndexOf('«') - 1, diagnostic.Location.Length);
    }

    // A sprite asset that spans more palette slots than the target allows is refused at its declaration.
    [Fact]
    public void A_sprite_asset_spanning_more_palette_slots_than_the_target_allows_is_placed_on_its_declaration()
    {
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/cross-target-camera/assets/sprites/marker.png"));
        var capabilities = NesTarget.Capabilities with { Color = NesTarget.Capabilities.Color with { MaxPaletteSlotsPerSprite = 1 } };

        var error = DiagnosticAssert.ThrowsCode(
            () => Prepare("import RetroSharp.Portable2D; SpriteAsset Hero = Sprite.Asset(\"marker.png\", 8, 8, 2); void Main() { }", baseDirectory, NesTarget.Intrinsics, capabilities),
            DiagnosticCodes.ResourceFactoryArguments);

        var span = error.Diagnostics[0].Location;
        Assert.Equal("Sprite.Asset(\"marker.png\", 8, 8, 2)", span.Document!.Text.Substring(span.Start, span.Length));
    }

    private static PreparedTargetProgram Prepare(
        string source,
        string? baseDirectory,
        TargetIntrinsicCatalog intrinsics,
        RetroSharp.Sdk.CompilerModel.Target2DCapabilities capabilities) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(source, intrinsics, capabilities)
        {
            BaseDirectory = baseDirectory,
            BaseLibraryRegistry = Portable2DRegistry,
            PluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
        });

    private static ProgramSyntax ParseProgram(string source)
    {
        var parsed = new RetroSharpParser().Parse(source);
        Assert.True(parsed.IsSuccess, parsed.IsFailure ? parsed.Error.Message : string.Empty);
        return parsed.Value;
    }
}
