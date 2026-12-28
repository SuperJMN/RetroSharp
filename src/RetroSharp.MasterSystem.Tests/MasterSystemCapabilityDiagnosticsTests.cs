namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Sdk;
using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

// Requests outside the Master System capabilities fail with a target-named diagnostic.
public sealed class MasterSystemCapabilityDiagnosticsTests
{
    private static Target2DCapabilities Capabilities => MasterSystemTarget.Capabilities;

    // The VDP cannot flip sprites, but mirrored copies of the flipped assets' tiles stand in.
    [Theory]
    [InlineData(SpriteTransform.FlipX)]
    [InlineData(SpriteTransform.FlipY)]
    public void Sprite_flips_are_supported_through_mirrored_copies(SpriteTransform transform)
    {
        TargetCapabilityChecks.RequireSpriteTransform(default, Capabilities, transform);
    }

    [Fact]
    public void Sprite_budget_rejects_16x16_mode_and_more_than_64_sprites_or_8_per_scanline()
    {
        var size = Assert.Throws<CompilerDiagnosticException>(() =>
            Portable2DChecks.ValidateFrameBudget(Capabilities, new Sdk2DFrameBudget(spriteSizeModes: SpriteSizeMode.Sprite16x16)));
        var total = Assert.Throws<CompilerDiagnosticException>(() =>
            Portable2DChecks.ValidateFrameBudget(Capabilities, new Sdk2DFrameBudget(hardwareSprites: 65)));
        var scanline = Assert.Throws<CompilerDiagnosticException>(() =>
            Portable2DChecks.ValidateFrameBudget(
                Capabilities,
                new Sdk2DFrameBudget(hardwareSprites: 9, hardwareSpritesByScanline: new Dictionary<int, int> { [40] = 9 })));

        Assert.All(new[] { size, total, scanline }, error => Assert.Equal(DiagnosticCodes.SdkOperationTarget, error.Diagnostics[0].Code));
        Assert.Equal("Target 'sms' does not support 16x16 sprite size mode.", size.Message);
        Assert.Contains("supports 64 hardware sprites per frame", total.Message, StringComparison.Ordinal);
        Assert.Contains("supports 8 hardware sprites per scanline", scanline.Message, StringComparison.Ordinal);

        Portable2DChecks.ValidateFrameBudget(
            Capabilities,
            new Sdk2DFrameBudget(hardwareSprites: 64, spriteSizeModes: SpriteSizeMode.Sprite8x16));
    }

    [Theory]
    [InlineData(PaletteKind.Background)]
    [InlineData(PaletteKind.Sprite)]
    public void Palette_slots_beyond_the_four_logical_slots_are_rejected(PaletteKind kind)
    {
        SdkPaletteValidator.Validate(Capabilities, kind, 3, 4, SourceSpan.Program);

        var exception = Assert.Throws<CompilerDiagnosticException>(() =>
            SdkPaletteValidator.Validate(Capabilities, kind, 4, 4, SourceSpan.Program));

        Assert.Equal(DiagnosticCodes.SdkArgumentOutOfRange, exception.Diagnostics[0].Code);
        Assert.Contains("Target 'sms' supports", exception.Message, StringComparison.Ordinal);
        Assert.Contains("slots 0..3", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Intrinsics_outside_the_catalog_are_rejected_by_the_frontend()
    {
        const string source = """
                              [target("sms")]
                              [intrinsic("world_tile_flags_at")]
                              extern u8 sms_tile_flags(u8 x, u8 y);

                              void Main() {
                                  u8 flags = sms_tile_flags(1, 2);
                              }
                              """;

        var exception = Assert.Throws<CompilerDiagnosticException>(() => Prepare(source));

        Assert.Equal(DiagnosticCodes.ExternIntrinsicDeclaration, exception.Diagnostics[0].Code);

        Assert.Equal(
            "Target 'sms' does not support intrinsic 'world_tile_flags_at' on extern function 'sms_tile_flags'.",
            exception.Message);
    }

    [Fact]
    public void Catalog_intrinsics_bind_through_the_frontend()
    {
        const string source = """
                              [target("sms")]
                              [intrinsic("vblank_wait")]
                              extern void sms_vblank_wait();

                              void Main() {
                                  sms_vblank_wait();
                              }
                              """;

        var prepared = Prepare(source);

        Assert.NotNull(prepared.LoweredProgram);
    }

    [Fact]
    public void Target_specific_members_select_the_master_system_variant()
    {
        const string source = """
                              interface IValue { pure u8 Read(); }
                              struct Item : IValue
                              {
                                  pure [target("gb")] u8 Read() => 1;
                                  pure [target("sms")] u8 Read() => 3;
                              }
                              void Main() { }
                              """;

        _ = Prepare(source);

        const string missing = """
                               interface IValue { pure u8 Read(); }
                               struct Item : IValue { pure [target("gb")] u8 Read() => 1; }
                               void Main() { }
                               """;

        var exception = DiagnosticAssert.Throws(() => Prepare(missing), DiagnosticCodes.StaticInterfaceViolation, missing, "struct Item : IValue { pure [target(\"gb\")] u8 Read() => 1; }");
        Assert.Contains("does not implement required member", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_setup_range_error_is_located_at_the_authors_call()
    {
        const string source = "import RetroSharp.Portable2D;\nvoid Main() { Tilemap.Fill(31, 0, 2, 1, 0); }";

        DiagnosticAssert.Throws(
            () => MasterSystemRomCompiler.CompileSource(
                source,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(RetroSharp.Sdk.Plugins.Portable2D.Portable2DPlugin.Create())),
            DiagnosticCodes.SdkArgumentOutOfRange,
            source,
            "Tilemap.Fill(31, 0, 2, 1, 0)");
    }

    private static PreparedTargetProgram Prepare(string source) =>
        TargetFrontendPreparation.Prepare(new FrontendRequest(
            source,
            MasterSystemTarget.Intrinsics,
            MasterSystemTarget.Capabilities));
}
