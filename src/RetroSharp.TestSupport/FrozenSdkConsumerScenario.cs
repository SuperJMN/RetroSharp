namespace RetroSharp.TestSupport;

using RetroSharp.Cli;
using RetroSharp.Cli.Tests;
using Xunit;
using ProcessResult = RetroSharp.Cli.Tests.FrozenSdkConsumerFixture.ProcessResult;

/// <summary>A frozen consumer's input-query program running on a target: it stores a result byte each frame.</summary>
internal interface IFrozenInputRun
{
    ISet<string> Held { get; }

    /// <summary>Runs until the program's result byte holds a value, and fails if it never does.</summary>
    void RunUntilResult(int value);
}

/// <summary>
/// What one target shows of the ROMs a frozen consumer builds (<see cref="FrozenSdkConsumerScenario"/>):
/// each check runs a ROM on the target's test CPU and asserts what it shows there, never resetting
/// and writing video memory only while the hardware allows it.
/// </summary>
internal interface IFrozenConsumerTarget
{
    /// <summary>The CLI's <c>--target</c>: <c>gb</c>, <c>nes</c>.</summary>
    string Target { get; }

    /// <summary>The ROM file extension: <c>.gb</c>, <c>.nes</c>.</summary>
    string Extension { get; }

    /// <summary>The raw palette program set background colors 1 to 3.</summary>
    void AssertRawPalette(byte[] rom);

    /// <summary>The palette declaration program set its background and sprite palettes.</summary>
    void AssertPaletteDeclaration(byte[] rom);

    /// <summary>The tilemap setup program put <paramref name="tile"/> in row 2, columns 3 to 5.</summary>
    void AssertTilemap(byte[] rom, int tile);

    /// <summary>The language-only program, built without any SDK, stores the boot marker at <paramref name="marker"/>.</summary>
    void AssertLanguageBoot(byte[] rom, ushort marker);

    /// <summary>Runs the input program until it stores 9 in its result, at <paramref name="result"/>, before its first poll.</summary>
    IFrozenInputRun StartInputQueries(byte[] rom, ushort result);

    /// <summary>The sound effect program writes the sound hardware.</summary>
    void AssertSfxPlays(byte[] rom);

    /// <summary>The sprite asset program shows its one sprite and hides every other slot.</summary>
    void AssertSpriteAsset(byte[] rom);

    /// <summary>The world asset program uploads its tiles.</summary>
    void AssertWorldAsset(byte[] rom);

    /// <summary>The animation frame program reads frame 2 of its clip.</summary>
    void AssertAnimationFrame(byte[] rom);
}

/// <summary>
/// A compiler copied out of the checkout, frozen, consumes the Portable2D product as an external SDK
/// author builds it (<see cref="FrozenSdkConsumerFixture"/>), the same on every target (#1395): each
/// product variant decides what the consumer accepts without the compiler changing, a consumer
/// without the product is rejected, and a rejected build writes no ROM. The Game Boy project and,
/// for the NES, the CLI project run these through their <see cref="IFrozenConsumerTarget"/>.
/// The product variants are compiled once per machine and shared through a cache, so a scenario
/// costs the compiler processes it runs (about 0.7 s each); the long story of the language boot
/// and the product families is split into scenarios with their own frozen compiler so that they
/// run side by side.
/// </summary>
internal sealed class FrozenSdkConsumerScenario(IFrozenConsumerTarget target)
{
    private string TargetName => target.Target;

    private string Extension => target.Extension;

    /// <summary>A raw palette program sets its colors with the product, is refused without it, and a call short of a color is refused.</summary>
    public void RawPaletteNeedsTheProduct()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var built = fixture.CompileRawPaletteFixture(TargetName, Extension, "raw-palette-product");
        AssertBuilt(built);
        target.AssertRawPalette(Rom(fixture, "raw-palette-product"));

        var absent = fixture.CompileRawPaletteFixture(TargetName, Extension, "raw-palette-no-product", includeProductPlugin: false);
        AssertRejected(fixture, absent, "raw-palette-no-product");

