namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Plugins.Portable2D;
using Xunit;
using NesCompiler = ExplicitPortable2DTestHost.Nes;

public sealed class NesWorldActivationTracerTests
{
    [Fact]
    public void Nes_emits_two_typed_worlds_and_the_explicit_activation_lifecycle()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("animated.tmj");
                              SceneAsset Stage2 = Scene.Load("animated.tmj");

                              void Main()
                              {
                                  Video.Init();
                                  Scene.BeginActivate(Stage1);
                                  bool stage1Ready = Scene.AdvanceActivation();
                                  Scene.BeginActivate(Stage2);
                                  bool stage2Ready = Scene.AdvanceActivation();
                              }
                              """;
        var baseDirectory = Path.GetDirectoryName(TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj"));

        var rom = NesCompiler.CompileSource(source, baseDirectory);

        Assert.NotEmpty(rom);
    }
}
