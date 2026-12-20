namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemAudioConversionTests
{
    private const double PsgClock = 3_579_545;

    [Fact]
    public void A_nes_pulse_becomes_a_psg_tone_at_its_frequency_and_volume()
    {
        // Pulse 1: constant volume 15, 50% duty, timer 253 (440 Hz).
        var states = Convert(VgmChip.Nes2A03, Frames(
            [(0x4015, 0x01), (0x4000, 0xBF), (0x4002, 0xFD), (0x4003, 0x08)],
            []), out var warnings);

        Assert.Equal(PsgPeriod(1_789_773 / (16.0 * 254)), states[0][0]);
        Assert.Equal(0, states[0][1]);
        Assert.Equal(states[0], states[1]);
        Assert.DoesNotContain(warnings, warning => warning.Contains("duty", StringComparison.Ordinal));
    }

    [Fact]
    public void A_nes_envelope_decays_and_the_length_counter_ends_the_note()
    {
        // Pulse 2: decaying envelope (period 0: one step per quarter frame), length index 1 (254)…
        // then a short note: length index 3 (2 half frames).
        var states = Convert(VgmChip.Nes2A03, Frames(
            [(0x4015, 0x02), (0x4004, 0x80), (0x4006, 0xFD), (0x4007, 0x08)],
            [],
            [],
            [(0x4007, 0x18)],
            [],
            []), out _);

        var volumes = states.Select(state => state[3]).ToArray();
        Assert.True(volumes[1] < volumes[2] && volumes[2] < volumes[3], $"attenuations {string.Join(',', volumes)}");
        Assert.Equal(15, volumes[5]); // two half frames end the short note
    }

    [Fact]
    public void The_nes_triangle_and_noise_take_the_third_tone_and_the_noise_channel()
    {
        var states = Convert(VgmChip.Nes2A03, Frames(
            [(0x4015, 0x0C), (0x4008, 0xFF), (0x400A, 0x7E), (0x400B, 0x08), (0x400C, 0x3A), (0x400E, 0x83), (0x400F, 0x08)],
            []), out _);

        Assert.Equal(PsgPeriod(1_789_773 / (32.0 * 127)), states[1][4]);
        Assert.Equal(Attenuation(12), states[1][5]);
        Assert.Equal(0, states[1][6] & 0x04);             // short mode: periodic noise
        Assert.Equal(Attenuation(10), states[1][7]);      // constant volume 10
    }

    [Fact]
    public void Nes_losses_are_reported_once_each()
    {
        var warnings = new List<Diagnostic>();
        LoadStream(
            VgmChip.Nes2A03,
            Frames(
                [(0x4010, 0x0F), (0x4013, 0x10), (0x4015, 0x11), (0x4000, 0x3F), (0x4001, 0x08), (0x4002, 0xFF), (0x4003, 0x0F)],
                [(0x4000, 0x7F), (0x4010, 0x0E)]),
            "song",
            warnings);

        Assert.Single(warnings, warning => warning.Message.Contains("DPCM", StringComparison.Ordinal));
        Assert.Single(warnings, warning => warning.Message.Contains("duty", StringComparison.Ordinal));
        Assert.Single(warnings, warning => warning.Message.Contains("raised by octaves", StringComparison.Ordinal));
        Assert.All(warnings, warning => Assert.StartsWith("song: ", warning.Message));
    }

    [Fact]
    public void Dmc_registers_without_a_sample_playing_lose_nothing()
    {
        var warnings = new List<Diagnostic>();
        LoadStream(
            VgmChip.Nes2A03,
            Frames(
                [(0x4015, 0x11), (0x4000, 0xBF), (0x4002, 0xFD), (0x4003, 0x08), (0x4010, 0x00)],
                [(0x4010, 0x00)]),
            "jump",
            warnings);

        Assert.DoesNotContain(warnings, warning => warning.Message.Contains("DPCM", StringComparison.Ordinal));
    }

    [Fact]
    public void Writes_that_only_set_up_or_silence_a_channel_do_not_claim_it()
    {
        var warnings = new List<Diagnostic>();
        var stream = LoadStream(
            VgmChip.Nes2A03,
            Frames(
                [(0x4015, 0x0F), (0x4000, 0x30), (0x4008, 0x80), (0x400C, 0x30), (0x4004, 0xBF), (0x4006, 0xFD), (0x4007, 0x08)],
                []),
            "blip",
            warnings);

        var asset = MasterSystemPsgTraceCompiler.Compile("blip", "blip", "trace.vgm", stream, loops: false);

        Assert.Equal(0x02, asset.ChannelMask);
        Assert.DoesNotContain(warnings, warning => warning.Message.Contains("duty", StringComparison.Ordinal) || warning.Message.Contains("triangle", StringComparison.Ordinal));
    }

    [Fact]
    public void The_nes_five_step_frame_counter_clocks_envelopes_at_192_hz()
    {
        // A decaying envelope steps once per quarter frame: 240 times a second in 4-step mode, 192
        // in 5-step mode, so after three frames the 5-step one is louder.
        var fourStep = Convert(VgmChip.Nes2A03, Frames(
            [(0x4015, 0x01), (0x4000, 0x80), (0x4001, 0x08), (0x4002, 0xFD), (0x4003, 0x08)], [], [], []), out _);
        var fiveStep = Convert(VgmChip.Nes2A03, Frames(
            [(0x4017, 0x80), (0x4015, 0x01), (0x4000, 0x80), (0x4001, 0x08), (0x4002, 0xFD), (0x4003, 0x08)], [], [], []), out _);

        Assert.True(fiveStep[3][1] < fourStep[3][1], $"5-step attenuation {fiveStep[3][1]}, 4-step {fourStep[3][1]}");
    }

    [Fact]
    public void A_low_nes_note_rises_by_octaves_to_fit_the_psg_period()
    {
        // Timer $6FF: about 62.4 Hz, under the PSG's 109.3 Hz floor; one octave up fits. The sweep
        // negates so its target stays in range and the note plays, as games set it.
        var states = Convert(VgmChip.Nes2A03, Frames(
            [(0x4015, 0x01), (0x4000, 0xBF), (0x4001, 0x08), (0x4002, 0xFF), (0x4003, 0x0E)]), out var warnings);

        var octaveUp = 2 * 1_789_773 / (16.0 * 0x700);
        Assert.InRange(PsgClock / (32 * states[0][0]), octaveUp * 0.99, octaveUp * 1.01);
        Assert.Contains(warnings, warning => warning.Contains("raised by octaves", StringComparison.Ordinal));
    }

    [Fact]
    public void A_game_boy_square_wave_and_noise_take_the_psg_channels()
    {
        var states = Convert(VgmChip.GameBoyDmg, Frames(
            [
                (0xFF26, 0x80), (0xFF25, 0xFF),
                (0xFF11, 0x80), (0xFF12, 0xF0), (0xFF13, 0xD6), (0xFF14, 0x86),  // square 1: 1750 (439.8 Hz), volume 15
                (0xFF1A, 0x80), (0xFF1C, 0x40), (0xFF1D, 0xD6), (0xFF1E, 0x86),  // wave: 50% level
                (0xFF21, 0xA0), (0xFF22, 0x31), (0xFF23, 0x80),                   // noise: volume 10, shift 3, divisor 1
            ],
            []), out var warnings);

        Assert.Equal(PsgPeriod(131072.0 / 298), states[0][0]);
        Assert.Equal(0, states[0][1]);
        Assert.Equal(PsgPeriod(65536.0 / 298), states[0][4]);
        Assert.Equal(Attenuation(7), states[0][5]);
        Assert.Equal(0x04, states[0][6] & 0x04); // 15-bit LFSR: white noise
        Assert.Equal(Attenuation(10), states[0][7]);
        Assert.Contains(warnings, warning => warning.Contains("wave channel", StringComparison.Ordinal));
    }

    [Fact]
    public void The_game_boy_master_volume_scales_every_channel()
    {
        var states = Convert(VgmChip.GameBoyDmg, Frames(
            [(0xFF26, 0x80), (0xFF24, 0x33), (0xFF25, 0xFF), (0xFF11, 0x80), (0xFF12, 0xF0), (0xFF13, 0xD6), (0xFF14, 0x86)]), out _);

        Assert.Equal(Attenuation(8), states[0][1]); // volume 15 at half master volume
    }

    [Fact]
    public void Turning_the_game_boy_apu_off_clears_its_channels()
    {
        var states = Convert(VgmChip.GameBoyDmg, Frames(
            [(0xFF26, 0x80), (0xFF25, 0xFF), (0xFF24, 0x77), (0xFF11, 0x80), (0xFF12, 0xF0), (0xFF13, 0xD6), (0xFF14, 0x86)],
            [(0xFF26, 0x00), (0xFF26, 0x80), (0xFF14, 0x86)]), out _);

        Assert.Equal(0, states[0][1]);
        Assert.Equal(15, states[1][1]); // the retrigger finds NR12, NR51 and NR50 cleared
    }

    [Fact]
    public void A_game_boy_channel_routed_to_neither_output_is_silent()
    {
        // Square 1 sounds on channel 0; square 2 (channel 1) is routed nowhere by NR51=$DD and stays silent.
        var states = Convert(VgmChip.GameBoyDmg, Frames(
            [
                (0xFF26, 0x80), (0xFF25, 0xDD),
                (0xFF11, 0x80), (0xFF12, 0xF0), (0xFF13, 0xD6), (0xFF14, 0x86),
                (0xFF16, 0x80), (0xFF17, 0xF0), (0xFF18, 0xD6), (0xFF19, 0x86),
            ]), out _);

        Assert.Equal(0, states[0][1]);
        Assert.Equal(15, states[0][3]); // square 2 is channel 1, routed nowhere
    }

    [Fact]
    public void A_converted_effect_writes_only_the_channels_its_source_uses()
    {
        var warnings = new List<Diagnostic>();
        var stream = LoadStream(
            VgmChip.Nes2A03,
            Frames([(0x4015, 0x08), (0x400C, 0x3F), (0x400E, 0x04), (0x400F, 0x08)], []),
            "hit",
            warnings);

        var asset = MasterSystemPsgTraceCompiler.Compile("hit", "hit", "trace.vgm", stream, loops: false);

        Assert.Equal(0x08, asset.ChannelMask);
    }

    [Fact]
    public void An_sms_variant_wins_then_the_nes_trace_then_the_game_boy_trace()
    {
        var directory = Directory();
        WriteVgm(Path.Combine(directory, "fx.vgm"), VgmChip.Nes2A03, Frames([(0x4015, 0x01), (0x4000, 0xBF), (0x4002, 0xFD), (0x4003, 0x08)]));
        WriteVgm(Path.Combine(directory, "fx.gb.vgm"), VgmChip.GameBoyDmg, Frames([(0xFF26, 0x80), (0xFF12, 0xF0), (0xFF14, 0x80)]));
        var warnings = new List<Diagnostic>();

        Load(Path.Combine(directory, "fx.vgm"), warnings);
        Assert.Contains(warnings, warning => warning.Message.Contains("NES 2A03 trace 'fx.vgm'", StringComparison.Ordinal));

        File.WriteAllBytes(Path.Combine(directory, "fx.sms.vgm"), PsgVgm([[0x9A]]));
        warnings.Clear();
        Load(Path.Combine(directory, "fx.vgm"), warnings);
        Assert.Empty(warnings);
    }

    [Fact]
    public void A_dpcm_only_nes_effect_gives_way_to_its_game_boy_trace()
    {
        var directory = Directory();
        WriteVgm(Path.Combine(directory, "pull.vgm"), VgmChip.Nes2A03, Frames([(0x4010, 0x0F), (0x4015, 0x10)], []));
        WriteVgm(Path.Combine(directory, "pull.gb.vgm"), VgmChip.GameBoyDmg, Frames([(0xFF26, 0x80), (0xFF25, 0xFF), (0xFF12, 0xF0), (0xFF13, 0x00), (0xFF14, 0x86)], []));
        var warnings = new List<Diagnostic>();

        var asset = Load(Path.Combine(directory, "pull.vgm"), warnings);

        Assert.Equal(0x01, asset.ChannelMask);
        Assert.Contains(warnings, warning => warning.Message.Contains("Game Boy DMG trace 'pull.gb.vgm'", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Message.Contains("NES 2A03 trace 'pull.vgm' plays nothing on the SN76489 PSG and was skipped", StringComparison.Ordinal));
    }

    [Fact]
    public void An_asset_with_nothing_the_psg_can_play_fails_with_a_diagnostic()
    {
        var directory = Directory();
        WriteVgm(Path.Combine(directory, "drum.vgm"), VgmChip.Nes2A03, Frames([(0x4010, 0x0F), (0x4015, 0x10)]));

        var exception = DiagnosticAssert.ThrowsInFile(() => Load(Path.Combine(directory, "drum.vgm"), []), DiagnosticCodes.ResourceContentInvalid, Path.Combine(directory, "drum.vgm"));

        Assert.Contains("no SN76489, NES 2A03 or Game Boy DMG trace that plays on the SN76489 PSG", exception.Message, StringComparison.Ordinal);
    }

    // Every VGM log in the samples and benchmarks, by asset (platform variants folded together), plays
    // on the PSG without a new variant; so does push-box's level music, frozen in a validation fixture.
    public static TheoryData<string> RepositoryAudio()
    {
        var root = TestRepository.Path(string.Empty);
        var logs = new[] { "samples", "benchmarks", Path.Combine("validation", "fixtures", "portable2d-music-operation-v1") }
            .SelectMany(folder => System.IO.Directory.EnumerateFiles(Path.Combine(root, folder), "*.vg?", SearchOption.AllDirectories))
            .Where(path => path.EndsWith(".vgm", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vgz", StringComparison.OrdinalIgnoreCase))
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Contains("bin"))
            .Select(path => Path.GetRelativePath(root, LogicalPath(path)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        var data = new TheoryData<string>();
        foreach (var log in logs)
        {
            data.Add(log);
        }

        return data;

        static string LogicalPath(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            foreach (var suffix in new[] { ".gb", ".nes", ".sms" })
            {
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    name = name[..^suffix.Length];
                }
            }

            return Path.Combine(Path.GetDirectoryName(path)!, name + Path.GetExtension(path));
        }
    }

    [Theory]
    [MemberData(nameof(RepositoryAudio))]
    public void Repository_audio_plays_on_the_psg_without_a_new_variant(string relativePath)
    {
        var warnings = new List<Diagnostic>();
        var asset = LoadCandidates(
            PlatformAssetPathResolver.Logs(TestRepository.Path(relativePath), PlatformAssetPathResolver.AudioPlatforms("sms")),
            Path.GetFileName(relativePath),
            warnings);

        Assert.NotEqual(0, asset.ChannelMask);
        Assert.Contains(warnings, warning => warning.Message.Contains("converted from the", StringComparison.Ordinal));
    }

    [Fact]
    public void The_audio_sfx_priority_sample_builds_with_the_losses_as_warnings()
    {
        // The project resolves its sources' paths from its own directory.
        var source = TestRepository.Path("samples/audio-sfx-priority/src/main.rcs");

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(source),
            TestRepository.Path("samples/audio-sfx-priority"),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.NotEmpty(result.Rom);
        Assert.Contains(result.Warnings, warning => warning.Message.StartsWith("RunnerTheme: no SN76489 PSG variant", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Message.StartsWith("DpcmEffect: no SN76489 PSG variant; converted from the Game Boy DMG trace", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Emberwick_builds_and_plays_converted_audio_on_master_system_and_game_gear(string target)
    {
        var profile = target == "gg" ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = TestRepository.Directory("validation/fixtures/emberwick-v1");

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, "src", "main.rcs")),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

        Assert.NotEmpty(result.Rom);
        Assert.Contains(result.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("OverworldTheme: no SN76489 PSG variant; converted from the NES 2A03 trace 'overworld.nes.vgz'", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("SwordSfx: no SN76489 PSG variant; converted from the NES 2A03 trace 'sword.nes.vgz'", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("SelectSfx: no SN76489 PSG variant; converted from the Game Boy DMG trace 'select.vgz'", StringComparison.Ordinal));

        var machine = new MasterSystemTestMachine(result.Rom, gameGear: target == "gg");
        var volumes = new PsgVolumes();
        PsgWindow(machine, volumes, frames: 20);
        var window = PsgWindow(machine, volumes, frames: 60);

        Assert.True(window.Sounding > 40, $"Emberwick on {target} sounds on only {window.Sounding} of 60 frames.");
        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData("sms", "nes")]
    [InlineData("gg", "nes")]
    [InlineData("sms", "gb")]
    [InlineData("gg", "gb")]
    public void Converts_single_source_chip_music_and_sfx_on_master_system_and_game_gear_without_disturbing_other_channels(string target, string sourceChip)
    {
        var profile = target == "gg" ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var directory = Directory();
        if (sourceChip == "nes")
        {
            WriteVgm(Path.Combine(directory, "theme.nes.vgm"), VgmChip.Nes2A03, Frames(
                [(0x4015, 0x01), (0x4000, 0xBF), (0x4001, 0x08), (0x4002, 0xFD), (0x4003, 0x08)],
                [(0x4002, 0xE0)],
                [(0x4002, 0xC0)],
                [(0x4002, 0xA0)]));
            WriteVgm(Path.Combine(directory, "swing.nes.vgm"), VgmChip.Nes2A03, Frames(
                [(0x4015, 0x0F), (0x4000, 0x30), (0x4004, 0x30), (0x4008, 0x80), (0x400C, 0x3F), (0x400E, 0x04), (0x400F, 0x08)],
                [(0x400E, 0x06)],
                [(0x4015, 0x00)]));
        }
        else
        {
            WriteVgm(Path.Combine(directory, "theme.gb.vgm"), VgmChip.GameBoyDmg, Frames(
                [(0xFF26, 0x80), (0xFF24, 0x77), (0xFF25, 0xFF), (0xFF11, 0x80), (0xFF12, 0xF0), (0xFF13, 0xD6), (0xFF14, 0x86)],
                [(0xFF13, 0xC0), (0xFF14, 0x06)],
                [(0xFF13, 0xB0), (0xFF14, 0x06)],
                [(0xFF13, 0xA0), (0xFF14, 0x06)]));
            WriteVgm(Path.Combine(directory, "swing.gb.vgm"), VgmChip.GameBoyDmg, Frames(
                [(0xFF26, 0x80), (0xFF24, 0x77), (0xFF25, 0xFF), (0xFF10, 0x00), (0xFF11, 0x80), (0xFF12, 0x00), (0xFF13, 0xD6), (0xFF14, 0x86), (0xFF21, 0xF1), (0xFF22, 0x31), (0xFF23, 0x80)],
                [(0xFF22, 0x32)],
                [(0xFF26, 0x00)]));
        }

        const string source = """
            import RetroSharp.Portable2D;
            MusicAsset Theme = Music.Asset("theme.vgm");
            SfxAsset Swing = Sfx.Asset("swing.vgm");
            void Main()
            {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                Video.WaitVBlank();
                Audio.Update();
                Sfx.Play(Swing);
                while (true)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

        var expectedChip = sourceChip == "nes" ? "NES 2A03" : "Game Boy DMG";
        Assert.Contains(result.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains($"Theme: no SN76489 PSG variant; converted from the {expectedChip} trace 'theme.{sourceChip}.vgm'", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains($"Swing: no SN76489 PSG variant; converted from the {expectedChip} trace 'swing.{sourceChip}.vgm'", StringComparison.Ordinal));

        var machine = new MasterSystemTestMachine(result.Rom, gameGear: target == "gg");
        var volumes = new PsgVolumes();
        var noiseSoundedWhileTone0Played = false;
        for (var frame = 0; frame < 15; frame++)
        {
            machine.RunFrame();
            volumes.Apply(machine.LastFramePsgWrites);
            if (volumes.Attenuation(0) < 15 && volumes.Attenuation(3) < 15)
            {
                noiseSoundedWhileTone0Played = true;
            }
        }

        Assert.True(noiseSoundedWhileTone0Played, $"Expected noise SFX to sound alongside tone 0 music on {target} from {sourceChip} logs.");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void A_file_a_music_envelope_names_is_refused_in_its_file_with_notes_at_the_envelope_and_the_declaration()
    {
        var directory = Directory();
        var log = Path.Combine(directory, "theme.vgm");
        File.WriteAllText(log, "not a vgm log");
        File.WriteAllText(
            Path.Combine(directory, "theme.music.json"),
            """{ "format": "retrosharp.music.v1", "platforms": { "sms": { "format": "vgm", "path": "theme.vgm" } } }""");

        var error = Assert.Throws<CompilerDiagnosticException>(() => MasterSystemRomCompiler.CompileSource(
            """
            import RetroSharp.Portable2D;
            MusicAsset Theme = Music.Asset("theme.music.json");
            void Main()
            {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                while (true) { Video.WaitVBlank(); Audio.Update(); }
            }
            """,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));

        Assert.Equal(Path.GetFullPath(log), error.Diagnostics[0].Location.Document!.Path);
        Assert.Equal("resource 'Theme' declared here", Assert.Single(error.Diagnostics[0].Notes.Where(note => note.Message.EndsWith("declared here", StringComparison.Ordinal))).Message);
        var named = Assert.Single(error.Diagnostics[0].Notes.Where(note => note.Message == "the file is named here"));
        Assert.Equal(Path.GetFullPath(Path.Combine(directory, "theme.music.json")), named.Location.Document!.Path);
    }

    [Fact]
    public void A_music_envelope_with_no_log_the_psg_plays_from_is_refused_in_its_file()
    {
        var directory = Directory();
        var envelope = Path.Combine(directory, "theme.music.json");
        File.WriteAllText(envelope, """{ "format": "retrosharp.music.v1", "platforms": {} }""");

        var error = DiagnosticAssert.ThrowsInFile(
            () => MasterSystemRomCompiler.CompileSource(
                """
                import RetroSharp.Portable2D;
                MusicAsset Theme = Music.Asset("theme.music.json");
                void Main() { Audio.Init(); Music.Play(Theme); }
                """,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())),
            DiagnosticCodes.ResourceContentInvalid,
            envelope);

        Assert.Equal("Music asset 'theme.music.json' declares no platform variant the Master System plays ('sms', 'nes', 'gb').", error.Message);
    }

    [Fact]
    public void Music_switch_sounds_on_the_psg_and_pause_switches_the_song()
    {
        var machine = new MasterSystemTestMachine(MusicSwitch().Rom);
        var volumes = new PsgVolumes();
        PsgWindow(machine, volumes, frames: 10);
        var drift = PsgWindow(machine, volumes, frames: 120);
        machine.Held.Add("pause");
        PsgWindow(machine, volumes, frames: 1);
        machine.Held.Clear();
        var relay = PsgWindow(machine, volumes, frames: 120);

        // A channel sounds on most frames of each song, and the switch plays a different song.
        Assert.True(drift.Sounding > 100, $"drift sounds on {drift.Sounding} of 120 frames");
        Assert.True(relay.Sounding > 100, $"relay sounds on {relay.Sounding} of 120 frames");
        Assert.NotEqual(drift.Bytes, relay.Bytes);
        Assert.Equal(0, machine.ResetCount);
    }

    // Over the next frames: the PSG bytes written, and how many frames end with a channel sounding.
    private static (byte[] Bytes, int Sounding) PsgWindow(MasterSystemTestMachine machine, PsgVolumes volumes, int frames)
    {
        var bytes = new List<byte>();
        var sounding = 0;
        for (var frame = 0; frame < frames; frame++)
        {
            machine.RunFrame();
            bytes.AddRange(machine.LastFramePsgWrites);
            volumes.Apply(machine.LastFramePsgWrites);
            sounding += volumes.AnySounding ? 1 : 0;
        }

        return ([.. bytes], sounding);
    }

    // The four PSG attenuations, from volume latch bytes (%1cc1vvvv); 15 is off.
    private sealed class PsgVolumes
    {
        private readonly int[] attenuations = [15, 15, 15, 15];

        public bool AnySounding => attenuations.Any(attenuation => attenuation < 15);

        public int Attenuation(int channel) => attenuations[channel];

        public void Apply(IEnumerable<byte> writes)
        {
            foreach (var value in writes.Where(value => (value & 0x90) == 0x90))
            {
                attenuations[(value >> 5) & 3] = value & 0x0F;
            }
        }
    }

    private static MasterSystemCompileResult MusicSwitch()
    {
        var source = TestRepository.Path("samples/music-switch/music-switch.rcs");
        return MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(source),
            Path.GetDirectoryName(source),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
    }

    private static MasterSystemAudioAsset Load(string path, List<Diagnostic> warnings) =>
        LoadCandidates(
            PlatformAssetPathResolver.Logs(path, PlatformAssetPathResolver.AudioPlatforms("sms")),
            Path.GetFileNameWithoutExtension(path),
            warnings);

    private static MasterSystemAudioAsset LoadCandidates(IReadOnlyList<string> candidates, string name, List<Diagnostic> warnings) =>
        VgmImporter.Load(
            candidates,
            VgmChip.Sn76489,
            name,
            warnings,
            (file, stream) => MasterSystemPsgTraceCompiler.CompileAudible("fx", name, file, stream, loops: false),
            (file, stream) => MasterSystemPsgTraceCompiler.TryCompileAudible("fx", name, file, stream, loops: false));

    // The PSG registers at the end of each frame of a converted trace, from silence.
    private static List<int[]> Convert(VgmChip chip, (int Address, int Value)[][] frames, out List<string> warnings)
    {
        var diagnostics = new List<Diagnostic>();
        var stream = LoadStream(chip, frames, "test", diagnostics);
        warnings = diagnostics.Select(diagnostic => diagnostic.Message).ToList();
        int[] registers = [0, 0x0F, 0, 0x0F, 0, 0x0F, 0, 0x0F];
        var latched = 0;
        var byFrame = stream.Frames.ToDictionary(frame => frame.Index);
        var states = new List<int[]>();
        for (var index = 0; index < stream.DurationFrames; index++)
        {
            if (byFrame.TryGetValue(index, out var frame))
            {
                foreach (var write in frame.Writes)
                {
                    var value = write.Value;
                    if ((value & 0x80) != 0)
                    {
                        latched = (value >> 4) & 7;
                        registers[latched] = latched is 0 or 2 or 4 ? (registers[latched] & 0x3F0) | (value & 0x0F) : value & 0x0F;
                    }
                    else
                    {
                        registers[latched] = (registers[latched] & 0x0F) | ((value & 0x3F) << 4);
                    }
                }
            }

            states.Add(registers.ToArray());
        }

        return states;
    }

    private static VgmFrameStream LoadStream(VgmChip chip, (int Address, int Value)[][] frames, string assetName, List<Diagnostic> warnings)
    {
        var path = Path.Combine(Directory(), "trace.vgm");
        WriteVgm(path, chip, frames);
        return VgmImporter.Load(
            [path],
            VgmChip.Sn76489,
            assetName,
            warnings,
            (_, stream) => stream,
            (_, stream) => stream);
    }

    private static int PsgPeriod(double frequency) => (int)Math.Round(PsgClock / (32 * frequency));

    private static int Attenuation(int volume) =>
        volume <= 0 ? 15 : Math.Clamp((int)Math.Round(20 * Math.Log10(15.0 / Math.Min(volume, 15)) / 2), 0, 14);

    private static (int Address, int Value)[][] Frames(params (int Address, int Value)[][] frames) => frames;

    // A VGM of 2A03 (command $B4) or DMG (command $B3) writes, one 60 Hz frame per entry.
    private static void WriteVgm(string path, VgmChip chip, (int Address, int Value)[][] frames)
    {
        var commands = new List<byte>();
        foreach (var frame in frames)
        {
            foreach (var (address, value) in frame)
            {
                commands.AddRange(chip == VgmChip.Nes2A03
                    ? [0xB4, (byte)(address - 0x4000), (byte)value]
                    : [0xB3, (byte)(address - 0xFF10), (byte)value]);
            }

            commands.Add(0x62);
        }

        commands.Add(0x66);
        var bytes = Header(0xC0, frames.Length);
        BitConverter.TryWriteBytes(bytes.AsSpan(chip == VgmChip.Nes2A03 ? 0x84 : 0x80, 4), chip == VgmChip.Nes2A03 ? 1_789_773u : 4_194_304u);
        File.WriteAllBytes(path, [.. bytes, .. commands]);
    }

    private static byte[] PsgVgm(byte[][] frames)
    {
        var commands = frames.SelectMany(frame => frame.SelectMany(value => new byte[] { 0x50, value }).Append((byte)0x62)).Append((byte)0x66).ToArray();
        var bytes = Header(0x40, frames.Length);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x0C, 4), 3_579_545u);
        return [.. bytes, .. commands];
    }

    private static byte[] Header(int commandStart, int frames)
    {
        var bytes = new byte[commandStart];
        "Vgm "u8.CopyTo(bytes);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x08, 4), 0x161u);
        BitConverter.TryWriteBytes(bytes.AsSpan(0x18, 4), (uint)(frames * 735));
        BitConverter.TryWriteBytes(bytes.AsSpan(0x34, 4), (uint)(commandStart - 0x34));
        return bytes;
    }

    private static string Directory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-transcoder-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        return directory;
    }
}
