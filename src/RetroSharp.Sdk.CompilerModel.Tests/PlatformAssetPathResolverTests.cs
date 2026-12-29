namespace RetroSharp.Sdk.CompilerModel.Tests;

using Xunit;

public sealed class PlatformAssetPathResolverTests
{
    [Fact]
    public void Resolves_target_variant_for_arbitrary_asset_extensions()
    {
        var directory = CreateTempDirectory();
        var fallback = Path.Combine(directory, "song.vgz");
        var nes = Path.Combine(directory, "song.nes.vgz");
        File.WriteAllText(fallback, "fallback");
        File.WriteAllText(nes, "nes");

        var resolved = PlatformAssetPathResolver.ResolveVariant(fallback, "nes");

        Assert.Equal(nes, resolved);
    }

    [Fact]
    public void Resolves_the_master_system_png_variant()
    {
        var directory = CreateTempDirectory();
        var fallback = Path.Combine(directory, "hero.png");
        var sms = Path.Combine(directory, "hero.sms.png");
        File.WriteAllText(fallback, "fallback");
        File.WriteAllText(sms, "sms");

        Assert.Equal(sms, PlatformAssetPathResolver.ResolveImageVariant(fallback, "sms"));
    }

    [Fact]
    public void Game_gear_png_prefers_its_own_variant_then_the_master_system_one()
    {
        var directory = CreateTempDirectory();
        var requested = Path.Combine(directory, "hero.png");
        var nes = Path.Combine(directory, "hero.nes.png");
        var sms = Path.Combine(directory, "hero.sms.png");
        var gameGear = Path.Combine(directory, "hero.gg.png");
        File.WriteAllText(nes, "nes");

        Assert.Equal(nes, PlatformAssetPathResolver.ResolveImageVariant(requested, "gg"));

        File.WriteAllText(sms, "sms");

        Assert.Equal(sms, PlatformAssetPathResolver.ResolveImageVariant(requested, "gg"));

        File.WriteAllText(gameGear, "gg");

        Assert.Equal(gameGear, PlatformAssetPathResolver.ResolveImageVariant(requested, "gg"));
        Assert.Equal(sms, PlatformAssetPathResolver.ResolveImageVariant(requested, "sms"));
    }

    [Fact]
    public void Game_gear_png_prefers_master_system_variant_over_unsuffixed_file_but_not_nes_or_game_boy()
    {
        var directory = CreateTempDirectory();
        var plain = Path.Combine(directory, "world.png");
        var nes = Path.Combine(directory, "world.nes.png");
        var sms = Path.Combine(directory, "world.sms.png");
        var gameGear = Path.Combine(directory, "world.gg.png");
        File.WriteAllText(plain, "plain");
        File.WriteAllText(nes, "nes");

        Assert.Equal(new ResolvedAssetPath(plain, IsPlatformVariant: false), PlatformAssetPathResolver.ResolveImage(plain, "gg"));

        File.WriteAllText(sms, "sms");
        Assert.Equal(new ResolvedAssetPath(sms, IsPlatformVariant: false), PlatformAssetPathResolver.ResolveImage(plain, "gg"));
        Assert.Equal(new ResolvedAssetPath(nes, IsPlatformVariant: true), PlatformAssetPathResolver.ResolveImage(plain, "nes"));
        Assert.Equal(new ResolvedAssetPath(plain, IsPlatformVariant: false), PlatformAssetPathResolver.ResolveImage(plain, "gb"));

        File.WriteAllText(gameGear, "gg");
        Assert.Equal(new ResolvedAssetPath(gameGear, IsPlatformVariant: true), PlatformAssetPathResolver.ResolveImage(plain, "gg"));
    }

