namespace RetroSharp.GameBoy.Tests;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class GameBoyMusicTests
{
    [Fact]
    public void Compiles_vgz_music_asset_to_game_boy_rom()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzip(
            Path.Combine(directory, "stage.gb.vgz"),
            chipClockOffset: 0x80,
            chipClockHz: 4_194_304,
            command: 0xB3,
            [0x14, 0x77],
            waitSamples: 735,
            [0x04, 0x87]);

        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var rom = build.Rom;

        Assert.Equal(32768, rom.Length);
        AssertPlaysInOrder(MusicWrites(build, updates: 4), "the VGM theme", (0xFF24, 0x77), (0xFF14, 0x87));
    }

    [Fact]
    public void Compiles_vgz_sfx_asset_to_game_boy_one_shot_runtime()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzip(
            Path.Combine(directory, "jump.gb.vgz"),
            chipClockOffset: 0x80,
            chipClockHz: 4_194_304,
            command: 0xB3,
            [0x02, 0xF0],
            waitSamples: 735,
            [0x04, 0x87]);
        // The theme sets channel 1's sweep and envelope once, then plays only channel 2, so only the
        // end of the effect can write channel 1's sweep and envelope again.
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.gb.vgz"),
            [
                [[0x00, 0x37], [0x02, 0xF3], [0x04, 0x80]],
                .. Enumerable.Repeat<IReadOnlyList<byte[]>>([[0x07, 0x41]], 30),
            ]);

        const string source = """
                              SfxAsset JumpSfx = Sfx.Asset("jump.vgz");
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(JumpSfx);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var rom = build.Rom;

        Assert.Equal(32768, rom.Length);
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(12);
        Assert.True(
            cpu.Wram(Audio(build, "SfxActive")) == 0 && cpu.Wram(Audio(build, "MusicActive")) != 0,
            "The effect has not ended while the theme plays: the test no longer checks what the end of an effect restores.");

        // The effect plays over the theme's channel 1, and its end gives the channel back with the
        // theme's sweep (NR10) and envelope (NR12), which the effect had replaced.
        AssertPlaysInOrder(cpu.ApuWrites, "the theme, the effect and its end", (0xFF10, 0x37), (0xFF12, 0xF3), (0xFF12, 0xF0), (0xFF14, 0x87), (0xFF10, 0x37), (0xFF12, 0xF3));
    }

    [Fact]
    public void Game_boy_sfx_asset_retains_authored_channels_globals_and_wave_ram()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "jump.gb.vgz");
        WriteVgmGzipFrames(
            path,
            [
                [[0x14, 0x66], [0x15, 0xE1], [0x16, 0x80], [0x00, 0x37], [0x04, 0x86], [0x06, 0x52], [0x0A, 0x80], [0x11, 0xD4], [0x20, 0xAB]],
            ]);

        var asset = GameBoySoundEffectAssetCompiler.CompileLog("jump_sfx", path, VgmImporter.Import(path, VgmChip.GameBoyDmg));

        Assert.Equal("jump_sfx", asset.Name);
        Assert.True(ContainsSequence(asset.Data, [0x10, 0x37]), "Channel 1 NR10 write must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x14, 0x86]), "Channel 1 trigger (NR14) must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x16, 0x52]), "Channel 2 NR21 write must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x1A, 0x80]), "Wave channel NR30 write must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x21, 0xD4]), "Noise channel NR42 write must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x24, 0x66]), "NR50 master volume must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x25, 0xE1]), "NR51 routing must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x26, 0x80]), "NR52 power state must survive.");
        Assert.True(ContainsSequence(asset.Data, [0x30, 0xAB]), "Wave RAM data must survive.");
    }

    // Offsets are from $FF10: NR41-NR44 are $11-$13 here, NR50 is $14 and wave RAM is $20-$2F.
    private static readonly IReadOnlyList<IReadOnlyList<byte[]>> NoiseOnlyEffectFrames =
    [
        [[0x00, 0x00], [0x01, 0x80], [0x02, 0x08], [0x03, 0xDA], [0x14, 0x66], [0x11, 0xF1], [0x12, 0x55], [0x13, 0x80]],
        [[0x11, 0xA1], [0x13, 0x80]],
        [[0x11, 0x91]],
    ];

    [Fact]
    public void Game_boy_sfx_owns_only_the_channels_its_trace_starts()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "sword.gb.vgz");
        WriteVgmGzipFrames(path, NoiseOnlyEffectFrames);

        var asset = GameBoySoundEffectAssetCompiler.CompileLog("sword", path, VgmImporter.Import(path, VgmChip.GameBoyDmg));

        Assert.Equal(0x08, asset.ChannelMask);
    }

    // With no music playing an effect owns the complete APU: its set-up of a channel it starts no note on and its master
    // volume reach the chip too.
    [Fact]
    public void A_standalone_effect_plays_every_write_of_its_trace()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(Path.Combine(directory, "sword.gb.vgz"), NoiseOnlyEffectFrames);
        const string source = """
                              SfxAsset Sword = Sfx.Asset("sword.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Sfx.Play(Sword);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(10);

        AssertPlaysInOrder(cpu.ApuWrites, "the effect's channel 1 set-up, master volume and noise", (0xFF11, 0x80), (0xFF13, 0xDA), (0xFF24, 0x66), (0xFF21, 0xF1), (0xFF23, 0x80));
    }

    [Fact]
    public void Sfx_over_music_plays_its_started_channel_and_leaves_the_others_to_the_music()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.gb.vgz"),
            [
                [[0x01, 0x82], [0x02, 0xF0], [0x03, 0x40], [0x04, 0x87]],
                .. Enumerable.Range(0x41, 60).Select(value => (IReadOnlyList<byte[]>)[[0x03, (byte)value]]),
            ]);
        WriteVgmGzipFrames(Path.Combine(directory, "sword.gb.vgz"), NoiseOnlyEffectFrames);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Sword = Sfx.Asset("sword.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(Sword);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(40);
        Assert.True(cpu.Wram(Audio(build, "SfxActive")) == 0, "The effect has not ended: the test no longer checks what its end does.");

        // The effect sounds on the noise channel; its channel 1 set-up and master volume never reach the chip.
        AssertPlaysInOrder(cpu.ApuWrites, "the effect's noise", (0xFF21, 0xF1), (0xFF23, 0x80), (0xFF21, 0xA1), (0xFF23, 0x80), (0xFF21, 0x91));
        Assert.DoesNotContain(cpu.ApuWrites, write => write == (0xFF13, 0xDA) || write == (0xFF12, 0x08) || write == (0xFF11, 0x80) || write == (0xFF24, 0x66));
        // The melody keeps playing on channel 1 through the effect, and its note is never started again.
        AssertPlaysInOrder(cpu.ApuWrites, "the melody", (0xFF13, 0x41), (0xFF13, 0x42), (0xFF13, 0x43), (0xFF13, 0x44), (0xFF13, 0x45));
        Assert.Single(cpu.ApuWrites, write => write.Register == 0xFF14);
    }

    [Fact]
    public void An_effect_that_replaces_another_over_music_gives_back_the_channels_it_does_not_own_as_it_starts()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.gb.vgz"),
            [
                [[0x11, 0xF3], [0x12, 0x22], [0x13, 0x80]],
                .. Enumerable.Repeat<IReadOnlyList<byte[]>>([[0x08, 0x10]], 60),
            ]);
        WriteVgmGzipFrames(Path.Combine(directory, "sword.gb.vgz"), NoiseOnlyEffectFrames);
        WriteVgmGzipFrames(
            Path.Combine(directory, "select.gb.vgz"),
            [
                [[0x02, 0xA0], [0x04, 0x86]],
                [[0x02, 0xB0]],
            ]);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Sword = Sfx.Asset("sword.vgz");
                              SfxAsset Select = Sfx.Asset("select.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(Sword);
                                  Audio.Update();
                                  Sfx.Play(Select);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(40);
        Assert.True(cpu.Wram(Audio(build, "SfxActive")) == 0, "The effect has not ended: the test no longer checks what its end gives back.");

        // The cut noise effect's channel goes back to the music as the replacement starts.
        AssertPlaysInOrder(cpu.ApuWrites, "the cut effect, the music's noise and the replacement", (0xFF21, 0xF1), (0xFF21, 0xF3), (0xFF23, 0x80), (0xFF12, 0xA0));
        Assert.Equal((0xFF21, 0xF3), cpu.ApuWrites.Last(write => write.Register == 0xFF21));
    }

    [Fact]
    public void An_effect_never_gives_back_a_channel_state_of_a_song_that_no_longer_plays()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "first.gb.vgz"),
            [
                [[0x11, 0xF0], [0x12, 0x22], [0x13, 0x80]],
                .. Enumerable.Repeat<IReadOnlyList<byte[]>>([[0x12, 0x22]], 60),
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "second.gb.vgz"),
            [
                [[0x02, 0xF0], [0x04, 0x87]],
                .. Enumerable.Repeat<IReadOnlyList<byte[]>>([[0x03, 0x40]], 60),
            ]);
        WriteVgmGzipFrames(Path.Combine(directory, "sword.gb.vgz"), NoiseOnlyEffectFrames);
        const string source = """
                              MusicAsset First = Music.Asset("first.vgz");
                              MusicAsset Second = Music.Asset("second.vgz");
                              SfxAsset Sword = Sfx.Asset("sword.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(First);
                                  Audio.Update();
                                  Music.Play(Second);
                                  Audio.Update();
                                  Sfx.Play(Sword);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(40);
        Assert.True(cpu.Wram(Audio(build, "SfxActive")) == 0, "The effect has not ended: the test no longer checks what its end gives back.");

        // The second song never plays noise, so the effect's end must not start the first song's noise note again.
        var writes = cpu.ApuWrites.ToList();
        var effectEnd = writes.LastIndexOf((0xFF21, 0x91));
        Assert.True(effectEnd >= 0, "The effect did not play its last noise write.");
        Assert.DoesNotContain(writes.Skip(effectEnd + 1), write => write.Register == 0xFF23 && (write.Value & 0x80) != 0);
    }

    [Fact]
    public void Sfx_over_music_on_the_wave_channel_restores_the_music_wave_ram_when_it_ends()
    {
        var directory = CreateTempDirectory();
        static byte[][] WaveBlock(byte first) => [.. Enumerable.Range(0, 16).Select(i => new byte[] { (byte)(0x20 + i), (byte)(first + i) })];
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.gb.vgz"),
            [
                [[0x0A, 0x00], .. WaveBlock(0x10), [0x0A, 0x80], [0x0C, 0x20], [0x0D, 0x00], [0x0E, 0x87]],
                [[0x0D, 0x01]],
                [[0x0A, 0x00], .. WaveBlock(0xB0), [0x0A, 0x80], [0x0E, 0x87]],
                [[0x20, 0xC0]],
                .. Enumerable.Repeat<IReadOnlyList<byte[]>>([[0x0D, 0x02]], 60),
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "heart.gb.vgz"),
            [
                [[0x0A, 0x00], .. WaveBlock(0xE0), [0x0A, 0x80], [0x0C, 0x20], [0x0D, 0x50], [0x0E, 0x86]],
                [[0x0C, 0x40]],
                [[0x0C, 0x60]],
            ]);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Heart = Sfx.Asset("heart.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  Audio.Update();
                                  Sfx.Play(Heart);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(40);
        Assert.True(cpu.Wram(Audio(build, "SfxActive")) == 0, "The effect has not ended: the test no longer checks what its end restores.");

        // The effect plays its own wave. The music's channel 3 writes while the effect owns it, a new wave and then one
        // wave byte, reach the chip only after the effect's last write, followed by the music's note.
        var writes = cpu.ApuWrites.ToList();
        AssertPlaysInOrder(writes, "the effect's wave and the music's after it", (0xFF30, 0xE0), (0xFF3F, 0xEF), (0xFF1E, 0x86), (0xFF1C, 0x60), (0xFF1A, 0x00), (0xFF30, 0xC0), (0xFF31, 0xB1), (0xFF3F, 0xBF), (0xFF1A, 0x80), (0xFF1E, 0x87));
        var effectWrites = writes[(writes.IndexOf((0xFF1E, 0x86)) + 1)..(writes.IndexOf((0xFF1C, 0x60)) + 1)];
        Assert.All(effectWrites, write => Assert.Equal(0xFF1C, write.Register));
        Assert.Equal([0xC0, .. Enumerable.Range(0xB1, 15).Select(value => (byte)value)], Enumerable.Range(0xFF30, 16).Select(register => cpu.IoRegister((ushort)register)));
    }

    // A game step runs the music update, so a step that meets the theme's densest tick loses what that tick costs
    // (#4509). This tick starts a note on each channel, its writes interleaved, and loads a new wave: 34 writes,
    // each shadowed for the declared effect, from a theme long enough to take ROM banks. The update cost 9,200
    // cycles there; a frame is 70,224.
    [Fact]
    public void A_tick_that_starts_every_channel_and_loads_a_wave_costs_under_3500_cycles()
    {
        var directory = CreateTempDirectory();
        static IReadOnlyList<byte[]> DenseFrame(int frame) =>
        [
            .. Enumerable.Range(1, 4).SelectMany(register => Enumerable.Range(0, 4).Select(channel =>
                new[] { (byte)(channel * 5 + register), (byte)((register == 4 ? 0x80 : 0) | (frame * 4 + channel)) })),
            [0x0A, 0x00],
            .. Enumerable.Range(0, 16).Select(index => new[] { (byte)(0x20 + index), (byte)(frame * 16 + index) }),
            [0x0A, 0x80],
        ];
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.gb.vgz"),
            [
                .. Enumerable.Range(0, 8).Select(DenseFrame),
                .. Enumerable.Range(0, 12_000).Select(frame => (IReadOnlyList<byte[]>)[[0x03, (byte)(frame & 1)]]),
            ]);
        WriteVgmGzipFrames(Path.Combine(directory, "sword.gb.vgz"), NoiseOnlyEffectFrames);
        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset Sword = Sfx.Asset("sword.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        Assert.True(build.Rom[0x0147] == 0x01, "The theme no longer takes ROM banks, whose reads cost the music update the most.");
        var ends = build.Report.CodeSymbols.Where(symbol => symbol.Name.StartsWith("audio_update_end", StringComparison.Ordinal)).Select(symbol => symbol.Address).ToHashSet();
        Assert.True(ends.Count > 0, "The music update no longer ends on the label the test knows, so it cannot time the update.");
        var cpu = Machine(build);
        var costs = new List<long>();
        cpu.OnStep = step =>
        {
            if (ends.Contains(step.ProgramCounter) && cpu.AudioUpdateCycles.Count > costs.Count)
            {
                costs.Add(step.Cycle - cpu.AudioUpdateCycles[^1]);
            }
        };

        cpu.RunUntilAudioUpdateCalls(9);

        Assert.Equal(34 * 8, cpu.ApuWrites.Count(write => write.Register is >= 0xFF10 and <= 0xFF3F and not (>= 0xFF24 and <= 0xFF26)));
        Assert.True(costs.Max() < 3_500, $"The music update's ticks cost {string.Join(", ", costs)} cycles.");
    }

    [Fact]
    public void Explicit_sfx_stop_before_update_is_idempotent_and_prevents_stale_playback()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.gb.vgz"),
            [
                [[0x02, 0xF0], [0x04, 0x87]],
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

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunFrames(8);

        Assert.Equal(0, cpu.Wram(Audio(build, "SfxActive")));
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxTick")));
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxCurrentPointerLow")));
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxCurrentPointerHigh")));
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0xF0);
        Assert.Single(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0);
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void Explicit_sfx_stop_restores_active_music_once_and_never_resumes_the_effect()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "stage.gb.vgz"),
            [
                [[0x01, 0x82], [0x02, 0xF0], [0x03, 0x40], [0x04, 0x87]],
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.gb.vgz"),
            [
                [[0x02, 0xA0], [0x04, 0x86]],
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

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunFrames(8);

        Assert.Equal(2, cpu.ApuWrites.Count(write => write.Register == 0xFF12 && write.Value == 0xF0));
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0xA0);
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0);
        Assert.NotEqual(0, cpu.Wram(Audio(build, "MusicActive")));
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxActive")));
    }

    [Fact]
    public void Natural_sfx_completion_followed_by_authored_stop_uses_one_terminal_transition()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.gb.vgz"),
            [
                [[0x02, 0xA0], [0x04, 0x86], [0x07, 0xA0], [0x09, 0x86], [0x0A, 0x80], [0x0E, 0x86], [0x11, 0xA0], [0x13, 0x80]],
            ]);
        var source = SfxNaturalStopSource;
        const string authoredStop = "    Sfx.Stop();\n";
        Assert.Contains(authoredStop, source, StringComparison.Ordinal);
        var naturalOnlySource = source.Replace(authoredStop, string.Empty, StringComparison.Ordinal);

        var naturalOnly = Build(naturalOnlySource, directory);
        Assert.Equal(naturalOnly.Rom, GameBoyRomCompiler.CompileSource(naturalOnlySource, directory));
        var naturalOnlyCpu = Machine(naturalOnly);
        naturalOnlyCpu.RunFrames(8);

        Assert.Contains(naturalOnlyCpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0xA0);
        Assert.Single(naturalOnlyCpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0);
        // A standalone effect silences every channel it played on when it ends.
        Assert.Equal([0, 0, 0], new[] { 0xFF17, 0xFF1A, 0xFF21 }.Select(register => (int)naturalOnlyCpu.IoRegister((ushort)register)));
        Assert.Equal(0, naturalOnlyCpu.Wram(Audio(naturalOnly, "SfxActive")));
        Assert.Equal(0, naturalOnlyCpu.Wram(Audio(naturalOnly, "SfxCurrentPointerLow")));
        Assert.Equal(0, naturalOnlyCpu.Wram(Audio(naturalOnly, "SfxCurrentPointerHigh")));
        Assert.Equal(0, naturalOnlyCpu.ResetCount);

        var build = Build(source, directory);
        var rom = build.Rom;
        Assert.Equal(rom, GameBoyRomCompiler.CompileSource(source, directory));
        var cpu = Machine(build);
        cpu.RunFrames(8);

        Assert.Contains(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0xA0);
        Assert.Single(cpu.ApuWrites, write => write.Register == 0xFF12 && write.Value == 0);
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxActive")));
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxCurrentPointerLow")));
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxCurrentPointerHigh")));
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void Nested_sfx_replacement_followed_by_stop_never_resumes_the_replaced_effect()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(
            Path.Combine(directory, "first.gb.vgz"),
            [
                [[0x02, 0xA0], [0x04, 0x86]],
                [[0x02, 0xA0], [0x04, 0x86]],
            ]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "second.gb.vgz"),
            [
                [[0x02, 0xB0], [0x04, 0x87]],
                [[0x02, 0xB0], [0x04, 0x87]],
            ]);
        var source = SfxReplacementStopSource;

        var build = Build(source, directory);
        var rom = build.Rom;
        Assert.Equal(rom, GameBoyRomCompiler.CompileSource(source, directory));
        var cpu = Machine(build);
        cpu.RunFrames(8);

        var writes = cpu.ApuWrites.ToList();
        var firstWrite = writes.FindIndex(write => write.Register == 0xFF12 && write.Value == 0xA0);
        var secondWrite = writes.FindIndex(write => write.Register == 0xFF12 && write.Value == 0xB0);
        Assert.True(firstWrite >= 0, "The first effect must play before it is replaced.");
        Assert.True(secondWrite > firstWrite, "The replacement effect must play after the first effect.");
        Assert.DoesNotContain(
            cpu.ApuWrites.Skip(secondWrite + 1),
            write => write.Register == 0xFF12 && write.Value == 0xA0);
        Assert.Single(
            cpu.ApuWrites.Skip(secondWrite + 1),
            write => write.Register == 0xFF12 && write.Value == 0);
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxActive")));
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void Compiles_large_music_resource_to_banked_game_boy_rom_without_source_bank_calls()
    {
        var directory = CreateTempDirectory();
        var musicPath = Path.Combine(directory, "large.vgz");
        WriteTriggerLog(musicPath, frameCount: 12000);

        const string source = """
                              MusicAsset StageTheme = Music.Asset("large.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var rom = build.Rom;

        Assert.Equal(65536, rom.Length);
        Assert.Equal(0x01, rom[0x0147]);            // MBC1 without RAM
        Assert.Equal(0x01, rom[0x0148]);            // 64 KiB ROM
        Assert.Equal(HeaderChecksum(rom), rom[0x014D]);
        Assert.Equal(0x02, rom[0x4000]);            // music stream marker at the start of bank 1

        // Playback selects the trace's bank through the MBC and plays the trace from there.
        var cpu = Machine(build);
        var played = cpu.RunUntilRegisterWrites(0xFF14, 8, maxInstructions: 5_000_000);
        Assert.Contains(cpu.RomBankWrites, write => write.SelectedBank == 1);
        Assert.Equal(ExpectedTriggerSequence(8), played);
    }

    [Fact]
    public void Only_a_program_that_plays_audio_reserves_the_player_state()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "small.vgz"), frameCount: 4);

        var playing = Build(MinimalPlaybackSource("small.vgz"), directory);
        var silent = Build("import RetroSharp.Portable2D;\nvoid Main() { Video.Init(); while (true) { Video.WaitVBlank(); } }", directory);

        Assert.Equal(Portable2DLibrary.PluginId, playing.RamBlock("audio").Library);
        // Aligned to 256, the shadow of NRxy sits at the block's page : $xy wherever the pool places the block.
        Assert.Equal(0x10, Audio(playing, "ChannelShadow") & 0xFF);
        Assert.DoesNotContain(silent.Report.LibraryRam, reserved => reserved.Name == "audio");
    }

    [Fact]
    public void Rom_only_music_playback_emits_the_source_log_register_writes_in_order()
    {
        // Control test: a ROM-only (non-banked) program must reproduce the source trace exactly.
        // This validates the SM83 test interpreter against the known-correct non-banked path, so a
        // divergence on the banked path can only mean a banking bug, not an interpreter artifact.
        var directory = CreateTempDirectory();
        var musicPath = Path.Combine(directory, "small.vgz");
        const int frameCount = 40;
        WriteTriggerLog(musicPath, frameCount);

        var build = Build(MinimalPlaybackSource("small.vgz"), directory);
        var rom = build.Rom;

        Assert.Equal(32768, rom.Length);            // ROM-only cartridge
        Assert.Equal(0x00, rom[0x0147]);            // ROM only

        var cpu = Machine(build);
        var played = cpu.RunUntilRegisterWrites(0xFF14, frameCount, maxInstructions: 5_000_000);

        Assert.Equal(ExpectedTriggerSequence(frameCount), played);
    }

    [Fact]
    public void Banked_music_playback_emits_the_source_log_across_rom_bank_boundaries()
    {
        // A single music asset large enough to span several MBC1 ROM banks must keep playing the
        // source trace in order as sequential playback crosses 16 KiB bank boundaries. The banked
        // runtime has to track the order-stream bank independently from the bank used to resolve
        // pooled group bodies; conflating them reads later order entries from the wrong bank.
        var directory = CreateTempDirectory();
        var musicPath = Path.Combine(directory, "large.vgz");
        const int frameCount = 12000;
        WriteTriggerLog(musicPath, frameCount);

        var build = Build(MinimalPlaybackSource("large.vgz"), directory);
        var rom = build.Rom;

        Assert.Equal(65536, rom.Length);            // banked MBC1 cartridge
        Assert.Equal(0x01, rom[0x0147]);            // MBC1

        // 11000 frames cross both the bank 1->2 boundary (~frame 5333) and the bank 2->3 boundary
        // (~frame 10793), exercising repeated transparent bank switches during sequential playback.
        const int checkedFrames = 11000;
        var cpu = Machine(build);
        var played = cpu.RunUntilRegisterWrites(0xFF14, checkedFrames, maxInstructions: 200_000_000);

        Assert.Equal(ExpectedTriggerSequence(checkedFrames), played);
    }

    // The pooled bodies take more than a 16 KiB bank. Each is one 8-byte run after the 5-byte header, so the body at
    // 5 + 8 × 2047 would put 5 of its bytes past the end of the first bank's window if the compiler did not start it in
    // the next bank.
    [Fact]
    public void Banked_music_plays_every_body_of_a_pool_larger_than_a_bank()
    {
        var directory = CreateTempDirectory();
        const int frameCount = 3_000;
        static byte Trigger(int value) => (byte)(0x80 | (value & 0x7F));
        var path = Path.Combine(directory, "large.vgz");
        WriteVgmGzipFrames(
            path,
            [.. Enumerable.Range(0, frameCount).Select(frame => (IReadOnlyList<byte[]>)[[0x03, (byte)frame], [0x04, Trigger(frame)], [0x04, Trigger(frame >> 7)]])]);

        var asset = GameBoyMusicAssetCompiler.CompileLog("large", path, VgmImporter.Import(path, VgmChip.GameBoyDmg));
        var orderStart = asset.Data[1] | asset.Data[2] << 8;
        Assert.True(orderStart > 0x4000, $"The pool ends at {orderStart:X4}, inside the first bank, so no body meets a bank's end.");
        var build = Build(MinimalPlaybackSource("large.vgz"), directory);
        var rom = build.Rom;
        Assert.True(rom[0x0147] == 0x01, "The theme no longer takes ROM banks, so its bodies are not read through a bank window.");
        var cpu = Machine(build);
        cpu.RunUntilRegisterWrites(0xFF14, 2 * frameCount, maxInstructions: 100_000_000);

        Assert.Equal(
            Enumerable.Range(0, frameCount).SelectMany(frame => new (ushort, byte)[] { (0xFF13, (byte)frame), (0xFF14, Trigger(frame)), (0xFF14, Trigger(frame >> 7)) }),
            cpu.ApuWrites.Where(write => write.Register is 0xFF13 or 0xFF14));
    }

    [Fact]
    public void Banked_sfx_stop_restores_background_music_and_its_selected_rom_bank()
    {
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "stage.vgz"), frameCount: 12_000);
        WriteVgmGzipFrames(
            Path.Combine(directory, "effect.gb.vgz"),
            [
                [[0x02, 0xA0], [0x04, 0x86]],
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
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(2);

        Assert.Equal(0x01, cpu.Wram(Audio(build, "MusicDataBank")));
        Assert.Equal(cpu.Wram(Audio(build, "MusicDataBank")), cpu.CurrentRomBank);
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxActive")));
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxCurrentBank")));
        Assert.Equal(0, cpu.ResetCount);
    }

    // Small banked themes and effects share a 16 KiB ROM bank at non-zero offsets above 0x4000; both the theme cursor
    // and the effect cursor resolve header and body offsets relative to their packed base address.
    [Fact]
    public void Banked_packed_music_and_sfx_play_every_write_from_nonzero_bank_offsets()
    {
        var directory = CreateTempDirectory();
        WriteVgmGzipFrames(Path.Combine(directory, "theme_a.gb.vgz"), [[[0x02, 0xF0], [0x03, 0x11], [0x04, 0x87]]]);
        WriteVgmGzipFrames(
            Path.Combine(directory, "theme_b.gb.vgz"),
            [
                [[0x01, 0x80], [0x02, 0xF2], [0x03, 0x42], [0x04, 0x87]],
                [[0x03, 0x55], [0x04, 0x87]],
            ]);
        WriteVgmGzipFrames(Path.Combine(directory, "sword.gb.vgz"), NoiseOnlyEffectFrames);
        const string source = """
                              MusicAsset ThemeA = Music.Asset("theme_a.vgz");
                              MusicAsset ThemeB = Music.Asset("theme_b.vgz");
                              SfxAsset Sword = Sfx.Asset("sword.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(ThemeA);
                                  Music.Play(ThemeB);
                                  u8 tick = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                      if (tick == 2) {
                                          Music.Stop();
                                          Sfx.Play(Sword);
                                      }
                                      tick++;
                                  }
                              }
                              """;

        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.MainInBank1, directory);
        var themeA = Assert.Single(build.Report.Segments, segment => segment.Owner == "bgm:ThemeA");
        var themeB = Assert.Single(build.Report.Segments, segment => segment.Owner == "bgm:ThemeB");
        var sword = Assert.Single(build.Report.Segments, segment => segment.Owner == "sfx:Sword");
        Assert.Equal(themeA.Bank, themeB.Bank);
        Assert.Equal(themeA.Bank, sword.Bank);
        Assert.True(themeB.CpuAddress > 0x4000, $"Expected ThemeB packed above 0x4000, got 0x{themeB.CpuAddress:X4}.");
        Assert.True(sword.CpuAddress > 0x4000, $"Expected Sword packed above 0x4000, got 0x{sword.CpuAddress:X4}.");

        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(20);

        AssertPlaysInOrder(cpu.ApuWrites, "ThemeB's packed frames", (0xFF11, 0x80), (0xFF12, 0xF2), (0xFF13, 0x42), (0xFF14, 0x87), (0xFF13, 0x55), (0xFF14, 0x87));
        AssertPlaysInOrder(cpu.ApuWrites, "Sword's packed standalone effect", (0xFF11, 0x80), (0xFF13, 0xDA), (0xFF24, 0x66), (0xFF21, 0xF1), (0xFF23, 0x80));
        Assert.Equal(0, cpu.ResetCount);
    }

    // Bank 0 holds one routine that starts a theme and one that starts an effect, whatever the program plays: each
    // play passes its asset to them, so more effects and themes cost bank 0 nothing.
    [Fact]
    public void A_banked_program_spends_the_same_bank_0_on_playing_whatever_its_count_of_effects_and_themes()
    {
        var few = BankZeroBytesOfAPlayer(themes: 1, effects: 1);
        var many = BankZeroBytesOfAPlayer(themes: 2, effects: 4);

        Assert.Equal(few, many);
    }

    private static int BankZeroBytesOfAPlayer(int themes, int effects)
    {
        var directory = CreateTempDirectory();
        var declarations = new System.Text.StringBuilder();
        var plays = new System.Text.StringBuilder();
        for (var theme = 0; theme < themes; theme++)
        {
            WriteVgmGzipFrames(Path.Combine(directory, $"theme{theme}.gb.vgz"), [[[0x02, (byte)(0xF0 + theme)], [0x04, 0x87]]]);
            declarations.AppendLine($"MusicAsset Theme{theme} = Music.Asset(\"theme{theme}.vgz\");");
            plays.AppendLine($"    Music.Play(Theme{theme});");
        }

        for (var effect = 0; effect < effects; effect++)
        {
            WriteVgmGzipFrames(Path.Combine(directory, $"effect{effect}.gb.vgz"), [[[0x11, (byte)(0xF0 + effect)], [0x13, 0x80]]]);
            declarations.AppendLine($"SfxAsset Effect{effect} = Sfx.Asset(\"effect{effect}.vgz\");");
            plays.AppendLine($"    Sfx.Play(Effect{effect});");
        }

        var source = $$"""
                       {{declarations}}
                       void Main() {
                           Video.Init();
                           Audio.Init();
                       {{plays}}
                           while (true) {
                               Video.WaitVBlank();
                               Audio.Update();
                           }
                       }
                       """;

        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.MainInBank1, directory);

        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        return build.Report.ProgramPlacement!.FixedResidentBytes
               ?? throw new InvalidOperationException("The banked build reports no bank 0 residents.");
    }

    [Fact]
    public void Multiple_music_themes_can_be_declared_and_switched_at_runtime()
    {
        // Two distinct themes (told apart by the APU register they drive). The program starts theme A,
        // then switches to theme B via Music.Play(...). Both must play their own data in order.
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "theme_a.vgz"), frameCount: 200, register: 0xFF14);
        WriteTriggerLog(Path.Combine(directory, "theme_b.vgz"), frameCount: 200, register: 0xFF19);

        const string source = """
                              MusicAsset ThemeA = Music.Asset("theme_a.vgz");
                              MusicAsset ThemeB = Music.Asset("theme_b.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(ThemeA);
                                  u8 ticks = 0;
                                  u8 switched = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                      ticks = ticks + 1;
                                      if (ticks == 80) {
                                          if (switched == 0) {
                                              Music.Play(ThemeB);
                                              switched = 1;
                                          }
                                      }
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var rom = build.Rom;
        Assert.Equal(32768, rom.Length);            // both small themes still fit a ROM-only cartridge

        var cpu = Machine(build);
        cpu.RunUntilRegisterWrites(0xFF19, count: 50, maxInstructions: 5_000_000);

        var themeA = cpu.ApuWrites.Where(w => w.Register == 0xFF14).Select(w => w.Value).ToList();
        var themeB = cpu.ApuWrites.Where(w => w.Register == 0xFF19).Select(w => w.Value).ToList();

        Assert.Equal(ExpectedTriggerSequence(50), themeA.Take(50).ToList());
        Assert.Equal(ExpectedTriggerSequence(50), themeB.Take(50).ToList());
    }

    [Fact]
    public void Switching_between_two_banked_themes_keeps_each_playing_across_its_own_bank_boundaries()
    {
        // The definitive multi-theme banked case: two large themes each occupy their own MBC1 bank range
        // (theme A in the low banks, theme B above it). The program plays theme A across its own internal
        // bank boundary, switches to theme B, and theme B must then play across *its* boundary from its
        // higher base bank. Each theme drives a different APU register so the two streams stay separable.
        var directory = CreateTempDirectory();
        WriteTriggerLog(Path.Combine(directory, "theme_a.vgz"), frameCount: 12000, register: 0xFF14);
        WriteTriggerLog(Path.Combine(directory, "theme_b.vgz"), frameCount: 12000, register: 0xFF19);

        // 16-bit frame counter (two u8s) so the switch can happen after theme A has crossed its boundary.
        const string source = """
                              MusicAsset ThemeA = Music.Asset("theme_a.vgz");
                              MusicAsset ThemeB = Music.Asset("theme_b.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(ThemeA);
                                  u8 lo = 0;
                                  u8 hi = 0;
                                  u8 switched = 0;
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                      lo = lo + 1;
                                      if (lo == 0) {
                                          hi = hi + 1;
                                      }
                                      if (hi == 24) {
                                          if (switched == 0) {
                                              Music.Play(ThemeB);
                                              switched = 1;
                                          }
                                      }
                                  }
                              }
                              """;

        var build = Build(source, directory);
        var rom = build.Rom;
        Assert.Equal(0x01, rom[0x0147]);            // MBC1
        Assert.True(rom.Length >= 128 * 1024, "Two large themes need several ROM banks each.");

        // Run until theme B has streamed past its own bank 1->2 boundary (~frame 5333).
        var cpu = Machine(build);
        cpu.RunUntilRegisterWrites(0xFF19, count: 7000, maxInstructions: 400_000_000);

        var themeA = cpu.ApuWrites.Where(w => w.Register == 0xFF14).Select(w => w.Value).ToList();
        var themeB = cpu.ApuWrites.Where(w => w.Register == 0xFF19).Select(w => w.Value).ToList();

        // Theme A played in order across its boundary before the switch; theme B does the same afterwards.
        Assert.Equal(ExpectedTriggerSequence(6000), themeA.Take(6000).ToList());
        Assert.Equal(ExpectedTriggerSequence(7000), themeB.Take(7000).ToList());
    }

    [Fact]
    public void Compiles_a_log_to_runs_of_one_channel_with_safe_deduplication()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "stage.vgz");
        WriteVgmGzipFrames(
            path,
            [
                [[0x14, 0x77], [0x14, 0x77], [0x04, 0x80], [0x04, 0x80]],
                [
                    [0x20, 0x00], [0x21, 0x11], [0x22, 0x22], [0x23, 0x33], [0x24, 0x44], [0x25, 0x55], [0x26, 0x66], [0x27, 0x77],
                    [0x28, 0x88], [0x29, 0x99], [0x2A, 0xAA], [0x2B, 0xBB], [0x2C, 0xCC], [0x2D, 0xDD], [0x2E, 0xEE], [0x2F, 0xFF],
                    [0x15, 0xFF],
                ],
                [[0x01, 0x11], [0x06, 0x22], [0x02, 0x33], [0x14, 0x55], [0x07, 0x44]],
            ]);

        var asset = GameBoyMusicAssetCompiler.CompileLog("stage_theme", path, VgmImporter.Import(path, VgmChip.GameBoyDmg));

        // Each body is runs, a header (channel bits << 4 | count; bits 0 for NR50-NR52) and its (register, value) pairs,
        // ended by 0. The repeated NR50 write goes and both triggers stay; the 16 wave RAM writes are runs of channel 3,
        // of 15 and 1; channel 1's writes join in one run before channel 2's, but none crosses the NR50 write.
        Assert.Equal(
            [
                0x02, 0x43, 0x00, 0x43, 0x00,
                0x01, 0x24, 0x77, 0x12, 0x14, 0x80, 0x14, 0x80, 0x00,
                0x4F, 0x30, 0x00, 0x31, 0x11, 0x32, 0x22, 0x33, 0x33, 0x34, 0x44, 0x35, 0x55, 0x36, 0x66, 0x37, 0x77,
                0x38, 0x88, 0x39, 0x99, 0x3A, 0xAA, 0x3B, 0xBB, 0x3C, 0xCC, 0x3D, 0xDD, 0x3E, 0xEE, 0x41, 0x3F, 0xFF,
                0x01, 0x25, 0xFF, 0x00,
                0x12, 0x11, 0x11, 0x12, 0x33, 0x21, 0x16, 0x22, 0x01, 0x24, 0x55, 0x21, 0x17, 0x44, 0x00,
                0x05, 0x00, 0x01,
                0x0E, 0x00, 0x01,
                0x34, 0x00, 0x01,
                0x00, 0x00, 0x00,
            ],
            asset.Data);
    }

    [Fact]
    public void Compiles_a_log_pooling_repeated_group_bodies_once()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "stage.vgz");
        WriteVgmGzipFrames(path, [[[0x04, 0x87]], [[0x04, 0x87]]]);

        var asset = GameBoyMusicAssetCompiler.CompileLog("stage_theme", path, VgmImporter.Import(path, VgmChip.GameBoyDmg));

        // Both frames produce the same body (a kept trigger write), so the pool stores it once
        // and the two order entries reference the same body offset (0x0005).
        Assert.Equal(
            [
                0x02, 0x09, 0x00, 0x09, 0x00,
                0x11, 0x14, 0x87, 0x00,
                0x05, 0x00, 0x01,
                0x05, 0x00, 0x01,
                0x00, 0x00, 0x00,
            ],
            asset.Data);
        Assert.Equal(1, CountSequence(asset.Data, [0x14, 0x87]));
    }

    [Fact]
    public void A_looping_log_resumes_at_its_loop_frame_and_writes_its_state_there_afresh()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "stage.vgz");
        // NR50 = $77 on the first frame and again on the loop frame: a repeat, but the loop must set it itself.
        WriteVgmGzipFrames(path, [[[0x14, 0x77]], [[0x14, 0x77]]], loopFrame: 1);

        var asset = GameBoyMusicAssetCompiler.CompileLog("stage_theme", path, VgmImporter.Import(path, VgmChip.GameBoyDmg));

        // Both frames keep their write and share one pooled body; the loop order offset (0x000C)
        // is the second order entry, the loop frame's.
        Assert.Equal(
            [
                0x02, 0x09, 0x00, 0x0C, 0x00,
                0x01, 0x24, 0x77, 0x00,
                0x05, 0x00, 0x01,
                0x05, 0x00, 0x01,
                0x00, 0x00, 0x00,
            ],
            asset.Data);
    }

    [Fact]
    public void Compiles_a_log_from_music_envelope()
    {
        var baseDirectory = CreateTempDirectory();
        Directory.CreateDirectory(Path.Combine(baseDirectory, "music"));
        WriteVgmGzipFrames(Path.Combine(baseDirectory, "music", "stage.vgz"), [[[0x02, 0xF0], [0x04, 0x87]]]);
        File.WriteAllText(
            Path.Combine(baseDirectory, "stage.music.json"),
            """
            {
              "format": "retrosharp.music.v1",
              "platforms": {
                "gb": {
                  "format": "vgm",
                  "path": "music/stage.vgz"
                }
              }
            }
            """);

        const string source = """
                              MusicAsset StageTheme = Music.Asset("stage.music.json");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(StageTheme);
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var build = Build(source, baseDirectory);
        var rom = build.Rom;

        Assert.Equal(32768, rom.Length);
        AssertPlaysInOrder(MusicWrites(build, updates: 4), "the theme of the music envelope", (0xFF12, 0xF0), (0xFF14, 0x87));
    }

    [Fact]
    public void Collector_reads_each_audio_call_as_its_plugin_operation_in_call_order()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              MusicAsset StageTheme = Music.Asset("stage.vgz");
                              SfxAsset JumpSfx = Sfx.Asset("jump.vgz");

                              void start() {
                                  Music.Play(StageTheme);
                                  Sfx.Play(JumpSfx);
                                  Sfx.Stop();
                                  Music.Stop();
                              }

                              void Main() {
                                  Audio.Init();
                                  start();
                                  while (true) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              """;

        var operations = GameBoyRomCompiler.CollectSdkAudioOperations(
            source,
            DirectoryWithAudioAssets(),
            sdkLibraryRegistry: GameBoyTestSupport.Portable2DRegistry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));

        Assert.Equal(
            [
                SdkAudioCall.Init,
                SdkAudioCall.MusicPlay,
                SdkAudioCall.SfxPlay,
                SdkAudioCall.SfxStop,
                SdkAudioCall.MusicStop,
                SdkAudioCall.Update,
            ],
            operations);
    }

    [Fact]
    public void Rejects_a_uge_music_asset_with_a_plugin_source_error() =>
        AssertUgeRejected("stage.uge", (compile, _) =>
            DiagnosticAssert.ThrowsCode(compile, DiagnosticCodes.PluginSourceError));

    [Fact]
    public void Rejects_a_music_envelope_over_a_uge_file_with_an_unsupported_format_error() =>
        AssertUgeRejected("stage.music.json", (compile, directory) =>
            DiagnosticAssert.ThrowsInFile(() => compile(), DiagnosticCodes.ResourceContentInvalid, Path.Combine(directory, "stage.music.json")));

    [Fact]
    public void A_log_without_a_write_is_refused_in_its_file()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "silence.vgz");
        WriteVgmGzipFrames(path, [[]]);

        var error = DiagnosticAssert.ThrowsInFile(
            () => GameBoyMusicAssetCompiler.CompileLog("silence", path, VgmImporter.Import(path, VgmChip.GameBoyDmg)),
            DiagnosticCodes.ResourceContentInvalid,
            path);

        Assert.Equal("Game Boy music log 'silence.vgz' must contain at least one event.", error.Diagnostics[0].Message);
    }

    [Fact]
    public void A_log_beyond_the_player_limits_is_refused_in_its_file_with_a_note_at_the_declaration()
    {
        var directory = CreateTempDirectory();
        var tracePath = Path.Combine(directory, "burst.vgz");
        WriteVgmGzipFrames(tracePath, [Enumerable.Range(0, 8_000).Select(i => new byte[] { 0x02, (byte)(i % 255 + 1) }).ToArray()]);
        const string source = """
                              MusicAsset Burst = Music.Asset("burst.vgz");
                              void Main() { Audio.Init(); Music.Play(Burst); }
                              """;

        var error = DiagnosticAssert.InFile(
            Assert.Throws<CompilerDiagnosticException>(() => GameBoyRomCompiler.CompileSource(source, directory)),
            DiagnosticCodes.ResourceLimitExceeded,
            tracePath);

        Assert.Equal("Game Boy music log 'burst.vgz' writes more registers in one frame than one 16 KiB ROM bank holds.", error.Diagnostics[0].Message);
        var note = Assert.Single(error.Diagnostics[0].Notes);
        Assert.Equal("resource 'Burst' declared here", note.Message);
    }

    [Fact]
    public void Converts_nes_only_music_and_sfx_on_the_fly_and_keeps_sfx_channels_narrow()
    {
        var directory = CreateTempDirectory();
        // Music: NES pulse 1 melody (constant volume 15, held with pitch changes across 12 frames so it does not loop within the 10-frame run).
        WriteNesVgmGzipFrames(
            Path.Combine(directory, "theme.nes.vgz"),
            [
                [[0x15, 0x01], [0x00, 0xBF], [0x01, 0x08], [0x02, 0xFD], [0x03, 0x08]],
                [[0x02, 0xF0]],
                [[0x02, 0xE4]],
                [[0x02, 0xD8]],
                [[0x02, 0xCC]],
                [[0x02, 0xC0]],
                [[0x02, 0xB4]],
                [[0x02, 0xA8]],
                [[0x02, 0x9C]],
                [[0x02, 0x90]],
                [[0x02, 0x84]],
                [[0x02, 0x78]],
            ]);
        // SFX: NES preamble on all channels, sounding only noise ($400F).
        WriteNesVgmGzipFrames(
            Path.Combine(directory, "swing.nes.vgz"),
            [
                [[0x15, 0x0F], [0x00, 0x30], [0x04, 0x30], [0x08, 0x80], [0x0C, 0x3F], [0x0E, 0x04], [0x0F, 0x08]],
                [[0x0E, 0x06]],
                [[0x15, 0x00]],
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
                while (true)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.Contains(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Theme: no Game Boy DMG variant; converted from the NES 2A03 trace 'theme.nes.vgz'", StringComparison.Ordinal));
        Assert.Contains(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Swing: no Game Boy DMG variant; converted from the NES 2A03 trace 'swing.nes.vgz'", StringComparison.Ordinal));

        var cpu = new GameBoyTestCpu(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress(), CycleAccurateLy = true };
        var observedSfxActive = false;
        var ch1UpdatesWhileSfxActive = 0;
        for (var frame = 0; frame < 10; frame++)
        {
            var sfxActiveAtFrameStart = cpu.Wram(Audio(build, "SfxActive")) != 0;
            var writeStart = cpu.ApuWrites.Count;
            cpu.RunPhysicalFrame();
            if (sfxActiveAtFrameStart && cpu.Wram(Audio(build, "SfxActive")) != 0)
            {
                observedSfxActive = true;
                if (cpu.ApuWrites.Skip(writeStart).Any(write => write.Register == 0xFF13))
                {
                    ch1UpdatesWhileSfxActive++;
                }
            }
        }

        Assert.True(observedSfxActive, "Expected the converted noise SFX to stay active across at least one observed frame.");
        Assert.True(ch1UpdatesWhileSfxActive > 0, "Expected CH1 BGM pitch updates while the converted noise SFX was active.");
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxActive")));
        // Both the converted NES pulse melody (CH1) and the converted NES noise SFX (CH4) trigger.
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0xFF14 && (write.Value & 0x80) != 0);
        Assert.Contains(cpu.ApuWrites, write => write.Register == 0xFF23 && (write.Value & 0x80) != 0);
        // The noise SFX must not claim CH1 or silence the BGM melody while playing.
        var writes = cpu.ApuWrites.ToList();
        var firstCh1Note = writes.FindIndex(write => write.Register == 0xFF14 && (write.Value & 0x80) != 0);
        var noiseTrigger = writes.FindIndex(write => write.Register == 0xFF23 && (write.Value & 0x80) != 0);
        Assert.True(firstCh1Note >= 0 && noiseTrigger > firstCh1Note);
        Assert.DoesNotContain(writes.Skip(firstCh1Note + 1), write => write.Register == 0xFF12 && write.Value == 0x00);
    }

    [Fact]
    public void Converts_sms_only_music_and_sfx_on_the_fly_and_keeps_sfx_channels_narrow()
    {
        var directory = CreateTempDirectory();
        // Music: SMS tone 0 melody (volume 0 loud) changing pitch across 12 frames so it does not loop within the 10-frame run.
        WriteSmsVgmGzipFrames(
            Path.Combine(directory, "theme.sms.vgz"),
            [
                [0x8E, 0x0F, 0x90],
                [0x84, 0x0E, 0x90],
                [0x8A, 0x0D, 0x90],
                [0x80, 0x0D, 0x90],
                [0x86, 0x0C, 0x90],
                [0x8C, 0x0B, 0x90],
                [0x82, 0x0B, 0x90],
                [0x88, 0x0A, 0x90],
                [0x8E, 0x09, 0x90],
                [0x84, 0x09, 0x90],
                [0x8A, 0x08, 0x90],
                [0x80, 0x08, 0x90],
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
                while (true)
                {
                    Video.WaitVBlank();
                    Audio.Update();
                }
            }
            """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.Contains(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Theme: no Game Boy DMG variant; converted from the SN76489 PSG trace 'theme.sms.vgz'", StringComparison.Ordinal));
        Assert.Contains(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("Blip: no Game Boy DMG variant; converted from the SN76489 PSG trace 'blip.sms.vgz'", StringComparison.Ordinal));

        var cpu = new GameBoyTestCpu(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress(), CycleAccurateLy = true };
        var observedSfxActive = false;
        var ch1UpdatesWhileSfxActive = 0;
        for (var frame = 0; frame < 10; frame++)
        {
            var sfxActiveAtFrameStart = cpu.Wram(Audio(build, "SfxActive")) != 0;
            var writeStart = cpu.ApuWrites.Count;
            cpu.RunPhysicalFrame();
            if (sfxActiveAtFrameStart && cpu.Wram(Audio(build, "SfxActive")) != 0)
            {
                observedSfxActive = true;
                if (cpu.ApuWrites.Skip(writeStart).Any(write => write.Register == 0xFF13))
                {
                    ch1UpdatesWhileSfxActive++;
                }
            }
        }

        Assert.True(observedSfxActive, "Expected the converted CH2 SFX to stay active across at least one observed frame.");
        Assert.True(ch1UpdatesWhileSfxActive > 0, "Expected CH1 BGM pitch updates while the converted CH2 SFX was active.");
        Assert.Equal(0, cpu.Wram(Audio(build, "SfxActive")));
        // Music plays on CH1, SFX plays on CH2, and CH1 keeps advancing without being silenced by the CH2 SFX.
        var writes = cpu.ApuWrites.ToList();
        var firstCh1Note = writes.FindIndex(write => write.Register == 0xFF14 && (write.Value & 0x80) != 0);
        var ch2Trigger = writes.FindIndex(write => write.Register == 0xFF19 && (write.Value & 0x80) != 0);
        Assert.True(firstCh1Note >= 0 && ch2Trigger > firstCh1Note);
        Assert.DoesNotContain(writes.Skip(firstCh1Note + 1), write => write.Register == 0xFF12 && write.Value == 0x00);
    }

    [Fact]
    public void Emberwick_without_game_boy_audio_variants_builds_and_plays_from_its_nes_logs()
    {
        var copy = CopyDirectoryWithout(TestRepository.Directory("validation/fixtures/emberwick-v1"), ".gb.vgz");
        try
        {
            Assert.Empty(Directory.EnumerateFiles(copy, "*.gb.vgz", SearchOption.AllDirectories));

            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                File.ReadAllText(Path.Combine(copy, "src", "main.rcs")),
                copy,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);

            Assert.NotEmpty(build.Rom);
            Assert.Contains(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("OverworldTheme: no Game Boy DMG variant; converted from the NES 2A03 trace 'overworld.nes.vgz'", StringComparison.Ordinal));
            Assert.Contains(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.Contains("SwordSfx: no Game Boy DMG variant; converted from the NES 2A03 trace 'sword.nes.vgz'", StringComparison.Ordinal));
            Assert.DoesNotContain(build.Report.Warnings, warning => warning.Code == DiagnosticCodes.AudioTranscoded && warning.Message.StartsWith("SelectSfx:", StringComparison.Ordinal));

            var cpu = new GameBoyTestCpu(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress(), CycleAccurateLy = true, EnforceVblankVramWrites = true };
            cpu.RunFrames(60);

            // Recognisable Game Boy audio: overworld music drives multiple DMG voices with distinct note triggers.
            var triggers = cpu.ApuWrites.Where(write => GameBoyMusicAssetCompiler.IsNoteStart(write.Register, write.Value)).ToArray();
            Assert.True(triggers.Length >= 8, $"Expected recognisable Game Boy audio triggers; saw {triggers.Length}.");
            Assert.Contains(triggers, write => write.Register == 0xFF14);
            Assert.Contains(triggers, write => write.Register == 0xFF19);
            Assert.Contains(triggers, write => write.Register == 0xFF1E);
        }
        finally
        {
            Directory.Delete(copy, recursive: true);
        }
    }

    private static string CopyDirectoryWithout(string source, string excludedSuffix)
    {
        var target = CreateTempDirectory();
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            if (relative.EndsWith(excludedSuffix, StringComparison.OrdinalIgnoreCase)
                || relative.Split(Path.DirectorySeparatorChar).Contains("bin"))
            {
                continue;
            }

            File.Copy(file, Path.Combine(target, relative));
        }

        return target;
    }

    private static void WriteNesVgmGzipFrames(string path, IReadOnlyList<IReadOnlyList<byte[]>> frames)
    {
        var commands = new List<byte>();
        foreach (var frame in frames)
        {
            foreach (var write in frame)
            {
                commands.Add(0xB4);
                commands.AddRange(write);
            }

            commands.Add(0x62);
        }

        commands.Add(0x66);
        var bytes = new byte[0xC0 + commands.Count];
        "Vgm "u8.CopyTo(bytes);
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, (uint)(735 * frames.Count));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, 0x84, 1_789_773);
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

    private void AssertUgeRejected(string declaredPath, Func<Func<object?>, string, Exception> rejection)
    {
        var directory = CreateTempDirectory();
        File.WriteAllBytes(Path.Combine(directory, "stage.uge"), [0, 0, 0, 0]);
        WriteMusicEnvelope(directory, "stage.music.json", "stage.uge");

        var source = $$"""
                       MusicAsset StageTheme = Music.Asset("{{declaredPath}}");
                       void Main() {
                       }
                       """;

        var exception = rejection(() => GameBoyRomCompiler.CompileSource(source, directory), directory);
        Assert.Contains("uge", exception.Message, StringComparison.Ordinal);
        Assert.Contains("VGM/VGZ", exception.Message, StringComparison.Ordinal);
    }

    // Runs the program through `updates` calls of Audio.Update and returns what it wrote to the APU
    // from the first of them on: Audio.Init's own writes (NR50 = $77, NR51 = $FF) could otherwise
    // stand in for a theme's. The test CPU counts a call when Audio.Update first reads the music state.
    private static IReadOnlyList<(ushort Register, byte Value)> MusicWrites(GameBoyRomBuildResult build, int updates)
    {
        var cpu = Machine(build);
        cpu.RunUntilAudioUpdateCalls(1);
        var initWrites = cpu.ApuWrites.Count;
        cpu.RunUntilAudioUpdateCalls(updates + 1);
        return cpu.ApuWrites.Skip(initWrites).ToArray();
    }

    // The writes appear in this order among the given ones.
    private static void AssertPlaysInOrder(IEnumerable<(ushort Register, byte Value)> writes, string what, params (ushort Register, byte Value)[] expected)
    {
        var all = writes.ToArray();
        var next = 0;
        foreach (var write in all)
        {
            if (next < expected.Length && write == expected[next])
            {
                next++;
            }
        }

        Assert.True(
            next == expected.Length,
            $"{what}: the APU writes miss ${expected[Math.Min(next, expected.Length - 1)].Register:X4} = ${expected[Math.Min(next, expected.Length - 1)].Value:X2} " +
            $"after the first {next} expected ones. They were: {string.Join(", ", all.Select(write => $"${write.Register:X4}=${write.Value:X2}"))}.");
    }

    // A directory holding the smallest theme and effect a program can declare, for tests that only collect their calls.
    private static string DirectoryWithAudioAssets()
    {
        var directory = CreateTempDirectory();
        foreach (var name in new[] { "stage", "jump" })
        {
            WriteVgmGzip(Path.Combine(directory, $"{name}.gb.vgz"), chipClockOffset: 0x80, chipClockHz: 4_194_304, command: 0xB3, [0x02, 0xF0], waitSamples: 735, [0x04, 0x87]);
        }

        return directory;
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-music-tests", Guid.NewGuid().ToString("N"));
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

    private static void WriteMusicEnvelope(string directory, string name, string ugePath)
    {
        var json = JsonSerializer.Serialize(new
        {
            format = "retrosharp.music.v1",
            platforms = new
            {
                gb = new
                {
                    format = "uge",
                    path = ugePath,
                },
            },
        });

        File.WriteAllText(Path.Combine(directory, name), json);
    }

    // A VGZ log that triggers `register` once a frame with the frame's TriggerValue.
    private static void WriteTriggerLog(string path, int frameCount, ushort register = 0xFF14) =>
        WriteVgmGzipFrames(
            path,
            Enumerable.Range(0, frameCount)
                .Select(frame => (IReadOnlyList<byte[]>)[[(byte)(register - 0xFF10), TriggerValue(frame)]])
                .ToArray());

    internal static void WriteVgmGzipFrames(string path, IReadOnlyList<IReadOnlyList<byte[]>> frames, int? loopFrame = null)
    {
        var commands = new List<byte>();
        var loopOffset = 0;
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            if (index == loopFrame)
            {
                loopOffset = commands.Count;
            }

            foreach (var write in frame)
            {
                commands.Add(0xB3);
                commands.AddRange(write);
            }

            commands.Add(0x61);
            commands.Add(0xDF);
            commands.Add(0x02);
        }

        commands.Add(0x66);

        var bytes = new byte[0xC0 + commands.Count];
        bytes[0] = (byte)'V';
        bytes[1] = (byte)'g';
        bytes[2] = (byte)'m';
        bytes[3] = (byte)' ';
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, (uint)(735 * frames.Count));
        if (loopFrame is { } loop)
        {
            WriteUInt32(bytes, 0x1C, (uint)(0xC0 + loopOffset - 0x1C));
            WriteUInt32(bytes, 0x20, (uint)(735 * (frames.Count - loop)));
        }

        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, 0x80, 4_194_304);
        commands.CopyTo(bytes, 0xC0);
        WriteUInt32(bytes, 0x04, (uint)(bytes.Length - 4));

        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
    }

    private static void WriteVgmGzip(
        string path,
        int chipClockOffset,
        int chipClockHz,
        byte command,
        byte[] firstPayload,
        int waitSamples,
        byte[] secondPayload)
    {
        var commands = new List<byte> { command };
        commands.AddRange(firstPayload);
        commands.Add(0x61);
        commands.Add((byte)(waitSamples & 0xFF));
        commands.Add((byte)(waitSamples >> 8));
        commands.Add(command);
        commands.AddRange(secondPayload);
        commands.Add(0x66);

        var bytes = new byte[0xC0 + commands.Count];
        bytes[0] = (byte)'V';
        bytes[1] = (byte)'g';
        bytes[2] = (byte)'m';
        bytes[3] = (byte)' ';
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, (uint)(waitSamples * 2));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, chipClockOffset, (uint)chipClockHz);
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

    private static byte TriggerValue(int frame) => (byte)(0x80 | (frame & 0x7F));

    private static List<byte> ExpectedTriggerSequence(int frameCount)
    {
        var expected = new List<byte>(frameCount);
        for (var frame = 0; frame < frameCount; frame++)
        {
            expected.Add(TriggerValue(frame));
        }

        return expected;
    }

    private static string MinimalPlaybackSource(string assetFileName) =>
        $$"""
          MusicAsset StageTheme = Music.Asset("{{assetFileName}}");
          void Main() {
              Video.Init();
              Audio.Init();
              Music.Play(StageTheme);
              while (true) {
                  Video.WaitVBlank();
                  Audio.Update();
              }
          }
          """;

    // The ROM of source, with the report that says where the audio library reserved its state.
    private static GameBoyRomBuildResult Build(string source, string directory) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);

    // A machine running build that counts each of its audio updates.
    private static GameBoyTestCpu Machine(GameBoyRomBuildResult build) =>
        new(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress() };

    // Where build's audio library keeps field.
    private static ushort Audio(GameBoyRomBuildResult build, string field) => build.RamAddress($"audio.{field}");

    private static byte HeaderChecksum(IReadOnlyList<byte> rom)
    {
        var checksum = 0;
        for (var i = 0x0134; i <= 0x014C; i++)
        {
            checksum = checksum - rom[i] - 1;
        }

        return (byte)checksum;
    }
}
