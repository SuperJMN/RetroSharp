namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// What the library prepared of a program for its own lowering on a target (ADR 0019).
/// </summary>
public sealed class Portable2DPreparedProgram
{
    internal Portable2DPreparedProgram(SpriteResidencyPlan spriteResidency, SdkWorldActivationProgram worldActivation, Sdk2DFrameRegionSummary frameRegions)
    {
        SpriteResidency = spriteResidency;
        WorldActivation = worldActivation;
        FrameRegions = frameRegions;
    }

    internal static Sdk2DFrameRegionSummary AnalyzeFrames(SdkProgramIndex programIndex, Target2DCapabilities capabilities, Sdk2DCollectionOptions options) =>
        programIndex.Main is { } main
            ? Portable2DAnalysis.AnalyzeFrameRegions(main.Block, programIndex.Functions, capabilities, options)
            : Sdk2DFrameRegionSummary.Empty;

    /// <summary>Reachable draws before target values are substituted, for placing patterns and palettes.</summary>
    public IReadOnlyList<SpriteDraw> ReachableOperations { get; internal init; } = [];

    /// <summary>The scenes the program activates and where (#4978), which the library's static setup compiles.</summary>
    public SdkWorldActivationProgram WorldActivation { get; }

    /// <summary>The displayed frames of <c>Main</c> (#4589), which the library's frame budgets read.</summary>
    public Sdk2DFrameRegionSummary FrameRegions { get; }

    /// <summary>Whole-program per-scene sprite residency plan and safe draw guards (#4569).</summary>
    public SpriteResidencyPlan SpriteResidency { get; }
}

/// <summary>Receives the final library plans before the target starts placing data.</summary>
public interface IPortable2DPreparation
{
    void Prepare(Portable2DPlans plans);
}

/// <summary>Library data shared by the layout attempts of one prepared program.</summary>
public sealed record Portable2DPlans(SdkStaticSetupPlan Setup, Portable2DPreparedProgram Program)
{
    public SdkRuntimeTilemapSets CellWrites(BlockSyntax main, ProgramFunctions functions, SdkResourceDeclarationRegistry resources) =>
        SdkRuntimeTilemapSets.Find(main, functions, resources, Setup.Hud);

    public SdkKeptCells KeptCells(Size2D screen, IEnumerable<(int Column, int Row)>? initial = null) =>
        SdkKeptCells.Of(Setup, screen, initial);
}

internal sealed class PreparedTargetProgram : IFrontendProgram
{
    public (SharedBodyPlan Plan, IReadOnlyList<SharedBodyChoice> Report) PlanSharedBodies(
        SdkProgramIndex index, SharedBodyCosts prices, SharedBodyRoom room, IEnumerable<string> romTables, int minimumSaving = 0) =>
        SdkSharedBodies.Plan(index, Capabilities, TargetIntrinsics, ResourceDeclarations, prices, room, romTables, minimumSaving);

    public void PrepareExtensions(IEnumerable<IMachineExtension> extensions)
    {
        foreach (var receiver in extensions.OfType<IPortable2DPreparation>())
        {
            receiver.Prepare(new Portable2DPlans(StaticSetupPlan, ForLibrary));
        }
    }

    internal PreparedTargetProgram(
        ProgramSyntax loweredProgram,
        SdkProgramIndex programIndex,
        SdkStaticSetupPlan staticSetupPlan,
        IReadOnlyDictionary<string, CompilerGeneratedRomTable> generatedRomTables,
        TargetIntrinsicCatalog targetIntrinsics,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlyList<SdkResourceHandle> resourceHandles,
        IReadOnlyList<SdkTypedResourceDeclaration> typedResources,
        SdkWorldActivationProgram worldActivationProgram,
        Target2DCapabilities capabilities,
        string? baseDirectory)
    {
        LoweredProgram = loweredProgram;
        ProgramIndex = programIndex;
        StaticSetupPlan = staticSetupPlan;
        GeneratedRomTables = generatedRomTables;
        TargetIntrinsics = targetIntrinsics;
        ResourceDeclarations = resourceDeclarations;
        ResourceHandles = resourceHandles;
        TypedResources = typedResources;
        WorldActivationProgram = worldActivationProgram;
        ResourceHandleResolver = new SdkResourceHandleResolver(resourceHandles);
        Capabilities = capabilities;
        BaseDirectory = baseDirectory;
    }

    public ProgramSyntax LoweredProgram { get; }

    public SdkProgramIndex ProgramIndex { get; }

    public SdkStaticSetupPlan StaticSetupPlan { get; }

    public IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables { get; }

    /// <summary>
    /// The ROM tables the analyzers of the kept run name for their libraries' machine extensions to fill from the
    /// target's import, whose names no other table of <see cref="GeneratedRomTables"/> takes.
    /// </summary>
    public IReadOnlyList<ImportedRomTable> ImportedRomTables { get; init; } = [];

    public TargetIntrinsicCatalog TargetIntrinsics { get; }

    public SdkResourceDeclarationRegistry ResourceDeclarations { get; }

    public IReadOnlyList<SdkResourceHandle> ResourceHandles { get; }

    public IReadOnlyList<SdkTypedResourceDeclaration> TypedResources { get; }

    public SdkWorldActivationProgram WorldActivationProgram { get; }

    public SdkResourceHandleResolver ResourceHandleResolver { get; }

    public Target2DCapabilities Capabilities { get; }

    public string? BaseDirectory { get; }

