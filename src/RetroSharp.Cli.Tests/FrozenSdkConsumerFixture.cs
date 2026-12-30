namespace RetroSharp.Cli.Tests;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Security;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>
/// Builds an SDK authoring fixture outside this checkout and consumes it from a copied, frozen CLI.
/// </summary>
/// <remarks>
/// This is deliberately linked into the target test assemblies: the process and authoring boundary is
/// shared, while each target owns the emulator observation of its emitted cartridge.
/// </remarks>
internal sealed class FrozenSdkConsumerFixture : IDisposable
{
    public const byte FirstMarker = 0x31;
    public const byte AnimationFrameValidatorMarker = 0xA7;
    public const byte MusicPlayDescriptorRemovalMarker = 0xDB;
    public const byte MusicPlayCapabilityRemovalMarker = 0xDC;
    public const byte MusicPlayHookRemovalMarker = 0xDD;
    public const byte CameraAabbTilesValidatorMarker = 0xDE;
    public const byte CameraAabbTilesCapabilityRemovalMarker = 0xDF;
    public const byte CameraAabbHitTopValidatorMarker = 0xE6;
    public const byte CameraAabbHitTopCapabilityRemovalMarker = 0xE7;
    public const byte CameraVerticalScrollMaxValidatorMarker = 0xEE;
    public const byte CameraVerticalScrollMaxCapabilityRemovalMarker = 0xEF;
    public const byte CameraVerticalScrollMaxReturnKindMarker = 0xF0;
    public const byte CameraVerticalScrollMaxLegacyFallbackMarker = 0xF1;
    public const byte CameraVerticalScrollMaxProductAbsentMarker = 0xF2;
    public const byte SfxPlayDescriptorRemovalMarker = 0xF3;
    public const byte SfxPlayCapabilityRemovalMarker = 0xF4;
    public const byte SfxPlayHookRemovalMarker = 0xF5;
    public const byte LanguageBootMarker = 0x31;
    private const string PluginAssemblyFileName = "RetroSharp.Sdk.Plugins.Portable2D.dll";
    private const string PluginHashFileName = "artifact.sha256";
    private const string PluginCacheFormatVersion = "plugin-compilation-v3";
    private const LanguageVersion PluginLanguageVersion = LanguageVersion.CSharp13;
    private const string PluginImplicitUsings = """
        global using global::System;
        global using global::System.Collections.Generic;
        global using global::System.IO;
        global using global::System.Linq;
        global using global::System.Net.Http;
        global using global::System.Threading;
        global using global::System.Threading.Tasks;
        [assembly: global::System.Runtime.Versioning.TargetFramework(".NETCoreApp,Version=v10.0")]
        [assembly: global::System.Reflection.AssemblyMetadata("RetroSharpProductVersion", "1.0.0")]
        """;
    private static readonly ConcurrentDictionary<string, Lazy<ProductionSnapshot>> ProductionSnapshots = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, string> frozenInventory;
    private readonly IReadOnlyDictionary<string, string> productionSourceHashes;
    private readonly IReadOnlyDictionary<string, string> productionLibraryHashes;
    private readonly IReadOnlyDictionary<string, string> productionProductManifest;

    private FrozenSdkConsumerFixture(
        string path,
        string cliPath,
        string pluginProjectPath,
        string authorPluginPath,
        string authorSourcePath,
        string externalLibraryPath,
        string checkoutPath,
        string productionSnapshotPath)
    {
        ProductionSnapshotPath = productionSnapshotPath;
        Path = path;
        CliPath = cliPath;
        PluginProjectPath = pluginProjectPath;
        AuthorPluginPath = authorPluginPath;
        AuthorSourcePath = authorSourcePath;
        ExternalLibraryPath = externalLibraryPath;
        CheckoutPath = checkoutPath;
        frozenInventory = Inventory(System.IO.Path.Combine(path, "frozen-compiler"));
        productionSourceHashes = SourceInventory(authorSourcePath);
        productionLibraryHashes = Inventory(ProductionLibraryPath);
        productionProductManifest = ProductManifest(productionSnapshotPath);
    }

    public string Path { get; }
    public string CliPath { get; }
    public string PluginProjectPath { get; }
    public string AuthorPluginPath { get; }
    public string AuthorSourcePath { get; }
    public string ExternalLibraryPath { get; }
    public string CheckoutPath { get; }
    public string ConsumerPath => System.IO.Path.Combine(Path, "consumer");
    public string ExternalProductPluginHash => Hash(AuthorPluginPath);

