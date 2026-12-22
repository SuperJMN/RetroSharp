namespace RetroSharp.NES.Tests;

using System.IO.Compression;
using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class NesMusicTests
{
    [Fact]
    public void Compiles_vgz_vgm_input_to_compact_nes_apu_trace()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "stage.nes.vgz");
        WriteVgmGzip(
            path,
            command: 0xB4,
            [0x00, 0x30],
            waitSamples: 735,
            [0x04, 0x7F]);

        var asset = NesMusicAssetCompiler.CompileStream("stage_theme", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        Assert.Equal("stage_theme", asset.Name);
        Assert.NotEmpty(asset.Data);
        Assert.True(ContainsSequence(asset.Data, [0x00, 0x30]), "Compiled NES trace should keep pulse 1 writes.");
        Assert.True(ContainsSequence(asset.Data, [0x04, 0x7F]), "Compiled NES trace should keep pulse 2 writes.");
    }

    [Fact]
    public void A_malformed_music_envelope_is_refused_in_the_envelope_at_the_parser_line_with_a_note_at_the_declaration()
    {
        var directory = CreateTempDirectory();
        var envelope = Path.Combine(directory, "theme.music.json");
        File.WriteAllText(envelope, "{\n  \"format\": \"retrosharp.music.v1\",\n  \"platforms\": oops\n}\n");

        var exception = DiagnosticAssert.ThrowsInDocument(
            () => ExplicitPortable2DTestHost.Nes.CompileSource(
                """
                MusicAsset Theme = Music.Asset("theme.music.json");
                void Main() {
                    Audio.Init();
                    Music.Play(Theme);
                    while (true) { Audio.Update(); }
                }
                """,
                directory),
            DiagnosticCodes.ResourceFileInvalid,
            envelope);

        var diagnostic = exception.Diagnostics[0];
        Assert.Contains("is not valid JSON", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(2, diagnostic.Location.Document!.PositionOf(diagnostic.Location.Start).Line);
        Assert.Equal("resource 'Theme' declared here", Assert.Single(diagnostic.Notes).Message);
    }

    [Fact]
    public void Compiles_vgm_bgm_calls_to_nes_apu_runtime()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzip(
            Path.Combine(directory, "stage.nes.vgz"),
            command: 0xB4,
            [0x00, 0x30],
            waitSamples: 735,
            [0x04, 0x7F]);

        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  while (true) { }
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, directory);

        Assert.Equal((byte)'N', rom[0]);
        Assert.Equal((byte)'E', rom[1]);
        Assert.Equal((byte)'S', rom[2]);
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(4);
        var enable = cpu.ApuWrites.FindIndex(write => write.Register == 0x4015 && write.Value == 0x0F);
        Assert.True(enable >= 0, "Audio.Init did not enable the NES pulse, triangle and noise channels through $4015.");
        Assert.True(
            cpu.ApuWrites.Skip(enable + 1).Any(write => write.Register == 0x4000 && write.Value == 0x30),
            "Audio.Update did not play the theme's first frame: no $4000 = $30 after Audio.Init.");
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4004 && write.Value == 0x7F);
    }

    /// <summary>
    /// A VGM log may write <c>$4017</c> with bit 6 clear, which lets the APU frame counter raise an IRQ, or
    /// <c>$4010</c> with bit 7 set, which enables the DMC IRQ. An MMC3 program runs with interrupts enabled (#3240),
    /// so the APU receives every such write, from music and from an effect, with the IRQ off and its other bits as
    /// authored.
    /// </summary>
    [Fact]
    public void Vgm_writes_reach_the_apu_with_its_irqs_off()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            [[[0x17, 0x81], [0x10, 0x8F], [0x00, 0x30]]]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "jump.nes.vgz"),
            [[[0x17, 0x02], [0x03, 0x08]]]);

        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset JumpSfx = Sfx.Asset("jump.vgz");
                              void Main() {
                                  Audio.Init();
                                  Sfx.Play(JumpSfx);
                                  Audio.Update();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  while (true) { }
                              }
                              """;

        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        cpu.RunFrames(4);

        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4017 && write.Value == 0xC1);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4017 && write.Value == 0x42);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4010 && write.Value == 0x0F);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4017 && (write.Value & 0x40) == 0);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4010 && (write.Value & 0x80) != 0);
    }

    [Fact]
    public void Compacts_repeated_nes_frame_counter_writes_in_bgm()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "stage.nes.vgz");
        WriteVgmGzipFrames(
            path,
            [
                [[0x17, 0xFF], [0x00, 0x30]],
                [[0x17, 0xFF]],
                [[0x17, 0xFF], [0x03, 0x08]],
            ]);

        var asset = NesMusicAssetCompiler.CompileStream("stage_theme", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        Assert.Equal(1, CountSequence(asset.Data, [0x17, 0xFF]));
        Assert.True(ContainsSequence(asset.Data, [0x00, 0x30]));
        Assert.True(ContainsSequence(asset.Data, [0x03, 0x08]));
    }


    [Fact]
    public void Compiles_vgz_sfx_calls_into_nes_rom_played_by_shared_apu_writer()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzip(
            Path.Combine(directory, "jump.nes.vgz"),
            command: 0xB4,
            [0x03, 0x08],
            waitSamples: 735,
            [0x00, 0x30]);

        const string source = """
                              SfxAsset JumpSfx = Sfx.Asset("jump.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Sfx.Play(JumpSfx);
                                  u8 played = 1;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        var played = build.Report.UserVariables.Single(variable => variable.Name == "played").Address;
        cpu.RunUntilRamEquals(played, 1);

        // Sfx.Play marks the channels the effect owns.
        Assert.NotEqual(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        cpu.RunFrames(60);
        Assert.True(
            cpu.Ram(build.RamAddress("audio.SfxActive")) == 0,
            "The effect has not ended after 60 frames: the test no longer checks what its end writes.");

        // Audio.Update plays both frames of the effect on pulse 1 and, when it ends, writes no
        // stale register state back: a second write to $4003 would retrigger a note.
        var trigger = cpu.ApuWrites.FindIndex(write => write.Register == 0x4003 && write.Value == 0x08);
        Assert.True(trigger >= 0, "Audio.Update did not play the effect's pulse 1 trigger ($4003 = $08).");
        Assert.Contains(cpu.ApuWrites.Skip(trigger + 1), write => write.Register == 0x4000 && write.Value == 0x30);
        Assert.Single(cpu.ApuWrites, write => write.Register == 0x4003);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4002);
    }

    [Fact]
    public void Sfx_play_after_music_stop_reenables_pulse_before_writing_the_effect()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzip(
            Path.Combine(directory, "stage.nes.vgz"),
            command: 0xB4,
            [0x00, 0x30],
            waitSamples: 735,
            [0x04, 0x7F]);
        WriteVgmGzip(
            Path.Combine(directory, "clear.nes.vgz"),
            command: 0xB4,
            [0x00, 0x82],
            waitSamples: 735,
            [0x03, 0x08]);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset ClearSfx = Sfx.Asset("clear.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Music.Stop();
                                  Sfx.Play(ClearSfx);
                                  Audio.Update();
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        var stopIndex = cpu.ApuWrites.FindIndex(write => write.Register == 0x4015 && write.Value == 0);
        var writesAfterStop = cpu.ApuWrites.Skip(stopIndex + 1).ToArray();
        var enableIndex = Array.FindIndex(
            writesAfterStop,
            write => write.Register == 0x4015 && (write.Value & 0x01) != 0);
        var pulseWriteIndex = Array.FindIndex(
            writesAfterStop,
            write => write.Register is >= 0x4000 and <= 0x4003);

        Assert.True(stopIndex >= 0, "Music.Stop did not disable the NES APU channels.");
        Assert.True(enableIndex >= 0, "Sfx.Play did not re-enable the NES pulse channel.");
        Assert.True(pulseWriteIndex > enableIndex, "The SFX wrote pulse data before enabling the NES pulse channel.");
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
    }

    [Fact]
    public void Multichannel_sfx_preempts_every_authored_voice_but_not_global_frame_state_during_active_bgm()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            [
                [[0x04, 0x31], [0x07, 0x08]],
                [[0x04, 0x32]],
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            [
                [[0x15, 0x0F], [0x17, 0xFF], [0x00, 0x82], [0x03, 0x09], [0x04, 0xDE], [0x07, 0x0A], [0x08, 0x7F], [0x0B, 0x09]],
            ]);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(Effect);
                                  Audio.Update();
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4000 && write.Value == 0x82);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4004 && write.Value == 0xDE);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4008 && write.Value == 0x7F);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4017 && write.Value == 0xFF);
        Assert.NotEqual(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
    }

    [Fact]
    public void Explicit_sfx_stop_before_update_is_idempotent_and_prevents_stale_playback()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            [
                [[0x00, 0x82], [0x03, 0x09]],
            ]);
        const string source = """
                              import RetroSharp.Portable2D;
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main()
                              {
                                  Audio.Init();
                                  Sfx.Play(Effect);
                                  Sfx.Stop();
                                  Sfx.Stop();
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerLow")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerHigh")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxLinger")));
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4000 && write.Value == 0x82);
        Assert.Single(cpu.ApuWrites, write => write.Register == 0x4015 && write.Value == 0);
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Audio_init_clears_an_armed_sfx_without_leaving_cursor_or_linger_state()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            [
                [[0x00, 0x82], [0x03, 0x09]],
            ]);
        const string source = """
                              import RetroSharp.Portable2D;
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main()
                              {
                                  Audio.Init();
                                  Sfx.Play(Effect);
                                  Audio.Init();
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerLow")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerHigh")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxLinger")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxChannelEnable")));
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4000 && write.Value == 0x82);
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Explicit_sfx_stop_releases_active_music_without_retriggering_either_old_note()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            [
                [[0x00, 0x30], [0x01, 0x08], [0x02, 0x40], [0x03, 0x09]],
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            [
                [[0x00, 0x82], [0x03, 0x08]],
            ]);
        const string source = """
                              import RetroSharp.Portable2D;
                              MusicAsset Stage = Music.Asset("stage.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main()
                              {
                                  Audio.Init();
                                  Music.Play(Stage);
                                  Audio.Update();
                                  Sfx.Play(Effect);
                                  Sfx.Stop();
                                  Sfx.Stop();
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.Single(cpu.ApuWrites, write => write.Register == 0x4000 && write.Value == 0x30);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4000 && write.Value == 0x82);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4015 && write.Value == 0);
        Assert.NotEqual(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
    }

    [Fact]
    public void Later_bgm_trigger_reapplies_voice_state_overwritten_by_a_completed_sfx()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            [
                [[0x00, 0x30], [0x02, 0x40], [0x03, 0x09]],
                [],
                [[0x02, 0x50], [0x03, 0x0A]],
                [],
                [[0x02, 0x60], [0x03, 0x0B]],
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            [
                [[0x00, 0x82], [0x02, 0x20], [0x03, 0x08]],
                [[0x15, 0x00]],
            ]);
        const string source = """
                              import RetroSharp.Portable2D;
                              MusicAsset Stage = Music.Asset("stage.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main()
                              {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(Stage);
                                  Audio.Update();
                                  Sfx.Play(Effect);
                                  Audio.Update();
                                  Audio.Update();
                                  Audio.Update();
                                  Audio.Update();
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        var sfxWrite = cpu.ApuWrites.FindIndex(write => write.Register == 0x4000 && write.Value == 0x82);
        var laterBgmTrigger = cpu.ApuWrites.FindIndex(
            sfxWrite + 1,
            write => write.Register == 0x4003 && write.Value == 0x0B);

        Assert.True(sfxWrite >= 0, "The SFX never overwrote the BGM voice.");
        Assert.True(laterBgmTrigger > sfxWrite, "The later authored BGM note never triggered.");
        Assert.Contains(
            cpu.ApuWrites.Skip(sfxWrite + 1).Take(laterBgmTrigger - sfxWrite - 1),
            write => write.Register == 0x4000 && write.Value == 0x30);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Later_bgm_dpcm_trigger_reapplies_sample_state_overwritten_by_a_completed_sfx()
    {
        var directory = CreateTempDirectory();
        var bgmSample = Enumerable.Range(0, 17).Select(index => (byte)(0x20 + index)).ToArray();
        var sfxSample = Enumerable.Range(0, 17).Select(index => (byte)(0xD0 - index)).ToArray();
        WriteDpcmVgmFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            bgmSample,
            [
                [[0x10, 0x0F], [0x12, 0x00], [0x13, 0x01], [0x15, 0x10]],
                [],
                [[0x15, 0x10]],
                [],
                [[0x15, 0x10]],
            ]);
        WriteDpcmVgmFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            sfxSample,
            [
                [[0x10, 0x0F], [0x12, 0x00], [0x13, 0x01], [0x15, 0x10]],
                [[0x15, 0x00]],
            ]);
        const string source = """
                              import RetroSharp.Portable2D;
                              MusicAsset Stage = Music.Asset("stage.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main()
                              {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(Stage);
                                  Audio.Update();
                                  Sfx.Play(Effect);
                                  Audio.Update();
                                  Audio.Update();
                                  Audio.Update();
                                  Audio.Update();
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var bgmAddressRegister = DpcmAddressRegister(LocateDpcmPayload(build, bgmSample));
        var sfxAddressRegister = DpcmAddressRegister(LocateDpcmPayload(build, sfxSample));
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        var sfxAddressWrite = cpu.ApuWrites.FindIndex(
            write => write.Register == 0x4012 && write.Value == sfxAddressRegister);
        var laterBgmAddressWrite = cpu.ApuWrites.FindIndex(
            sfxAddressWrite + 1,
            write => write.Register == 0x4012 && write.Value == bgmAddressRegister);
        var laterBgmTrigger = cpu.ApuWrites.FindIndex(
            laterBgmAddressWrite + 1,
            write => write.Register == 0x4015 && (write.Value & 0x10) != 0);

        Assert.True(sfxAddressWrite >= 0, "The SFX never overwrote the BGM DPCM address.");
        Assert.True(laterBgmAddressWrite > sfxAddressWrite, "The later BGM trigger did not restore its own DPCM address.");
        Assert.True(laterBgmTrigger > laterBgmAddressWrite, "The later BGM sample did not trigger after restoring its state.");
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Natural_sfx_completion_followed_by_authored_stop_uses_one_terminal_transition()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            [
                [[0x00, 0x82], [0x03, 0x09]],
            ]);
        var source = SfxNaturalStopSource;
        const string authoredStop = "    Sfx.Stop();\n";
        Assert.Contains(authoredStop, source, StringComparison.Ordinal);
        var naturalOnlySource = source.Replace(authoredStop, string.Empty, StringComparison.Ordinal);

        var naturalOnlyBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(naturalOnlySource, directory);
        var naturalOnlyRom = naturalOnlyBuild.Rom;
        Assert.Equal(naturalOnlyRom, ExplicitPortable2DTestHost.Nes.CompileSource(naturalOnlySource, directory));
        var naturalOnlyCpu = new NesTestCpu(naturalOnlyRom);
        naturalOnlyCpu.RunFrames(8);

        Assert.Contains(naturalOnlyCpu.ApuWrites, write => write.Register == 0x4000 && write.Value == 0x82);
        Assert.Single(naturalOnlyCpu.ApuWrites, write => write.Register == 0x4015 && write.Value == 0);
        Assert.Equal(0, naturalOnlyCpu.Ram(naturalOnlyBuild.RamAddress("audio.SfxActive")));
        Assert.Equal(0, naturalOnlyCpu.Ram(naturalOnlyBuild.RamAddress("audio.SfxPointerLow")));
        Assert.Equal(0, naturalOnlyCpu.Ram(naturalOnlyBuild.RamAddress("audio.SfxPointerHigh")));
        Assert.Equal(1, naturalOnlyCpu.ResetCount);

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var rom = build.Rom;
        Assert.Equal(rom, ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(8);

        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4000 && write.Value == 0x82);
        Assert.Single(cpu.ApuWrites, write => write.Register == 0x4015 && write.Value == 0);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerLow")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerHigh")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Nested_sfx_replacement_followed_by_stop_never_resumes_the_replaced_effect()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "first.nes.vgz"),
            [
                [[0x00, 0x82], [0x03, 0x08]],
                [[0x00, 0x82], [0x03, 0x08]],
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "second.nes.vgz"),
            [
                [[0x04, 0x41], [0x07, 0x09]],
                [[0x04, 0x41], [0x07, 0x09]],
            ]);
        var source = SfxReplacementStopSource;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var rom = build.Rom;
        Assert.Equal(rom, ExplicitPortable2DTestHost.Nes.CompileSource(source, directory));
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(8);

        var firstWrite = cpu.ApuWrites.FindIndex(write => write.Register == 0x4000 && write.Value == 0x82);
        var secondWrite = cpu.ApuWrites.FindIndex(write => write.Register == 0x4004 && write.Value == 0x41);
        Assert.True(firstWrite >= 0, "The first effect must play before it is replaced.");
        Assert.True(secondWrite > firstWrite, "The replacement effect must play after the first effect.");
        Assert.DoesNotContain(
            cpu.ApuWrites.Skip(secondWrite + 1),
            write => write.Register == 0x4000 && write.Value == 0x82);
        Assert.Single(
            cpu.ApuWrites.Skip(secondWrite + 1),
            write => write.Register == 0x4015 && write.Value == 0);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Compiles_vgm_sfx_asset_to_flat_owned_channel_multi_frame_trace()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "jump.nes.vgz");
        WriteVgmGzipFrames(
            path,
            [
                [[0x15, 0x1F], [0x17, 0xFF], [0x00, 0x82], [0x01, 0xA7], [0x02, 0x7C], [0x03, 0x09], [0x10, 0x00]],
                [[0x17, 0xFF], [0x01, 0xF6], [0x00, 0x5F], [0x10, 0x00]],
            ]);

        var asset = NesSoundEffectAssetCompiler.CompileStream("jump_sfx", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        Assert.Equal("jump_sfx", asset.Name);

        // Flat per-frame trace: frame 0 body, frame 1 body (only changed sound registers), then the
        // 0xFF end-of-effect marker. Channel enable and frame-counter state are retained for faithful
        // standalone playback; DMC control remains filtered.
        Assert.Equal(
            [
                0x06, 0x15, 0x0F, 0x17, 0xFF, 0x00, 0x82, 0x01, 0xA7, 0x02, 0x7C, 0x03, 0x09,
                0x03, 0x17, 0xFF, 0x01, 0xF6, 0x00, 0x5F,
                0xFF,
            ],
            asset.Data);
        Assert.Equal(24, asset.LingerFrames);
        Assert.Equal(0x01, asset.ChannelMask);
        Assert.Empty(asset.DpcmBlocks);
        Assert.True(ContainsSequence(asset.Data, [0x15, 0x0F]), "Standalone SFX should retain non-DMC channel enables.");
        Assert.True(ContainsSequence(asset.Data, [0x17, 0xFF]), "Standalone SFX should retain its frame-counter setup.");
        Assert.False(ContainsSequence(asset.Data, [0x10, 0x00]), "A tone-only SFX must not claim incidental DMC control writes captured from global APU state.");
    }

    [Fact]
    public void Nes_sfx_owns_only_the_voices_its_trace_starts()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "swing.nes.vgz");
        WriteVgmGzipFrames(
            path,
            [
                [[0x15, 0x0F], [0x00, 0x30], [0x01, 0x08], [0x04, 0x30], [0x08, 0x80], [0x0C, 0x3F], [0x0E, 0x04], [0x0F, 0x08]],
                [[0x0E, 0x06]],
                [[0x15, 0x00]],
                [[0x00, 0x30], [0x08, 0x80]],
            ]);

        var asset = NesSoundEffectAssetCompiler.CompileStream("swing", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        Assert.Equal(0x08, asset.ChannelMask);
        Assert.Equal(0, asset.LingerFrames);
        Assert.Equal(
            [
                0x04, 0x15, 0x0F, 0x0C, 0x3F, 0x0E, 0x04, 0x0F, 0x08,
                0x01, 0x0E, 0x06,
                0x01, 0x15, 0x00,
                0xFF,
            ],
            asset.Data);
    }

    [Fact]
    public void Nes_sfx_ignores_voices_triggered_only_at_muted_control_and_claims_voices_that_become_audible()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "muted.nes.vgz");
        WriteVgmGzipFrames(
            path,
            [
                // Pulse 1 triggered while muted ($4000=$30) and never unmuted -> not owned.
                // Triangle triggered while linear reload 0 ($4008=$00) and never unmuted -> not owned.
                // Pulse 2 triggered while muted ($4004=$30) then raised to audible volume on frame 1 -> owned.
                [[0x15, 0x0F], [0x00, 0x30], [0x03, 0x08], [0x08, 0x00], [0x0B, 0x08], [0x04, 0x30], [0x07, 0x08]],
                [[0x04, 0x3F]],
                [[0x15, 0x00]],
            ]);

        var asset = NesSoundEffectAssetCompiler.CompileStream("muted", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        Assert.Equal(0x02, asset.ChannelMask);
    }

    [Fact]
    public void Converts_gb_only_music_and_sfx_on_the_fly_and_keeps_sfx_channels_narrow()
    {
        var directory = CreateTempDirectory();
        // Music: DMG CH1 melody (volume 15, ~440 Hz) changing pitch across frames.
        WriteGbVgmGzipFrames(
            Path.Combine(directory, "theme.gb.vgz"),
            [
                [[0x16, 0x80], [0x14, 0x77], [0x15, 0xFF], [0x01, 0x80], [0x02, 0xF0], [0x03, 0xD6], [0x04, 0x86]],
                [[0x03, 0xC0], [0x04, 0x06]],
                [[0x03, 0xB0], [0x04, 0x06]],
                [[0x03, 0xA0], [0x04, 0x06]],
            ]);
        // SFX: DMG preamble on CH1 (including silent DAC-off trigger) and CH2, sounding only CH4 noise.
        WriteGbVgmGzipFrames(
            Path.Combine(directory, "swing.gb.vgz"),
            [
                [[0x16, 0x80], [0x14, 0x77], [0x15, 0xFF], [0x00, 0x00], [0x01, 0x80], [0x02, 0x00], [0x03, 0xD6], [0x04, 0x86], [0x06, 0x80], [0x07, 0x08], [0x11, 0xF1], [0x12, 0x31], [0x13, 0x80]],
                [[0x12, 0x32]],
                [[0x16, 0x00]],
            ]);

        var source = """
            import RetroSharp.Portable2D;

            MusicAsset Theme = Music.Asset("theme.vgz");
            SfxAsset Swing = Sfx.Asset("swing.vgz");

            void Main()
            {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                Video.WaitVBlank();
                Audio.Update();
                Sfx.Play(Swing);
                for (u8 tick = 0; tick < 6; tick++)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }

                while (true)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.Contains(build.Report.AssetWarnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Theme: no NES 2A03 variant; converted from the Game Boy DMG trace 'theme.gb.vgz'", StringComparison.Ordinal));
        Assert.Contains(build.Report.AssetWarnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Swing: no NES 2A03 variant; converted from the Game Boy DMG trace 'swing.gb.vgz'", StringComparison.Ordinal));

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(10);

        // Converted BGM drives pulse 1 ($4003), converted SFX drives noise ($400F), and pulse 1 keeps playing without being silenced by the noise SFX.
        var pulse1Start = cpu.ApuWrites.FindIndex(write => write.Register == 0x4003);
        var noiseStart = cpu.ApuWrites.FindIndex(write => write.Register == 0x400F);
        Assert.True(pulse1Start >= 0 && noiseStart > pulse1Start);
        Assert.Contains(cpu.ApuWrites.Skip(noiseStart), write => write.Register == 0x4002);
        Assert.DoesNotContain(cpu.ApuWrites.Skip(pulse1Start + 1), write => write.Register == 0x4000 && (write.Value & 0x0F) == 0);
    }

    [Fact]
    public void Converts_sms_only_music_and_sfx_on_the_fly_and_keeps_sfx_channels_narrow()
    {
        var directory = CreateTempDirectory();
        // Music: SMS tone 0 melody changing pitch across frames.
        WriteSmsVgmGzipFrames(
            Path.Combine(directory, "theme.sms.vgz"),
            [
                [0x8E, 0x0F, 0x90],
                [0x84, 0x0E, 0x90],
                [0x8A, 0x0D, 0x90],
                [0x80, 0x0D, 0x90],
            ]);
        // SFX: SMS sets silent period on tone 0 (attenuation 15), sounds only tone 1 (period 160, volume 0).
        WriteSmsVgmGzipFrames(
            Path.Combine(directory, "blip.sms.vgz"),
            [
                [0x88, 0x0C, 0x9F, 0xA0, 0x0A, 0xB0],
                [0xB4],
                [0xBF],
            ]);

        var source = """
            import RetroSharp.Portable2D;

            MusicAsset Theme = Music.Asset("theme.vgz");
            SfxAsset Blip = Sfx.Asset("blip.vgz");

            void Main()
            {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                Video.WaitVBlank();
                Audio.Update();
                Sfx.Play(Blip);
                for (u8 tick = 0; tick < 6; tick++)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }

                while (true)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.Contains(build.Report.AssetWarnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Theme: no NES 2A03 variant; converted from the SN76489 PSG trace 'theme.sms.vgz'", StringComparison.Ordinal));
        Assert.Contains(build.Report.AssetWarnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Blip: no NES 2A03 variant; converted from the SN76489 PSG trace 'blip.sms.vgz'", StringComparison.Ordinal));

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(10);

        // Music plays on pulse 1 ($4003), SFX plays on pulse 2 ($4007), and the SFX must not claim or silence pulse 1.
        var pulse1Start = cpu.ApuWrites.FindIndex(write => write.Register == 0x4003);
        var pulse2Start = cpu.ApuWrites.FindIndex(write => write.Register == 0x4007);
        Assert.True(pulse1Start >= 0 && pulse2Start > pulse1Start);
        Assert.DoesNotContain(cpu.ApuWrites.Skip(pulse1Start + 1), write => write.Register == 0x4000 && (write.Value & 0x0F) == 0);
    }

    [Fact]
    public void Emberwick_select_sfx_converts_from_game_boy_trace_and_sounds_on_nes()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SfxAsset SelectSfx = Sfx.Asset("assets/sfx/select.vgz");

            void Main()
            {
                Video.Init();
                Audio.Init();
                Sfx.Play(SelectSfx);
                while (true)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            TestRepository.Directory("samples/shared/emberwick"),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        Assert.Contains(
            build.Report.AssetWarnings,
            warning => warning.Code == DiagnosticCodes.AudioTranscoded
                && warning.Message.Contains("SelectSfx: no NES 2A03 variant; converted from the Game Boy DMG trace 'select.vgz'", StringComparison.Ordinal));

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(15);

        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4003);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4000 && (write.Value & 0x0F) > 0);
        Assert.Equal(1, cpu.ResetCount);
    }

    private static void WriteGbVgmGzipFrames(string path, IReadOnlyList<IReadOnlyList<byte[]>> frames)
    {
        var commands = new List<byte>();
        foreach (var frame in frames)
        {
            foreach (var payload in frame)
            {
                commands.Add(0xB3);
                commands.AddRange(payload);
            }

            commands.Add(0x62);
        }

        commands.Add(0x66);
        var bytes = new byte[0xC0 + commands.Count];
        "Vgm "u8.CopyTo(bytes);
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, (uint)(735 * frames.Count));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, 0x80, 4_194_304);
        commands.CopyTo(bytes, 0xC0);
        WriteUInt32(bytes, 0x04, (uint)(bytes.Length - 4));
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
    }

    private static void WriteSmsVgmGzipFrames(string path, IReadOnlyList<IReadOnlyList<byte>> frames)
    {
        var commands = new List<byte>();
        foreach (var frame in frames)
        {
            foreach (var value in frame)
            {
                commands.Add(0x50);
                commands.Add(value);
            }

            commands.Add(0x62);
        }

        commands.Add(0x66);
        var bytes = new byte[0x40 + commands.Count];
        "Vgm "u8.CopyTo(bytes);
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, (uint)(735 * frames.Count));
        WriteUInt32(bytes, 0x34, 0x0C);
        WriteUInt32(bytes, 0x0C, 3_579_545);
        bytes[0x28] = 0x09;
        bytes[0x2A] = 16;
        commands.CopyTo(bytes, 0x40);
        WriteUInt32(bytes, 0x04, (uint)(bytes.Length - 4));
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
    }

    [Fact]
    public void Nes_sfx_trace_encodes_gap_frames_as_empty_bodies()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "blip.nes.vgz");
        WriteVgmGzipFrames(
            path,
            [
                [[0x00, 0x82], [0x03, 0x09]],
                [],
                [],
                [[0x00, 0x40]],
            ]);

        var asset = NesSoundEffectAssetCompiler.CompileStream("blip", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        // Frame 0 body, two empty gap frames, frame 3 body, then 0xFF (ring-out is a runtime linger).
        Assert.Equal(
            [
                0x02, 0x00, 0x82, 0x03, 0x09,
                0x00, 0x00,
                0x01, 0x00, 0x40,
                0xFF,
            ],
            asset.Data);
    }

    [Fact]
    public void Nes_sfx_linger_matches_source_note_off_frame()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "beep.nes.vgz");
        WriteVgmGzipFrames(
            path,
            [
                [[0x15, 0x0F], [0x00, 0x82], [0x03, 0x09]], // frame 0: note-on
                [],                                          // frames 1-3: note rings
                [],
                [],
                [[0x15, 0x00]],                              // frame 4: note-off (clears pulse 1 enable)
            ]);

        var asset = NesSoundEffectAssetCompiler.CompileStream("beep", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        // The authored note-off is part of the trace, including its three gap frames, so no
        // synthetic linger is needed.
        Assert.Equal(
            [
                0x03, 0x15, 0x0F, 0x00, 0x82, 0x03, 0x09,
                0x00, 0x00, 0x00,
                0x01, 0x15, 0x00,
                0xFF,
            ],
            asset.Data);
        Assert.Equal(0, asset.LingerFrames);
    }

    [Fact]
    public void Compiles_dmc_sample_block_and_dmc_register_writes_to_nes_rom()
    {
        var directory = CreateTempDirectory();
        var sample = Enumerable.Range(0, 17).Select(i => (byte)(0xA0 + i)).ToArray();
        var dataBlock = new byte[2 + sample.Length];
        dataBlock[1] = 0xE0;
        sample.CopyTo(dataBlock, 2);
        WriteVgmGzipWithDataBlock(
            Path.Combine(directory, "dmc.nes.vgz"),
            dataBlockType: 0xC2,
            dataBlock: dataBlock,
            command: 0xB4,
            [0x10, 0x0F],
            [0x12, 0x80],
            [0x13, 0x01],
            [0x15, 0x1F]);

        const string source = """
                              MusicAsset DmcTheme = Music.Asset("dmc.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(DmcTheme);
                                  Audio.Update();
                                  while (true) { }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var sampleAddress = LocateDpcmPayload(build, sample);
        Assert.Equal(0, (sampleAddress - 0xC000) % 64);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(4);

        // Audio.Update writes the DMC registers, the sample address rewritten to the relocated sample.
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4010 && write.Value == 0x0F);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4012 && write.Value == DpcmAddressRegister(sampleAddress));
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4012 && write.Value == 0x80);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4013 && write.Value == 0x01);
    }

    [Fact]
    public void Music_that_sets_up_no_sample_never_starts_the_sample_channel()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "theme.nes.vgz");
        WriteVgmGzipFrames(path, [[[0x10, 0x0F], [0x15, 0x1F], [0x00, 0xBF], [0x02, 0x80], [0x03, 0x01]]]);
        const string source = """
                              MusicAsset Theme = Music.Asset("theme.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(Theme);
                                  Audio.Update();
                                  while (true) { }
                              }
                              """;

        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory).Rom);
        cpu.RunFrames(4);

        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4015 && write.Value == 0x0F);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0x4015 && (write.Value & 0x10) != 0);
    }

    [Fact]
    public void Mapper0_dpcm_sfx_places_relocates_plays_and_clears_its_sample()
    {
        var directory = CreateTempDirectory();
        var sample = Enumerable.Range(0, 17).Select(i => (byte)(0xD0 + i)).ToArray();
        var dataBlock = new byte[2 + sample.Length];
        sample.CopyTo(dataBlock, 2);
        WriteVgmGzipWithDataBlock(
            Path.Combine(directory, "effect.nes.vgz"),
            dataBlockType: 0xC2,
            dataBlock,
            command: 0xB4,
            [0x15, 0x1F], // incidental initial state before the DPCM registers are configured
            [0x10, 0x0F],
            [0x12, 0x00],
            [0x13, 0x01],
            [0x15, 0x0F],
            [0x15, 0x10]);
        const string source = """
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Sfx.Play(Effect);
                                  Audio.Update();
                                  Sfx.Stop();
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var sampleAddress = LocateDpcmPayload(build, sample);
        var relocatedAddressRegister = DpcmAddressRegister(sampleAddress);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.Equal("nes-mapper-0-current", build.Report.SelectedProfile);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4010 && write.Value == 0x0F);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4012 && write.Value == relocatedAddressRegister);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4013 && write.Value == 0x01);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0x4015 && write.Value == 0x10);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxChannelEnable")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Music_play_during_active_dpcm_sfx_preserves_the_running_sample()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            [
                [[0x00, 0x30], [0x03, 0x09]],
            ]);
        var sample = Enumerable.Range(0, 17).Select(index => (byte)(0x60 + index)).ToArray();
        var dataBlock = new byte[2 + sample.Length];
        sample.CopyTo(dataBlock, 2);
        WriteVgmGzipWithDataBlock(
            Path.Combine(directory, "effect.nes.vgz"),
            dataBlockType: 0xC2,
            dataBlock,
            command: 0xB4,
            [0x10, 0x0F],
            [0x12, 0x00],
            [0x13, 0x01],
            [0x15, 0x10]);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(Effect);
                                  Audio.Update();
                                  Music.Play(StageTheme);
                                  Sfx.Stop();
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        var channelWrites = cpu.ApuWrites.Where(write => write.Register == 0x4015).ToArray();
        var dpcmStartIndex = Array.FindIndex(channelWrites, write => (write.Value & 0x10) != 0);

        Assert.True(dpcmStartIndex >= 0, "The SFX never started its DPCM sample.");
        Assert.True(dpcmStartIndex + 1 < channelWrites.Length, "Music.Play did not update channel ownership after the DPCM trigger.");
        Assert.NotEqual(
            0,
            channelWrites[dpcmStartIndex + 1].Value & 0x10);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(1, cpu.ResetCount);
    }

    // Music.Play during an effect gives the music every channel the effect does not own and keeps the effect's own
    // enabled, so the triangle an effect plays keeps sounding when the music starts again.
    [Fact]
    public void Music_play_during_an_active_triangle_sfx_keeps_the_effect_s_triangle_enabled()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            [
                [[0x00, 0x30], [0x03, 0x09]],
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.nes.vgz"),
            [
                [[0x15, 0x04], [0x08, 0x7F], [0x0B, 0x09]],
                [[0x08, 0x7F]],
                [[0x08, 0x7F]],
            ]);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(Effect);
                                  Audio.Update();
                                  Music.Play(StageTheme);
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.Equal(0x04, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(0x0F, cpu.ApuWrites.Last(write => write.Register == 0x4015).Value);
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Music_stop_during_active_dpcm_sfx_preserves_the_running_sample()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.nes.vgz"),
            [
                [[0x00, 0x30], [0x03, 0x09]],
            ]);
        var sample = Enumerable.Range(0, 17).Select(index => (byte)(0x90 + index)).ToArray();
        var dataBlock = new byte[2 + sample.Length];
        sample.CopyTo(dataBlock, 2);
        WriteVgmGzipWithDataBlock(
            Path.Combine(directory, "effect.nes.vgz"),
            dataBlockType: 0xC2,
            dataBlock,
            command: 0xB4,
            [0x10, 0x0F],
            [0x12, 0x00],
            [0x13, 0x01],
            [0x15, 0x10]);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(Effect);
                                  Audio.Update();
                                  Music.Stop();
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        var channelWrites = cpu.ApuWrites.Where(write => write.Register == 0x4015).ToArray();
        var dpcmStartIndex = Array.FindIndex(channelWrites, write => (write.Value & 0x10) != 0);

        Assert.True(dpcmStartIndex >= 0, "The SFX never started its DPCM sample.");
        Assert.NotEqual(0, channelWrites[^1].Value & 0x10);
        Assert.Equal(0x10, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Forced_mmc3_tvrom_link_keeps_dpcm_aligned_in_the_fixed_prg_region()
    {
        var directory = CreateTempDirectory();
        var sample = Enumerable.Range(0, 17).Select(i => (byte)(0xB0 + i)).ToArray();
        var dataBlock = new byte[2 + sample.Length];
        dataBlock[1] = 0xE0;
        sample.CopyTo(dataBlock, 2);
        WriteVgmGzipWithDataBlock(
            Path.Combine(directory, "dmc.nes.vgz"),
            dataBlockType: 0xC2,
            dataBlock: dataBlock,
            command: 0xB4,
            [0x10, 0x0F],
            [0x12, 0x80],
            [0x13, 0x01],
            [0x15, 0x1F]);

        const string source = """
                              MusicAsset DmcTheme = Music.Asset("dmc.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(DmcTheme);
                                  Audio.Update();
                                  return;
                              }
                              """;

        var rom = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTests(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var sampleOffset = IndexOfSequence(rom, sample);
        var fixedPhysicalOffset = 16 + 6 * 8 * 1_024;
        var pinnedR7 = rom.AsSpan(16 + 1 * 8 * 1_024, 8 * 1_024);

        Assert.InRange(sampleOffset, fixedPhysicalOffset, 16 + 64 * 1_024 - 7);
        var sampleAddress = 0xC000 + sampleOffset - fixedPhysicalOffset;
        Assert.Equal(0, (sampleAddress - 0xC000) % 64);
        var relocatedAddressRegister = (byte)((sampleAddress - 0xC000) / 64);
        Assert.True(ContainsSequence(pinnedR7.ToArray(), [0x12, relocatedAddressRegister]));
    }

    [Theory]
    [InlineData(false, "nes-mapper-0-current")]
    [InlineData(true, "nes-mmc3-tvrom-v1")]
    public void Two_dpcm_themes_with_the_same_source_address_receive_independent_relocations(
        bool forceMmc3,
        string expectedProfile)
    {
        var directory = CreateTempDirectory();
        var firstSample = Enumerable.Range(0, 17).Select(index => (byte)(0x81 + index * 3)).ToArray();
        var secondSample = Enumerable.Range(0, 17).Select(index => (byte)(0x22 + index * 5)).ToArray();
        var firstPath = Path.Combine(directory, "first.nes.vgz");
        var secondPath = Path.Combine(directory, "second.nes.vgz");
        WriteDpcmTheme(firstPath, firstSample, streamMarker: 0x31);
        WriteDpcmTheme(secondPath, secondSample, streamMarker: 0x42);

        var firstAsset = NesMusicAssetCompiler.CompileStream("first_theme", firstPath, VgmImporter.Import(firstPath, VgmChip.Nes2A03));
        var secondAsset = NesMusicAssetCompiler.CompileStream("second_theme", secondPath, VgmImporter.Import(secondPath, VgmChip.Nes2A03));
        Assert.Equal((ushort)0xC000, Assert.Single(firstAsset.DpcmBlocks).SourceAddress);
        Assert.Equal((ushort)0xC000, Assert.Single(secondAsset.DpcmBlocks).SourceAddress);

        var build = CompileDpcmPair(directory, forceMmc3);
        var firstAddress = LocateDpcmPayload(build, firstSample);
        var secondAddress = LocateDpcmPayload(build, secondSample);
        var firstAddressRegister = DpcmAddressRegister(firstAddress);
        var secondAddressRegister = DpcmAddressRegister(secondAddress);

        Assert.Equal(expectedProfile, build.Report.SelectedProfile);
        Assert.NotEqual(firstAddress, secondAddress);
        Assert.Equal(0, (firstAddress - 0xC000) % 64);
        Assert.Equal(0, (secondAddress - 0xC000) % 64);
        Assert.True(
            firstAddress + firstSample.Length <= secondAddress ||
            secondAddress + secondSample.Length <= firstAddress,
            "Distinct per-asset DPCM payloads must not overlap in the fixed hardware window.");
        Assert.NotEqual(firstAddressRegister, secondAddressRegister);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(4);

        Assert.Equal(
            new[] { firstAddressRegister, secondAddressRegister, firstAddressRegister, secondAddressRegister },
            cpu.ApuWrites
                .Where(write => write.Register == 0x4012)
                .Select(write => write.Value)
                .ToArray());
        Assert.Equal(1, cpu.ResetCount);
        if (forceMmc3)
        {
            Assert.Equal(2, build.Report.Segments.Count(segment => segment.Window == "fixed $C000-$FFF9"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Identical_dpcm_payloads_share_one_unambiguous_placement(bool forceMmc3)
    {
        var directory = CreateTempDirectory();
        var sharedSample = Enumerable.Range(0, 17).Select(index => (byte)(0x93 + index * 3)).ToArray();
        WriteDpcmTheme(Path.Combine(directory, "first.nes.vgz"), sharedSample, streamMarker: 0x31);
        WriteDpcmTheme(Path.Combine(directory, "second.nes.vgz"), sharedSample, streamMarker: 0x42);

        var build = CompileDpcmPair(directory, forceMmc3);
        var address = LocateDpcmPayload(build, sharedSample);
        var addressRegister = DpcmAddressRegister(address);

        Assert.Equal(1, CountSequence(build.Rom, sharedSample));
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(4);

        Assert.Equal(
            Enumerable.Repeat(addressRegister, 4),
            cpu.ApuWrites
                .Where(write => write.Register == 0x4012)
                .Select(write => write.Value));
        Assert.Equal(1, cpu.ResetCount);
        if (forceMmc3)
        {
            Assert.Single(build.Report.Segments, segment => segment.Window == "fixed $C000-$FFF9");
        }
    }

    [Fact]
    public void Aggregate_per_asset_dpcm_overflow_keeps_the_dpcm_constraint_and_owner()
    {
        var directory = CreateTempDirectory();
        const int mergedSampleLength = 0x1FB1;
        WriteLargeDpcmTheme(
            Path.Combine(directory, "first.nes.vgz"),
            Enumerable.Repeat((byte)0x35, mergedSampleLength).ToArray(),
            streamMarker: 0x31);
        WriteLargeDpcmTheme(
            Path.Combine(directory, "second.nes.vgz"),
            Enumerable.Repeat((byte)0xCA, mergedSampleLength).ToArray(),
            streamMarker: 0x42);

        var exception = Assert.Throws<NesLinkCapacityException>(() => CompileDpcmPair(directory, forceMmc3: true));

        Assert.Equal(NesLinkConstraint.Dpcm, exception.Constraint);
        Assert.Contains("SecondTheme", exception.Message, StringComparison.Ordinal);
        Assert.Contains("$FF80", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Music_play_stop_via_library_helpers_are_byte_identical_nes()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzip(
            Path.Combine(directory, "stage.nes.vgz"),
            command: 0xB4,
            [0x00, 0x30],
            waitSamples: 735,
            [0x04, 0x7F]);

        const string direct = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Music.Stop();
                                  return;
                              }
                              """;
        const string library = """
                               MusicAsset StageTheme = Music.Asset("stage.vgz");
                               void Main() {
                                   Audio.Init();
                                   Music.Play(StageTheme);
                                   Audio.Update();
                                   Music.Stop();
                                   return;
                               }
                               """;

        Assert.Equal(
            ExplicitPortable2DTestHost.Nes.CompileSource(direct, directory),
            ExplicitPortable2DTestHost.Nes.CompileSource(library, directory));
    }

    private static NesRomBuildResult CompileDpcmPair(string directory, bool forceMmc3)
    {
        const string source = """
                              MusicAsset FirstTheme = Music.Asset("first.vgz");
                              MusicAsset SecondTheme = Music.Asset("second.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(FirstTheme);
                                  Audio.Update();
                                  Music.Play(SecondTheme);
                                  Audio.Update();
                                  Music.Play(FirstTheme);
                                  Audio.Update();
                                  Music.Play(SecondTheme);
                                  Audio.Update();
                                  return;
                              }
                              """;

        return forceMmc3
            ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import])
            : ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
    }

    private static void WriteDpcmTheme(string path, byte[] sample, byte streamMarker)
    {
        var dataBlock = new byte[2 + sample.Length];
        dataBlock[1] = 0xC0;
        sample.CopyTo(dataBlock, 2);
        WriteVgmGzipWithDataBlock(
            path,
            dataBlockType: 0xC2,
            dataBlock,
            command: 0xB4,
            [0x00, streamMarker],
            [0x12, 0x00],
            [0x13, 0x01],
            [0x15, 0x1F]);
    }

    private static void WriteDpcmVgmFrames(
        string path,
        byte[] sample,
        IReadOnlyList<IReadOnlyList<byte[]>> frames)
    {
        var dataBlock = new byte[2 + sample.Length];
        sample.CopyTo(dataBlock, 2);
        var commands = new List<byte>
        {
            0x67,
            0x66,
            0xC2,
        };
        commands.AddRange(BitConverter.GetBytes(dataBlock.Length));
        commands.AddRange(dataBlock);
        foreach (var frame in frames)
        {
            foreach (var payload in frame)
            {
                commands.Add(0xB4);
                commands.AddRange(payload);
            }

            commands.AddRange([0x61, 0xDF, 0x02]);
        }

        commands.Add(0x66);
        WriteVgmGzipCommands(path, commands, totalSamples: 735 * frames.Count);
    }

    private static void WriteLargeDpcmTheme(string path, byte[] sample, byte streamMarker)
    {
        var dataBlock = new byte[2 + sample.Length];
        dataBlock[1] = 0xC0;
        sample.CopyTo(dataBlock, 2);
        var commands = new List<byte>
        {
            0x67, 0x66, 0xC2,
        };
        commands.AddRange(BitConverter.GetBytes(dataBlock.Length));
        commands.AddRange(dataBlock);
        commands.AddRange([0xB4, 0x00, streamMarker]);
        commands.AddRange([0xB4, 0x12, 0x00]);
        commands.AddRange([0xB4, 0x13, 0xFF]);
        commands.AddRange([0xB4, 0x15, 0x1F]);
        commands.AddRange([0x61, 0xDF, 0x02]);
        commands.AddRange([0xB4, 0x12, 0x3F]);
        commands.AddRange([0xB4, 0x13, 0xFF]);
        commands.AddRange([0xB4, 0x15, 0x1F]);
        commands.Add(0x66);
        WriteVgmGzipCommands(path, commands, totalSamples: 735 * 2);
    }

    private static ushort LocateDpcmPayload(NesRomBuildResult build, byte[] payload)
    {
        var romOffset = IndexOfSequence(build.Rom, payload);
        Assert.True(romOffset >= 16, "Compiled NES ROM should contain the DPCM payload.");
        var physicalStart = romOffset - 16;
        var segment = Assert.Single(
            build.Report.Segments,
            candidate => physicalStart >= candidate.PhysicalStart &&
                         physicalStart < candidate.PhysicalStart + candidate.Length);
        var cpuAddress = checked((ushort)(segment.CpuAddress + physicalStart - segment.PhysicalStart));

        Assert.InRange(cpuAddress, (ushort)0xC000, (ushort)0xFFF9);
        return cpuAddress;
    }

    private static byte DpcmAddressRegister(ushort cpuAddress) =>
        checked((byte)((cpuAddress - 0xC000) / 64));

    private static void WriteVgmGzip(string path, byte command, byte[] firstPayload, int waitSamples, byte[] secondPayload)
    {
        var commands = new List<byte> { command };
        commands.AddRange(firstPayload);
        commands.Add(0x61);
        commands.Add((byte)(waitSamples & 0xFF));
        commands.Add((byte)(waitSamples >> 8));
        commands.Add(command);
        commands.AddRange(secondPayload);
        commands.Add(0x66);
        WriteVgmGzipCommands(path, commands, totalSamples: waitSamples * 2);
    }

    private static void WriteVgmGzipFrames(string path, IReadOnlyList<IReadOnlyList<byte[]>> frames)
    {
        var commands = new List<byte>();
        foreach (var frame in frames)
        {
            foreach (var payload in frame)
            {
                commands.Add(0xB4);
                commands.AddRange(payload);
            }

            commands.Add(0x61);
            commands.Add(0xDF);
            commands.Add(0x02);
        }

        commands.Add(0x66);
        WriteVgmGzipCommands(path, commands, totalSamples: 735 * frames.Count);
    }

    private static void WriteVgmGzipWithDataBlock(
        string path,
        byte dataBlockType,
        byte[] dataBlock,
        byte command,
        params byte[][] commandPayloads)
    {
        var commands = new List<byte>
        {
            0x67,
            0x66,
            dataBlockType,
        };
        commands.AddRange(BitConverter.GetBytes(dataBlock.Length));
        commands.AddRange(dataBlock);
        foreach (var payload in commandPayloads)
        {
            commands.Add(command);
            commands.AddRange(payload);
        }

        commands.Add(0x66);
        WriteVgmGzipCommands(path, commands, totalSamples: 735);
    }

    private static void WriteVgmGzipCommands(string path, List<byte> commands, int totalSamples)
    {
        var bytes = new byte[0xC0 + commands.Count];
        bytes[0] = (byte)'V';
        bytes[1] = (byte)'g';
        bytes[2] = (byte)'m';
        bytes[3] = (byte)' ';
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, checked((uint)totalSamples));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, 0x84, 1_789_773);
        commands.CopyTo(bytes, 0xC0);
        WriteUInt32(bytes, 0x04, (uint)(bytes.Length - 4));

        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
    }

    private static void WriteUInt32(byte[] bytes, int offset, uint value)
    {
        bytes[offset] = (byte)(value & 0xFF);
        bytes[offset + 1] = (byte)((value >> 8) & 0xFF);
        bytes[offset + 2] = (byte)((value >> 16) & 0xFF);
        bytes[offset + 3] = (byte)(value >> 24);
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-nes-music-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private const string SfxNaturalStopSource = """
        import RetroSharp.Portable2D;

        SfxAsset Effect = Sfx.Asset("effect.vgz");

        void Main()
        {
            Audio.Init();
            Sfx.Play(Effect);
            for (u8 tick = 0; tick < 64; tick++)
            {
                Audio.Update();
            }

            Sfx.Stop();
            while (true)
            {
                Video.WaitVBlank();
                Audio.Update();
            }
        }
        """;

    private const string SfxReplacementStopSource = """
        import RetroSharp.Portable2D;

        SfxAsset First = Sfx.Asset("first.vgz");
        SfxAsset Second = Sfx.Asset("second.vgz");

        void Main()
        {
            Audio.Init();
            Sfx.Play(First);
            Audio.Update();
            Sfx.Play(Second);
            Audio.Update();
            Sfx.Stop();

            while (true)
            {
                Video.WaitVBlank();
                Audio.Update();
            }
        }
        """;
}
