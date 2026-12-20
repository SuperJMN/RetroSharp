namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

public sealed class MasterSystemAudioTests
{
    private const int BootFrames = 10;
    private const int SfxIteration = 30;

    // Music on channels 0, 1 and the noise channel: a tone that steps every 4 frames, a fixed tone,
    // and noise retriggered every 6 frames. It loops from frame 8 to its end at frame 24.
    private static readonly byte[][] MusicFrames = BuildMusicFrames();

    // An effect on channel 0, which the music keeps changing: a falling tone for 6 frames, then off
    // at frame 6.
    private static readonly byte[][] EffectFrames =
    [
        [0x84, 0x08, 0x92],
        [0x88, 0x08],
        [0x8C, 0x08],
        [0x80, 0x09, 0x94],
        [0x84, 0x09],
        [0x88, 0x09],
        [0x9F],
    ];

    // A short effect on channel 1, the music's fixed tone.
    private static readonly byte[][] PingFrames = [[0xA2, 0x05, 0xB1], [0xB8], [0xBF]];

    [Fact]
    public void Music_reaches_the_psg_frame_by_frame_and_loops()
    {
        var directory = AudioDirectory();
        var machine = Run(Compile(MusicOnlySource, directory), BootFrames + 80, out var states);

        var start = FirstFrameMatching(states, VgmStates(MusicFrames, loopFrame: 8, frames: 1)[0]);
        var expected = VgmStates(MusicFrames, loopFrame: 8, frames: 60);
        for (var frame = 0; frame < expected.Length; frame++)
        {
            Assert.True(
                expected[frame].SequenceEqual(states[start + frame]),
                $"music frame {frame}: PSG {Describe(states[start + frame])}, VGM {Describe(expected[frame])}");
        }

        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void An_effect_takes_its_channel_and_the_music_gets_it_back()
    {
        var directory = AudioDirectory();
        Run(Compile(MusicAndEffectSource, directory), BootFrames + 80, out var states);

        var start = FirstFrameMatching(states, VgmStates(MusicFrames, loopFrame: 8, frames: 1)[0]);
        var music = VgmStates(MusicFrames, loopFrame: 8, frames: 70);
        var effect = VgmStates(EffectFrames, loopFrame: null, frames: EffectFrames.Length);
        for (var frame = 0; frame < 60; frame++)
        {
            var actual = states[start + frame];
            var effectFrame = frame - SfxIteration;
            var expected = music[frame].ToArray();
            if (effectFrame >= 0 && effectFrame < EffectFrames.Length)
            {
                expected[0] = effect[effectFrame][0];
                expected[1] = effect[effectFrame][1];
            }

            Assert.True(
                expected.SequenceEqual(actual),
                $"frame {frame} (effect frame {effectFrame}): PSG {Describe(actual)}, expected {Describe(expected)}");
        }
    }

    // 1,400 frames that each change every register take 13 event bytes a frame, about 18 KiB: more
    // than one 16 KiB bank, whose events end near frame 1,260. The stream starts in a data bank and
    // goes on in the next one; music looping from frame 100 goes back to the first, music looping
    // from frame 1,300 stays in the second, and an effect (no loop) ends there.
    [Theory]
    [InlineData(100, new[] { 0, 1, 0 })]
    [InlineData(1300, new[] { 0, 1 })]
    [InlineData(null, new[] { 0, 1 })]
    public void A_stream_larger_than_a_bank_plays_through_its_bank_boundary(int? loopFrame, int[] reachedBanks)
    {
        var music = loopFrame is not null;
        var frames = LongFrames(1400);
        var directory = AudioDirectory();
        PsgVgm.Write(Path.Combine(directory, "long.sms.vgm"), frames, loopFrame);
        var declaration = music ? "MusicAsset Long = Music.Asset(\"long.vgm\");" : "SfxAsset Long = Sfx.Asset(\"long.vgm\");";
        var play = music ? "Music.Play(Long);" : "Sfx.Play(Long);";
        var build = CompileBuild(
            $$"""
              import RetroSharp.Portable2D;
              {{declaration}}
              void Main()
              {
                  Video.Init();
                  Audio.Init();
                  {{play}}
                  while (true)
                  {
                      Video.WaitVBlank();
                      Audio.Update();
                  }
              }
              """,
            directory);

        var machine = new MasterSystemTestMachine(build.Rom);
        var model = new PsgModel();
        var states = new List<int[]>();
        var banks = new List<int>();
        var bankAddress = build.RamAddress(music ? "audio.MusicBank" : "audio.SfxBank");
        for (var frame = 0; frame < BootFrames + frames.Length + 200; frame++)
        {
            machine.RunFrame();
            model.Apply(machine.LastFramePsgWrites);
            states.Add(model.Registers.ToArray());
            banks.Add(machine.Peek(bankAddress));
        }

        var played = music ? frames.Length + 200 : frames.Length;
        var expected = VgmStates(frames, loopFrame, played);
        var start = FirstFrameMatching(states, expected[0]);
        for (var frame = 0; frame < played; frame++)
        {
            Assert.True(
                expected[frame].SequenceEqual(states[start + frame]),
                $"frame {frame}: PSG {Describe(states[start + frame])}, VGM {Describe(expected[frame])}");
        }

        // The banks the stream was read from, in the order it reached them.
        var first = banks[start];
        Assert.True(first >= 2, $"the stream starts in bank {first}, not a data bank");
        Assert.Equal(
            reachedBanks.Select(bank => first + bank),
            banks.GetRange(start, played).Where((bank, index) => index == 0 || bank != banks[start + index - 1]));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Stopping_the_effect_and_the_music_restores_and_silences_the_channels()
    {
        var directory = AudioDirectory();
        Run(Compile(StopSource, directory), BootFrames + 40, out var states);

        var start = FirstFrameMatching(states, VgmStates(MusicFrames, loopFrame: 8, frames: 1)[0]);
        var music = VgmStates(MusicFrames, loopFrame: 8, frames: 30);

        // The falling effect takes channel 0 on update 4, while the music changes its tone there.
        Assert.Equal(new[] { 0x084, 0x2 }, states[start + 4][..2]);
        Assert.Equal(music[4][2..], states[start + 4][2..]);
        Assert.Equal(new[] { 0x088, 0x2 }, states[start + 5][..2]);

        // The ping replaces it on update 6: channel 0 gets the music's current tone and volume back,
        // and channel 1 plays the ping.
        Assert.Equal(music[6][..2], states[start + 6][..2]);
        Assert.Equal(new[] { 0x052, 0x1 }, states[start + 6][2..4]);

        // Sfx.Stop before update 7 gives channel 1 back.
        Assert.Equal(music[7], states[start + 7]);

        // Music.Stop before update 12 silences every channel; nothing plays afterwards.
        var silent = new[] { 0, 0x0F, 0, 0x0F, 0, 0x0F, 0, 0x0F };
        Assert.Equal(silent, states[start + 12]);
        Assert.Equal(silent, states[start + 20]);
    }

    [Fact]
    public void Audio_scenario_sees_every_service_and_the_effects_play_through()
    {
        var report = RunAudioScenario(ServicedSource(frozenAfter: null));

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }

        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
    }

    [Fact]
    public void Audio_scenario_fails_when_the_service_freezes()
    {
        var report = RunAudioScenario(ServicedSource(frozenAfter: 100));

        Assert.False(report.Passed);
        Assert.Contains(report.TimingChecks, check => check.Metric == "audio-service-gap" && !check.Passed);
    }

    // The PSG's state is Portable2D's RAM (#4827): a block of the library's that only a program playing audio reserves,
    // with the music shadow's eleven bytes on one page.
    [Fact]
    public void Only_a_program_that_plays_audio_reserves_the_psg_state()
    {
        var playing = CompileBuild(MusicOnlySource, AudioDirectory());
        var silent = CompileBuild(
            "import RetroSharp.Portable2D;\nvoid Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }",
            AudioDirectory());

        var block = playing.RamBlock("audio");
        var shadow = playing.RamAddress("audio.ShadowLatches");
        Assert.Equal(Portable2DLibrary.PluginId, block.Library);
        // Aligned to 16, the shadow stays on one page wherever the pool places the block.
        Assert.Equal(0, shadow % 16);
        Assert.DoesNotContain(silent.LibraryRam, reserved => reserved.Name == "audio");
    }

    [Fact]
    public void Audio_progress_counts_restarts_and_stops()
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            StopSource,
            AudioDirectory(),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var machine = new MasterSystemFunctionalRomMachineFactory(Layout.UserLocals.Start, new Dictionary<string, ushort>(), audio: MasterSystemManagedGame.AudioAddresses(compiled))
            .Create(compiled.Rom);
        var observation = machine.ObserveInitial();
        for (var frame = 1; frame <= BootFrames; frame++)
        {
            observation = machine.AdvanceFrame(frame, new HashSet<string>());
        }

        // Once the loop runs, every frame serves the audio.
        for (var frame = BootFrames + 1; frame <= BootFrames + 30; frame++)
        {
            var previous = observation.AudioServiceTicks;
            observation = machine.AdvanceFrame(frame, new HashSet<string>());
            Assert.True(observation.AudioServiceTicks > previous, $"frame {frame} served no audio");
        }

        // Fall starts, Ping replaces it while it plays, Sfx.Stop ends Ping, and Music.Stop ends the
        // music.
        var audio = observation.AudioProgress!;
        Assert.Equal(new FunctionalAudioPlaybackObservation(Active: false, Starts: 1, Completions: 1, Restarts: 0), audio.Music);
        Assert.Equal(new FunctionalAudioPlaybackObservation(Active: false, Starts: 2, Completions: 1, Restarts: 1), audio.SoundEffect);
        Assert.False(audio.Dpcm.Active);
        Assert.True(audio.RegisterEventCount > 0);
    }

