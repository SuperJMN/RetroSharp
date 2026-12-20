namespace RetroSharp.Cli.Tests;

using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The frozen compiler consuming the external Portable2D product for the Game Boy (<see cref="FrozenSdkConsumerScenario"/>).
/// Each test has its own frozen compiler, so that they run beside one another.
/// </summary>
[LongRunning]
public sealed class GameBoyFrozenSdkConsumerAcceptanceTests
{
    private static readonly FrozenSdkConsumerScenario Scenario = new(GameBoyFrozenConsumer.Instance);

    [Fact]
    public void Frozen_product_raw_palette_needs_the_product_on_game_boy() =>
        Scenario.RawPaletteNeedsTheProduct();

    [Fact]
    public void Frozen_product_palette_declaration_needs_the_product_on_game_boy() =>
        Scenario.PaletteDeclarationNeedsTheProduct();

    [Fact]
    public void Frozen_product_tilemap_setup_needs_the_product_and_boots_safely_on_game_boy() =>
        Scenario.TilemapSetupNeedsTheProduct();

    [Fact]
    public void Frozen_product_replacement_controls_camera_aabb_tiles_before_rom_output() =>
        Scenario.ReplacementControlsCameraAabbTilesBeforeRomOutput();

    [Fact]
    public void Frozen_product_replacement_controls_word_camera_aabb_hit_top_before_rom_output() =>
        Scenario.ReplacementControlsWordCameraAabbHitTopBeforeRomOutput();

    [Fact]
    public void Frozen_product_descriptor_owns_byte_camera_vertical_scroll_max_before_rom_output() =>
        Scenario.DescriptorOwnsByteCameraVerticalScrollMaxBeforeRomOutput();

    [Fact]
    public void Isolated_published_compiler_boots_language_and_consumes_two_external_sdk_variants_on_game_boy() =>
        Scenario.BootsLanguageAndConsumesTwoProductVariants();

    [Fact]
    public void Frozen_product_owns_music_play_on_game_boy() =>
        Scenario.MusicProductOwnsPlay();

    [Fact]
    public void Frozen_product_owns_the_sfx_play_descriptor_capability_and_hook_on_game_boy() =>
        Scenario.SfxPlayProductOwnsTheDescriptorCapabilityAndHook();

    [Fact]
    public void Frozen_product_builds_sprite_and_world_assets_on_game_boy() =>
        Scenario.SpriteAndWorldAssetsNeedTheProduct();

    [Fact]
    public void Frozen_product_validators_decide_animations_on_game_boy() =>
        Scenario.AnimationsFollowTheProductValidators();
}
