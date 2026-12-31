namespace RetroSharp.TestSupport;

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The frontend the targets' test hosts compile with: the same source, prepared for a test's second build or for another
/// test, is prepared once (<see cref="SharedBuilds{T}"/>). Each caller gets a program with an index of its own, whose
/// memos one build at a time may fill; what it shares, no target changes.
/// </summary>
internal sealed class SharedFrontend : ITargetFrontend
{
    private static readonly ConditionalWeakTable<object, string> Identities = new();
    private static int identities;

    // A prepared program holds the whole library's syntax, several megabytes.
    private readonly SharedBuilds<PreparedTargetProgram> programs = new(capacity: 32);

    public static SharedFrontend Instance { get; } = new();

    public IFrontendProgram Prepare(FrontendRequest request)
    {
        var key = Key(
            request.Project, request.BaseDirectory, request.BaseLibraryRegistry, request.LibraryImports, request.PluginRegistry, request.AssetImports,
            request.ProjectImmutableData, request.BaseTargetIntrinsics, request.Capabilities, JsonSerializer.Serialize(request.InlineIntrinsicBytes));
        var shared = programs.Get(key, request.BaseDirectory, () => TargetFrontendPreparation.Prepare(request with { OnWarnings = null }));
        request.OnWarnings?.Invoke([.. shared.Locations.Place(shared.Warnings)]);
        return shared.With(shared.LoweredProgram.With());
    }

    /// <summary>
    /// The inputs of a build as a <see cref="SharedBuilds{T}"/> key: a text or data by its content, and anything else, such
    /// as a library registry, a plugin or a bank capacity, by its identity, so only callers that hold the same one share.
    /// </summary>
    public static string Key(
        SdkProjectSources source,
        string? baseDirectory,
        SdkLibraryRegistry? libraries,
        IReadOnlyList<string>? imports,
        SdkPluginRegistry? plugins,
        IReadOnlyList<SdkPluginAssetImportRequest>? assetImports,
        IReadOnlyList<ProjectImmutableDataTable>? immutableData,
        params object?[] options) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new object?[]
        {
            source.Files.Select(file => new { file.Path, file.Source, file.IsPluginPackage, file.IsLibrary }), source.Physical?.RootNamespace, source.Physical?.SourceRoot,
            Identity(source.DeclaredLibraries), baseDirectory, Identity(libraries), imports, plugins?.Plugins.Select(Identity), assetImports, immutableData,
            options.Select(Identity),
        })));

    private static object? Identity(object? input) =>
        input is null or string or byte[] ? input : Identities.GetValue(input, _ => $"#{Interlocked.Increment(ref identities)}");
}