    [Fact]
    public void Boot_silences_the_psg_before_anything_plays()
    {
        var machine = new MasterSystemTestMachine(Compile(MusicOnlySource, AudioDirectory()));
        machine.RunFrame();

        Assert.Equal([0x9F, 0xBF, 0xDF, 0xFF], machine.LastFramePsgWrites.Take(4));
    }

    // Boot starts the player as Audio.Init does: an effect that ends gives its channels back to a silent music
    // shadow, even in a program that never calls Audio.Init.
    [Fact]
    public void An_effect_in_a_program_without_audio_init_ends_in_silence()
    {
        var directory = AudioDirectory();
        PsgVgm.Write(Path.Combine(directory, "loud.sms.vgm"), [[0x8A, 0x02, 0x90], []], loopFrame: null);
        var machine = new MasterSystemTestMachine(Compile(
            """
            import RetroSharp.Portable2D;

            SfxAsset Loud = Sfx.Asset("loud.vgm");

            void Main()
            {
                Video.Init();
                Sfx.Play(Loud);
                while (true)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """,
            directory));
        var model = new PsgModel();
        var loud = false;
        for (var frame = 0; frame < BootFrames + 30; frame++)
        {
            machine.RunFrame();
            model.Apply(machine.LastFramePsgWrites);
            loud |= model.Registers[1] == 0;
        }

        Assert.True(loud, "the effect never sounded");
        Assert.Equal(0x0F, model.Registers[1]);
    }