    [Fact]
    public void Master_system_png_falls_back_to_the_nes_then_the_game_boy_variant()
    {
        var directory = CreateTempDirectory();
        var requested = Path.Combine(directory, "hero.png");
        var nes = Path.Combine(directory, "hero.nes.png");
        var gameBoy = Path.Combine(directory, "hero.gb.png");
        File.WriteAllText(gameBoy, "gb");

        Assert.Equal(gameBoy, PlatformAssetPathResolver.ResolveImageVariant(requested, "sms"));

        File.WriteAllText(nes, "nes");

        Assert.Equal(nes, PlatformAssetPathResolver.ResolveImageVariant(requested, "sms"));
    }

    [Fact]
    public void Unsuffixed_png_wins_over_other_platform_variants_on_master_system()
    {
        var directory = CreateTempDirectory();
        var requested = Path.Combine(directory, "hero.png");
        File.WriteAllText(requested, "plain");
        File.WriteAllText(Path.Combine(directory, "hero.nes.png"), "nes");

        Assert.Equal(requested, PlatformAssetPathResolver.ResolveImageVariant(requested, "sms"));
    }

    [Fact]
    public void Master_system_honors_an_existing_requested_variant_and_resolves_a_missing_one_by_its_asset()
    {
        var directory = CreateTempDirectory();
        var requestedNes = Path.Combine(directory, "hero.nes.png");
        var plain = Path.Combine(directory, "hero.png");
        File.WriteAllText(Path.Combine(directory, "hero.gb.png"), "gb");

        // A missing variant resolves like its asset: the unsuffixed file first, then the fallbacks.
        Assert.Equal(Path.Combine(directory, "hero.gb.png"), PlatformAssetPathResolver.ResolveImageVariant(requestedNes, "sms"));
        File.WriteAllText(plain, "plain");
        Assert.Equal(plain, PlatformAssetPathResolver.ResolveImageVariant(requestedNes, "sms"));

        File.WriteAllText(requestedNes, "nes");
        Assert.Equal(requestedNes, PlatformAssetPathResolver.ResolveImageVariant(requestedNes, "sms"));
    }

    [Fact]
    public void Game_boy_and_nes_png_never_fall_back_to_another_platform()
    {
        var directory = CreateTempDirectory();
        var requested = Path.Combine(directory, "hero.png");
        File.WriteAllText(Path.Combine(directory, "hero.nes.png"), "nes");
        File.WriteAllText(Path.Combine(directory, "hero.sms.png"), "sms");

        Assert.Equal(requested, PlatformAssetPathResolver.ResolveImageVariant(requested, "gb"));
        File.Delete(Path.Combine(directory, "hero.nes.png"));
        File.WriteAllText(Path.Combine(directory, "hero.gb.png"), "gb");
        Assert.Equal(requested, PlatformAssetPathResolver.ResolveImageVariant(requested, "nes"));
    }

    [Fact]
    public void Falls_back_to_original_asset_when_target_variant_is_absent()
    {
        var directory = CreateTempDirectory();
        var fallback = Path.Combine(directory, "song.vgm");
        File.WriteAllText(fallback, "fallback");

        var resolved = PlatformAssetPathResolver.ResolveVariant(fallback, "gb");

        Assert.Equal(fallback, resolved);
    }

    [Fact]
    public void Png_variant_resolution_routes_through_generic_resolver()
    {
        var directory = CreateTempDirectory();
        var fallback = Path.Combine(directory, "sprite.png");
        var gameBoy = Path.Combine(directory, "sprite.gb.png");
        File.WriteAllText(fallback, "fallback");
        File.WriteAllText(gameBoy, "gb");

        var resolved = PlatformAssetPathResolver.ResolveImageVariant(fallback, "gb");

        Assert.Equal(gameBoy, resolved);
    }

    [Fact]
    public void Strips_existing_target_suffix_before_looking_for_current_platform()
    {
        var directory = CreateTempDirectory();
        var requested = Path.Combine(directory, "song.gb.vgm");
        var nes = Path.Combine(directory, "song.nes.vgm");
        File.WriteAllText(requested, "gb");
        File.WriteAllText(nes, "nes");

        var resolved = PlatformAssetPathResolver.ResolveVariant(requested, "nes");

        Assert.Equal(nes, resolved);
    }

