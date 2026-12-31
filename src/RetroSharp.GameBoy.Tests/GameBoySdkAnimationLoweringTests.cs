namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.GameBoy.Tests.GameBoySdkOperationBoundaryTests;

public sealed class GameBoySdkAnimationLoweringTests
{
    private static string HeroDirectory() => TestAseprite.OfTicks(6, 6, 6, 6).Tag("run", 1, 3).WriteAlone("hero.aseprite");

    [Fact]
    public void Animation_frame_maps_constant_ticks_through_looping_clip_data()
    {
        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                              AnimationClip Run = Animation.Clip(Hero, "run");
                              void Main() {
                                  Video.Init();
                                  i16 f0 = (i16)Animation.Frame(Run, 0);
                                  i16 f5 = (i16)Animation.Frame(Run, 5);
                                  i16 f6 = (i16)Animation.Frame(Run, 6);
                                  i16 f17 = (i16)Animation.Frame(Run, 17);
                                  i16 f18 = (i16)Animation.Frame(Run, 18);
                                  while (true) { }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, HeroDirectory());
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunFrames(2);
        var addresses = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

        // Ticks 0 and 5 are in the first 6-tick frame, 6 in the second, 17 in the third, and 18 loops back.
        Assert.Equal(new[] { 1, 1, 2, 3, 1 }, new[] { "f0", "f5", "f6", "f17", "f18" }.Select(name => cpu.Wram(addresses[name]) | cpu.Wram((ushort)(addresses[name] + 1)) << 8).ToArray());
    }

    [Fact]
    public void Animation_frame_lowers_dynamic_ticks_with_predictable_modulo_and_boundary_checks()
    {
        const string source = """
                              SpriteAsset Hero = Sprite.Asset("hero.aseprite");
                              AnimationClip Run = Animation.Clip(Hero, "run");
                              void Main() {
                                  Video.Init();
                                  i16 tick = 18;
                                  i16 frame = (i16)Animation.Frame(Run, tick);
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source, HeroDirectory());

        Assert.True(ContainsSequence(rom, [0xD6, 0x12]), "animation_frame should subtract total clip duration while the tick is outside the clip.");
        Assert.True(ContainsSequence(rom, [0x3E, 0x01]), "animation_frame should be able to return frame 1.");
        Assert.True(ContainsSequence(rom, [0x3E, 0x02]), "animation_frame should be able to return frame 2.");
        Assert.True(ContainsSequence(rom, [0x3E, 0x03]), "animation_frame should be able to return frame 3.");
    }
}