    [Fact]
    public void A_program_without_audio_silences_the_psg_at_boot_and_leaves_it()
    {
        var machine = new MasterSystemTestMachine(Compile(
            """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                while (true) { Video.WaitVBlank(); }
            }
            """,
            AudioDirectory()));
        machine.RunFrame();
        Assert.Equal([0x9F, 0xBF, 0xDF, 0xFF], machine.LastFramePsgWrites);

        machine.RunFrames(BootFrames);
        Assert.Empty(machine.LastFramePsgWrites);
    }

    [Fact]
    public void Waits_longer_than_255_frames_continue_through_empty_events()
    {
        var stream = Stream([[0x9A], .. Enumerable.Repeat(Array.Empty<byte>(), 299), [0x9F]], loopFrame: null);

        var asset = MasterSystemPsgTraceCompiler.Compile("long", "long", "trace.vgm", stream, loops: false);

        // The first event writes channel 0 whole (it owns it), waits 255, an empty event waits the
        // remaining 45, and the last event turns it off.
        Assert.Equal([[3, 0x80, 0x00, 0x9A, 255], [0, 45], [1, 0x9F, 1]], asset.Events);
        Assert.Equal(0x01, asset.ChannelMask);
    }

    [Fact]
    public void A_repeated_noise_control_write_is_kept_because_it_restarts_the_noise()
    {
        var stream = Stream([[0xE4, 0xF0], [0xE4], [], [0xE4]], loopFrame: null);

        var asset = MasterSystemPsgTraceCompiler.Compile("noise", "noise", "trace.vgm", stream, loops: false);

        Assert.Equal([[2, 0xE4, 0xF0, 1], [1, 0xE4, 2], [1, 0xE4, 1]], asset.Events);
    }