    /// <summary>The warnings of the authored program, each at the place that causes it, which each target reports with its own.</summary>
    public IReadOnlyList<Diagnostic> Warnings { get; init; } = [];

    /// <summary>Where the warnings that no line causes go: the declaration of the resource they are about, otherwise <c>Main</c>.</summary>
    public ProgramLocations Locations { get; init; } = ProgramLocations.None;

    /// <summary>The post-link sidecars declared by plugin analyzers in the kept analysis run.</summary>
    public IReadOnlyList<SdkDeclaredSidecar> Sidecars { get; init; } = [];

    /// <summary>Post-link resolver for static/global storage tracked by plugin analyzers in the kept run.</summary>
    public SdkTrackedStorageBindings TrackedStorage { get; init; } = SdkTrackedStorageBindings.Empty;

    /// <summary>One displayed-frame region summary of <c>Main</c>, shared by frame budgets, loop bands and sprite residency (#4589).</summary>
    internal Sdk2DFrameRegionSummary FrameRegions { get; init; } = Sdk2DFrameRegionSummary.Empty;

    /// <summary>Whole-program per-scene sprite residency plan and safe draw guards (#4569).</summary>
    public SpriteResidencyPlan SpriteResidency { get; init; } = SpriteResidencyPlan.Empty;

    /// <summary>What a target hands on to the library's own lowering without reading it.</summary>
    internal Portable2DPreparedProgram ForLibrary => new(SpriteResidency, WorldActivationProgram, FrameRegions) { ReachableOperations = ReachableSdkOperations };

    /// <summary>The program's camera init/set-position calls collected once after constant-branch pruning.</summary>
    public SdkCameraProgram CameraProgram { get; init; } = SdkCameraProgram.Empty;

    /// <summary>The program's collision queries collected once after constant-branch pruning.</summary>
    public SdkCollisionProgram CollisionProgram { get; init; } = SdkCollisionProgram.Empty;

    /// <summary>The program's reachable 2D operations (<c>SkipUnreachableStatements = true</c>), collected once for camera features.</summary>
    public IReadOnlyList<SpriteDraw> ReachableSdkOperations { get; init; } = [];

    /// <summary>The program's reachable camera init/set-position calls (<c>SkipUnreachableStatements = true</c>).</summary>
    public SdkCameraProgram ReachableCameraProgram { get; init; } = SdkCameraProgram.Empty;

    /// <summary>The program's reachable collision queries (<c>SkipUnreachableStatements = true</c>).</summary>
    public SdkCollisionProgram ReachableCollisionProgram { get; init; } = SdkCollisionProgram.Empty;

    /// <summary>
    /// Resolves calls to the <c>battery_ram_bytes</c> hardware intrinsic against <paramref name="bytes"/>,
    /// returning <see langword="this"/> unchanged when the program does not call it.
    /// </summary>
    public IFrontendProgram WithBatteryRamBytes(int bytes)
    {
        var resolved = BatteryRamWork.SubstituteSize(LoweredProgram, TargetIntrinsics, bytes);
        if (ReferenceEquals(resolved, LoweredProgram))
        {
            return this;
        }

        return new PreparedTargetProgram(
            resolved,
            ProgramIndex.WithProgram(resolved),
            StaticSetupPlan,
            GeneratedRomTables,
            TargetIntrinsics,
            ResourceDeclarations,
            ResourceHandles,
            TypedResources,
            WorldActivationProgram,
            Capabilities,
            BaseDirectory)
        {
            Warnings = Warnings,
            Locations = Locations,
            Sidecars = Sidecars,
            ImportedRomTables = ImportedRomTables,
            TrackedStorage = TrackedStorage,
            FrameRegions = FrameRegions,
            SpriteResidency = SpriteResidency,
            CameraProgram = CameraProgram,
            CollisionProgram = CollisionProgram,
            ReachableSdkOperations = ReachableSdkOperations,
            ReachableCameraProgram = ReachableCameraProgram,
            ReachableCollisionProgram = ReachableCollisionProgram,
        };
    }
}

internal static class TargetFrontendPreparation
{
    /// <summary>
    /// Prepares the program for the target of <paramref name="options"/>. A run decides two inputs it also reads, the
    /// outer counterpart of the constants the analyses settle over the bind (<see cref="SdkConstantRounds"/>). Whether
    /// the target draws its HUD with sprites, which the code reads as <c>Hud.UsesSprites</c> (#3375,
    /// <see cref="SdkHud.UsesSprites"/>), follows from its camera, known once it is lowered: the first run takes the
    /// value a camera that scrolls the map gives on the target. The tiles the program draws ([tile_name] arguments, collected
    /// tiles, <c>SdkStaticSetupPlan.WorldSetTileNames</c>) follow the code the analyses' constants select, and the
    /// analyses read each scene's animated tiles, those of drawn tiles included (#4945): the first run reads with none.
    /// When the first run decides another HUD value the program reads, or drawn tiles that animate other tiles of a map
    /// its analyses read, the preparation runs once more with the inputs it decided, which must then settle. A program
    /// whose camera scrolls the map only where Hud.UsesSprites is false never settles, an error at that camera.
    /// </summary>
    internal static PreparedTargetProgram Prepare(FrontendRequest options)
    {
        var targetId = options.BaseTargetIntrinsics.TargetId;
        var scrolling = options.Capabilities.ScrollsBackgroundWhole;
        var maps = new SdkPluginTiledMapReader(targetId, []);
        var (prepared, reads) = PrepareOnce(options, scrolling, maps);
        var hudSprites = reads ? prepared.StaticSetupPlan.Hud.UsesSprites : scrolling;
        var drawn = prepared.StaticSetupPlan.WorldSetTileNames;
        if (hudSprites != scrolling || !maps.Keeps(drawn))
        {
            maps = new SdkPluginTiledMapReader(targetId, drawn);
            (prepared, reads) = PrepareOnce(options, hudSprites, maps);
            if (reads && prepared.StaticSetupPlan.Hud.UsesSprites != hudSprites)
            {
                throw prepared.StaticSetupPlan.Hud.SpritesNeverSettle();
            }

            if (!maps.Keeps(prepared.StaticSetupPlan.WorldSetTileNames))
            {
                throw new InternalCompilerError("The tiles the program draws changed with the animated tiles its analyses read.");
            }
        }

        options.OnWarnings?.Invoke(prepared.Locations.Place(prepared.Warnings).ToArray());
        return prepared;
    }

