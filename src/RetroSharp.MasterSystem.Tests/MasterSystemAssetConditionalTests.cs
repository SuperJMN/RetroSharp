namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A conditional of two declared assets of one type is taken wherever that asset type is (#3957), on the Master System
/// as on the Game Boy and the NES: the target-neutral selector lowering makes it the if/else an author writes.
/// </summary>
public sealed class MasterSystemAssetConditionalTests
{
    private const string Declarations = """
        SfxAsset HurtSfx = Sfx.Asset("platformer-assets/sfx/pull.vgm");
        SfxAsset DieSfx = Sfx.Asset("platformer-assets/sfx/jump.vgm");
        MusicAsset ThemeA = Music.Asset("managed-audio/theme.vgz");
        MusicAsset ThemeB = Music.Asset("platformer-assets/music/runner.vgz");
        SpriteAsset HeroA = Sprite.Asset("managed-audio/hero.png");
        SpriteAsset HeroB = Sprite.Asset("managed-world/hero.png");
        SceneAsset RoomA = Scene.Load("tiled-triggers/room-a.tmj");
        SceneAsset RoomB = Scene.Load("tiled-triggers/room-b.tmj");
        """;

    public static TheoryData<string> Forms => new()
    {
        "Sfx.Play(c ? DieSfx : HurtSfx);",
        "Music.Play(c ? ThemeA : ThemeB);",
        "Sprite.Draw(c ? HeroA : HeroB, 8, 8, 0);",
        "Scene.BeginActivate(c ? RoomA : RoomB);",
        "SfxAsset pick = c ? DieSfx : HurtSfx; Sfx.Play(pick);",
        "PlayIt(c ? DieSfx : HurtSfx);",
    };

    [Theory]
    [MemberData(nameof(Forms))]
    public void A_conditional_of_assets_builds_where_that_asset_type_is_taken(string statement)
    {
        Assert.NotEmpty(Compile(Program(statement)));
    }

    [Fact]
    public void A_conditional_of_handles_builds_the_rom_of_its_if_else()
    {
        Assert.Equal(
            Compile(Program("if (c) { Sfx.Play(DieSfx); } else { Sfx.Play(HurtSfx); }")),
            Compile(Program("Sfx.Play(c ? DieSfx : HurtSfx);")));
    }

    private static string Program(string statement) => $$"""
        import RetroSharp.Portable2D;
        {{Declarations}}
        struct Player { u8 hp; }
        void PlayIt(SfxAsset s) { Sfx.Play(s); }
        void Main()
        {
            Video.Init();
            Audio.Init();
            Player player;
            while (true)
            {
                u8 hp = player.hp;
                bool c = hp == 0;
                {{statement}}
                player.hp = hp + 1;
                Video.WaitVBlank();
                Audio.Update();
            }
        }
        """;

    private static byte[] Compile(string source) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            TestRepository.Directory("samples/shared"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