    [Fact]
    public void Noise_clocked_by_tone_2_makes_the_effect_own_channel_2_as_well()
    {
        var stream = Stream([[0xE7, 0xF0], [0xFF]], loopFrame: null);

        var asset = MasterSystemPsgTraceCompiler.Compile("tuned-noise", "tuned-noise", "trace.vgm", stream, loops: false);

        Assert.Equal(0b1100, asset.ChannelMask);
    }

    [Fact]
    public void An_effect_starts_at_its_first_write()
    {
        var stream = Stream([[], [], [0x9A], [0x9F]], loopFrame: null);

        var asset = MasterSystemPsgTraceCompiler.Compile("late", "late", "trace.vgm", stream, loops: false);

        Assert.Equal([[3, 0x80, 0x00, 0x9A, 1], [1, 0x9F, 1]], asset.Events);
    }

    [Fact]
    public void Music_writes_every_register_at_its_loop_frame()
    {
        var stream = Stream([[0x81, 0x02, 0x90], [0x92], [0x94]], loopFrame: 1);

        var asset = MasterSystemPsgTraceCompiler.Compile("loop", "loop", "trace.vgm", stream, loops: true);

        Assert.NotNull(asset.LoopEvent);
        var loopEvent = asset.Events[asset.LoopEvent!.Value];
        Assert.Equal(11, loopEvent[0]); // three tones of two bytes, five single-byte registers
    }

    [Fact]
    public void Music_that_starts_later_than_its_first_frame_waits_through_an_empty_event()
    {
        var stream = Stream([[], [], [0x9A], [0x9F]], loopFrame: 2);

        var asset = MasterSystemPsgTraceCompiler.Compile("late", "late", "trace.vgm", stream, loops: true);

        Assert.Equal([0, 2], asset.Events[0]);
        Assert.Equal(1, asset.LoopEvent);
    }

