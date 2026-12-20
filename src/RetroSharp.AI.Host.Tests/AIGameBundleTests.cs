namespace RetroSharp.AI.Host.Tests;

using Xunit;

/// <summary>
/// A game bundle (#4393): a built game's manifest with every file it names, which a host reads with no source checkout.
/// </summary>
public sealed class AIGameBundleTests
{
    // A path that leaves the bundle, relative or rooted, would read the machine the host runs on instead of what the bundle
    // carries, even where that machine has the file.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_bundle_naming_a_file_outside_it_fails_at_load_naming_the_file(bool rooted)
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-bundle-");
        try
        {
            var outside = Path.Combine(work.FullName, "director.md");
            File.WriteAllText(outside, "Direct the story from outside.");
            var bundle = Directory.CreateDirectory(Path.Combine(work.FullName, "bundle")).FullName;
            var manifestPath = TestFixtures.WriteFullGame(bundle);
            var path = rooted ? outside : "../director.md";
            File.WriteAllText(
                manifestPath,
                File.ReadAllText(manifestPath).Replace("\"prompts/director.md\"", $"\"{path}\"", StringComparison.Ordinal));

            var error = Assert.Throws<AIManifestException>(() => AIGameBundle.Load(bundle));

            Assert.Contains($"'{path}', which is outside it", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_bundle_missing_a_file_it_names_fails_at_load_naming_the_file()
    {
        var bundle = Directory.CreateTempSubdirectory("retrosharp-ai-bundle-");
        try
        {
            TestFixtures.WriteFullGame(bundle.FullName);
            File.Delete(Path.Combine(bundle.FullName, "entry.tmj"));

            var error = Assert.Throws<AIManifestException>(() => AIGameBundle.Load(bundle.FullName));

            Assert.Contains("'entry.tmj', which it does not hold", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            bundle.Delete(recursive: true);
        }
    }

    // #4464: a scene's picture is drawn with the art its tilesets name, which the build copies; a bundle without it is
    // refused as one without a file its manifest names.
    [Fact]
    public void A_bundle_missing_a_tileset_image_fails_at_load_naming_the_file()
    {
        var bundle = Directory.CreateTempSubdirectory("retrosharp-ai-bundle-");
        try
        {
            TestFixtures.WriteFullGame(bundle.FullName);
            Directory.CreateDirectory(Path.Combine(bundle.FullName, "tilesets"));
            File.WriteAllText(
                Path.Combine(bundle.FullName, "tilesets", "world.tsj"),
                """{ "name": "world", "tilewidth": 8, "tileheight": 8, "tilecount": 1, "columns": 1, "image": "../art/world.png", "imagewidth": 8, "imageheight": 8 }""");
            File.WriteAllText(
                Path.Combine(bundle.FullName, "world.tmj"),
                """{ "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8, "tilesets": [{ "firstgid": 1, "source": "tilesets/world.tsj" }], "layers": [] }""");

            var error = Assert.Throws<AIManifestException>(() => AIGameBundle.Load(bundle.FullName));

            Assert.Contains(Path.Combine("art", "world.png") + "', which it does not hold", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            bundle.Delete(recursive: true);
        }
    }

    // #4464: an image outside the bundle is refused too, though the file is there.
    [Fact]
    public void A_bundle_whose_tileset_image_is_outside_it_fails_at_load_naming_the_file()
    {
        var work = Directory.CreateTempSubdirectory("retrosharp-ai-bundle-");
        try
        {
            var bundle = Directory.CreateDirectory(Path.Combine(work.FullName, "bundle"));
            TestFixtures.WriteFullGame(bundle.FullName);
            File.WriteAllBytes(Path.Combine(work.FullName, "world.png"), [0x89, 0x50, 0x4E, 0x47]);
            File.WriteAllText(
                Path.Combine(bundle.FullName, "world.tmj"),
                """{ "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8, "tilesets": [{ "firstgid": 1, "tilewidth": 8, "tileheight": 8, "tilecount": 1, "columns": 1, "image": "../world.png" }], "layers": [] }""");

            var error = Assert.Throws<AIManifestException>(() => AIGameBundle.Load(bundle.FullName));

            Assert.Contains($"'{Path.Combine("..", "world.png")}', which is outside it", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    // #4464: the build reads a TMX scene, which the host does not draw: a bundle of one loads, its art unchecked.
    [Fact]
    public void A_bundle_of_a_tmx_scene_loads()
    {
        var bundle = Directory.CreateTempSubdirectory("retrosharp-ai-bundle-");
        try
        {
            var manifest = TestFixtures.WriteFullGame(bundle.FullName);
            File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"entry.tmj\"", "\"entry.tmx\"", StringComparison.Ordinal));
            File.WriteAllText(
                Path.Combine(bundle.FullName, "entry.tmx"),
                """<map width="1" height="1" tilewidth="8" tileheight="8"><tileset firstgid="1" tilewidth="8" tileheight="8" tilecount="1" columns="1"><image source="missing.png"/></tileset></map>""");

            var loaded = AIGameBundle.Load(bundle.FullName);

            Assert.Contains(loaded.Manifest.Assets.Scenes, scene => scene.Path == "entry.tmx");
        }
        finally
        {
            bundle.Delete(recursive: true);
        }
    }

    // #4423: nothing a console reports tells apart two ROMs whose mailbox header is one, such as one game's builds for two
    // targets, so a catalog never holds both.
    [Fact]
    public void A_catalog_of_two_bundles_with_one_buildId_fails_at_load_naming_both()
    {
        var catalog = Directory.CreateTempSubdirectory("retrosharp-ai-catalog-");
        try
        {
            var gb = Directory.CreateDirectory(Path.Combine(catalog.FullName, "ember.gb")).FullName;
            var sms = Directory.CreateDirectory(Path.Combine(catalog.FullName, "ember.sms")).FullName;
            TestFixtures.WriteFullGame(gb);
            TestFixtures.WriteFullGame(sms);

            var error = Assert.Throws<AIConfigurationException>(() => AIGameCatalog.Load(catalog.FullName));

            Assert.Contains($"'{gb}' and '{sms}' share the buildId 0x4215", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            catalog.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_catalog_holding_no_bundle_fails_at_load()
    {
        var catalog = Directory.CreateTempSubdirectory("retrosharp-ai-catalog-");
        try
        {
            var error = Assert.Throws<AIConfigurationException>(() => AIGameCatalog.Load(catalog.FullName));

            Assert.Contains("holds no game bundle", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            catalog.Delete(recursive: true);
        }
    }
}