    // One run of the preparation with the HUD drawn with sprites or not, and whether the program reads which
    // (Portable2DConstants.ReadsHudSprites): one that does not builds the same with either, and the targets read the HUD's
    // decision from the plan, so it needs no second run, which would double the time of most Master System builds. Its
    // analyses read maps with the reader of the run (maps).
    private static (PreparedTargetProgram Program, bool ReadsHudSprites) PrepareOnce(FrontendRequest options, bool hudSprites, SdkPluginTiledMapReader maps)
    {
        var pluginRegistry = options.PluginRegistry ?? SdkPluginRegistry.Empty;
        var targetIntrinsics = options.BaseTargetIntrinsics.WithSdkPlugins(pluginRegistry);
        if (options.InlineIntrinsicBytes is { Count: > 0 } inlineBytes)
        {
            targetIntrinsics = targetIntrinsics.WithInlineBytes(inlineBytes);
        }
        // The author's files, each read once, which the merge keeps as their trees.
        var project = options.Project.Read();
        var libraryRegistry = (options.BaseLibraryRegistry ?? SdkLibraryRegistry.Default).WithSdkPlugins(pluginRegistry);
        var resourceDeclarations = pluginRegistry.ResourceDeclarations;
        var importedAssets = SdkPluginAssetImportPreparation.Prepare(pluginRegistry, options.AssetImports);
        var projectImmutableData = ProjectImmutableDataPreparation.Prepare(options.ProjectImmutableData);
        // The author's files are trees of the program, with the generated asset code and each library file beside them.
        var mergedSource = SdkLibrarySource.Merge(
            targetIntrinsics,
            project,
            libraryRegistry,
            options.LibraryImports,
            SdkPluginAssetImportPreparation.GeneratedFiles(importedAssets));
        SdkExtensionPoints.CheckDeclarations(mergedSource.Program);
        var pluginRequirementEffects = pluginRegistry.Plugins.SelectMany(plugin => plugin.Operations
            .Where(operation => operation.Effect.RequirementEffect is not null)
            .Select(operation => new SdkRequirementEffectMetadata(
                operation.OperationId,
                operation.Effect.RequirementEffect!.Kind switch
                {
                    SdkPluginRequirementEffectKind.CompileTimeOnly => SdkRequirementEffectKind.CompileTimeOnly,
                    SdkPluginRequirementEffectKind.FrameLocal => SdkRequirementEffectKind.FrameLocal,
                    SdkPluginRequirementEffectKind.ImmutableAffinity => SdkRequirementEffectKind.ImmutableAffinity,
                    _ => throw new InternalCompilerError("Unsupported SDK plugin requirement effect."),
                },
                plugin.SourcePackage.ImportPath,
                operation.Effect.RequirementEffect.Bindings
                    .Select(binding => new SdkRequirementEffectBinding(binding.ParameterName, binding.ResourceId))
                    .ToArray())))
            .ToArray();
        // Each source's tables by name, the sources in this order: the order the program declares their lookups in.
        IReadOnlyList<CompilerGeneratedRomTable> declaredTables = [.. ByName(projectImmutableData), .. ByName(importedAssets.GeneratedRomTables)];
        var romTables = declaredTables.Where(table => !table.IsBanked).Select(table => table.FunctionName).ToArray();
        // The imported packages' factories, beside the plugins'. Registered before the bind, which measures a field of each
        // resource type by the byte the selector lowering stores it in, and so before the analyzers, which read the
        // resources of the view; a generated document declares none. A package's factory for an id a plugin declares
        // stays its own, with its package, forms and declaration type.
        resourceDeclarations = resourceDeclarations.RegisterFactories(mergedSource.ResourceFactoryContracts, mergedSource.LibraryDocuments);
        // Before the bind, which measures a field of a resource type as the selector lowering stores it, and the analyzers,
        // which match those types and the target's owners by name: no type of the program takes one of those names.
        SdkProvidedTypeNames.Reject(mergedSource.Program, resourceDeclarations, Portable2DConstants.All);
        var selectorFields = SdkResourceSelectorLowering.ScalarFields(resourceDeclarations);
        // The analyzers read the view, whose bind has a value for each of the target's constants, before the constants are
        // injected, and may add documents and ROM tables: the program is composed again from the files the merge read,
        // with each document in its library, the extension points the documents implement take their bodies, and that
        // program is bound, so an error in a document is reported in it, and every name outside the documents names what
        // it named before them. They may declare the values of constants they decide, such as the playfield's height under
        // the HUD they find (#3237): the program is bound with the values the target gives, and again with those they
        // declare, until a run declares the values it was bound with (SdkConstantRounds, #3370). As a source generator's
        // input in Roslyn, a bind may hold errors; the errors reported are those of the bind and the run the build keeps,
        // the last, the bind's first, an extension point named outside its library's files among them, which also explain
        // a failure of a run, then the HUD's, then the constants', then the run's. A program whose analyzers declare no
        // other value binds and runs them once.
        var rounds = new SdkConstantRounds(Portable2DConstants.All, Portable2DConstants.Values(options.Capabilities, hudSprites));
        var (binding, programView) = Bind(mergedSource, rounds.Bound);
        // Diagnose the call as written, before analyzers or target selection
        // can replace it with a call inside a library that has no backend here.
        if (!options.Capabilities.SupportsMappedBackgroundWrites && Portable2DLibrary.IsActiveIn(pluginRegistry) &&
            mergedSource.LibraryDocuments.ContainsKey(Portable2DLibrary.PluginId))
        {
            Diagnostics.ThrowIfAny(programView.CallsTo(Portable2DLibrary.PluginId)
                .Where(call => call.Function.Container?.Name switch
                {
                    "Scene" => call.Function.Name is not ("Strip" or "Load" or "Activate" or "BeginActivate" or "AdvanceActivation"
                        or "Cover" or "IsCovered" or "Uncover" or "IsActivating" or "IsActive" or "SetTile" or "TouchTiles" or "Forget" or "Collect" or "Width" or "Height" or "TileKindAt" or "AabbTiles" or "AabbHitTop"),
                    "Camera" => call.Function.Name is not ("Init" or "SetPosition" or "SetX" or "SetY" or "SetFollowWindow" or "Apply" or "Follow" or "StopFollow" or "ResumeFollow" or "SetFollowProfile"
                        or "ScreenX" or "ScreenY" or "X" or "Y" or "VerticalScrollMax" or "AabbOverlaps" or "AabbTiles" or "AabbHitTop"),
                    _ => call.Function.IntrinsicId is { } id && !targetIntrinsics.TryResolve(id, out _),
                })
                .Select(call => Diagnostics.At(call.Span, DiagnosticCodes.SdkTargetUnsupported,
                    $"{targetIntrinsics.TargetName} does not yet support '{call.Function.QualifiedName}'. Select another target.")).ToArray());
        }
        var analyses = Analyze();
        while (rounds.Again(analyses.Constants))
        {
            (binding, programView) = Bind(mergedSource, rounds.Bound);
            analyses = Analyze();
        }

        var hud = SdkHud.Declared(analyses.Facts).Below(Portable2DConstants.PlayfieldRows(rounds.Bound));
        RequireValidBind();
        hud.RequireRoom(options.Capabilities, targetIntrinsics.TargetName);
        if (rounds.Error is { } error)
        {
            throw error;
        }

        Diagnostics.ThrowIfAny(analyses.Errors);

        void RequireValidBind()
        {
            LanguageFrontend.ThrowErrors(binding);
            SdkExtensionPoints.RequireOwnLibrary(binding, programView, mergedSource.LibraryDocuments);
        }

        SdkPluginProgramAnalysesResult Analyze()
        {
            try
            {
                SdkStaticSetupPlanner.RequireSceneArguments(programView);
                return SdkPluginProgramAnalyses.Run(
                    pluginRegistry,
                    programView,
                    mergedSource.LibraryDocuments.Keys.ToHashSet(StringComparer.Ordinal),
                    new SdkPluginResourceReadings(programView, binding, resourceDeclarations, options.BaseDirectory,
                        Portable2DResources.FileKind, maps.Read),
                    Portable2DConstants.All,
                    rounds.Target);
            }
            // An author's error the analyses raise, such as a resource file an analyzer reads, gives way to the bind's
            // errors, which explain it; an internal error, a contract an analyzer broke among them, propagates.
            catch (CompilerDiagnosticException)
            {
                RequireValidBind();
                throw;
            }
        }
        var spriteEffectDraws = analyses.Facts.Where(fact => fact.Name == Portable2DIds.SpriteEffectDrawFactId && fact.Value != 0)
            .Select(fact => fact.At).ToArray();
        declaredTables = [.. declaredTables, .. ByName(analyses.Tables)];
        _ = CompilerGeneratedRomTable.Merge(declaredTables);
        romTables = declaredTables.Where(table => !table.IsBanked).Select(table => table.FunctionName).ToArray();
        IReadOnlyDictionary<string, string> specializedPoints = new Dictionary<string, string>(StringComparer.Ordinal);
        if (analyses.Documents.Count != 0)
        {
            var composed = SdkLibrarySource.Compose(mergedSource, analyses.Documents);
            var implemented = SdkExtensionPoints.Implement(composed.Program, analyses.Documents, composed.LibraryDocuments);
            mergedSource = composed with { Program = implemented.Program };
            specializedPoints = implemented.Specializations;
            var before = (binding, programView);
            (binding, programView) = Bind(mergedSource, rounds.Bound);
            SdkExtensionPoints.CheckBindings(before, (binding, programView), analyses.Analyzers, implemented.Replaced, mergedSource.Program);
            SdkExtensionPoints.RequireOwnLibrary(binding, programView, mergedSource.LibraryDocuments);
        }

        // The places the analyzers publish, static fields of their documents, which only this bind holds.
        var publications = analyses.ResolvePublications(programView);

        // Game.Run's services, as the setup planner tells the SDK's loop from the author's: the extension points of the
        // plugins' source packages, as the program names them, which no source but their library's calls.
        var packages = mergedSource.Libraries.SelectMany(library => library.SourceSet.Files).Where(file => file.IsPluginPackage)
            .Select(file => file.Document).OfType<SourceFile>().ToHashSet();
        var serviceIds = mergedSource.Program.Functions
            .Where(function => SdkExtensionPoints.IsPoint(function) && function.Span.Document is { } document && packages.Contains(document))
            .Select(function => function.Name).ToHashSet(StringComparer.Ordinal);

        var parsed = LanguageFrontend.LowerAggregates(binding);

        // The merged whole program, so a call or a default value of the author's code that names nothing in scope is
        // an error. Before selection, which drops the variants of other targets: whether a name exists is a property
        // of the source, the same on every target and in code no target emits. Whether a call's candidates leave its
        // build one function is this build's target's, since a variant of another target is no candidate of it. The
        // plugins' view of the program as written reads the same bind, for this build's target, with the target's
        // constants of the given values.
        (NameBinding, SdkPluginProgramViewBuilder) Bind(SdkLibraryMergeResult merged, IReadOnlyDictionary<string, int> constants)
        {
            var bound = LanguageFrontend.Bind(
                merged.Program,
                new WholeProgram(romTables.ToArray())
                {
                    Documents = project.Documents,
                    ArgumentsBoundLater = ResourceCalls(merged.Program, resourceDeclarations),
                    ParametersBoundLater = SdkTileNameBinder.Parameters(merged.Program),
                    Target = options.BaseTargetIntrinsics.TargetId,
                    ScalarFields = selectorFields,
                },
                Portable2DConstants.All.Symbols,
                TargetConstants.Definitions(constants));
            // The analyses read calls by parameter. A missing or extra argument cannot change as constants settle.
            if (bound.HasInvalidCallShape)
                LanguageFrontend.ThrowErrors(bound);
            return (bound, new SdkPluginProgramViewBuilder(
                merged.Program,
                bound,
                options.BaseTargetIntrinsics.TargetId,
                new SdkPluginAuthoredNames(merged.Definitions),
                merged.LibraryDocuments,
                resourceDeclarations));
        }

        var tileNames = SdkTileNameBinder.Bind(parsed, binding, project.Documents);
        var declaredPluginIntrinsicIds = tileNames.Program.Functions
            .Where(function => function.IsExtern)
            .Select(function => TargetAttributeReader.StringArgument(function, "intrinsic"))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var requirementEffects = mergedSource.RequirementEffects.Concat(
                pluginRequirementEffects.Where(effect => declaredPluginIntrinsicIds.Contains(effect.IntrinsicId)))
            .ToArray();

        SdkRequirementEffectContractValidator.Validate(
            tileNames.Program,
            requirementEffects,
            resourceDeclarations.ResourceFactoryContracts.ToArray(),
            mergedSource.LibraryDocuments);
        var withLookups = CompilerGeneratedRomTable.DeclareLookups(tileNames.Program, romTables);
        // Once the target's functions are chosen, so a member a type writes for another target only is not its own,
        // and before the passes below, which read only the program's functions, meet a body.
        var targetProgram = LanguageFrontend.ExpandInterfaceBodies(TargetProgramSelector.Select(withLookups, targetIntrinsics), binding);
        targetIntrinsics = targetIntrinsics.WithFunctionSelection(FunctionSelection(tileNames.Program, targetProgram, targetIntrinsics.TargetId));
        CompilerGeneratedRomTable.RequireOwnNames(declaredTables, targetProgram);
        targetProgram = Portable2DConstants.All.Inject(targetProgram, rounds.Bound);

        // Before the authored-program phase, so every later pass sees asset selectors as u8 storage and
        // constant handles.
        SdkResourceBinder.ValidateFactoryUses(targetProgram, resourceDeclarations, binding, targetIntrinsics.TargetId);
        targetProgram = SdkResourceSelectorLowering.Lower(targetProgram, resourceDeclarations, binding);
        var trackedStorageRoots = analyses.TrackedStorages
            .Concat(publications.Select(publication => publication.Storage))
            .Select(request => request.RootName)
            .ToHashSet(StringComparer.Ordinal);
        var languageFrontend = LanguageFrontend.WithCompileTimeParameters(
            function => Portable2DAnalysis.CompileTimeOperandNames(function, targetIntrinsics),
            trackedStorageRoots);
        var authoredProgram = languageFrontend.PrepareAuthoredProgram(targetProgram, binding, specializedPoints);
        targetProgram = authoredProgram.Program;
        // From here on the program holds the specializations of the externs with type parameters, which a message about
        // an intrinsic names as their author declared them, and every struct, class and union in targetProgram.Structs.
        var typeSpelling = LanguageFrontend.TypeSpelling(targetProgram.Functions, targetProgram.Structs, targetProgram.Declarations);
        targetIntrinsics = targetIntrinsics
            .WithFunctionSpelling(LanguageFrontend.FunctionSpelling(targetProgram.Functions, targetProgram.Structs, targetProgram.Declarations))
            .WithAggregateTypes(targetProgram.Structs.ToDictionary(structure => structure.Name, structure => typeSpelling(structure.Name), StringComparer.Ordinal));
        TargetIntrinsicResolver.ValidateDeclarations(targetProgram.Functions, targetIntrinsics);
        var boundResources = SdkResourceBinder.Bind(
            targetProgram,
            resourceDeclarations,
            Portable2DResources.Binders,
            binding,
            options.BaseDirectory,
            targetIntrinsics.TargetId,
            requirementEffects);
        resourceDeclarations = resourceDeclarations.WithResourceHandles(boundResources.Handles);
        ValidateSpritePaletteSlots(options.Capabilities, boundResources.Resources.OfType<SdkPluginSpriteAssetResourceDeclaration>());

        targetProgram = boundResources.RuntimeProgram;
        SdkCanonicalResourceGuard.Validate(
            targetProgram,
            resourceDeclarations,
            targetIntrinsics,
            validateTargetIntrinsicCalls: false,
            requirementEffects);
        var worldCatalog = new SdkWorldCatalog(boundResources.Resources.OfType<WorldAssetDeclaration>());
        var finalization = languageFrontend.FinalizeGeneratedProgram(targetProgram, binding);
        var loweredProgram = finalization.Program;
        var generatedRomTables = CompilerGeneratedRomTable.Merge(declaredTables.Concat(finalization.ConstArrayTables.Select(constArray =>
            new CompilerGeneratedRomTable(constArray.Key, constArray.Value.ToArray()) { ReadInPlace = true, Owner = $"the const array '{constArray.Key}'" })));
        ImportedRomTable.RequireFreeNames(analyses.ImportedTables, generatedRomTables.Values);
        SdkCanonicalResourceGuard.Validate(
            loweredProgram,
            resourceDeclarations,
            targetIntrinsics,
            validateTargetIntrinsicCalls: true,
            requirementEffects);

        // A 2D operation reads some operands in place, such as a draw's position or a camera query's box, so any
        // other expression a caller passes there is stored once in a local of its own first; the collector and every
        // target then read the same program.
        loweredProgram = SpanInheritance.FillMissing(LanguageFrontend.CaptureInPlaceOperands(
            loweredProgram,
            (_, declaration, slot) => Portable2DAnalysis.InPlaceOperandForm(declaration, targetIntrinsics, slot)));

        // After the capture, which types the operands of code no target compiles too, so every static field is still
        // declared there.
        loweredProgram = LanguageFrontend.ReserveStorage(loweredProgram, trackedStorageRoots);

        // The checks over every arm, an arm a constant condition removes included, as the language reports an error in
        // an if (false): each SDK call's operands, which the 2D walk resolves for every intrinsic, the kinds each
        // Scene.Collect reads, and the setup calls out of setup position.
        var authoredLocals = LanguageFrontend.AuthoredLocals(loweredProgram.Declarations);
        var writtenIndex = SdkProgramIndex.Create(loweredProgram);
        var writtenCollects = CollectWorldTiles(writtenIndex);
        SdkStaticSetupPlanner.RequireSetupPosition(writtenIndex, resourceDeclarations, serviceIds);

        // Then what reads the program, the targets included, reads the code they compile: the runtime routines a
        // program selects come from it, not from an arm that never runs (#2880).
        loweredProgram = LanguageFrontend.RemoveConstantBranches(loweredProgram);
        var programIndex = SdkProgramIndex.Create(loweredProgram, pluginRegistry);
        // A hardware call may contain a library operation the 2D collector does not need to read.
        bool readsSceneColors = false;
        foreach (var intrinsic in TargetIntrinsicResolver.CalledIntrinsics(programIndex.Functions, targetIntrinsics))
        {
            Portable2DOperationContracts.Require(intrinsic);
            readsSceneColors |= SdkWorldActivationOperations.TryClassify(intrinsic, out var operation)
                && operation == SdkWorldActivationOperationKind.SceneColor;
        }

        var (_, cameraProgram, collisionProgram, tileChangeProgram) = CollectOperations(programIndex);
        var tileKinds = SdkTileKindBinder.Bind(programIndex, writtenCollects, [.. tileChangeProgram.InCallOrder().OfType<SdkCollectWorldTilesCall>()]);

        // The Scene.Collect operations of the program the index reads, with every user function inlined.
        SdkCollectWorldTilesCall[] CollectWorldTiles(SdkProgramIndex index) => [.. CollectOperations(index, written: true).TileChanges.InCallOrder().OfType<SdkCollectWorldTilesCall>()];

        // The 2D, camera, collision, and tile-change operations of the program the index reads, with every user function inlined; those no run reaches left
        // out where reachable asks, as every target's run-time stream leaves them.
        (IReadOnlyList<SpriteDraw> Operations, SdkCameraProgram Camera, SdkCollisionProgram Collision, SdkTileChangeProgram TileChanges) CollectOperations(SdkProgramIndex index, bool reachable = false, bool written = false) =>
            index.Main is { } main
                ? Portable2DAnalysis.CollectAll(main.Block, index.Functions, options.Capabilities, new Sdk2DCollectionOptions(targetIntrinsics, resourceDeclarations) { AuthoredLocals = authoredLocals, Declarations = index.Declarations, SkipUnreachableStatements = reachable, BeforeFolding = written })
                : ([], SdkCameraProgram.Empty, SdkCollisionProgram.Empty, SdkTileChangeProgram.Empty);

        var staticSetupPlan = SdkStaticSetupPlanner.Create(
            programIndex,
            boundResources.Resources,
            resourceDeclarations,
            options.BaseDirectory,
            serviceIds,
            options.Capabilities.Name,
            tileKinds.Kinds,
            tileKinds.Collected,
            tileNames.Names,
            hud) with
        {
            ScreenEffects = Portable2DConstants.ScreenEffects(rounds.Bound),
            ReadsSceneColors = readsSceneColors,
            SpriteEffectDraws = spriteEffectDraws,
            CoverRows = SdkCoverRows.Declared(analyses.Facts),
            AnimationOvers = [.. analyses.Facts.Where(fact => fact.Name == Portable2DIds.AnimationOverFactId)
                .Select(fact => new SpriteOver(fact.ResolvedSymbols[0], fact.ResolvedSymbols[1], fact.Value))],
            CoveredPrints = analyses.Facts.Where(fact => fact.Name == Portable2DIds.CoveredTextPrintFactId).Select(fact => fact.At).ToHashSet(),
            HudCoveredPrints = analyses.Facts.Where(fact => fact.Name == Portable2DIds.CoveredTextPrintFactId && fact.Value != 0).Select(fact => fact.At).ToHashSet(),
        };
        Portable2DChecks.RequireScene(tileChangeProgram, staticSetupPlan.ShowsScene);
        var declaredScenes = boundResources.Resources
            .OfType<WorldAssetDeclaration>()
            .Select(world => world.Handle)
            .ToArray();
        var tiledSpawnPools = TiledSpawnPoolFact.FromFacts(analyses.Facts);
        var analysisOptions = new Sdk2DCollectionOptions(targetIntrinsics, resourceDeclarations)
        {
            AuthoredLocals = authoredLocals,
            Declarations = programIndex.Declarations,
        };
        // The frame walk knows which runtime writes survive helper expansion and returns.
        // Only those writes evaluate arguments that can require activation storage.
        var runtimeWrites = new List<FunctionCall>();
        var frameRegions = Portable2DPreparedProgram.AnalyzeFrames(
            programIndex, options.Capabilities, analysisOptions with { RuntimeWrites = runtimeWrites });
        var worldActivationProgram = SdkWorldActivationOperationCollector.Collect(
            loweredProgram,
            targetIntrinsics,
            resourceDeclarations,
            worldCatalog,
            runtimeWrites);
        var spriteResidency = programIndex.Main is { } residencyMain
            ? SpriteResidencyPlan.Analyze(
                residencyMain.Block,
                programIndex.Functions,
                options.Capabilities,
                analysisOptions,
                declaredScenes,
                tiledSpawnPools,
                worldActivationProgram.RequiresTargetAdapter,
                frameRegions)
            : SpriteResidencyPlan.Empty;

        var locations = new ProgramLocations(
            programIndex.Main?.Span ?? default,
            boundResources.DeclarationSpans
                .Concat(staticSetupPlan.LegacySteps.OfType<SdkStaticSetupStep.WorldLoad>()
                    .Select(load => KeyValuePair.Create(load.Scene.Handle.Name, load.Scene.Span)))
                .Where(declaration => declaration.Value.Document is not null)
                .ToDictionary(declaration => declaration.Key, declaration => declaration.Value),
            DeclaredFiles(boundResources, options.BaseDirectory));

        // The program's camera, described once from the operations a run reaches and its scenes' sizes (#3620), which
        // decides whether the HUD is drawn with sprites (#3241, #3375); a scene file's error points at its declaration too.
        // The follow's range counts the playfield above the HUD (#3654).
        IReadOnlyList<SpriteDraw> reachableOperations = [];
        var reachableCameraProgram = SdkCameraProgram.Empty;
        var reachableCollisionProgram = SdkCollisionProgram.Empty;
        var (camera, sceneShapes) = locations.Read(() =>
        {
            var scenes = staticSetupPlan.SceneShapes(options.BaseDirectory).ToArray();
            var declaredWorlds = staticSetupPlan.TypedResources.OfType<WorldAssetDeclaration>().ToArray();
            SdkHorizontalRepeat.Require(staticSetupPlan.RepeatsHorizontally, scenes, declaredWorlds, options.Capabilities);
            SdkVerticalRepeat.Require(staticSetupPlan.RepeatsVertically);
            (reachableOperations, reachableCameraProgram, reachableCollisionProgram, _) = CollectOperations(programIndex, reachable: true);
            var streaming = SdkCameraStreamingFeatures.From(
                reachableCameraProgram.EachOnce(),
                scenes,
                options.Capabilities,
                hud.PlayfieldRows(options.Capabilities.ScreenTiles),
                staticSetupPlan.RepeatsHorizontally.Any(step => step.Scene is null));
            return (streaming, scenes);
        });
        hud = hud.Drawn(options.Capabilities, camera);
        staticSetupPlan = staticSetupPlan with { Hud = hud, Camera = camera, Scenes = sceneShapes };

        return (new PreparedTargetProgram(
            loweredProgram,
            programIndex,
            staticSetupPlan,
            generatedRomTables,
            targetIntrinsics,
            resourceDeclarations,
            boundResources.Handles,
            boundResources.Resources,
            worldActivationProgram,
            options.Capabilities,
            options.BaseDirectory)
        {
            Locations = locations,
            Sidecars = analyses.Sidecars,
            ImportedRomTables = analyses.ImportedTables,
            TrackedStorage = SdkTrackedStorageResolver.Bind(analyses.TrackedStorages, publications, authoredProgram.TrackedStorageLayouts),
            FrameRegions = frameRegions,
            SpriteResidency = spriteResidency,
            CameraProgram = cameraProgram,
            CollisionProgram = collisionProgram,
            ReachableSdkOperations = reachableOperations,
            ReachableCameraProgram = reachableCameraProgram,
            ReachableCollisionProgram = reachableCollisionProgram,
            Warnings =
            [
                .. analyses.Warnings,
                .. authoredProgram.Warnings,
                .. staticSetupPlan.RuntimeFillWarnings,
                .. SpriteDrawPlan.StillPictureWarnings(
                    reachableOperations,
                    staticSetupPlan.TypedResources.OfType<SdkPluginSpriteAssetResourceDeclaration>().ToDictionary(sprite => sprite.Handle.Symbol, sprite => sprite.Descriptor, StringComparer.Ordinal)),
                // Once a print: the arms of a font's selector chain are prints of one call.
                .. SdkTextPrints.ClipWarnings([.. staticSetupPlan.LegacySteps, .. staticSetupPlan.RuntimePrints], options.Capabilities.ScreenTiles, targetIntrinsics.TargetName)
                    .Concat(SdkKeptCells.FrameWarnings(staticSetupPlan.RuntimePrints, options.Capabilities.ScreenTiles, options.Capabilities.TilemapQueueCapacity, targetIntrinsics.TargetName))
                    // A fixed window keeps whole rows regardless of the starting column.
                    .Concat(staticSetupPlan.QueuesBoardText(options.Capabilities) ? [] : SdkKeptCells.CostWarnings(staticSetupPlan.RuntimePrints, !options.Capabilities.HasFixedTextWindow
                        ? options.Capabilities.ScreenTiles
                        : options.Capabilities.ScreenTiles with { Height = hud.PlayfieldRows(options.Capabilities.ScreenTiles) }))
                    .Concat(hud.SpriteRowWarnings([.. staticSetupPlan.HudPrints], options.Capabilities.ScreenTiles, options.Capabilities, targetIntrinsics.TargetName, camera))
                    .Concat(hud.HiddenColumnWarnings(staticSetupPlan.RuntimePrints, options.Capabilities.ScreenTiles, options.Capabilities, targetIntrinsics.TargetName))
                    .Concat(SdkTextPrints.ScrollWarnings([.. staticSetupPlan.LegacySteps, .. staticSetupPlan.RuntimePrints], hud, camera, staticSetupPlan.CoversScene))
                    .Distinct(),
            ],
        }, Portable2DConstants.ReadsHudSprites(binding));
    }