    // 13-byte events after a first one of 3 bytes fill a bank exactly with the next bank's marker;
    // after one of 4 bytes, the event that would leave no byte for the marker starts the next part.
    // A stream that fits a bank stays one blob, packed with the others.
    [Theory]
    [InlineData(3, 1300, new[] { 0x4000, 521 })]
    [InlineData(4, 1300, new[] { 0x4000 - 12, 534 })]
    [InlineData(3, 100, new[] { 1304 })]
    public void A_stream_larger_than_a_bank_splits_between_events_into_parts_of_at_most_a_bank(int firstEvent, int events, int[] parts)
    {
        byte[][] stream = [new byte[firstEvent], .. Enumerable.Repeat(new byte[13], events)];
        var asset = new MasterSystemAudioAsset("long", "long", stream, LoopEvent: null, ChannelMask: 1, Stream([[0x9F]], loopFrame: null));

        var blobs = Portable2DMasterSystemAudio.Blobs(asset, 0x4000).ToList();

        Assert.Equal(parts, blobs.Select(blob => blob.Length));
        Assert.All(blobs, blob => Assert.Equal(parts.Length > 1, blob.BankAligned));
        Assert.Equal(
            [.. Enumerable.Repeat(Portable2DMasterSystemAudio.NextBank, parts.Length - 1), Portable2DMasterSystemAudio.EndOfStream],
            blobs.Select(blob => blob.Build(0x8000, 2)[^1]));
    }