    public static FrozenSdkConsumerFixture Create(string cliAssemblyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cliAssemblyPath);
        return CreateFromCheckout(TestRepository.Root(new FileInfo(cliAssemblyPath).Directory!));
    }

    /// <summary>
    /// Creates a fixture from this process's snapshot of <paramref name="checkoutPath"/>: every fixture of the process
    /// builds the same production sources, against the compiler built from that same snapshot, so a file edited in the
    /// checkout while the tests run reaches none of them.
    /// </summary>
    internal static FrozenSdkConsumerFixture CreateFromCheckout(string checkoutPath)
    {
        var snapshot = ProductionSnapshots.GetOrAdd(checkoutPath, path => new Lazy<ProductionSnapshot>(() => TakeProductionSnapshot(path))).Value;
        return CreateFromCompilerDirectory(snapshot.CompilerDirectory, checkoutPath, snapshot.Path);
    }

    private static FrozenSdkConsumerFixture CreateFromCompilerDirectory(string compilerDirectory, string checkoutPath, string productionSnapshotPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(compilerDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(checkoutPath);
        Require(Directory.Exists(compilerDirectory), $"Compiler directory '{compilerDirectory}' does not exist.");
        Require(Directory.Exists(checkoutPath), $"Checkout directory '{checkoutPath}' does not exist.");

        var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "retrosharp-frozen-sdk-consumer", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        var frozenCompiler = System.IO.Path.Combine(root, "frozen-compiler");
        Directory.CreateDirectory(frozenCompiler);
        CopyDirectory(compilerDirectory, frozenCompiler);

        var frozenCli = System.IO.Path.Combine(frozenCompiler, "RetroSharp.Cli.dll");
        Require(File.Exists(frozenCli), $"Frozen compiler does not contain '{frozenCli}'.");
        Require(File.Exists(System.IO.Path.Combine(frozenCompiler, "RetroSharp.Sdk.Plugin.Abstractions.dll")),
            "Frozen compiler does not contain the SDK authoring contract.");
        Require(!Directory.Exists(System.IO.Path.Combine(frozenCompiler, "sdk")),
            "Frozen compiler unexpectedly contains an SDK bundle.");
        Require(!Directory.EnumerateFiles(frozenCompiler).Any(path =>
                    System.IO.Path.GetFileName(path).StartsWith("RetroSharp.Sdk.Plugins.", StringComparison.Ordinal)),
            "Frozen compiler unexpectedly contains a concrete SDK plugin.");
        RequireNoRepositoryAncestor(frozenCompiler);
        RequireCompilerOnlyArtifactInventory(frozenCompiler);
        RequireNoConcretePluginReferences(frozenCompiler);

        var authoring = System.IO.Path.Combine(root, "external-author");
        var contracts = System.IO.Path.Combine(authoring, "contracts");
        Directory.CreateDirectory(contracts);
        var contractPath = System.IO.Path.Combine(frozenCompiler, "RetroSharp.Sdk.Plugin.Abstractions.dll");
        var copiedContractPath = System.IO.Path.Combine(contracts, "RetroSharp.Sdk.Plugin.Abstractions.dll");
        File.Copy(contractPath, copiedContractPath);
        Require(Hash(contractPath) == Hash(copiedContractPath), "External authoring contract identity changed while copying it.");

        var projectPath = System.IO.Path.Combine(authoring, "RetroSharp.Sdk.Plugins.Portable2D.csproj");
        var authorSourcePath = System.IO.Path.Combine(authoring, "src");
        var externalLibraryPath = System.IO.Path.Combine(root, "external-library");
        var productionPluginSourcePath = ProductionPluginSourcePathIn(productionSnapshotPath);
        var productionLibraryPath = ProductionLibraryPathIn(productionSnapshotPath);
        CopyDirectory(productionPluginSourcePath, authorSourcePath, include: path => IsProductSourceFile(productionPluginSourcePath, path));
        CopyDirectory(productionLibraryPath, System.IO.Path.Combine(externalLibraryPath, "RetroSharp.Portable2D"));
        Require(File.Exists(System.IO.Path.Combine(externalLibraryPath, "RetroSharp.Portable2D", "retrosharp-library.json")),
            "External Portable2D library copy is incomplete.");
        RequireNoRepositoryAncestor(authoring);
        RequireNoRepositoryAncestor(externalLibraryPath);

        var fixture = new FrozenSdkConsumerFixture(
            root,
            frozenCli,
            projectPath,
            System.IO.Path.Combine(authoring, "bin", "Release", "net10.0", "RetroSharp.Sdk.Plugins.Portable2D.dll"),
            authorSourcePath,
            externalLibraryPath,
            checkoutPath,
            productionSnapshotPath);
        fixture.WritePluginProject(includeForbiddenCompilerReference: false);
        fixture.AssertProductionSourceProvenance();
        return fixture;
    }

    public void BuildVariant(
        byte marker,
        bool includeForbiddenCompilerReference = false,
        string? customAfterMicrosoftCommonTargets = null)
    {
        RestoreProductionSources();
        if (marker == AnimationFrameValidatorMarker)
        {
            ApplyAnimationFrameVariantTwoValidatorDelta();
        }
        else if (marker == CameraAabbTilesValidatorMarker)
        {
            ApplyCameraAabbTilesVariantTwoValidatorDelta();
        }
        else if (marker == CameraAabbTilesCapabilityRemovalMarker)
        {
            var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
            var source = File.ReadAllText(path);
            const string fragment = "            new(CameraAabbTilesCapabilityId),\n";
            Require(Count(source, fragment) == 1, "Frozen Camera.AabbTiles capability V2 could not locate the PRODUCT capability exactly once.");
            File.WriteAllText(path, source.Replace(fragment, string.Empty, StringComparison.Ordinal));
        }
        else if (marker == CameraAabbHitTopValidatorMarker)
        {
            ApplyCameraAabbHitTopVariantTwoValidatorDelta();
        }
        else if (marker == CameraAabbHitTopCapabilityRemovalMarker)
        {
            var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
            var source = File.ReadAllText(path);
            const string fragment = "            new(CameraAabbHitTopCapabilityId),\n";
            Require(Count(source, fragment) == 1, "Frozen Camera.AabbHitTop capability V2 could not locate the PRODUCT capability exactly once.");
            File.WriteAllText(path, source.Replace(fragment, string.Empty, StringComparison.Ordinal));
        }
        else if (marker == CameraVerticalScrollMaxValidatorMarker)
        {
            ApplyCameraVerticalScrollMaxValidatorDelta();
        }
        else if (marker == CameraVerticalScrollMaxCapabilityRemovalMarker)
        {
            var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
            var source = File.ReadAllText(path);
            const string fragment = "            new(CameraVerticalScrollMaxCapabilityId),\n";
            Require(Count(source, fragment) == 1,
                "Frozen Camera.VerticalScrollMax capability-removal variant could not locate the PRODUCT capability exactly once.");
            File.WriteAllText(path, source.Replace(fragment, string.Empty, StringComparison.Ordinal));
        }
        else if (marker == CameraVerticalScrollMaxReturnKindMarker)
        {
            var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
            var source = File.ReadAllText(path);
            const string original = "                OperationId: CameraVerticalScrollMaxOperationId,\n                ReturnKind: SdkPluginReturnKind.U8,";
            const string replacement = "                OperationId: CameraVerticalScrollMaxOperationId,\n                ReturnKind: SdkPluginReturnKind.I16,";
            Require(Count(source, original) == 1,
                "Frozen Camera.VerticalScrollMax return-kind variant could not locate the PRODUCT descriptor exactly once.");
            File.WriteAllText(path, source.Replace(original, replacement, StringComparison.Ordinal));
        }
        else if (marker == CameraVerticalScrollMaxLegacyFallbackMarker)
        {
            var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
            var source = File.ReadAllText(path);
            const string original = "[intrinsic(\"RetroSharp.Portable2D.CameraVerticalScrollMax\")]";
            const string replacement = "[intrinsic(\"camera_vertical_scroll_max\")]";
            Require(Count(source, original) == 1,
                "Frozen Camera.VerticalScrollMax fallback variant could not locate the PRODUCT source-package intrinsic exactly once.");
            File.WriteAllText(path, source.Replace(original, replacement, StringComparison.Ordinal));
        }
        else if (marker == CameraVerticalScrollMaxProductAbsentMarker)
        {
            var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPluginEntryPoint.cs");
            var source = File.ReadAllText(path);
            const string original = "public sealed class Portable2DPluginEntryPoint : ISdkPluginEntryPoint";
            const string replacement = "internal sealed class Portable2DPluginEntryPoint : ISdkPluginEntryPoint";
            Require(Count(source, original) == 1,
                "Frozen Camera.VerticalScrollMax PRODUCT-absence variant could not locate the public PRODUCT entry point exactly once.");
            File.WriteAllText(path, source.Replace(original, replacement, StringComparison.Ordinal));
        }
        else if (marker is MusicPlayDescriptorRemovalMarker or MusicPlayCapabilityRemovalMarker or MusicPlayHookRemovalMarker)
        {
            ApplyMusicPlayProductAbsenceDelta(marker);
        }
        else if (marker is SfxPlayDescriptorRemovalMarker or SfxPlayCapabilityRemovalMarker or SfxPlayHookRemovalMarker)
        {
            ApplySfxPlayProductAbsenceDelta(marker);
        }

        AssertVariantSource(marker);
        WritePluginProject(includeForbiddenCompilerReference);

        if (customAfterMicrosoftCommonTargets is not null)
        {
            var result = RunProcessWithEnvironmentTrap(
                System.IO.Path.GetDirectoryName(PluginProjectPath)!,
                "dotnet",
                customAfterMicrosoftCommonTargets,
                "build", PluginProjectPath, "-t:Rebuild", "-c", "Release", "--nologo");
            Require(result.ExitCode == 0, $"External SDK fixture build failed:{Environment.NewLine}{result.CombinedOutput}");
            Require(File.Exists(AuthorPluginPath), $"External SDK fixture did not produce '{AuthorPluginPath}'.");
            RequirePluginReferencesOnlyTheContract(AuthorPluginPath);
            WritePluginMetadata();
            AssertFrozen();
            return;
        }

        CompilePluginWithRoslyn(includeForbiddenCompilerReference);
        Require(File.Exists(AuthorPluginPath), $"External SDK fixture did not produce '{AuthorPluginPath}'.");
        RequirePluginReferencesOnlyTheContract(AuthorPluginPath);
        AssertFrozen();
    }

    public void AssertHostileCheckoutImportIsIgnored()
    {
        var trap = System.IO.Path.Combine(Path, "checkout-import-trap.targets");
        var checkoutSolution = SecurityElement.Escape(System.IO.Path.Combine(CheckoutPath, "RetroSharp.sln"));
        File.WriteAllText(
            trap,
            $$"""
              <Project>
                <Target Name="FrozenSdkConsumerCheckoutLeak" BeforeTargets="CoreCompile">
                  <ReadLinesFromFile File="{{checkoutSolution}}">
                    <Output TaskParameter="Lines" ItemName="FrozenSdkConsumerCheckoutLines" />
                  </ReadLinesFromFile>
                  <Error Text="Frozen SDK consumer inherited CustomAfterMicrosoftCommonTargets and read the checkout." />
                </Target>
              </Project>
              """);
        BuildVariant(FirstMarker, customAfterMicrosoftCommonTargets: trap);
    }

    public void AssertCameraVerticalScrollMaxCapabilityIsRemoved()
    {
        var source = File.ReadAllText(System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs"));
        Require(Count(source, "RequiredCapabilities: [CameraVerticalScrollMaxCapabilityId])") == 1,
            "Frozen Camera.VerticalScrollMax capability variant changed the operation contract instead of only its declared capability.");
        Require(Count(source, "            new(CameraVerticalScrollMaxCapabilityId),") == 0,
            "Frozen Camera.VerticalScrollMax capability variant retained the declared PRODUCT capability.");
        AssertFrozen();
    }

    public ProcessResult CompileSource(string target, string extension, string name, bool includeProductPlugin = true)
    {
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = System.IO.Path.Combine(ConsumerPath, name + extension);
        Directory.CreateDirectory(ConsumerPath);
        File.WriteAllText(
            source,
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                u8 result = 9;
                u8 phase = 0;
                Video.Init();
                while (true)
                {
                    Input.Poll();
                    if (phase == 0) { result = Input.IsDown(Button.A) ? 11 : 0; }
                    else if (phase == 1) { result = 21; }
                    else if (phase == 2) { result = Input.WasPressed(Button.A) ? 12 : 0; }
                    else if (phase == 3) { result = 23; }
                    else if (phase == 4) { result = Input.HoldTicks(Button.A) > 0 ? 13 : 0; }
                    else if (phase == 5) { result = 25; }
                    else { result = Input.WasReleased(Button.A) ? 14 : 0; }
                    phase += 1;
                    Video.WaitVBlank();
                }
            }
            """);

        var arguments = new List<string>
        {
            CliPath,
            "--target", target,
            "--no-default-libraries",
            "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath,
            "--out", output,
            "--symbols-out", SymbolsPath(name, extension),
            source,
        };
        var result = RunWithExternalPlugin(ConsumerPath, includeProductPlugin, arguments.ToArray());
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileProject(string target, string extension, string name)
    {
        Directory.CreateDirectory(ConsumerPath);
        var sourceName = name + ".rcs";
        var source = System.IO.Path.Combine(ConsumerPath, sourceName);
        var output = System.IO.Path.Combine(ConsumerPath, name + extension);
        var project = System.IO.Path.Combine(ConsumerPath, name + ".retrosharp.json");
        File.WriteAllText(
            source,
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                u8 result = 9;
                u8 phase = 0;
                Video.Init();
                while (true)
                {
                    Input.Poll();
                    if (phase == 0) { result = Input.IsDown(Button.A) ? 11 : 0; }
                    else if (phase == 1) { result = 21; }
                    else if (phase == 2) { result = Input.WasPressed(Button.A) ? 12 : 0; }
                    else if (phase == 3) { result = 23; }
                    else if (phase == 4) { result = Input.HoldTicks(Button.A) > 0 ? 13 : 0; }
                    else if (phase == 5) { result = 25; }
                    else { result = Input.WasReleased(Button.A) ? 14 : 0; }
                    phase += 1;
                    Video.WaitVBlank();
                }
            }
            """);
        File.WriteAllText(
            project,
            $$"""
              {
                "target": "{{target}}",
                "sources": [ "{{sourceName}}" ],
                "output": "{{name}}{{extension}}",
                "libraryPaths": [ "../external-library" ]
              }
              """);
        Require(File.ReadAllText(project).Contains("\"libraryPaths\": [ \"../external-library\" ]", StringComparison.Ordinal),
            "Frozen project route must declare its external Portable2D source library path.");

        var arguments = new[]
        {
            CliPath,
            "--target", target,
            "--no-default-libraries",
            "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath,
            "--out", output,
            "--symbols-out", SymbolsPath(name, extension),
            project,
        };
        AssertExternalConsumerArguments(arguments);

        var result = RunProcess(
            ConsumerPath,
            "dotnet",
            arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileSpriteAssetFixture(string target, string extension, string name)
    {
        Directory.CreateDirectory(System.IO.Path.Combine(ConsumerPath, "assets"));
        var fixture = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-sprite-asset-v1");
        File.Copy(System.IO.Path.Combine(fixture, "assets", "marker.png"),
            System.IO.Path.Combine(ConsumerPath, "assets", "marker.png"), overwrite: true);
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.WriteAllText(source, File.ReadAllText(System.IO.Path.Combine(fixture, "src", "main.rcs")));
        var arguments = new[]
        {
            CliPath,
            "--target", target,
            "--no-default-libraries",
            "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath,
            "--out", output,
            source,
        };
        AssertExternalConsumerArguments(arguments);
        var result = RunProcess(ConsumerPath, "dotnet", arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileMusicAssetFixture(string target, string extension, bool includeProductPlugin = true)
    {
        var musicDirectory = System.IO.Path.Combine(ConsumerPath, "shared", "platformer-assets", "music");
        Directory.CreateDirectory(musicDirectory);
        foreach (var variant in new[] { "gb", "nes" })
        {
            var asset = System.IO.Path.Combine(CheckoutPath, "samples", "shared", "platformer-assets", "music", $"runner.{variant}.vgz");
            File.Copy(asset, System.IO.Path.Combine(musicDirectory, $"runner.{variant}.vgz"), overwrite: true);
        }

        File.WriteAllText(System.IO.Path.Combine(musicDirectory, "music.json"),
            "{ \"format\": \"retrosharp.music.v1\", \"platforms\": { \"gb\": { \"format\": \"vgm\", \"path\": \"runner.gb.vgz\" }, \"nes\": { \"format\": \"vgm\", \"path\": \"runner.nes.vgz\" } } }");
        var source = System.IO.Path.Combine(ConsumerPath, $"music-asset-frozen-{target}.rcs");
        var output = OutputPath($"music-asset-frozen-{target}", extension);
        File.Delete(output);
        File.Delete(output + ".sym");
        File.WriteAllText(source, """
            import RetroSharp.Portable2D;
            MusicAsset Theme = Music.Asset("shared/platformer-assets/music/music.json");
            void Main() { Video.Init(); Audio.Init(); Music.Play(Theme); while (true) { Video.WaitVBlank(); Audio.Update(); } }
            """);
        var arguments = new[] { CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(ConsumerPath, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileBackgroundAnimationFixture(string target, string extension, string name, bool includeProductPlugin = true)
    {
        var fixture = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-background-animation-v1");
        CopyDirectory(System.IO.Path.Combine(fixture, "assets"), System.IO.Path.Combine(ConsumerPath, "assets"));
        var tileset = System.IO.Path.Combine(ConsumerPath, "assets", "animated.tsj");
        File.WriteAllText(tileset, File.ReadAllText(tileset).Replace(
            "../../../../samples/shared/platformer-assets/tilesets/stage1.png", "stage1.png", StringComparison.Ordinal));
        File.Copy(System.IO.Path.Combine(CheckoutPath, "samples", "shared", "platformer-assets", "tilesets", "stage1.png"),
            System.IO.Path.Combine(ConsumerPath, "assets", "stage1.png"), overwrite: true);
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.Delete(output);
        File.WriteAllText(source, File.ReadAllText(System.IO.Path.Combine(fixture, "src", "main.rcs")));
        var arguments = new[] { CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(ConsumerPath, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileAnimationClipFixture(string target, string extension, string name)
    {
        Directory.CreateDirectory(ConsumerPath);
        var fixture = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-animation-clip-v1");
        CopyDirectory(System.IO.Path.Combine(fixture, "assets"), System.IO.Path.Combine(ConsumerPath, "assets"));
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.WriteAllText(source, File.ReadAllText(System.IO.Path.Combine(fixture, "src", "main.rcs")));
        var arguments = new[]
        {
            CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source,
        };
        AssertExternalConsumerArguments(arguments);
        var result = RunProcess(ConsumerPath, "dotnet", arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileAnimationFrameFixture(string target, string extension, string name)
    {
        Directory.CreateDirectory(ConsumerPath);
        var fixture = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-animation-frame-v1");
        CopyDirectory(System.IO.Path.Combine(fixture, "assets"), System.IO.Path.Combine(ConsumerPath, "assets"));
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.WriteAllText(source, File.ReadAllText(System.IO.Path.Combine(fixture, "src", "main.rcs")));
        var arguments = new[] { CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source };
        AssertExternalConsumerArguments(arguments);
        var result = RunProcess(ConsumerPath, "dotnet", arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileSfxPlayProductFixture(string target, string extension, string name)
    {
        var fixture = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-sfx-play-product-v1", "src", "main.rcs");
        var assetFileName = target == "gb" ? "jump.gb.vgm" : "jump.vgm";
        var assetSource = System.IO.Path.Combine(CheckoutPath, "samples", "shared", "platformer-assets", "sfx", assetFileName);
        var assetDestination = System.IO.Path.Combine(ConsumerPath, "shared", "platformer-assets", "sfx", "jump.vgm");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(assetDestination)!);
        File.Copy(assetSource, assetDestination, overwrite: true);
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.Delete(output);
        File.Delete(output + ".sym");
        File.WriteAllText(source, File.ReadAllText(fixture));
        var arguments = new[]
        {
            CliPath,
            "--target", target,
            "--no-default-libraries",
            "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath,
            "--out", output,
            source,
        };
        AssertExternalConsumerArguments(arguments);
        var result = RunProcess(ConsumerPath, "dotnet", arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileWorldAssetFixture(string target, string extension, string name, bool includeProductPlugin = true)
    {
        var fixtureAssets = System.IO.Path.Combine(
            CheckoutPath, "validation", "fixtures", "requirement-lifetimes-nes-capability-v1", "assets");
        CopyDirectory(fixtureAssets, System.IO.Path.Combine(ConsumerPath, "assets"));
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.WriteAllText(source,
            $$"""
              import RetroSharp.Portable2D;

              SceneAsset Stage1 = Scene.Load("assets/world-activation/stage1.tmj");

              void Main()
              {
                  Video.Init();
                  i16 frameCount = 0;
                  while (true)
                  {
                      Video.WaitVBlank();
                      frameCount++;
                  }
              }
              """);
        var arguments = new[]
        {
            CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source,
        };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(ConsumerPath, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileCameraAabbTilesFixture(string target, string extension, string name, bool includeProductPlugin = true)
    {
        var sourceRoot = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-camera-world-query-v1");
        var fixtureRoot = System.IO.Path.Combine(ConsumerPath, name);
        CopyDirectory(sourceRoot, fixtureRoot);
        CopyDirectory(System.IO.Path.Combine(sourceRoot, "assets"), System.IO.Path.Combine(fixtureRoot, "src", "assets"));
        CopyDirectory(System.IO.Path.Combine(CheckoutPath, "samples", "shared"), System.IO.Path.Combine(Path, "samples", "shared"));
        var source = System.IO.Path.Combine(fixtureRoot, "src", "main.rcs");
        var output = OutputPath(name, extension);
        var arguments = new[]
        {
            CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source,
        };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(fixtureRoot, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileCameraAabbHitTopFixture(string target, string extension, string name, bool includeProductPlugin = true)
    {
        var sourceRoot = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-camera-aabb-hit-top-v1");
        var fixtureRoot = System.IO.Path.Combine(ConsumerPath, name);
        CopyDirectory(sourceRoot, fixtureRoot);
        CopyDirectory(System.IO.Path.Combine(sourceRoot, "assets"), System.IO.Path.Combine(fixtureRoot, "src", "assets"));
        CopyDirectory(System.IO.Path.Combine(CheckoutPath, "samples", "shared"), System.IO.Path.Combine(Path, "samples", "shared"));
        var source = System.IO.Path.Combine(fixtureRoot, "src", "main.rcs");
        var output = OutputPath(name, extension);
        var arguments = new[]
        {
            CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source,
        };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(fixtureRoot, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileCameraVerticalScrollMaxFixture(string target, string extension, string name)
    {
        var sourceRoot = System.IO.Path.Combine(CheckoutPath, "validation", "fixtures", "portable2d-camera-vertical-scroll-max-v1");
        var fixtureRoot = System.IO.Path.Combine(ConsumerPath, name);
        CopyDirectory(sourceRoot, fixtureRoot);
        var source = System.IO.Path.Combine(fixtureRoot, "src", "main.rcs");
        var output = OutputPath(name, extension);
        File.Delete(output);
        File.Delete(output + ".sym");
        var arguments = new[]
        {
            CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source,
        };
        AssertExternalConsumerArguments(arguments);
        var result = RunProcess(fixtureRoot, "dotnet", arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileTilemapSetupFixture(string target, string extension, string name, int tile, bool includeProductPlugin = true)
    {
        Directory.CreateDirectory(ConsumerPath);
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.Delete(output);
        File.WriteAllText(source,
            $$"""
              import RetroSharp.Portable2D;
              void Main()
              {
                  Tilemap.Set(3, 2, {{tile}});
                  Tilemap.Fill(4, 2, 2, 1, {{tile}});
                  Video.Init();
                  while (true) { Video.WaitVBlank(); }
              }
              """);
        var arguments = new[] { CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(ConsumerPath, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompilePaletteDeclarationFixture(string target, string extension, string name, bool includeProductPlugin = true)
    {
        Directory.CreateDirectory(ConsumerPath);
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.Delete(output);
        File.WriteAllText(source,
            """
            import RetroSharp.Portable2D;
            BackgroundPalette Background = Palette.Background(0, 0, 3, 1, 2);
            SpritePalette Hero = Palette.Sprite(0, 0, 0, 1, 3);
            SpritePalette Enemy = Palette.Sprite(1, 0, 3, 2, 1);
            void Main()
            {
                Video.Init();
                while (true) { Video.WaitVBlank(); }
            }
            """);
        var arguments = new[] { CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(ConsumerPath, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileRawPaletteFixture(
        string target,
        string extension,
        string name,
        bool includeProductPlugin = true,
        bool omitColor = false)
    {
        Directory.CreateDirectory(ConsumerPath);
        var source = System.IO.Path.Combine(ConsumerPath, name + ".rcs");
        var output = OutputPath(name, extension);
        File.Delete(output);
        var palette = omitColor
            ? "Palette.Set(3);"
            : target == "gb"
            ? "Palette.Set(0, 3);\n    Palette.Set(1, 2);\n    Palette.Set(2, 1);\n    Palette.Set(3, 0);"
            : "Palette.Set(0, 0x30);\n    Palette.Set(1, 0x21);\n    Palette.Set(2, 0x32);\n    Palette.Set(3, 0x03);";
        File.WriteAllText(source,
            $$"""
              import RetroSharp.Portable2D;
              void Main()
              {
                  Video.Init();
                  {{palette}}
                  while (true) { Video.WaitVBlank(); }
              }
              """);
        var arguments = new[] { CliPath, "--target", target, "--no-default-libraries", "--lib-path", ExternalLibraryPath,
            "--sdk-plugin-path", AuthorPluginPath, "--out", output, source };
        AssertExternalConsumerArguments(arguments);
        var result = RunWithExternalPlugin(ConsumerPath, includeProductPlugin, arguments);
        AssertFrozen();
        return result;
    }

    public ProcessResult CompileLanguageOnly(string target, string extension)
    {
        Directory.CreateDirectory(ConsumerPath);
        var source = System.IO.Path.Combine(ConsumerPath, "language-only.rcs");
        var output = System.IO.Path.Combine(ConsumerPath, "language-only" + extension);
        File.WriteAllText(source,
            $$"""
            void Main()
            {
                u8 bootMarker = 0;
                while (true) { bootMarker = {{LanguageBootMarker}}; }
            }
            """);
        var result = RunProcess(
            ConsumerPath,
            "dotnet",
            CliPath,
            "--target", target,
            "--no-default-libraries",
            "--symbols-out", output + ".sym",
            "--out", output,
            source);
        AssertFrozen();
        return result;
    }

    public ushort LanguageBootMarkerAddress(string extension) => SymbolAddress("language-only", extension, "bootMarker");

    public ProcessResult CompileWithMissingExplicitPath(string target, string extension, string option)
    {
        var output = OutputPath("missing-explicit-path", extension);
        var result = RunProcess(
            ConsumerPath, "dotnet", CliPath,
            "--target", target, "--no-default-libraries",
            option, System.IO.Path.Combine(Path, "absent-sdk"),
            "--out", output, System.IO.Path.Combine(ConsumerPath, "language-only.rcs"));
        Require(!File.Exists(output), "A missing explicitly requested SDK path produced a ROM.");
        AssertFrozen();
        return result;
    }

    public string OutputPath(string name, string extension) => System.IO.Path.Combine(ConsumerPath, name + extension);

    // The symbol file of a build of CompileSource or CompileProject.
    public string SymbolsPath(string name, string extension) => OutputPath(name, extension) + ".sym";

    /// <summary>The address the build named <paramref name="name"/> gives the variable <paramref name="variable"/>.</summary>
    public ushort SymbolAddress(string name, string extension, string variable) =>
        checked((ushort)RetroSharp.Sdk.CompilerModel.SymbolFileProjection.ParseSymbols(File.ReadAllText(SymbolsPath(name, extension)))[variable].Address);

    public void AssertFrozen()
    {
        var current = Inventory(System.IO.Path.Combine(Path, "frozen-compiler"));
        Require(frozenInventory.Count == current.Count && frozenInventory.All(entry =>
                    current.TryGetValue(entry.Key, out var hash) && hash == entry.Value),
            "A frozen compiler artifact changed during external SDK authoring or consumption.");
        RequireCompilerOnlyArtifactInventory(System.IO.Path.Combine(Path, "frozen-compiler"));
        RequireNoConcretePluginReferences(System.IO.Path.Combine(Path, "frozen-compiler"));
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }

    private void RequirePluginReferencesOnlyTheContract(string pluginPath)
    {
        using var stream = File.OpenRead(pluginPath);
        using var peReader = new PEReader(stream);
        var metadataReader = peReader.GetMetadataReader();
        var references = metadataReader.AssemblyReferences
            .Select(handle => metadataReader.GetAssemblyReference(handle))
            .Select(reference => metadataReader.GetString(reference.Name))
            .Where(name => name.StartsWith("RetroSharp.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Require(references.SequenceEqual(["RetroSharp.Sdk.Plugin.Abstractions"], StringComparer.Ordinal),
            "External SDK fixture references compiler assemblies other than RetroSharp.Sdk.Plugin.Abstractions: " +
            string.Join(", ", references));
        Require(metadataReader.GetString(metadataReader.GetAssemblyDefinition().Name) == "RetroSharp.Sdk.Plugins.Portable2D",
            "External authoring fixture must preserve the product Portable2D assembly identity.");
    }

    private void WritePluginProject(bool includeForbiddenCompilerReference)
    {
        var forbiddenSourcePath = System.IO.Path.Combine(AuthorSourcePath, "FrozenForbiddenCompilerReference.cs");
        if (includeForbiddenCompilerReference)
        {
            File.WriteAllText(
                forbiddenSourcePath,
                "using RetroSharp.Cli; internal static class FrozenForbiddenCompilerReference { internal static Type Value => typeof(CliRunner); }");
        }
        else if (File.Exists(forbiddenSourcePath))
        {
            File.Delete(forbiddenSourcePath);
        }

        var forbiddenReference = includeForbiddenCompilerReference
            ? $$"""
                    <Reference Include="RetroSharp.Cli">
                      <HintPath>{{CliPath}}</HintPath>
                      <Private>true</Private>
                    </Reference>
              """
            : string.Empty;
        File.WriteAllText(
            PluginProjectPath,
            $$"""
              <Project Sdk="Microsoft.NET.Sdk">
                <PropertyGroup>
                  <TargetFramework>net10.0</TargetFramework>
                  <AssemblyName>RetroSharp.Sdk.Plugins.Portable2D</AssemblyName>
                  <LangVersion>13.0</LangVersion>
                  <ImplicitUsings>enable</ImplicitUsings>
                  <Nullable>enable</Nullable>
                </PropertyGroup>
                <ItemGroup>
                  <AssemblyAttribute Include="System.Reflection.AssemblyMetadataAttribute">
                    <_Parameter1>RetroSharpProductVersion</_Parameter1>
                    <_Parameter2>1.0.0</_Parameter2>
                  </AssemblyAttribute>
                  <Reference Include="RetroSharp.Sdk.Plugin.Abstractions">
                    <HintPath>contracts/RetroSharp.Sdk.Plugin.Abstractions.dll</HintPath>
                    <Private>false</Private>
                  </Reference>
              {{forbiddenReference}}
                </ItemGroup>
              </Project>
              """);
        Require(!File.ReadAllText(PluginProjectPath).Contains("ProjectReference", StringComparison.Ordinal),
            "External authoring fixture must not reference a compiler project.");
    }

    private static readonly Lazy<IReadOnlyList<string>> CachedFrameworkReferencePaths = new(ResolveFrameworkReferencePaths);
    private static readonly Lazy<IReadOnlyList<MetadataReference>> CachedFrameworkReferences = new(() =>
        CachedFrameworkReferencePaths.Value.Select(path => MetadataReference.CreateFromFile(path)).ToArray());
    private static readonly Lazy<string> PluginCompilationEnvironmentHash = new(ComputePluginCompilationEnvironmentHash);
    private static readonly CSharpParseOptions PluginParseOptions =
        CSharpParseOptions.Default.WithLanguageVersion(PluginLanguageVersion);
    private static readonly CSharpCompilationOptions PluginCompilationOptions = new(
        OutputKind.DynamicallyLinkedLibrary,
        optimizationLevel: OptimizationLevel.Release,
        nullableContextOptions: NullableContextOptions.Enable,
        deterministic: true,
        assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default);
    private static readonly ConcurrentDictionary<string, byte[]> CompiledPluginMemoryCache = new();

    internal static IReadOnlyList<string> FrameworkReferencePaths => CachedFrameworkReferencePaths.Value;

    private string ComputePluginCompilationHash(bool includeForbiddenCompilerReference)
    {
        using var sha = SHA256.Create();
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);

        writer.Write(PluginCompilationEnvironmentHash.Value);
        var contractPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PluginProjectPath)!, "contracts", "RetroSharp.Sdk.Plugin.Abstractions.dll");
        writer.Write(Hash(contractPath));

        writer.Write(includeForbiddenCompilerReference);
        if (includeForbiddenCompilerReference)
        {
            writer.Write(Hash(CliPath));
        }

        var files = Directory.EnumerateFiles(AuthorSourcePath, "*.cs", SearchOption.AllDirectories)
            .OrderBy(file => System.IO.Path.GetRelativePath(AuthorSourcePath, file), StringComparer.Ordinal);

        foreach (var file in files)
        {
            writer.Write(System.IO.Path.GetRelativePath(AuthorSourcePath, file));
            var fileBytes = File.ReadAllBytes(file);
            writer.Write(fileBytes.Length);
            writer.Write(fileBytes);
        }

        writer.Flush();
        return Convert.ToHexStringLower(sha.ComputeHash(ms.ToArray()));
    }

    private void CompilePluginWithRoslyn(bool includeForbiddenCompilerReference)
    {
        var compilationHash = ComputePluginCompilationHash(includeForbiddenCompilerReference);
        var diskCacheRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "retrosharp-plugin-variant-cache-v3");
        var diskCacheDirectory = System.IO.Path.Combine(diskCacheRoot, compilationHash);

        if (CompiledPluginMemoryCache.TryGetValue(compilationHash, out var cachedBytes))
        {
            WriteEmittedPlugin(cachedBytes);
            return;
        }

        if (TryReadCachedPlugin(diskCacheDirectory, out var diskBytes))
        {
            CompiledPluginMemoryCache[compilationHash] = diskBytes;
            WriteEmittedPlugin(diskBytes);
            return;
        }

        var contractPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PluginProjectPath)!, "contracts", "RetroSharp.Sdk.Plugin.Abstractions.dll");
        var references = new List<MetadataReference>(CachedFrameworkReferences.Value)
        {
            MetadataReference.CreateFromFile(contractPath),
        };

        if (includeForbiddenCompilerReference)
        {
            references.Add(MetadataReference.CreateFromFile(CliPath));
        }

        var syntaxTrees = new List<SyntaxTree>();
        foreach (var file in Directory.EnumerateFiles(AuthorSourcePath, "*.cs", SearchOption.AllDirectories))
        {
            var sourceText = File.ReadAllText(file);
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(sourceText, PluginParseOptions, path: file, encoding: Encoding.UTF8));
        }

        syntaxTrees.Add(CSharpSyntaxTree.ParseText(PluginImplicitUsings, PluginParseOptions));

        var compilation = CSharpCompilation.Create(
            "RetroSharp.Sdk.Plugins.Portable2D",
            syntaxTrees,
            references,
            PluginCompilationOptions);

        using var ms = new MemoryStream();
        var emitResult = compilation.Emit(ms);
        if (!emitResult.Success)
        {
            var errors = emitResult.Diagnostics
                .Where(d => d.IsWarningAsError || d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.ToString());
            throw new InvalidOperationException($"Roslyn compilation of external plugin variant failed:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }

        var emittedBytes = ms.ToArray();
        var bytesToUse = emittedBytes;
        var sourceDirectory = System.IO.Path.Combine(diskCacheRoot, "source-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(sourceDirectory);
            File.WriteAllBytes(System.IO.Path.Combine(sourceDirectory, PluginAssemblyFileName), emittedBytes);
            File.WriteAllText(
                System.IO.Path.Combine(sourceDirectory, PluginHashFileName),
                Convert.ToHexStringLower(SHA256.HashData(emittedBytes)));
            TestArtifactCache.PublishDirectory(sourceDirectory, diskCacheDirectory, IsValidPluginCacheDirectory);
            if (TryReadCachedPlugin(diskCacheDirectory, out var publishedBytes))
            {
                bytesToUse = publishedBytes;
            }
        }
        catch
        {
            // Ignore disk cache write errors
        }
        finally
        {
            if (Directory.Exists(sourceDirectory))
            {
                try { Directory.Delete(sourceDirectory, recursive: true); } catch { }
            }
        }

        CompiledPluginMemoryCache[compilationHash] = bytesToUse;
        WriteEmittedPlugin(bytesToUse);
    }

    private static IReadOnlyList<string> ResolveFrameworkReferencePaths()
    {
        var dotnetRoot = System.IO.Path.GetDirectoryName(ResolveExecutable("dotnet"))!;
        var packRoot = System.IO.Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
        Require(Directory.Exists(packRoot), $"The .NET reference-pack root '{packRoot}' does not exist.");

        var referenceDirectory = Directory.EnumerateDirectories(packRoot)
            .Select(path => new
            {
                Path = path,
                Version = ParsePackVersion(System.IO.Path.GetFileName(path)),
            })
            .Where(candidate => candidate.Version?.Major == 10)
            .OrderByDescending(candidate => candidate.Version)
            .Select(candidate => System.IO.Path.Combine(candidate.Path, "ref", "net10.0"))
            .FirstOrDefault(Directory.Exists);
        Require(referenceDirectory is not null, $"No net10.0 reference assemblies were found under '{packRoot}'.");

        var paths = Directory.EnumerateFiles(referenceDirectory!, "*.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(System.IO.Path.GetFileName, StringComparer.Ordinal)
            .ToArray();
        Require(paths.Length > 0, $"The reference directory '{referenceDirectory}' contains no assemblies.");
        return paths;
    }

    private static Version? ParsePackVersion(string value)
    {
        var stablePart = value.Split('-', 2)[0];
        return Version.TryParse(stablePart, out var version) ? version : null;
    }

    private static string ComputePluginCompilationEnvironmentHash()
    {
        using var sha = SHA256.Create();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(PluginCacheFormatVersion);
        writer.Write(typeof(CSharpCompilation).Assembly.FullName ?? string.Empty);
        writer.Write(Hash(typeof(CSharpCompilation).Assembly.Location));
        writer.Write(PluginParseOptions.LanguageVersion.ToString());
        writer.Write(PluginParseOptions.Kind.ToString());
        writer.Write(PluginParseOptions.DocumentationMode.ToString());
        writer.Write(PluginImplicitUsings);
        writer.Write(PluginCompilationOptions.OutputKind.ToString());
        writer.Write(PluginCompilationOptions.OptimizationLevel.ToString());
        writer.Write(PluginCompilationOptions.NullableContextOptions.ToString());
        writer.Write(PluginCompilationOptions.Platform.ToString());
        writer.Write(PluginCompilationOptions.WarningLevel);
        writer.Write(PluginCompilationOptions.CheckOverflow);
        writer.Write(PluginCompilationOptions.AllowUnsafe);
        writer.Write(PluginCompilationOptions.Deterministic);
        writer.Write(PluginCompilationOptions.AssemblyIdentityComparer.GetType().AssemblyQualifiedName ?? string.Empty);
        foreach (var path in CachedFrameworkReferencePaths.Value)
        {
            writer.Write(System.IO.Path.GetFileName(path));
            writer.Write(Hash(path));
        }

        writer.Flush();
        return Convert.ToHexStringLower(sha.ComputeHash(stream.ToArray()));
    }

    private static bool IsValidPluginCacheDirectory(string directory) =>
        TryReadCachedPlugin(directory, out _);

    private static bool TryReadCachedPlugin(string directory, out byte[] bytes)
    {
        bytes = [];
        if (!Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            var entries = Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
                .Select(path => System.IO.Path.GetRelativePath(directory, path))
                .ToArray();
            if (entries.Length != 2 ||
                !entries.Contains(PluginAssemblyFileName, StringComparer.Ordinal) ||
                !entries.Contains(PluginHashFileName, StringComparer.Ordinal))
            {
                return false;
            }

            bytes = File.ReadAllBytes(System.IO.Path.Combine(directory, PluginAssemblyFileName));
            var expectedHash = File.ReadAllText(System.IO.Path.Combine(directory, PluginHashFileName)).Trim();
            var actualHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (!string.Equals(expectedHash, actualHash, StringComparison.Ordinal))
            {
                bytes = [];
                return false;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                bytes = [];
                return false;
            }

            var metadata = peReader.GetMetadataReader();
            if (!metadata.IsAssembly ||
                !string.Equals(
                    metadata.GetString(metadata.GetAssemblyDefinition().Name),
                    "RetroSharp.Sdk.Plugins.Portable2D",
                    StringComparison.Ordinal))
            {
                bytes = [];
                return false;
            }

            return true;
        }
        catch
        {
            bytes = [];
            return false;
        }
    }

    private void WriteEmittedPlugin(byte[] bytes)
    {
        var outputDir = System.IO.Path.GetDirectoryName(AuthorPluginPath)!;
        Directory.CreateDirectory(outputDir);
        File.WriteAllBytes(AuthorPluginPath, bytes);
        WritePluginMetadata();
    }

    private void WritePluginMetadata()
    {
        // Metadata derives from the frozen binary contract supplied to the external author.
        var contractPath = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(PluginProjectPath)!,
            "contracts", "RetroSharp.Sdk.Plugin.Abstractions.dll");
        using var stream = File.OpenRead(contractPath);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var versionAttribute = metadata.GetAssemblyDefinition().GetCustomAttributes()
            .Select(metadata.GetCustomAttribute).Single(attribute =>
                attribute.Constructor.Kind == HandleKind.MemberReference &&
                metadata.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is var parent &&
                parent.Kind == HandleKind.TypeReference &&
                metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name) == "AssemblyInformationalVersionAttribute");
        var blob = metadata.GetBlobReader(versionAttribute.Value);
        Require(blob.ReadUInt16() == 1, "Invalid frozen contract version attribute.");
        var contractVersion = blob.ReadSerializedString()!.Split('+')[0];
        var manifest = new
        {
            schemaVersion = 1,
            packageId = "RetroSharp.Portable2D",
            version = "1.0.0",
            kind = "sdk-plugin",
            libraryManifest = "retrosharp/retrosharp-library.json",
            plugin = new
            {
                assembly = System.IO.Path.GetFileName(AuthorPluginPath),
                requiredContractVersion = contractVersion,
                requiredCompilerAbi = "sdk-plugin-static-v2",
                targetFramework = "net10.0",
                entryPoint = "RetroSharp.Sdk.Plugins.Portable2D.Portable2DPluginEntryPoint",
                dependencies = Array.Empty<string>(),
            },
        };
        File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(AuthorPluginPath)!, "retrosharp-package.json"),
            System.Text.Json.JsonSerializer.Serialize(manifest));
    }

    private ProcessResult RunWithExternalPlugin(
        string workingDirectory,
        bool includeProductPlugin,
        params string[] arguments)
    {
        if (includeProductPlugin)
        {
            AssertExternalConsumerArguments(arguments);
            return RunProcess(workingDirectory, "dotnet", arguments);
        }

        var withoutPlugin = arguments.ToList();
        var pluginOption = withoutPlugin.IndexOf("--sdk-plugin-path");
        Require(pluginOption >= 0 && pluginOption + 1 < withoutPlugin.Count,
            "External consumer invocation must explicitly carry the Portable2D plugin path.");
        withoutPlugin.RemoveRange(pluginOption, 2);
        Require(!withoutPlugin.Contains(AuthorPluginPath, StringComparer.Ordinal),
            "Missing-plugin control retained the external Portable2D plugin path.");
        return RunProcess(workingDirectory, "dotnet", withoutPlugin.ToArray());
    }

    private static IReadOnlyDictionary<string, string> Inventory(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToDictionary(
                path => System.IO.Path.GetRelativePath(directory, path),
                Hash,
                StringComparer.Ordinal);

    private void AssertProductionSourceProvenance()
    {
        var production = SourceInventory(ProductionPluginSourcePath);
        var authoring = SourceInventory(AuthorSourcePath);
        Require(SourceInventoriesMatch(ProductManifest(ProductionSnapshotPath), productionProductManifest),
            "The snapshot of the productive Portable2D plugin, camera facade, or camera-limit contract source changed after the frozen manifest was captured.");
        Require(SourceInventoriesMatch(production, productionSourceHashes) &&
                SourceInventoriesMatch(authoring, productionSourceHashes) &&
                SourceInventoriesMatch(Inventory(ExternalProductLibraryPath), productionLibraryHashes),
            "External authoring V1 sources do not exactly match the production Portable2D sources.");
        Require(production.ContainsKey("Portable2DPlugin.cs") && production.ContainsKey("Portable2DPluginEntryPoint.cs") &&
                File.Exists(System.IO.Path.Combine(ExternalProductLibraryPath, "src", "camera.rcs")),
            "External authoring V1 is missing the production Portable2D descriptor, entry point, or camera facade source.");
    }

    private void RestoreProductionSources()
    {
        foreach (var file in Directory.EnumerateFiles(AuthorSourcePath, "*.cs", SearchOption.AllDirectories))
        {
            File.Delete(file);
        }

        CopyDirectory(ProductionPluginSourcePath, AuthorSourcePath, path => IsProductSourceFile(ProductionPluginSourcePath, path));
        CopyDirectory(ProductionLibraryPath, ExternalProductLibraryPath);
        AssertProductionSourceProvenance();
    }

    private void ApplyCameraAabbTilesVariantTwoValidatorDelta()
    {
        const string validationStart = "    private static void ValidateCameraAabbTiles(SdkPluginValidationContext context)";
        const string nextMember = "    private static void ValidateCameraAabbHitTop";
        const string variantValidation = """
                private static void ValidateCameraAabbTiles(SdkPluginValidationContext context)
                {
                    throw new InvalidOperationException("Frozen Portable2D replacement rejects Camera.AabbTiles.");
                }

            """;
        var sourcePath = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
        var source = File.ReadAllText(sourcePath);
        var start = source.IndexOf(validationStart, StringComparison.Ordinal);
        var end = source.IndexOf(nextMember, StringComparison.Ordinal);
        Require(start >= 0 && end > start && Count(source, validationStart) == 1 && Count(source, nextMember) == 1,
            "Frozen Camera.AabbTiles V2 could not locate the production validator exactly once.");
        File.WriteAllText(sourcePath, source[..start] + variantValidation + source[end..]);
    }

    private void ApplyCameraAabbHitTopVariantTwoValidatorDelta()
    {
        const string validationStart = "    private static void ValidateCameraAabbHitTop(SdkPluginValidationContext context)";
        const string nextMember = "    private static void ValidateWorldAabb";
        const string variantValidation = """
                private static void ValidateCameraAabbHitTop(SdkPluginValidationContext context)
                {
                    throw new InvalidOperationException("Frozen Portable2D replacement rejects Camera.AabbHitTop.");
                }

            """;
        var sourcePath = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
        var source = File.ReadAllText(sourcePath);
        var start = source.IndexOf(validationStart, StringComparison.Ordinal);
        var end = source.IndexOf(nextMember, StringComparison.Ordinal);
        Require(start >= 0 && end > start && Count(source, validationStart) == 1 && Count(source, nextMember) == 1,
            "Frozen Camera.AabbHitTop V2 could not locate the production validator exactly once.");
        File.WriteAllText(sourcePath, source[..start] + variantValidation + source[end..]);
    }

    private void ApplyCameraVerticalScrollMaxValidatorDelta()
    {
        const string original = "    private static void ValidateCameraVerticalScrollMax(SdkPluginValidationContext context)\n    {\n        if (context.RuntimeOperands.Count != 0 || context.CompileTimeOperands.Count != 0)\n            throw new SdkPluginContractException(\"Camera.VerticalScrollMax requires no operands.\");\n    }\n";
        const string replacement = "    private static void ValidateCameraVerticalScrollMax(SdkPluginValidationContext context)\n    {\n        throw new InvalidOperationException(\"Frozen Portable2D replacement rejects Camera.VerticalScrollMax.\");\n    }\n";
        var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
        var source = File.ReadAllText(path);
        Require(Count(source, original) == 1,
            "Frozen Camera.VerticalScrollMax V2 could not locate only the PRODUCT validator body exactly once.");
        File.WriteAllText(path, source.Replace(original, replacement, StringComparison.Ordinal));
    }

    private void ApplyAnimationFrameVariantTwoValidatorDelta()
    {
        const string validationStart = "    private static void ValidateAnimationFrame(SdkPluginValidationContext context)";
        const string nextMember = "    private static void ValidateWorldAssetOperand";
        const string variantValidation = """
                private static void ValidateAnimationFrame(SdkPluginValidationContext context)
                {
                    throw new InvalidOperationException("Frozen Portable2D replacement rejects Animation.Frame.");
                }

            """;
        var sourcePath = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
        var source = File.ReadAllText(sourcePath);
        var start = source.IndexOf(validationStart, StringComparison.Ordinal);
        var end = source.IndexOf(nextMember, StringComparison.Ordinal);
        Require(start >= 0 && end > start && Count(source, validationStart) == 1 && Count(source, nextMember) == 1,
            "Frozen Animation.Frame variant V2 could not locate the production validator exactly once.");
        File.WriteAllText(sourcePath, source[..start] + variantValidation + source[end..]);
    }

    private void ApplyMusicPlayProductAbsenceDelta(byte marker)
    {
        var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
        var source = File.ReadAllText(path);
        var fragment = marker switch
        {
            MusicPlayDescriptorRemovalMarker => "            new SdkPluginOperationDescriptor(MusicPlayOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,\n                [new(0, SdkPluginOperandRole.AssetRef, MusicAssetResourceId)], [MusicPlayCapabilityId]),\n",
            MusicPlayCapabilityRemovalMarker => "            new(MusicPlayCapabilityId),\n",
            MusicPlayHookRemovalMarker => "            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, MusicPlayOperationId, [MusicPlayCapabilityId]),\n",
            _ => throw new InvalidOperationException("Unknown Music.Play product absence marker."),
        };
        Require(Count(source, fragment) == 1, "Frozen Music.Play V2 could not locate exactly one PRODUCT fragment.");
        File.WriteAllText(path, source.Replace(fragment, string.Empty, StringComparison.Ordinal));
    }

    private void ApplySfxPlayProductAbsenceDelta(byte marker)
    {
        var path = System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs");
        var source = File.ReadAllText(path);
        var fragment = marker switch
        {
            SfxPlayDescriptorRemovalMarker => "            new SdkPluginOperationDescriptor(SfxPlayOperationId, SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement,\n                [new(0, SdkPluginOperandRole.AssetRef, SfxAssetResourceId)], [SfxPlayCapabilityId]),\n",
            SfxPlayCapabilityRemovalMarker => "            new(SfxPlayCapabilityId),\n",
            SfxPlayHookRemovalMarker => "            target => SdkPluginTargetLoweringDescriptor.LibraryEmitter(target, SfxPlayOperationId, [SfxPlayCapabilityId]),\n",
            _ => throw new InvalidOperationException("Unknown Sfx.Play product absence marker."),
        };
        Require(Count(source, fragment) == 1, "Frozen Sfx.Play V2 could not locate exactly one PRODUCT fragment.");
        File.WriteAllText(path, source.Replace(fragment, string.Empty, StringComparison.Ordinal));
    }

    private void AssertVariantSource(byte marker)
    {
        if (marker == FirstMarker)
        {
            AssertProductionSourceProvenance();
            return;
        }

        Require(marker is SfxPlayDescriptorRemovalMarker or SfxPlayCapabilityRemovalMarker or SfxPlayHookRemovalMarker or AnimationFrameValidatorMarker or MusicPlayDescriptorRemovalMarker or MusicPlayCapabilityRemovalMarker or MusicPlayHookRemovalMarker or CameraAabbTilesValidatorMarker or CameraAabbTilesCapabilityRemovalMarker or CameraAabbHitTopValidatorMarker or CameraAabbHitTopCapabilityRemovalMarker or CameraVerticalScrollMaxValidatorMarker or CameraVerticalScrollMaxCapabilityRemovalMarker or CameraVerticalScrollMaxReturnKindMarker or CameraVerticalScrollMaxLegacyFallbackMarker or CameraVerticalScrollMaxProductAbsentMarker, $"Unknown frozen Portable2D source variant marker '{marker}'.");
        var current = SourceInventory(AuthorSourcePath);
        var changed = current.Where(entry => !productionSourceHashes.TryGetValue(entry.Key, out var hash) || hash != entry.Value)
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var expectedChangedSources = marker == CameraVerticalScrollMaxProductAbsentMarker
            ? new[] { "Portable2DPluginEntryPoint.cs" }
            : new[] { "Portable2DPlugin.cs" };
        Require(changed.SequenceEqual(expectedChangedSources, StringComparer.Ordinal),
            "Frozen variant V2 changed a PRODUCT source outside its permitted replacement.");
        var variantSource = File.ReadAllText(System.IO.Path.Combine(AuthorSourcePath, "Portable2DPlugin.cs"));
        var changedLibrary = Inventory(ExternalProductLibraryPath)
            .Where(entry => !productionLibraryHashes.TryGetValue(entry.Key, out var hash) || hash != entry.Value)
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Require(changedLibrary.Length == 0,
            "Frozen variant V2 changed an external Portable2D library file outside its permitted product replacement.");
        if (marker == CameraVerticalScrollMaxProductAbsentMarker)
        {
            Require(File.ReadAllText(System.IO.Path.Combine(AuthorSourcePath, "Portable2DPluginEntryPoint.cs"))
                    .Contains("internal sealed class Portable2DPluginEntryPoint", StringComparison.Ordinal),
                "Frozen Camera.VerticalScrollMax PRODUCT-absence variant retained a public entry point.");
            return;
        }

        var delta = marker switch
        {
            AnimationFrameValidatorMarker => "Frozen Portable2D replacement rejects Animation.Frame.",
            MusicPlayDescriptorRemovalMarker or MusicPlayCapabilityRemovalMarker or MusicPlayHookRemovalMarker => "MusicPlayOperationId",
            SfxPlayDescriptorRemovalMarker or SfxPlayCapabilityRemovalMarker or SfxPlayHookRemovalMarker => "SfxPlayOperationId",
            CameraAabbTilesValidatorMarker => "Frozen Portable2D replacement rejects Camera.AabbTiles.",
            CameraAabbTilesCapabilityRemovalMarker => "CameraAabbTilesCapabilityId",
            CameraAabbHitTopValidatorMarker => "Frozen Portable2D replacement rejects Camera.AabbHitTop.",
            CameraAabbHitTopCapabilityRemovalMarker => "CameraAabbHitTopCapabilityId",
            CameraVerticalScrollMaxValidatorMarker => "Frozen Portable2D replacement rejects Camera.VerticalScrollMax.",
            CameraVerticalScrollMaxCapabilityRemovalMarker => "CameraVerticalScrollMaxCapabilityId",
            CameraVerticalScrollMaxReturnKindMarker => "OperationId: CameraVerticalScrollMaxOperationId,\n                ReturnKind: SdkPluginReturnKind.I16,",
            CameraVerticalScrollMaxLegacyFallbackMarker => "[intrinsic(\"camera_vertical_scroll_max\")]",
            _ => throw new InvalidOperationException($"Unknown frozen Portable2D source variant marker '{marker}'."),
        };
        Require(variantSource.Contains(delta, StringComparison.Ordinal),
            "Frozen variant V2 is missing its localized Portable2D validation delta.");
    }

    private void AssertExternalConsumerArguments(IReadOnlyList<string> arguments)
    {
        Require(arguments.Contains("--no-default-libraries", StringComparer.Ordinal),
            "Frozen external consumer must opt out of CLI default libraries.");
        Require(ContainsOption(arguments, "--lib-path", ExternalLibraryPath),
            "Frozen external consumer must use the copied external Portable2D library path.");
        Require(ContainsOption(arguments, "--sdk-plugin-path", AuthorPluginPath),
            "Frozen external consumer must use the externally authored Portable2D plugin path.");
        Require(!arguments.Any(argument => argument.StartsWith(System.IO.Path.Combine(Path, "frozen-compiler", "sdk"), StringComparison.Ordinal)),
            "Frozen external consumer unexpectedly uses an SDK path inside the frozen compiler.");
    }

    private string ProductionSnapshotPath { get; }

    private string ProductionPluginSourcePath => ProductionPluginSourcePathIn(ProductionSnapshotPath);

    private string ProductionLibraryPath => ProductionLibraryPathIn(ProductionSnapshotPath);

    private sealed record ProductionSnapshot(string Path, string CompilerDirectory);

    // Taken once per process and checkout: the compiler sources, the production plugin sources, the Portable2D library
    // and every file of the product manifest, then the compiler built from that copy.
    private static ProductionSnapshot TakeProductionSnapshot(string checkoutPath)
    {
        var snapshotPath = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "retrosharp-frozen-production-snapshot", Guid.NewGuid().ToString("N"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(snapshotPath, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of a temporary copy.
            }
        };
        Directory.CreateDirectory(snapshotPath);
        CompilerOnlyBuildFixture.StageCompilerSources(checkoutPath, snapshotPath);
        SnapshotProductionSources(checkoutPath, snapshotPath);
        return new ProductionSnapshot(snapshotPath, CompilerOnlyBuildFixture.GetOrPublishShared(snapshotPath));
    }

    private static string ProductionPluginSourcePathIn(string checkoutOrSnapshot) =>
        System.IO.Path.Combine(checkoutOrSnapshot, "src", "RetroSharp.Sdk.Plugins.Portable2D");

    private static string ProductionLibraryPathIn(string checkoutOrSnapshot) =>
        System.IO.Path.Combine(checkoutOrSnapshot, "sdk", "RetroSharp.Portable2D");

    // Copies, with the checkout's layout, the production plugin sources, the Portable2D library and every file of the
    // product manifest.
    private static void SnapshotProductionSources(string checkoutPath, string snapshotPath)
    {
        var pluginSourcePath = ProductionPluginSourcePathIn(checkoutPath);
        CopyDirectory(pluginSourcePath, ProductionPluginSourcePathIn(snapshotPath), include: path => IsProductSourceFile(pluginSourcePath, path));
        CopyDirectory(ProductionLibraryPathIn(checkoutPath), ProductionLibraryPathIn(snapshotPath));
        foreach (var manifestPath in ProductManifestPaths)
        {
            var destination = System.IO.Path.Combine(snapshotPath, manifestPath);
            if (!File.Exists(destination))
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
                File.Copy(System.IO.Path.Combine(checkoutPath, manifestPath), destination);
            }
        }
    }

    private string ExternalProductLibraryPath => System.IO.Path.Combine(
        ExternalLibraryPath,
        "RetroSharp.Portable2D");

    private static bool ContainsOption(IReadOnlyList<string> arguments, string option, string value)
    {
        var index = arguments.ToList().IndexOf(option);
        return index >= 0 && index + 1 < arguments.Count && arguments[index + 1] == value;
    }

    private static IReadOnlyDictionary<string, string> SourceInventory(string directory) =>
        Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => IsProductSourceFile(directory, path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToDictionary(path => System.IO.Path.GetRelativePath(directory, path), Hash, StringComparer.Ordinal);

    // The plugin contract sources the descriptor and its contract families live in.
    internal static readonly string[] PluginContractSourcePaths =
    [
        "src/RetroSharp.Sdk.Plugin.Abstractions/SdkPluginDescriptor.cs",
        "src/RetroSharp.Sdk.Plugin.Abstractions/SdkPluginOperations.cs",
        "src/RetroSharp.Sdk.Plugin.Abstractions/SdkPluginResources.cs",
        "src/RetroSharp.Sdk.Plugin.Abstractions/SdkPluginTargetLowering.cs",
        "src/RetroSharp.Sdk.Plugin.Abstractions/SdkPluginTargetPorts.cs",
        "src/RetroSharp.Sdk.Plugin.Abstractions/SdkPluginValidation.cs",
    ];

    private static readonly string[] ProductManifestPaths =
    [
        "src/RetroSharp.Sdk.Plugins.Portable2D/Portable2DPlugin.cs",
        "sdk/RetroSharp.Portable2D/src/camera.rcs",
        .. PluginContractSourcePaths,
    ];

    private static IReadOnlyDictionary<string, string> ProductManifest(string checkoutOrSnapshot) =>
        ProductManifestPaths.ToDictionary(path => path, path => Hash(System.IO.Path.Combine(checkoutOrSnapshot, path)), StringComparer.Ordinal);

    private static bool IsProductSourceFile(string root, string path)
    {
        var relativePath = System.IO.Path.GetRelativePath(root, path);
        return relativePath.EndsWith(".cs", StringComparison.Ordinal) &&
               !relativePath.StartsWith("obj" + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !relativePath.StartsWith("bin" + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static int Count(string source, string value) => source.Split(value, StringSplitOptions.None).Length - 1;

    private static bool SourceInventoriesMatch(
        IReadOnlyDictionary<string, string> actual,
        IReadOnlyDictionary<string, string> expected) =>
        actual.Count == expected.Count && actual.All(entry =>
            expected.TryGetValue(entry.Key, out var hash) && hash == entry.Value);

    private static void CopyDirectory(string source, string destination, Func<string, bool>? include = null)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(System.IO.Path.Combine(destination, System.IO.Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (include is not null && !include(file))
            {
                continue;
            }

            var destinationPath = System.IO.Path.Combine(destination, System.IO.Path.GetRelativePath(source, file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destinationPath)!);
            File.Copy(file, destinationPath, overwrite: true);
        }
    }

    public static void RequireCompilerOnlyArtifactInventory(string directory)
    {
        RequireArtifactInventory(directory, CompilerArtifactFiles());
        var expectedDirectories = new HashSet<string>(StringComparer.Ordinal)
        {
            "runtimes", "runtimes/win", "runtimes/win/lib", "runtimes/win/lib/net8.0",
        };
        var actualDirectories = Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories)
            .Select(path => System.IO.Path.GetRelativePath(directory, path).Replace('\\', '/'))
            .ToHashSet(StringComparer.Ordinal);
        Require(expectedDirectories.SetEquals(actualDirectories),
            "Compiler-only artifact contains unexpected or missing directories.");
    }

    public static void RequireBundledArtifactInventory(string directory, string sourceLibraryDirectory)
    {
        var bundledFiles = Directory.EnumerateFiles(sourceLibraryDirectory, "*", SearchOption.AllDirectories)
            .Select(path => "sdk/RetroSharp.Portable2D/" +
                System.IO.Path.GetRelativePath(sourceLibraryDirectory, path).Replace('\\', '/'));
        var checkoutRoot = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(sourceLibraryDirectory)!)!;
        var templateSource = System.IO.Path.Combine(checkoutRoot, "templates", "RetroSharp.Templates", "content");
        var templateFiles = new[] { "platformer", "basic", "minimal" }
            .SelectMany(name => Directory.EnumerateFiles(System.IO.Path.Combine(templateSource, name), "*", SearchOption.AllDirectories)
                .Select(path => "templates/" + name + "/" +
                    System.IO.Path.GetRelativePath(System.IO.Path.Combine(templateSource, name), path).Replace('\\', '/')));
        RequireArtifactInventory(directory, CompilerArtifactFiles()
            .Concat(bundledFiles)
            .Concat(templateFiles)
            .Append("sdk/plugins/RetroSharp.Sdk.Plugins.Portable2D.dll"));
    }

    private static IEnumerable<string> CompilerArtifactFiles()
    {
        // Exact inventory for the documented framework-dependent net10.0 build/publish,
        // with default portable PDBs in Debug and Release and a platform-specific apphost.
        // The compiler's own assemblies are the projects RetroSharp.Cli references in a compiler-only build.
        var compilerDlls = CompilerProjectGraph.CompilerOnly.Select(project => project + ".dll").ToArray();
        string[] dependencyDlls =
        [
            "Antlr4.Runtime.Standard.dll",
            "CSharpFunctionalExtensions.dll",
            "DynamicData.dll",
            "Microsoft.Bcl.HashCode.dll",
            "Microsoft.Reactive.Testing.dll",
            "MoreLinq.dll",
            "Newtonsoft.Json.dll",
            "NodaTime.dll",
            "NuGet.Common.dll",
            "NuGet.Commands.dll",
            "NuGet.Configuration.dll",
            "NuGet.Credentials.dll",
            "NuGet.DependencyResolver.Core.dll",
            "NuGet.Frameworks.dll",
            "NuGet.LibraryModel.dll",
            "NuGet.Packaging.dll",
            "NuGet.ProjectModel.dll",
            "NuGet.Protocol.dll",
            "NuGet.Versioning.dll",
            "Microsoft.Extensions.FileSystemGlobbing.dll",
            "Optional.dll",
            "ReactiveUI.dll",
            "Serilog.dll",
            "SoulConverter.dll",
            "Splat.dll",
            "System.IO.Abstractions.dll",
            "System.Reactive.dll",
            "System.Security.Cryptography.Pkcs.dll",
            "System.Security.Cryptography.ProtectedData.dll",
            "Zafiro.Core.dll",
        ];
        return compilerDlls
            .Concat(compilerDlls.Select(file => System.IO.Path.ChangeExtension(file, ".pdb")))
            .Concat(dependencyDlls)
            .Concat([
                "RetroSharp.Cli.runtimeconfig.json",
                "RetroSharp.Cli.deps.json",
                "runtimes/win/lib/net8.0/System.Security.Cryptography.Pkcs.dll",
                OperatingSystem.IsWindows() ? "RetroSharp.Cli.exe" : "RetroSharp.Cli",
            ]);
    }

    private static void RequireArtifactInventory(string directory, IEnumerable<string> expectedFiles)
    {
        var expected = expectedFiles.ToHashSet(StringComparer.Ordinal);
        var actual = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => System.IO.Path.GetRelativePath(directory, path).Replace('\\', '/'))
            .ToHashSet(StringComparer.Ordinal);
        var missing = expected.Except(actual).Order(StringComparer.Ordinal).ToArray();
        var unexpected = actual.Except(expected).Order(StringComparer.Ordinal).ToArray();
        Require(missing.Length == 0 && unexpected.Length == 0,
            $"Compiler artifact inventory mismatch. Missing: [{string.Join(", ", missing)}]. " +
            $"Unexpected: [{string.Join(", ", unexpected)}].");
    }

    public static void RequireNoConcretePluginReferences(string directory)
    {
        foreach (var dllPath in Directory.EnumerateFiles(directory, "*.dll", SearchOption.AllDirectories))
        {
            using var stream = File.OpenRead(dllPath);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                continue;
            }

            var metadataReader = peReader.GetMetadataReader();
            var references = metadataReader.AssemblyReferences
                .Select(handle => metadataReader.GetAssemblyReference(handle))
                .Select(reference => metadataReader.GetString(reference.Name))
                .Where(name => name.StartsWith("RetroSharp.", StringComparison.Ordinal))
                .ToArray();

            foreach (var reference in references)
            {
                Require(!reference.StartsWith("RetroSharp.Sdk.Plugins.", StringComparison.Ordinal),
                    $"Assembly '{System.IO.Path.GetFileName(dllPath)}' in compiler-only output references concrete plugin assembly '{reference}'.");
            }

            if (System.IO.Path.GetFileName(dllPath) == "RetroSharp.Cli.dll")
            {
                // The CLI reaches the SDK frontend through the targets. Other assemblies need a direct reference.
                var unexpected = references
                    .Except(CompilerProjectGraph.CliReferences.Append("RetroSharp.Sdk.Frontend"), StringComparer.Ordinal)
                    .ToArray();
                Require(unexpected.Length == 0,
                    $"RetroSharp.Cli.dll references unexpected compiler assemblies: {string.Join(", ", unexpected)}");
            }
        }
    }

    private static void RequireNoRepositoryAncestor(string path)
    {
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
        {
            Require(!File.Exists(System.IO.Path.Combine(directory.FullName, "RetroSharp.sln")),
                $"Frozen compiler unexpectedly has checkout ancestor '{directory.FullName}'.");
        }
    }

    internal static ProcessResult RunProcess(string workingDirectory, string fileName, params string[] arguments) =>
        RunProcessWithEnvironmentTrap(workingDirectory, fileName, customAfterMicrosoftCommonTargets: null, arguments);

    private static ProcessResult RunProcessWithEnvironmentTrap(
        string workingDirectory,
        string fileName,
        string? customAfterMicrosoftCommonTargets,
        params string[] arguments)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(ResolveExecutable(fileName))
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (customAfterMicrosoftCommonTargets is not null)
        {
            process.StartInfo.Environment["CustomAfterMicrosoftCommonTargets"] = customAfterMicrosoftCommonTargets;
        }

        ConfigureIsolatedEnvironment(process.StartInfo, workingDirectory);
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new ProcessResult(
            process.ExitCode,
            stdout.GetAwaiter().GetResult(),
            stderr.GetAwaiter().GetResult(),
            arguments.ToArray());
    }

    private static void ConfigureIsolatedEnvironment(ProcessStartInfo startInfo, string workingDirectory)
    {
        var baseDir = workingDirectory.StartsWith(System.IO.Path.GetTempPath(), StringComparison.Ordinal)
            ? workingDirectory
            : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "retrosharp-isolated-" + Guid.NewGuid().ToString("N"));
        var dotnetHome = System.IO.Path.Combine(baseDir, ".dotnet-home");
        var temporaryDirectory = System.IO.Path.Combine(baseDir, ".tmp");
        Directory.CreateDirectory(dotnetHome);
        Directory.CreateDirectory(temporaryDirectory);

        startInfo.Environment.Clear();
        startInfo.Environment["DOTNET_CLI_HOME"] = dotnetHome;
        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        // An isolated build starts MSBuild nodes of its own: one that reuses the machine's waits forever on a node that
        // accepts no connection, as a node left hung by another build does.
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["DOTNET_ROOT"] = System.IO.Path.GetDirectoryName(ResolveExecutable("dotnet"))!;
        startInfo.Environment["HOME"] = dotnetHome;
        startInfo.Environment["TMP"] = temporaryDirectory;
        startInfo.Environment["TEMP"] = temporaryDirectory;
        startInfo.Environment["TMPDIR"] = temporaryDirectory;

        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(path))
        {
            startInfo.Environment["PATH"] = path;
        }

        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(javaHome))
        {
            startInfo.Environment["JAVA_HOME"] = javaHome;
        }

        var nugetPackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        if (Directory.Exists(nugetPackages))
        {
            startInfo.Environment["NUGET_PACKAGES"] = nugetPackages;
        }

        // Antlr4BuildTasks downloads its JRE and its tool jar into the user profile ($HOME/.jre and $HOME/.m2). The
        // isolated HOME is new on every run, so it shares those caches (when they exist) instead of downloading
        // them on each cold build.
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var cache in new[] { ".jre", ".m2" })
        {
            var userCache = System.IO.Path.Combine(userProfile, cache);
            var isolatedCache = System.IO.Path.Combine(dotnetHome, cache);
            if (Directory.Exists(userCache) && !Directory.Exists(isolatedCache))
            {
                Directory.CreateSymbolicLink(isolatedCache, userCache);
            }
        }
    }

    private static string ResolveExecutable(string fileName)
    {
        if (!string.Equals(fileName, "dotnet", StringComparison.Ordinal))
        {
            return fileName;
        }

        var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(dotnetHost) && File.Exists(dotnetHost))
        {
            return dotnetHost;
        }

        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        var hostFromRoot = string.IsNullOrWhiteSpace(dotnetRoot)
            ? null
            : System.IO.Path.Combine(dotnetRoot, "dotnet");
        if (hostFromRoot is not null && File.Exists(hostFromRoot))
        {
            return hostFromRoot;
        }

        throw new InvalidOperationException("Frozen SDK consumer acceptance requires DOTNET_HOST_PATH or DOTNET_ROOT.");
    }

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    internal sealed record ProcessResult(
        int ExitCode,
        string StandardOutput,
        string StandardError,
        IReadOnlyList<string> Arguments)
    {
        public string CombinedOutput => $"{StandardOutput}{StandardError}";
    }
}