    private static IEnumerable<CompilerGeneratedRomTable> ByName(IEnumerable<CompilerGeneratedRomTable> tables) =>
        tables.OrderBy(table => table.FunctionName, StringComparer.Ordinal);

    // The files each resource that names one declares, by full path, with the declaration: where an error in the file
    // points. The file read is the declared path or a variant of it for any platform, as the resolver picks it.
    private static ILookup<string, DeclaredResourceFile> DeclaredFiles(ResourceBoundProgram bound, string? baseDirectory)
    {
        var files = new List<(string Path, DeclaredResourceFile Declared)>();
        foreach (var resource in bound.Resources)
        {
            var path = resource switch
            {
                WorldAssetDeclaration world => world.DeclaredPath,
                SoundEffectAssetDeclaration sound => sound.DeclaredPath,
                SdkPluginSpriteAssetResourceDeclaration sprite => sprite.Descriptor.DeclaredPath,
                SdkPluginMusicAssetResourceDeclaration music => music.ResolvedPath,
                _ => null,
            };
            if (path is not null && bound.DeclarationSpans.TryGetValue(resource.Handle.Name, out var span) && span.Document is not null)
            {
                files.AddRange(SdkPluginResourceReadings.FilesOf(resource.Handle.Name, span, path, baseDirectory));
            }
        }

        return files.ToLookup(file => file.Path, file => file.Declared, StringComparer.Ordinal);
    }

