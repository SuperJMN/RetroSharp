namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;

internal static class GameBoyRomCompiler
{
    private static readonly string[] DefaultLibraryImports = [Portable2DTestLibrary.Import];

    public static byte[] CompileSource(
        string source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null)
    {
        return ExplicitPortable2DTestHost.GameBoy.CompileSource(
            source,
            baseDirectory,
            Registry(sdkLibraryRegistry),
            Imports(sdkLibraryRegistry, sdkLibraryImports),
            sdkPluginRegistry);
    }

    public static IReadOnlyList<SpriteDraw> CollectSdkOperations(
        string source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null)
    {
        return ExplicitPortable2DTestHost.GameBoy.CollectSdkOperations(
            source,
            baseDirectory,
            Registry(sdkLibraryRegistry),
            Imports(sdkLibraryRegistry, sdkLibraryImports),
            sdkPluginRegistry);
    }

    public static IReadOnlyList<SdkAudioCall> CollectSdkAudioOperations(
        string source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null)
    {
        return ExplicitPortable2DTestHost.GameBoy.CollectSdkAudioOperations(
            source,
            baseDirectory,
            Registry(sdkLibraryRegistry),
            Imports(sdkLibraryRegistry, sdkLibraryImports),
            sdkPluginRegistry);
    }

    private static SdkLibraryRegistry Registry(SdkLibraryRegistry? sdkLibraryRegistry) =>
        sdkLibraryRegistry ?? Portable2DTestLibrary.Registry;

    private static IReadOnlyList<string> Imports(
        SdkLibraryRegistry? sdkLibraryRegistry,
        IReadOnlyList<string>? sdkLibraryImports) =>
        sdkLibraryImports ?? (sdkLibraryRegistry is null ? DefaultLibraryImports : []);
}
