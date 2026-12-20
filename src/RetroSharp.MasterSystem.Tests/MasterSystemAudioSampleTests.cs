namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

// The audio samples on the Master System: each tracked ROM matches the compiler and passes its
// functional scenario, served every frame with coherent PSG progress.
public sealed class MasterSystemAudioSampleTests(ITestOutputHelper output)
{
    // These samples keep no gameplay counter and their scenarios do not check ticks, so the tick the
    // machine reads here (the first user local) is not evidence.
    private static readonly ushort UncheckedTickAddress = Layout.UserLocals.Start;

    // A frame writes at most the music's 11-byte shadow, an effect's registers and the restore of
    // its channels.
    private const int MaximumPsgBytesPerFrame = 33;

    // Sample, its source, the directory it builds from, and the ROM name its report shows.
    public static TheoryData<string, string, string, string> Samples => new()
    {
        { "audio-sfx-priority", "samples/audio-sfx-priority/src/main.rcs", "samples/audio-sfx-priority", "samples/audio-sfx-priority/bin/audio-sfx-priority.sms" },
        { "managed-audio", "samples/managed-audio/src/main.rcs", "samples/managed-audio", "samples/managed-audio/bin/managed-audio.sms" },
        { "music-switch", "samples/music-switch/music-switch.rcs", "samples/music-switch", "samples/music-switch/music-switch.sms" },
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Audio_sample_passes_its_functional_scenario(string sampleId, string source, string directory, string rom)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(TestRepository.Path(source)),
            TestRepository.Path(directory),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        var adapter = new MasterSystemFunctionalRomAdapter(
            new MasterSystemFunctionalRomMachineFactory(UncheckedTickAddress, new Dictionary<string, ushort>(), audio: MasterSystemManagedGame.AudioAddresses(compiled)),
            new FunctionalAdapterCapabilities(InputTimeline: true, AudioService: true, AudioProgress: true));
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path($"validation/scenarios/{sampleId}.sms.json"));

        var report = FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact(rom, compiled.Rom), adapter);

        output.WriteLine(report.ToHumanReadable());
        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }

        Assert.Equal(0, report.Summary.ResetCount);

        var frames = report.FrameEvidence.Select(evidence => evidence.Observed).ToArray();
        Assert.All(frames, AssertCoherentPsgWrites);
        AssertEffectsGiveTheirChannelsBack(frames);
        var audio = frames[^1].AudioProgress!;
        switch (sampleId)
        {
            case "music-switch":
                // Each Start (Pause) plays the other song over the one playing.
                Assert.Equal(2, audio.Music.Restarts);
                break;
            case "managed-audio":
                // B stops the first blip within a frame or two, well before its own end.
                var stopped = frames.First(frame => frame.AudioProgress!.SoundEffect.Completions == 1).Frame;
                Assert.InRange(stopped, 66, 68);
                break;
        }
    }

    // The player writes a tone as its latch byte (%1cc0dddd) and then its data byte, and a volume or
    // the noise control as a latch alone; so every data byte follows a tone latch in its frame.
    private static void AssertCoherentPsgWrites(FunctionalFrameObservation frame)
    {
        var writes = frame.AudioProgress!.RegisterEvents.Select(write => write.Value).ToArray();
        Assert.True(writes.Length <= MaximumPsgBytesPerFrame, $"frame {frame.Frame} wrote {writes.Length} PSG bytes");
        var toneLatched = false;
        foreach (var value in writes)
        {
            if ((value & 0x80) != 0)
            {
                var register = (value >> 4) & 0x07;
                toneLatched = register is 0 or 2 or 4;
                continue;
            }

            Assert.True(toneLatched, $"frame {frame.Frame} wrote data byte ${value:X2} without a tone latch: {string.Join(' ', writes.Select(write => write.ToString("X2")))}");
            toneLatched = false;
        }
    }

    // When an effect ends, its channels go back to the music: that frame writes their volumes.
    private static void AssertEffectsGiveTheirChannelsBack(IReadOnlyList<FunctionalFrameObservation> frames)
    {
        for (var index = 1; index < frames.Count; index++)
        {
            if (frames[index].AudioProgress!.SoundEffect.Completions > frames[index - 1].AudioProgress!.SoundEffect.Completions)
            {
                Assert.Contains(frames[index].AudioProgress!.RegisterEvents, write => (write.Value & 0x90) == 0x90);
            }
        }
    }
}
