namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>The frontend chosen by the build's composition root, including builds with no machine extensions.</summary>
public interface ITargetFrontend
{
    IFrontendProgram Prepare(FrontendRequest request);
}

public sealed record FrontendRequest(
    SdkProjectSources Project,
    TargetIntrinsicCatalog BaseTargetIntrinsics,
    Target2DCapabilities Capabilities)
{
    public string? BaseDirectory { get; init; }

    public SdkLibraryRegistry? BaseLibraryRegistry { get; init; }

    public IReadOnlyList<string>? LibraryImports { get; init; }

    public SdkPluginRegistry? PluginRegistry { get; init; }

    public IReadOnlyList<SdkPluginAssetImportRequest>? AssetImports { get; init; }

    public IReadOnlyList<ProjectImmutableDataTable>? ProjectImmutableData { get; init; }

    /// <summary>Per-intrinsic inline byte estimates supplied by registered machine extensions for shared-body sizing.</summary>
    public IReadOnlyDictionary<string, int>? InlineIntrinsicBytes { get; init; }

    /// <summary>
    /// Receives the placed frontend warnings as soon as preparation settles, before any target-specific lowering,
    /// validation or linking runs, so a target failure does not discard them.
    /// </summary>
    public Action<IReadOnlyList<Diagnostic>>? OnWarnings { get; init; }
}

/// <summary>A byte result for a flat cartridge with a single input.</summary>
public abstract record ByteOperation
{
    public sealed record Constant(int Value) : ByteOperation;
    public sealed record Lookup(CompilerGeneratedRomTable Table) : ByteOperation;
    public sealed record Increment(int Limit, int AtLimit) : ByteOperation;
}

/// <summary>The target-facing result. Library plans go directly to their extensions on each materialization.</summary>
public interface IFrontendProgram
{
    ProgramSyntax LoweredProgram { get; }
    SdkProgramIndex ProgramIndex { get; }
    IReadOnlyDictionary<string, CompilerGeneratedRomTable> GeneratedRomTables { get; }
    IReadOnlyList<ImportedRomTable> ImportedRomTables { get; }
    TargetIntrinsicCatalog TargetIntrinsics { get; }
    SdkResourceDeclarationRegistry ResourceDeclarations { get; }
    string? BaseDirectory { get; }
    IReadOnlyList<Diagnostic> Warnings { get; }
    ProgramLocations Locations { get; }
    IReadOnlyList<SdkDeclaredSidecar> Sidecars { get; }
    SdkTrackedStorageBindings TrackedStorage { get; }

    IFrontendProgram WithBatteryRamBytes(int bytes);

    void PrepareExtensions(IEnumerable<IMachineExtension> extensions);

    ByteOperation? ResolveByteOperation(FunctionSyntax function, FunctionCall call, int? constant);

    (SharedBodyPlan Plan, IReadOnlyList<SharedBodyChoice> Report) PlanSharedBodies(
        SdkProgramIndex index, SharedBodyCosts prices, SharedBodyRoom room, IEnumerable<string> romTables, int minimumSaving = 0);
}