    // The Master System plays its own log, then the unsuffixed one, meant for every target, then the NES and Game Boy ones.
    [Theory]
    [InlineData(new[] { "song.sms.vgz", "song.vgz", "song.nes.vgz", "song.gb.vgz" }, new[] { "song.sms.vgz", "song.vgz", "song.nes.vgz", "song.gb.vgz" })]
    [InlineData(new[] { "song.vgz", "song.nes.vgz", "song.gb.vgz" }, new[] { "song.vgz", "song.nes.vgz", "song.gb.vgz" })]
    [InlineData(new[] { "song.gb.vgz", "song.gg.vgz" }, new[] { "song.gb.vgz" })]
    [InlineData(new[] { "song.gg.vgz" }, new string[0])]
    public void Audio_logs_are_the_own_variant_then_the_unsuffixed_file_then_the_other_platforms(string[] present, string[] logs)
    {
        var directory = CreateTempDirectory();
        foreach (var file in present)
        {
            File.WriteAllText(Path.Combine(directory, file), file);
        }

        Assert.Equal(
            logs.Select(file => Path.Combine(directory, file)),
            PlatformAssetPathResolver.Logs(Path.Combine(directory, "song.vgz"), ["sms", "nes", "gb"]));
    }

    [Fact]
    public void ResolveImage_reports_whether_the_chosen_file_is_the_requested_platforms_variant()
    {
        var directory = CreateTempDirectory();
        var plain = Path.Combine(directory, "world.png");
        var nes = Path.Combine(directory, "world.nes.png");
        File.WriteAllText(plain, "plain");

        var portable = PlatformAssetPathResolver.ResolveImage(plain, "nes");
        Assert.Equal(plain, portable.Path);
        Assert.False(portable.IsPlatformVariant);

        File.WriteAllText(nes, "nes");
        var variant = PlatformAssetPathResolver.ResolveImage(plain, "nes");
        Assert.Equal(nes, variant.Path);
        Assert.True(variant.IsPlatformVariant);

        // Master System falling back to a NES variant is not a Master System variant.
        File.Delete(plain);
        var fallback = PlatformAssetPathResolver.ResolveImage(plain, "sms");
        Assert.Equal(nes, fallback.Path);
        Assert.False(fallback.IsPlatformVariant);
    }

    [Fact]
    public void ImageFiles_are_the_unsuffixed_file_then_every_platforms_own_of_the_same_kind()
    {
        var directory = CreateTempDirectory();
        string[] files = ["hero.aseprite", "hero.gb.aseprite", "hero.md.aseprite"];
        foreach (var file in (string[])[.. files, "hero.nes.png", "heroine.aseprite", "hero.old.aseprite"])
        {
            File.WriteAllText(Path.Combine(directory, file), file);
        }

        var all = files.Select(file => Path.Combine(directory, file));
        Assert.Equal(all.Order(), PlatformAssetPathResolver.ImageFiles(Path.Combine(directory, "hero.aseprite")).Order());
        Assert.Equal(Path.Combine(directory, "hero.aseprite"), PlatformAssetPathResolver.ImageFiles(Path.Combine(directory, "hero.md.aseprite"))[0]);
        Assert.Equal(Path.Combine(directory, "hero.md.aseprite"), PlatformAssetPathResolver.ResolveImageVariant(Path.Combine(directory, "hero.aseprite"), "md"));
    }

    [Theory]
    [InlineData("gb", new[] { "gb", "nes", "sms" })]
    [InlineData("nes", new[] { "nes", "gb", "sms" })]
    [InlineData("sms", new[] { "sms", "nes", "gb" })]
    public void Audio_platforms_put_each_targets_own_chip_first_and_fall_back_to_the_others(string platform, string[] expected)
    {
        Assert.Equal(expected, PlatformAssetPathResolver.AudioPlatforms(platform));
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-asset-resolver-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