    [Fact]
    public void A_sound_effect_without_psg_writes_fails_with_a_diagnostic()
    {
        var directory = AudioDirectory();
        PsgVgm.Write(Path.Combine(directory, "silent.sms.vgm"), [[], []], loopFrame: null);

        var exception = DiagnosticAssert.ThrowsInFile(() => Compile(
            """
            import RetroSharp.Portable2D;

            SfxAsset Silent = Sfx.Asset("silent.vgm");

            void Main()
            {
                Video.Init();
                Audio.Init();
                Sfx.Play(Silent);
                while (true) { Video.WaitVBlank(); Audio.Update(); }
            }
            """,
            directory), DiagnosticCodes.ResourceContentInvalid, Path.Combine(directory, "silent.sms.vgm"));

        Assert.Contains("silent", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Music_for_another_chip_fails_with_a_diagnostic()
    {
        var directory = AudioDirectory();
        var bytes = PsgVgm.Build([[0x9F]], loopFrame: null);
        Array.Clear(bytes, 0x0C, 4); // no SN76489 clock
        File.WriteAllBytes(Path.Combine(directory, "nes-only.vgm"), bytes);

        var exception = DiagnosticAssert.ThrowsInFile(() => Compile(
            """
            import RetroSharp.Portable2D;

            MusicAsset Theme = Music.Asset("nes-only.vgm");

            void Main()
            {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                while (true) { Video.WaitVBlank(); Audio.Update(); }
            }
            """,
            directory), DiagnosticCodes.ResourceContentInvalid, Path.Combine(directory, "nes-only.vgm"));

        Assert.Contains("SN76489", exception.Message, StringComparison.Ordinal);
        Assert.Equal("resource 'Theme' declared here", Assert.Single(exception.Diagnostics[0].Notes).Message);
    }

    private const string MusicOnlySource = """
                                           import RetroSharp.Portable2D;

                                           MusicAsset Theme = Music.Asset("theme.vgm");

                                           void Main()
                                           {
                                               Video.Init();
                                               Audio.Init();
                                               Music.Play(Theme);
                                               while (true)
                                               {
                                                   Video.WaitVBlank();
                                                   Audio.Update();
                                               }
                                           }
                                           """;

    private const string MusicAndEffectSource = """
                                                import RetroSharp.Portable2D;

                                                MusicAsset Theme = Music.Asset("theme.vgm");
                                                SfxAsset Fall = Sfx.Asset("fall.vgm");

                                                void Main()
                                                {
                                                    Video.Init();
                                                    Audio.Init();
                                                    Music.Play(Theme);
                                                    u8 updates = 0;
                                                    while (true)
                                                    {
                                                        Video.WaitVBlank();
                                                        if (updates == 30)
                                                        {
                                                            Sfx.Play(Fall);
                                                        }
                                                        Audio.Update();
                                                        if (updates < 200)
                                                        {
                                                            updates += 1;
                                                        }
                                                    }
                                                }
                                                """;

    private const string StopSource = """
                                      import RetroSharp.Portable2D;

                                      MusicAsset Theme = Music.Asset("theme.vgm");
                                      SfxAsset Fall = Sfx.Asset("fall.vgm");
                                      SfxAsset Ping = Sfx.Asset("ping.vgm");

                                      void Main()
                                      {
                                          Video.Init();
                                          Audio.Init();
                                          Music.Play(Theme);
                                          u8 updates = 0;
                                          while (true)
                                          {
                                              Video.WaitVBlank();
                                              if (updates == 4)
                                              {
                                                  Sfx.Play(Fall);
                                              }
                                              if (updates == 6)
                                              {
                                                  Sfx.Play(Ping);
                                              }
                                              if (updates == 7)
                                              {
                                                  Sfx.Stop();
                                              }
                                              if (updates == 12)
                                              {
                                                  Music.Stop();
                                              }
                                              Audio.Update();
                                              if (updates < 200)
                                              {
                                                  updates += 1;
                                              }
                                          }
                                      }
                                      """;

    private static byte[][] BuildMusicFrames()
    {
        var frames = new byte[24][];
        for (var frame = 0; frame < frames.Length; frame++)
        {
            var bytes = new List<byte>();
            if (frame == 0)
            {
                bytes.AddRange([0xA0, 0x10, 0xB3]);       // channel 1: fixed tone, volume 3
                bytes.AddRange([0x91]);                   // channel 0: volume 1
                bytes.AddRange([0xF5]);                   // noise: volume 5
            }

            if (frame % 4 == 0)
            {
                var tone = 0x100 + (frame * 8);
                bytes.AddRange([(byte)(0x80 | (tone & 0x0F)), (byte)(tone >> 4)]); // channel 0 tone
            }

            if (frame % 6 == 0)
            {
                bytes.Add(0xE4);                          // noise control: retrigger
            }

            frames[frame] = bytes.ToArray();
        }

        return frames;
    }

    // Frames that each change every register: the three tones, the four volumes and the noise.
    private static byte[][] LongFrames(int count) =>
        Enumerable.Range(0, count).Select(frame =>
        {
            var bytes = new List<byte>();
            for (var channel = 0; channel < 3; channel++)
            {
                var tone = 1 + (((frame * 7) + (channel * 101)) % 0x3FF);
                bytes.AddRange([(byte)(0x80 | (channel << 5) | (tone & 0x0F)), (byte)(tone >> 4)]);
            }

            for (var channel = 0; channel < 4; channel++)
            {
                bytes.Add((byte)(0x90 | (channel << 5) | ((frame + channel) % 15)));
            }

            bytes.Add((byte)(0xE0 | (frame % 3)));
            return bytes.ToArray();
        }).ToArray();

    // The PSG register state at the end of each frame of a VGM, starting from silence and
    // continuing at the loop frame after the last.
    private static int[][] VgmStates(byte[][] source, int? loopFrame, int frames)
    {
        var model = new PsgModel();
        var states = new int[frames][];
        var next = 0;
        for (var frame = 0; frame < frames; frame++)
        {
            if (next == source.Length)
            {
                next = loopFrame ?? throw new InvalidOperationException("The stream ended.");
            }

            model.Apply(source[next++]);
            states[frame] = model.Registers.ToArray();
        }

        return states;
    }

    private static MasterSystemTestMachine Run(byte[] rom, int frames, out List<int[]> states)
    {
        var machine = new MasterSystemTestMachine(rom);
        var model = new PsgModel();
        states = [];
        for (var frame = 0; frame < frames; frame++)
        {
            machine.RunFrame();
            model.Apply(machine.LastFramePsgWrites);
            states.Add(model.Registers.ToArray());
        }

        return machine;
    }

    private static int FirstFrameMatching(List<int[]> states, int[] state)
    {
        var index = states.FindIndex(candidate => candidate.SequenceEqual(state));
        Assert.True(index >= 0, $"The PSG never reached {Describe(state)}.");
        return index;
    }

    private static string Describe(IEnumerable<int> registers) => string.Join(' ', registers.Select(value => value.ToString("X3")));

    private static VgmFrameStream Stream(byte[][] frames, int? loopFrame)
    {
        var path = Path.Combine(AudioDirectory(), "stream.vgm");
        PsgVgm.Write(path, frames, loopFrame);
        return VgmImporter.Import(path, VgmChip.Sn76489);
    }

    // The music plays throughout; the falling effect plays twice, far apart; Audio.Update runs once
    // per frame, or stops for good after a number of frames.
    private static string ServicedSource(int? frozenAfter) => $$"""
        import RetroSharp.Portable2D;

        MusicAsset Theme = Music.Asset("theme.vgm");
        SfxAsset Fall = Sfx.Asset("fall.vgm");

        void Main()
        {
            Video.Init();
            Audio.Init();
            Music.Play(Theme);
            u8 ticks = 0;
            u8 updates = 0;
            while (true)
            {
                Video.WaitVBlank();
                ticks += 1;
                if (updates == 40 || updates == 110)
                {
                    Sfx.Play(Fall);
                }
                {{(frozenAfter is { } frames ? $"if (updates < {frames}) {{ Audio.Update(); }}" : "Audio.Update();")}}
                if (updates < 200)
                {
                    updates += 1;
                }
            }
        }
        """;

    // A 150-frame window after the boot: the service runs every frame, the PSG hears the music at
    // least every few frames, and both effects start and end inside it.
    private static FunctionalAcceptanceReport RunAudioScenario(string source)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            AudioDirectory(),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var ticks = compiled.UserVariables.Single(variable => variable.Name == "ticks").Address;
        var adapter = new MasterSystemFunctionalRomAdapter(
            new MasterSystemFunctionalRomMachineFactory(ticks, new Dictionary<string, ushort>(), audio: MasterSystemManagedGame.AudioAddresses(compiled)),
            new FunctionalAdapterCapabilities(GameplayTicks: true, AudioService: true, AudioProgress: true));
        var scenario = new FunctionalScenario(
            Id: "sms-audio-service",
            SampleId: "sms-audio-service",
            Target: FunctionalTarget.MasterSystem,
            WarmUpFrames: 20,
            ObservationFrames: 150,
            Inputs: [],
            Checkpoints: [],
            ExpectedFeatures: new(GameplayTicks: true, AudioService: true, AudioProgress: true),
            Audio: new(
                ServiceExpectedByDefault: true,
                AuthoredSilence: [],
                MinimumRegisterEvents: 50,
                MaximumRegisterEventGapFrames: 6,
                MinimumSoundEffectStarts: 2,
                MaximumSoundEffectStarts: 2,
                MinimumSoundEffectCompletions: 2,
                MaximumSoundEffectCompletions: 2,
                MaximumDpcmStarts: 0,
                MaximumDpcmCompletions: 0,
                MusicActiveAtEnd: true,
                SoundEffectActiveAtEnd: false,
                DpcmActiveAtEnd: false),
            BudgetEvidence: new(
                "Audio.Update runs once per loop after Video.WaitVBlank, so every frame is served",
                "The music changes the PSG every few frames; each effect is seven frames long"),
            Budgets: new(
                MinimumGameplayTickRatio: 0.95,
                MaximumConsecutiveMissedGameplayTicks: 1,
                MaximumUnplannedAudioGapFrames: 1,
                MaximumAudioDriftTicks: 2));
        return FunctionalScenarioRunner.Run(scenario, new FunctionalRomArtifact("sms-audio-service.sms", compiled.Rom), adapter);
    }

    // The log an SMS build plays may be another platform's variant of the declared path; its error still leads back
    // to the declaration.
    [Fact]
    public void An_error_in_another_platforms_music_variant_leads_back_to_the_declaration()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-audio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var broken = Path.Combine(directory, "theme.nes.vgm");
            File.WriteAllText(broken, "not a VGM");

            var error = DiagnosticAssert.ThrowsInFile(
                () => Compile(
                    "import RetroSharp.Portable2D;\nMusicAsset Theme = Music.Asset(\"theme.vgm\");\nvoid Main() { Audio.Init(); Music.Play(Theme); }",
                    directory),
                DiagnosticCodes.ResourceFileInvalid,
                broken);

            Assert.Equal("resource 'Theme' declared here", Assert.Single(error.Diagnostics[0].Notes).Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A directory with the test music and effect as Master System variants.
    private static string AudioDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-audio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        PsgVgm.Write(Path.Combine(directory, "theme.sms.vgm"), MusicFrames, loopFrame: 8);
        PsgVgm.Write(Path.Combine(directory, "fall.sms.vgm"), EffectFrames, loopFrame: null);
        PsgVgm.Write(Path.Combine(directory, "ping.sms.vgm"), PingFrames, loopFrame: null);
        return directory;
    }

    private static byte[] Compile(string source, string directory) => CompileBuild(source, directory).Rom;

    private static MasterSystemCompileResult CompileBuild(string source, string directory) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

    // The eight SN76489 registers as a program sets them: a latch byte (%1ccrdddd) names a register
    // and sets its low bits; a data byte sets a tone's high six bits, or a volume or noise control
    // again.
    private sealed class PsgModel
    {
        private int latched;

        public int[] Registers { get; } = [0, 0x0F, 0, 0x0F, 0, 0x0F, 0, 0x0F];

        public void Apply(IEnumerable<byte> bytes)
        {
            foreach (var value in bytes)
            {
                var isTone = latched is 0 or 2 or 4;
                if ((value & 0x80) != 0)
                {
                    latched = (value >> 4) & 7;
                    isTone = latched is 0 or 2 or 4;
                    Registers[latched] = isTone ? (Registers[latched] & 0x3F0) | (value & 0x0F) : value & (latched == 6 ? 0x07 : 0x0F);
                }
                else
                {
                    Registers[latched] = isTone ? (Registers[latched] & 0x0F) | ((value & 0x3F) << 4) : value & (latched == 6 ? 0x07 : 0x0F);
                }
            }
        }
    }

    // SN76489 VGM files: one frame (735 samples at 44.1 kHz) per entry, with an optional loop.
    private static class PsgVgm
    {
        private const int CommandStart = 0x40;
        private const int SamplesPerFrame = 735;

        public static void Write(string path, byte[][] frames, int? loopFrame) => File.WriteAllBytes(path, Build(frames, loopFrame));

        public static byte[] Build(byte[][] frames, int? loopFrame)
        {
            var commands = new List<byte>();
            var loopOffset = 0;
            for (var frame = 0; frame < frames.Length; frame++)
            {
                if (frame == loopFrame)
                {
                    loopOffset = CommandStart + commands.Count;
                }

                foreach (var value in frames[frame])
                {
                    commands.AddRange([0x50, value]);
                }

                commands.Add(0x62); // wait one 60 Hz frame
            }

            commands.Add(0x66);
            var bytes = new byte[CommandStart + commands.Count];
            "Vgm "u8.CopyTo(bytes);
            WriteUInt32(bytes, 0x04, (uint)(bytes.Length - 4));
            WriteUInt32(bytes, 0x08, 0x150);
            WriteUInt32(bytes, 0x0C, 3_579_545);
            WriteUInt32(bytes, 0x18, (uint)(frames.Length * SamplesPerFrame));
            if (loopFrame is { } loop)
            {
                WriteUInt32(bytes, 0x1C, (uint)(loopOffset - 0x1C));
                WriteUInt32(bytes, 0x20, (uint)((frames.Length - loop) * SamplesPerFrame));
            }

            WriteUInt32(bytes, 0x34, CommandStart - 0x34);
            commands.CopyTo(bytes, CommandStart);
            return bytes;
        }

        private static void WriteUInt32(byte[] bytes, int offset, uint value) =>
            BitConverter.TryWriteBytes(bytes.AsSpan(offset, 4), value);
    }
}