        var malformed = fixture.CompileRawPaletteFixture(TargetName, Extension, "raw-palette-arity", omitColor: true);
        AssertRejected(fixture, malformed, "raw-palette-arity", "RS1205: Expected argument 2 for 'Palette.Set'");
        fixture.AssertFrozen();
    }

    /// <summary>A palette declaration program sets its palettes with the product, and is refused without it.</summary>
    public void PaletteDeclarationNeedsTheProduct()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var built = fixture.CompilePaletteDeclarationFixture(TargetName, Extension, "palette-product");
        AssertBuilt(built);
        target.AssertPaletteDeclaration(Rom(fixture, "palette-product"));

        var absent = fixture.CompilePaletteDeclarationFixture(TargetName, Extension, "palette-no-product", includeProductPlugin: false);
        AssertRejected(fixture, absent, "palette-no-product");
        fixture.AssertFrozen();
    }

    /// <summary>A tilemap setup program puts its tile with the product and boots safely, and is refused without it.</summary>
    public void TilemapSetupNeedsTheProduct()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var built = fixture.CompileTilemapSetupFixture(TargetName, Extension, "tilemap-product", 1);
        AssertBuilt(built);
        target.AssertTilemap(Rom(fixture, "tilemap-product"), 1);

        var withoutProduct = fixture.CompileTilemapSetupFixture(TargetName, Extension, "tilemap-no-product", 1, includeProductPlugin: false);
        AssertRejected(fixture, withoutProduct, "tilemap-no-product");
        fixture.AssertFrozen();
    }

    public void ReplacementControlsCameraAabbTilesBeforeRomOutput()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var v1 = fixture.CompileCameraAabbTilesFixture(TargetName, Extension, "camera-aabb-v1");
        AssertBuilt(v1);
        Assert.True(File.Exists(fixture.OutputPath("camera-aabb-v1", Extension)));

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraAabbTilesValidatorMarker);
        var v2 = fixture.CompileCameraAabbTilesFixture(TargetName, Extension, "camera-aabb-v2");
        AssertRejected(fixture, v2, "camera-aabb-v2", "Frozen Portable2D replacement rejects Camera.AabbTiles.");
        fixture.AssertFrozen();

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraAabbTilesCapabilityRemovalMarker);
        var missingCapability = fixture.CompileCameraAabbTilesFixture(TargetName, Extension, "camera-aabb-missing-capability");
        AssertRejected(fixture, missingCapability, "camera-aabb-missing-capability");

        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var alternateBuiltin = fixture.CompileCameraAabbTilesFixture(TargetName, Extension, "camera-aabb-no-product", includeProductPlugin: false);
        AssertRejected(fixture, alternateBuiltin, "camera-aabb-no-product");
    }

    public void ReplacementControlsWordCameraAabbHitTopBeforeRomOutput()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var v1 = fixture.CompileCameraAabbHitTopFixture(TargetName, Extension, "camera-aabb-hit-top");
        AssertBuilt(v1);
        Assert.True(File.Exists(fixture.OutputPath("camera-aabb-hit-top", Extension)));
        File.Delete(fixture.OutputPath("camera-aabb-hit-top", Extension));

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraAabbHitTopValidatorMarker);
        var v2 = fixture.CompileCameraAabbHitTopFixture(TargetName, Extension, "camera-aabb-hit-top");
        Assert.Equal(v1.Arguments, v2.Arguments);
        AssertRejected(fixture, v2, "camera-aabb-hit-top", "Frozen Portable2D replacement rejects Camera.AabbHitTop.");
        fixture.AssertFrozen();

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraAabbHitTopCapabilityRemovalMarker);
        var missingCapability = fixture.CompileCameraAabbHitTopFixture(TargetName, Extension, "camera-aabb-hit-top-missing-capability");
        AssertRejected(fixture, missingCapability, "camera-aabb-hit-top-missing-capability");

        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var missingProduct = fixture.CompileCameraAabbHitTopFixture(TargetName, Extension, "camera-aabb-hit-top-no-product", includeProductPlugin: false);
        AssertRejected(fixture, missingProduct, "camera-aabb-hit-top-no-product");
    }

    public void DescriptorOwnsByteCameraVerticalScrollMaxBeforeRomOutput()
    {
        const string name = "camera-vertical-scroll-max-product";
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var v1 = fixture.CompileCameraVerticalScrollMaxFixture(TargetName, Extension, name);
        AssertBuilt(v1);
        Assert.True(File.Exists(fixture.OutputPath(name, Extension)));
        var productV1Hash = fixture.ExternalProductPluginHash;

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraVerticalScrollMaxValidatorMarker);
        Assert.NotEqual(productV1Hash, fixture.ExternalProductPluginHash);
        var validator = fixture.CompileCameraVerticalScrollMaxFixture(TargetName, Extension, name);
        Assert.Equal(v1.Arguments, validator.Arguments);
        AssertRejected(fixture, validator, name, "Frozen Portable2D replacement rejects Camera.VerticalScrollMax.");
        fixture.AssertFrozen();

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraVerticalScrollMaxCapabilityRemovalMarker);
        fixture.AssertCameraVerticalScrollMaxCapabilityIsRemoved();
        var capability = fixture.CompileCameraVerticalScrollMaxFixture(TargetName, Extension, name);
        Assert.Equal(v1.Arguments, capability.Arguments);
        AssertRejected(fixture, capability, name, "broke the plugin API's contract");

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraVerticalScrollMaxReturnKindMarker);
        var shape = fixture.CompileCameraVerticalScrollMaxFixture(TargetName, Extension, name);
        Assert.Equal(v1.Arguments, shape.Arguments);
        AssertRejected(fixture, shape, name, "declares return type 'u8', but intrinsic 'RetroSharp.Portable2D.CameraVerticalScrollMax' returns 'i16'");

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraVerticalScrollMaxLegacyFallbackMarker);
        var fallback = fixture.CompileCameraVerticalScrollMaxFixture(TargetName, Extension, name);
        Assert.Equal(v1.Arguments, fallback.Arguments);
        AssertRejected(fixture, fallback, name, "camera_vertical_scroll_max");

        fixture.BuildVariant(FrozenSdkConsumerFixture.CameraVerticalScrollMaxProductAbsentMarker);
        var absent = fixture.CompileCameraVerticalScrollMaxFixture(TargetName, Extension, name);
        Assert.Equal(v1.Arguments, absent.Arguments);
        AssertRejected(fixture, absent, name, "Entry point requires exactly one public, concrete ISdkPluginEntryPoint");
        fixture.AssertFrozen();
    }

    /// <summary>
    /// The frozen compiler boots a language-only program, names a missing explicit path, ignores an import
    /// planted in the checkout, needs the product for <c>Input.Poll</c>, builds the first variant from a
    /// source and a project, refuses a product that references the compiler, and lets the second variant
    /// reject <c>Input.Poll</c>.
    /// </summary>
    public void BootsLanguageAndConsumesTwoProductVariants()
    {
        using var fixture = Create();
        var languageOnly = fixture.CompileLanguageOnly(TargetName, Extension);
        AssertBuilt(languageOnly);
        Assert.True(File.Exists(fixture.OutputPath("language-only", Extension)), languageOnly.CombinedOutput);
        target.AssertLanguageBoot(Rom(fixture, "language-only"), fixture.LanguageBootMarkerAddress(Extension));

        foreach (var option in new[] { "--lib-path", "--sdk-plugin-path" })
        {
            var missing = fixture.CompileWithMissingExplicitPath(TargetName, Extension, option);
            AssertRejected(fixture, missing, output: null, "does not exist");
        }

        fixture.AssertHostileCheckoutImportIsIgnored();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var absentPlugin = fixture.CompileSource(TargetName, Extension, "missing-plugin", includeProductPlugin: false);
        AssertRejected(fixture, absentPlugin, output: null, "Function '__rs_game_Init' called in function 'Game.Run' is not declared");

        var first = fixture.CompileSource(TargetName, Extension, "fixture");
        AssertBuilt(first);
        AssertInputPoll(fixture, "fixture");

        var projectRoute = fixture.CompileProject(TargetName, Extension, "project-route");
        AssertBuilt(projectRoute);
        AssertInputPoll(fixture, "project-route");

        var forbiddenReference = Assert.Throws<InvalidOperationException>(() =>
            fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker, includeForbiddenCompilerReference: true));
        Assert.Contains("RetroSharp.Cli", forbiddenReference.Message, StringComparison.Ordinal);
        fixture.AssertFrozen();
    }

    /// <summary>
    /// Each variant that drops the music-play descriptor, capability or hook rejects a music program,
    /// which builds with the first variant and not without the product.
    /// </summary>
    public void MusicProductOwnsPlay()
    {
        using var fixture = Create();
        var musicOutput = $"music-asset-frozen-{TargetName}";
        foreach (var marker in new[]
                 {
                     FrozenSdkConsumerFixture.MusicPlayDescriptorRemovalMarker,
                     FrozenSdkConsumerFixture.MusicPlayCapabilityRemovalMarker,
                     FrozenSdkConsumerFixture.MusicPlayHookRemovalMarker,
                 })
        {
            fixture.BuildVariant(marker);
            var result = fixture.CompileMusicAssetFixture(TargetName, Extension);
            AssertRejected(fixture, result, musicOutput);
            fixture.AssertFrozen();
        }

        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var musicWithoutProduct = fixture.CompileMusicAssetFixture(TargetName, Extension, includeProductPlugin: false);
        AssertRejected(fixture, musicWithoutProduct, output: null);
        var music = fixture.CompileMusicAssetFixture(TargetName, Extension);
        AssertBuilt(music);
        fixture.AssertFrozen();
    }

    /// <summary>The first variant's sound effect plays, and each variant that drops the sfx-play descriptor, capability or hook rejects the same program.</summary>
    public void SfxPlayProductOwnsTheDescriptorCapabilityAndHook()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var observed = fixture.CompileSfxPlayProductFixture(TargetName, Extension, "sfx-play-product");
        AssertBuilt(observed);
        target.AssertSfxPlays(Rom(fixture, "sfx-play-product"));

        foreach (var marker in new[]
                 {
                     FrozenSdkConsumerFixture.SfxPlayDescriptorRemovalMarker,
                     FrozenSdkConsumerFixture.SfxPlayCapabilityRemovalMarker,
                     FrozenSdkConsumerFixture.SfxPlayHookRemovalMarker,
                 })
        {
            fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
            var v1 = fixture.CompileSfxPlayProductFixture(TargetName, Extension, "sfx-play-product");
            AssertBuilt(v1);
            var productV1Hash = fixture.ExternalProductPluginHash;
            fixture.BuildVariant(marker);
            var v2 = fixture.CompileSfxPlayProductFixture(TargetName, Extension, "sfx-play-product");
            Assert.NotEqual(productV1Hash, fixture.ExternalProductPluginHash);
            Assert.Equal(v1.Arguments, v2.Arguments);
            AssertRejected(fixture, v2, "sfx-play-product");
            fixture.AssertFrozen();
        }
    }

    /// <summary>
    /// The first variant's sprite and world assets build and show; without the product the world
    /// program does not build.
    /// </summary>
    public void SpriteAndWorldAssetsNeedTheProduct()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var sprite = fixture.CompileSpriteAssetFixture(TargetName, Extension, "sprite-asset");
        AssertBuilt(sprite);
        target.AssertSpriteAsset(Rom(fixture, "sprite-asset"));

        var worldWithoutProduct = fixture.CompileWorldAssetFixture(TargetName, Extension, "world-asset-without-product", includeProductPlugin: false);
        AssertRejected(fixture, worldWithoutProduct, "world-asset-without-product");
        var world = fixture.CompileWorldAssetFixture(TargetName, Extension, "world-asset");
        AssertBuilt(world);
        target.AssertWorldAsset(Rom(fixture, "world-asset"));
        fixture.AssertFrozen();
    }

    /// <summary>
    /// The first variant's animation clip and animation frame build and show, and the validator
    /// variant rejects <c>Animation.Frame</c>.
    /// </summary>
    public void AnimationsFollowTheProductValidators()
    {
        using var fixture = Create();
        fixture.BuildVariant(FrozenSdkConsumerFixture.FirstMarker);
        var clip = fixture.CompileAnimationClipFixture(TargetName, Extension, "animation-clip");
        AssertBuilt(clip);
        var frameV1 = fixture.CompileAnimationFrameFixture(TargetName, Extension, "animation-frame-v1");
        AssertBuilt(frameV1);
        target.AssertAnimationFrame(Rom(fixture, "animation-frame-v1"));
        fixture.BuildVariant(FrozenSdkConsumerFixture.AnimationFrameValidatorMarker);
        var animationV2 = fixture.CompileAnimationFrameFixture(TargetName, Extension, "animation-frame-v2");
        AssertRejected(fixture, animationV2, "animation-frame-v2", "Frozen Portable2D replacement rejects Animation.Frame.");
        fixture.AssertFrozen();
    }

    private static FrozenSdkConsumerFixture Create() => FrozenSdkConsumerFixture.Create(typeof(CliRunner).Assembly.Location);

    private static void AssertBuilt(ProcessResult result) => Assert.True(result.ExitCode == 0, result.CombinedOutput);

    // A build that failed with the message, when one is given, and wrote no ROM under the output name, when one is given.
    private void AssertRejected(FrozenSdkConsumerFixture fixture, ProcessResult result, string? output, string? message = null)
    {
        Assert.Equal(1, result.ExitCode);
        if (message is not null)
        {
            Assert.Contains(message, result.CombinedOutput, StringComparison.Ordinal);
        }

        if (output is not null)
        {
            Assert.False(File.Exists(fixture.OutputPath(output, Extension)), $"A rejected build wrote {output}{Extension}.");
        }
    }

    // The input program polls the pad: its first query reads A held, and then A no longer held.
    private void AssertInputPoll(FrozenSdkConsumerFixture fixture, string name)
    {
        var run = target.StartInputQueries(Rom(fixture, name), fixture.SymbolAddress(name, Extension, "result"));
        run.Held.Add("a");
        run.RunUntilResult(11);
        run.Held.Clear();
        run.RunUntilResult(0);
    }

    private byte[] Rom(FrozenSdkConsumerFixture fixture, string name)
    {
        var path = fixture.OutputPath(name, Extension);
        Assert.True(File.Exists(path), $"Expected the ROM '{path}'.");
        return File.ReadAllBytes(path);
    }

    private static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
}
