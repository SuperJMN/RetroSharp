namespace RetroSharp.NES.Tests;

using Xunit;
using RetroSharp.TestFixtures;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;

public sealed class ManagedAudioTests : ManagedAudioCompileTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override IReadOnlyList<SdkAudioCall> CollectOperations(
        string source, string? baseDirectory = null, RetroSharp.Sdk.SdkLibraryRegistry? libraries = null) =>
        ExplicitPortable2DTestHost.Nes.CollectSdkAudioOperations(source, baseDirectory, sdkLibraryRegistry: libraries);

    internal override bool BuildsAudioService(string source, string? baseDirectory = null) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, baseDirectory).Report.CodeSymbols.Keys.Any(name => name.Contains("nes_audio_", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Audio_runtime_keeps_one_service_and_input_snapshot_with_play_stop_controls()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(ManagedGameFixture.InstrumentedAudioSource(), ManagedGameFixture.DirectoryPath("audio"));
        var cpu = new NesTestCpu(build.Rom);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name);
        int Read(string name) => cpu.Ram(vars["game." + name].Address) | cpu.Ram((ushort)(vars["game." + name].Address + 1)) << 8;
        var activeEntryPcs = build.Report.CodeSymbols
            .Where(pair => pair.Key.StartsWith("nes_audio_active", StringComparison.Ordinal))
            .Select(pair => pair.Value.CpuAddress)
            .ToHashSet();
        Assert.NotEmpty(activeEntryPcs);
        var serviceCount = 0;
        cpu.OnStep = step =>
        {
            if (activeEntryPcs.Contains(step.ProgramCounter))
            {
                serviceCount++;
            }
        };
        cpu.RunFrames(30); var ticks = Read("ticks"); var services = serviceCount;
        cpu.RunFrames(60);
        Assert.Equal(Read("ticks") - ticks, serviceCount - services);
        Assert.Equal(1, Read("starts"));
        var initializationWrites = cpu.ApuWrites.Count(write => write.Register == 0x4017);
        Assert.NotEqual(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4003 && write.Value != 0);
        cpu.Held.Add("a"); cpu.RunFrames(70);
        Assert.Equal(1, Read("plays")); Assert.Equal(Read("plays"), Read("repeated"));
        Assert.NotEqual(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        cpu.RunFrames(100); Assert.Equal(1, Read("plays"));
        cpu.Held.Clear(); cpu.RunFrames(105); cpu.Held.Add("a"); cpu.RunFrames(110);
        Assert.Equal(2, Read("plays"));
        cpu.Held.Clear(); cpu.Held.Add("b"); cpu.RunFrames(115);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        cpu.Held.Clear(); cpu.Held.Add("start"); cpu.RunFrames(120);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
        cpu.Held.Clear(); cpu.Held.Add("select"); cpu.RunFrames(125);
        Assert.NotEqual(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
        Assert.Equal(initializationWrites, cpu.ApuWrites.Count(write => write.Register == 0x4017));
        Assert.Equal(1, Read("starts")); Assert.Equal(1, cpu.ResetCount);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Audio_continues_through_follow_bootstrap_and_extra_waits(bool playBeforeFollow)
    {
        var directory = ManagedGameFixture.DirectoryPath("world");
        var source = FollowBootstrapSource(directory, playBeforeFollow);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom) { TracedRamReadBytes = new HashSet<ushort> { build.RamAddress("audio.MusicOrderPointerLow"), build.RamAddress("audio.MusicOrderPointerHigh") } };
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name);
        int Ticks() => cpu.Ram(vars["game.ticks"].Address) | cpu.Ram((ushort)(vars["game.ticks"].Address + 1)) << 8;
        // The follow's first settle places the camera on the player, 172 pixels in, in a few frames with rendering
        // off (#3429): the audio ticks in them, before the game's first step.
        var (frame, audioBeforeTheFirstStep, notesBeforeTheFirstStep) = (0, 0, 0);
        while (frame < 240 && Ticks() == 0)
        {
            audioBeforeTheFirstStep = cpu.Ram(build.RamAddress("audio.TickCount"));
            notesBeforeTheFirstStep = cpu.ApuWrites.Count(write => write.Register == 0x4003 && write.Value != 0);
            cpu.RunFrames(++frame);
        }

        Assert.True(audioBeforeTheFirstStep > 0, "no audio tick came before the game's first step");
        if (playBeforeFollow) Assert.True(notesBeforeTheFirstStep > 0, "no note started before the game's first step");
        cpu.RunFrames(240);
        Assert.True(Ticks() > 0);
        Assert.InRange((long)cpu.Ram(build.RamAddress("audio.TickCount")), Ticks(), 243L);
        Assert.Equal(1, cpu.ResetCount);
    }

    // In a scene-activating Camera.Follow game, audio ticks on every displayed settle frame both during Register's
    // bootstrap settle (when Start leaves no pending activation) and during a multi-frame post-commit settle after
    // Scene.Activate.
    [Fact]
    public void Audio_continues_through_activation_follow_bootstrap_and_scene_switch()
    {
        var directory = ManagedGameFixture.DirectoryPath("transitions");
        var source = File.ReadAllText(Path.Combine(directory, "audio.rcs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("Player player;", "Player player; i16 ticks; i16 startCamX; bool inB;", StringComparison.Ordinal)
            .Replace("player.x = 72;", "player.x = 300;", StringComparison.Ordinal)
            .Replace("Music.Play(Theme);\n        Scene.Activate(RoomA);", "Music.Play(Theme);", StringComparison.Ordinal)
            .Replace("Camera.Follow(player);", "Camera.Follow(player);\n        startCamX = Camera.X();", StringComparison.Ordinal)
            .Replace("if (Scene.IsActive(RoomA))", "if (!Scene.IsActive(RoomB))", StringComparison.Ordinal)
            .Replace("if (Input.WasPressed(Button.B))", "ticks += 1; inB = Scene.IsActive(RoomB); if (Input.WasPressed(Button.B))", StringComparison.Ordinal);
        Assert.DoesNotContain("Music.Play(Theme);\n        Scene.Activate(RoomA);", source, StringComparison.Ordinal);
        Assert.Contains("startCamX = Camera.X();", source, StringComparison.Ordinal);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name);
        int ReadWord(string name) => cpu.Ram(vars["game." + name].Address) | cpu.Ram((ushort)(vars["game." + name].Address + 1)) << 8;
        int Ticks() => ReadWord("ticks");
        bool InB() => cpu.Ram(vars["game.inB"].Address) != 0;
        var activeEntryPcs = build.Report.CodeSymbols
            .Where(pair => pair.Key.StartsWith("nes_audio_active", StringComparison.Ordinal)
                || pair.Key.StartsWith("nes_banked_audio_active", StringComparison.Ordinal))
            .Select(pair => pair.Value.CpuAddress)
            .ToHashSet();
        Assert.NotEmpty(activeEntryPcs);
        var audioTicks = 0;
        cpu.OnStep = step =>
        {
            if (activeEntryPcs.Contains(step.ProgramCounter))
            {
                audioTicks++;
            }
        };

        // Phase 1: bootstrap settle in Register (SettleActivation(target, true)) ticks audio on every settle frame
        // from Music.Play through the final settle pass before the first Update.
        var (frame, musicStartFrame, audioBeforeFirstStep) = (0, -1, 0);
        while (frame < 120 && Ticks() == 0)
        {
            if (musicStartFrame < 0 && cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")) != 0)
            {
                musicStartFrame = frame;
            }

            audioBeforeFirstStep = audioTicks;
            cpu.RunFrames(++frame);
        }

        Assert.True(Ticks() > 0, "the game never reached its first Update after Register settle");
        Assert.True(ReadWord("startCamX") > 0, "Camera.Follow in Start did not settle the camera before returning");
        Assert.True(musicStartFrame >= 0, "Music.Play did not activate music before the first Update");
        var settleFrames = frame - 2 - musicStartFrame;
        Assert.True(settleFrames >= 5, $"expected multi-frame bootstrap settle (settleFrames={settleFrames})");
        Assert.InRange(audioBeforeFirstStep, settleFrames - 1, settleFrames + 1);

        // Phase 2: switch to RoomB with player at x=300 so SettleActivation(target, false) takes multiple frames and
        // ticks audio once per displayed settle frame.
        cpu.RunFrames(frame += 4);
        var ticksBeforeSwitch = Ticks();
        var frameBeforeSwitch = frame;
        var audioBeforeSwitch = audioTicks;
        cpu.Held.Add("a");
        cpu.RunFrames(frame += 4);
        cpu.Held.Clear();
        while (frame < 400 && !InB())
        {
            cpu.RunFrames(++frame);
        }

        Assert.True(InB(), "the game never switched to RoomB");
        var elapsedFrames = frame - frameBeforeSwitch;
        var elapsedUpdates = Ticks() - ticksBeforeSwitch;
        var audioDelta = audioTicks - audioBeforeSwitch;
        // Multiple frames are spent loading and settling while Updates pause, and audio keeps ticking across them.
        Assert.True(elapsedFrames - elapsedUpdates >= 3, $"expected multi-frame load+settle (frames={elapsedFrames}, updates={elapsedUpdates})");
        Assert.True(audioDelta > elapsedUpdates + 5, $"expected audio ticks during settle beyond updates (audio={audioDelta}, updates={elapsedUpdates}, frames={elapsedFrames})");
        Assert.InRange(audioDelta, elapsedFrames - 5, elapsedFrames + 1);
        Assert.Equal(1, cpu.ResetCount);
    }
}
