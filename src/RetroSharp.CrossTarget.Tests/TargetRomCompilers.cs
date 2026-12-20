namespace RetroSharp.CrossTarget.Tests;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;

internal static class NesRomCompiler
{
    private static readonly string[] DefaultLibraryImports = [Portable2DTestLibrary.Import];

    public static byte[] CompileSource(
        string source,
        string? baseDirectory = null,
        SdkLibraryRegistry? sdkLibraryRegistry = null,
        IReadOnlyList<string>? sdkLibraryImports = null,
        SdkPluginRegistry? sdkPluginRegistry = null)
    {
        return ExplicitPortable2DTestHost.Nes.CompileSource(
            source,
            baseDirectory,
            sdkLibraryRegistry ?? Portable2DTestLibrary.Registry,
            sdkLibraryImports ?? DefaultLibraryImports,
            sdkPluginRegistry);
    }
}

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
            sdkLibraryRegistry ?? Portable2DTestLibrary.Registry,
            sdkLibraryImports ?? DefaultLibraryImports,
            sdkPluginRegistry);
    }
}
