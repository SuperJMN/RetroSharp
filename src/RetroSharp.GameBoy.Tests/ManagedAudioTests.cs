namespace RetroSharp.GameBoy.Tests;

using Xunit;
using RetroSharp.TestFixtures;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;

public sealed class ManagedAudioTests : ManagedAudioCompileTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    internal override IReadOnlyList<SdkAudioCall> CollectOperations(
        string source, string? baseDirectory = null, RetroSharp.Sdk.SdkLibraryRegistry? libraries = null) =>
        ExplicitPortable2DTestHost.GameBoy.CollectSdkAudioOperations(source, baseDirectory, sdkLibraryRegistry: libraries);

    internal override bool BuildsAudioService(string source, string? baseDirectory = null) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, baseDirectory).Report.CodeSymbols.Any(symbol => symbol.Name.Contains("audio_update", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Audio_runtime_keeps_one_service_and_input_snapshot_with_play_stop_controls()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ManagedGameFixture.InstrumentedAudioSource(), ManagedGameFixture.DirectoryPath("audio"));
        var cpu = new GameBoyTestCpu(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress(), CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name);
        int Read(string name) => cpu.Wram(vars["game." + name].Address) | cpu.Wram((ushort)(vars["game." + name].Address + 1)) << 8;
        cpu.RunFrames(60);
        Assert.Equal(1, Read("starts"));
        Assert.InRange(cpu.AudioUpdateCalls - Read("ticks"), 0, 1);
        Assert.InRange(Read("draws") - Read("ticks"), 0, 1);
        Assert.NotEqual(0, cpu.Wram(build.RamAddress("audio.MusicActive")));
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0xFF14 && (write.Value & 0x80) != 0);
        cpu.Held.Add("a"); cpu.RunFrames(70);
        Assert.Equal(1, Read("plays")); Assert.Equal(Read("plays"), Read("repeated"));
        Assert.NotEqual(0, cpu.Wram(build.RamAddress("audio.SfxActive")));
        cpu.RunFrames(100); Assert.Equal(1, Read("plays"));
        cpu.Held.Clear(); cpu.RunFrames(105); cpu.Held.Add("a"); cpu.RunFrames(110);
        Assert.Equal(2, Read("plays"));
        cpu.Held.Clear(); cpu.Held.Add("b"); cpu.RunFrames(115);
        Assert.Equal(0, cpu.Wram(build.RamAddress("audio.SfxActive")));
        cpu.Held.Clear(); cpu.Held.Add("start"); cpu.RunFrames(120);
        Assert.Equal(0, cpu.Wram(build.RamAddress("audio.MusicActive")));
        cpu.Held.Clear(); cpu.Held.Add("select"); cpu.RunFrames(125);
        Assert.NotEqual(0, cpu.Wram(build.RamAddress("audio.MusicActive")));
        Assert.Equal(1, Read("starts")); Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Audio_continues_through_follow_bootstrap_and_extra_waits(bool playBeforeFollow)
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = FollowBootstrapSource(directory, playBeforeFollow);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var cpu = new GameBoyTestCpu(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress(), CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name);
        int Ticks() => cpu.Wram(vars["game.ticks"].Address) | cpu.Wram((ushort)(vars["game.ticks"].Address + 1)) << 8;
        // The follow settles with the LCD off, before the first picture (#2370): the music ticks once per shown frame
        // and sounds from the show on.
        cpu.RunFrames(240);
        Assert.True(Ticks() > 0);
        if (playBeforeFollow) Assert.Contains(cpu.ApuWrites, write => write.Register == 0xFF14 && (write.Value & 0x80) != 0);
        Assert.InRange(cpu.AudioUpdateCalls, Ticks(), Ticks() + 1L);
        Assert.NotEqual(0, cpu.ApuWrites.Last(write => write.Register == 0xFF25).Value); // NR51 routes the music again
        Assert.Equal(0, cpu.ResetCount);
    }
}