    // The functions the target kept no variant of, reported where a target emits a call of one.
    private static TargetFunctionSelection FunctionSelection(ProgramSyntax unfiltered, ProgramSyntax forTarget, string targetId)
    {
        var kept = forTarget.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
        var removed = unfiltered.Functions.Select(function => function.Name)
            .Where(name => !kept.Contains(name))
            .ToHashSet(StringComparer.Ordinal);
        return new TargetFunctionSelection(
            targetId,
            removed,
            LanguageFrontend.FunctionSpelling(unfiltered.Functions, unfiltered.Structs, unfiltered.Declarations),
            () => unfiltered.Functions.Where(function => function.Span.IsAuthored).Select(function => function.Name).ToHashSet(StringComparer.Ordinal));
    }

    // The SDK interprets resource operands, but only factories and variadic setup calls have argument lists
    // of their own. The language checks the shape of the others while it still knows the written name.
    private static IReadOnlyCollection<FunctionSyntax> ResourceCalls(ProgramSyntax program, SdkResourceDeclarationRegistry registry) =>
        program.Functions.Concat(program.Aggregates.SelectMany(source => source.StaticMethods.Concat(source.InstanceMethods)))
            .Where(function => TargetAttributeReader.StringArgument(function, "resource") is { } id
                && (id is Portable2DIds.WorldColumnResourceId or Portable2DIds.WorldFlagsResourceId
                    || registry.TryResolve(id, out var resource) && resource.Declaration.Forms.Count != 0))
            .ToList();

    // Sprite assets reach the target either as bound typed resources or through static setup calls;
    // both carry a plugin-bound maxPaletteSlots that only the target capabilities can bound.
    private static void ValidateSpritePaletteSlots(
        Target2DCapabilities capabilities,
        IEnumerable<SdkPluginSpriteAssetResourceDeclaration> sprites)
    {
        foreach (var sprite in sprites)
        {
            SdkSpriteAssetValidator.ValidatePaletteSlots(capabilities, sprite.Descriptor.DisplayName, sprite.Descriptor.MaxPaletteSlots, sprite.Span);
        }
    }
}
