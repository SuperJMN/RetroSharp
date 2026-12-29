namespace RetroSharp.NES.Tests;

using System.IO.Compression;
using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.TestSupport;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using Xunit;

public sealed class NesMusicSequenceLinkerTests
{
    private const int FrameCount = 682;

    private static readonly byte[] Registers = Enumerable.Range(0, 0x14)
        .Select(value => (byte)value)
        .Concat([(byte)0x15, (byte)0x17])
        .ToArray();

    [Fact]
    public void Linker_places_each_useful_sequence_byte_once_without_crossing_r7_banks()
    {
        var directory = CreateTempDirectory();
        var path = Path.Combine(directory, "banked.nes.vgz");
        WriteFourBankVgm(path, FrameCount);
        var asset = NesMusicAssetCompiler.CompileStream("banked_theme", path, VgmImporter.Import(path, VgmChip.Nes2A03));

        var placement = NesMusicSequenceLinker.Link([asset], [], bank => checked((byte)(bank + 10)));

        var banks = placement.Segments.Select(segment => segment.Bank).Distinct().ToArray();
        Assert.True(banks.Length >= 4);
        Assert.Equal(Enumerable.Range(0, banks.Length), banks);
        Assert.All(placement.Segments, segment =>
        {
            Assert.Equal("banked_theme", segment.AssetName);
            Assert.True(
                segment.BankOffset + segment.Bytes.Length <= NesMusicSequenceLinker.BankSize,
                $"segment in bank {segment.Bank} crosses the R7 window");
        });
        Assert.All(placement.Asset("banked_theme").OrderBanks, bank => Assert.InRange(bank, 10, 10 + banks.Length - 1));
        var pool = asset.Data.AsSpan(5, asset.OrderStartOffset - 5).ToArray();
        var orderBytes = (asset.OrderEntries.Count + 1) * NesMusicSequenceLinker.BankedOrderEntrySize;
        var linked = placement.Segments
            .OrderBy(segment => segment.Bank)
            .ThenBy(segment => segment.BankOffset)
            .SelectMany(segment => segment.Bytes)
            .ToArray();
        Assert.Equal(pool.Length + orderBytes, linked.Length);
        Assert.Equal(pool, linked.Take(pool.Length));
    }

    [Fact]
    public void Generated_four_bank_bgm_selects_the_smallest_fitting_board_and_loops_twice_in_matching_runs()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  while (true) {
                                      Audio.Update();
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var music = Assert.IsType<NesR7BankReport>(build.Report.R7Banks);
        var musicSegments = build.Report.Segments
            .Where(segment => segment.Owner == "music:sequence:BankedTheme")
            .ToArray();

        Assert.Equal("nes-mmc3-tvrom-v1", build.Report.SelectedProfile);
        Assert.Equal(16 * 8 * 1_024, build.Report.PrgRomSize);
        Assert.True(music.PhysicalBanks.Count >= 4);
        Assert.Equal(music.PhysicalBanks, musicSegments.Select(segment => segment.PhysicalBank).Distinct());
        Assert.DoesNotContain(music.PhysicalBanks, bank => bank is 1 or 2 or 14 or 15);

        var first = Observe(build.Rom, music.PhysicalBanks, FrameCount * 2 + 8);
        var second = Observe(build.Rom, music.PhysicalBanks, FrameCount * 2 + 8);
        var expectedLoop = ExpectedApuLoop();
        var expectedTwoLoops = expectedLoop.Concat(expectedLoop).ToArray();

        Assert.Equal(expectedTwoLoops, first.BgmWrites.Take(expectedTwoLoops.Length));
        Assert.Equal(first.BgmWrites, second.BgmWrites);
        Assert.Equal(first.SelectedMusicBanks, second.SelectedMusicBanks);
        Assert.Equal(first with { BgmWrites = [], SelectedMusicBanks = [] }, second with { BgmWrites = [], SelectedMusicBanks = [] });
        Assert.Equal(1, first.ResetCount);
        Assert.True(first.NmiCount >= FrameCount * 2);
        Assert.Equal(0, first.UnsafePpuWrites);
        Assert.Equal(0, first.UnsafeOamWrites);
        Assert.Equal(1, first.FinalR7Bank);
        Assert.Equal(1, first.FinalR7Shadow);
        Assert.All(music.PhysicalBanks, bank => Assert.Contains(bank, first.SelectedMusicBanks));
    }

    [Fact]
    public void Small_bgm_preserves_mapper0_selection()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "small.nes.vgz"), frames: 2);
        const string source = """
                              MusicAsset Theme = Music.Asset("small.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(Theme);
                                  Audio.Update();
                                  return;
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        Assert.Equal("nes-mapper-0-current", build.Report.SelectedProfile);
        Assert.Null(build.Report.R7Banks);
    }

    [Fact]
    public void Multiple_resident_sized_bgm_assets_promote_by_cumulative_owner_to_the_smallest_board()
    {
        var directory = CreateTempDirectory();
        var assetNames = new[] { "theme_a", "theme_b", "theme_c" };
        foreach (var (assetName, assetIndex) in assetNames.Select((name, index) => (name, index)))
        {
            var sample = Enumerable.Range(0, 0xFF * 16 + 1)
                .Select(index => (byte)(0x51 + assetIndex + index))
                .ToArray();
            WriteFourBankDpcmVgm(
                Path.Combine(directory, $"{assetName}.nes.vgz"),
                frames: 140,
                sample,
                dpcmLengthRegister: 0xFF);
        }

        var compiledAssets = assetNames
            .Select(assetName =>
            {
                var path = Path.Combine(directory, $"{assetName}.nes.vgz");
                return NesMusicAssetCompiler.CompileStream(assetName, path, VgmImporter.Import(path, VgmChip.Nes2A03));
            })
            .ToArray();
        Assert.All(compiledAssets, asset => Assert.True(asset.Data.Length < NesMusicSequenceLinker.BankSize));
        Assert.True(compiledAssets.Sum(asset => asset.Data.Length) > NesMusicSequenceLinker.BankSize);

        const string source = """
                              MusicAsset ThemeA = Music.Asset("theme_a.vgz");
                              MusicAsset ThemeB = Music.Asset("theme_b.vgz");
                              MusicAsset ThemeC = Music.Asset("theme_c.vgz");
                              void Main() {
                                  Audio.Init();
                                  Music.Play(ThemeA);
                                  Audio.Update();
                                  return;
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var r7Banks = Assert.IsType<NesR7BankReport>(build.Report.R7Banks);

        Assert.Equal("nes-mmc3-tvrom-v1", build.Report.SelectedProfile);
        Assert.Equal(8 * 8 * 1_024, build.Report.PrgRomSize);
        Assert.Equal(
            new[] { "music:sequence:ThemeA", "music:sequence:ThemeB", "music:sequence:ThemeC" },
            r7Banks.Segments.Select(segment => segment.Owner).Distinct());
    }

    /// <summary>
    /// The tables of a packed camera's column prepare close the pinned R7 bank, after the audio. Resident music that
    /// fits there beside the world's lookups but not once those tables follow it moves to banked R7, as music that
    /// alone overflows the bank does, and the program builds.
    /// </summary>
    [Fact]
    public void Resident_music_that_the_column_prepare_tables_push_out_of_pinned_r7_moves_to_banked_r7()
    {
        var directory = NesTiledAnimationTests.WriteWideAnimatedLevel();
        try
        {
            NesRomBuildResult Compile(bool playsMusic) => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                $$"""
                {{(playsMusic ? "MusicAsset Theme = Music.Asset(\"theme.vgz\");" : string.Empty)}}
                void Main()
                {
                    Video.Init();
                    {{(playsMusic ? "Audio.Init(); Music.Play(Theme);" : string.Empty)}}
                    Scene.Load("level.tmj");
                    Camera.Init(80, 0, 30);
                    i16 x = 0;
                    while (true)
                    {
                        x++;
                        Camera.SetPosition(x, 0);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var silent = Compile(playsMusic: false);
            var columnTables = Assert.Single(
                silent.Report.Segments,
                segment => segment.Owner == "pinned:worldpack-column-tables").Length;
            var freeAfterTables = 8 * 1_024 - silent.Report.Segments
                .Where(segment => segment.Owner.StartsWith("pinned:", StringComparison.Ordinal) && segment.Owner != "pinned:routines")
                .Sum(segment => segment.Length);
            var musicBytes = WriteMusicOfAtMost(Path.Combine(directory, "theme.nes.vgz"), freeAfterTables + columnTables);
            Assert.True(
                musicBytes > freeAfterTables,
                $"The music of {musicBytes} bytes fits pinned R7 beside the {columnTables} bytes of column tables ({freeAfterTables} bytes free after them); the test needs music that fits only without them.");

            var build = Compile(playsMusic: true);

            Assert.Equal("nes-mmc3-tvrom-v1", silent.Report.SelectedProfile);
            Assert.Equal("nes-mmc3-tvrom-v1", build.Report.SelectedProfile);
            var r7Banks = Assert.IsType<NesR7BankReport>(build.Report.R7Banks);
            Assert.Equal(["music:sequence:Theme"], r7Banks.Segments.Select(segment => segment.Owner).Distinct());
            Assert.Contains(build.Report.Segments, segment => segment.Owner == "pinned:worldpack-column-tables");
            Assert.DoesNotContain(build.Report.Segments, segment => segment.Owner == "pinned:bgm:Theme");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Capacity_projection_serializes_music_owner_segments_and_headroom_deterministically()
    {
        var (build, _) = CompileGeneratedBankedMusic();

        var first = NesCapacityReportProjection.Serialize(build);
        var second = NesCapacityReportProjection.Serialize(build);
        using var document = JsonDocument.Parse(first);
        var music = document.RootElement.GetProperty("r7Banks");
        var asset = Assert.Single(music.GetProperty("owners").EnumerateArray());

        Assert.Equal(first, second);
        Assert.Equal("r7-banks", music.GetProperty("region").GetProperty("region").GetString());
        Assert.True(music.GetProperty("region").GetProperty("usedBytes").GetInt32() > 4 * 8 * 1_024);
        Assert.True(music.GetProperty("region").GetProperty("headroomBytes").GetInt32() >= 0);
        Assert.Equal("music:sequence:BankedTheme", asset.GetProperty("owner").GetString());
        Assert.True(asset.GetProperty("physicalBanks").GetArrayLength() >= 4);
        Assert.NotEmpty(asset.GetProperty("segments").EnumerateArray());
    }

    [Fact]
    public void Banked_bgm_keeps_dpcm_fixed_and_releases_pulse1_for_a_later_bgm_note_after_sfx()
    {
        var directory = CreateTempDirectory();
        var sample = Enumerable.Range(0, 17).Select(index => (byte)(0x91 + index * 3)).ToArray();
        WriteFourBankDpcmVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount + 160, sample);
        WritePulseSfxVgm(Path.Combine(directory, "effect.nes.vgz"));
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  Sfx.Play(Effect);
                                  while (true) {
                                      Audio.Update();
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var placement = Assert.IsType<NesR7BankReport>(build.Report.R7Banks);
        var dpcm = Assert.Single(
            build.Report.Segments,
            segment => segment.Owner.StartsWith("fixed:dpcm:BankedTheme@", StringComparison.Ordinal));
        var relocatedAddressRegister = checked((byte)((dpcm.CpuAddress - 0xC000) / 64));

        Assert.Equal(0, (dpcm.CpuAddress - 0xC000) % 64);
        Assert.True(dpcm.CpuAddress + dpcm.Length <= 0xFF80);
        Assert.Equal(sample, build.Rom.AsSpan(16 + dpcm.PhysicalStart, sample.Length).ToArray());

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);
        cpu.SetR7Bank(9);
        cpu.SetRam(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow, 9);
        cpu.RunFrames(9);
        Assert.Equal(9, cpu.CurrentR7Bank);
        Assert.Equal(9, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
        cpu.SetR7Bank(1);
        cpu.SetRam(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow, 1);
        cpu.RunFrames(FrameCount + 200);
        var dpcmAddressWrites = cpu.ApuWrites
            .Where(write => write.Register == 0x4012)
            .Select(write => write.Value)
            .ToArray();
        Assert.NotEmpty(dpcmAddressWrites);
        Assert.All(dpcmAddressWrites, value => Assert.Equal(relocatedAddressRegister, value));
        Assert.True(
            cpu.ApuWrites.Count(write => write.Register == 0x4004) >= FrameCount,
            "pulse 2 BGM writes must continue while pulse 1 SFX is active");
        Assert.DoesNotContain(
            cpu.ApuWrites.Zip(cpu.ApuWrites.Skip(1)),
            pair => pair.First.Register == 0x4003 && pair.Second.Register == 0x4002);
        Assert.NotEqual(0x82, cpu.ApuWrites.Last(write => write.Register == 0x4000).Value);

        Assert.Equal(1, cpu.CurrentR7Bank);
        Assert.Equal(1, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
        Assert.All(placement.PhysicalBanks, bank => Assert.Contains(bank, cpu.R7BankWrites));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Dpcm_sfx_preempts_banked_bgm_and_releases_the_channel_for_a_later_bgm_trigger()
    {
        var directory = CreateTempDirectory();
        var bgmSample = Enumerable.Range(0, 17).Select(index => (byte)(0x21 + index * 3)).ToArray();
        var sfxSample = Enumerable.Range(0, 17).Select(index => (byte)(0xB1 - index * 2)).ToArray();
        WriteFourBankDpcmVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount + 160, bgmSample);
        WriteDpcmSfxVgm(Path.Combine(directory, "effect.nes.vgz"), sfxSample);
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              SfxAsset Effect = Sfx.Asset("effect.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  u8 tick = 0;
                                  while (true) {
                                      Audio.Update();
                                      if (tick == 8) {
                                          Sfx.Play(Effect);
                                      }
                                      tick++;
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var bgmDpcm = Assert.Single(
            build.Report.Segments,
            segment => segment.Owner.StartsWith("fixed:dpcm:BankedTheme@", StringComparison.Ordinal));
        var sfxDpcm = Assert.Single(
            build.Report.Segments,
            segment => segment.Owner.StartsWith("fixed:dpcm:Effect@", StringComparison.Ordinal));
        var bgmAddressRegister = checked((byte)((bgmDpcm.CpuAddress - 0xC000) / 64));
        var sfxAddressRegister = checked((byte)((sfxDpcm.CpuAddress - 0xC000) / 64));
        Assert.Equal(bgmSample, build.Rom.AsSpan(16 + bgmDpcm.PhysicalStart, bgmSample.Length).ToArray());
        Assert.Equal(sfxSample, build.Rom.AsSpan(16 + sfxDpcm.PhysicalStart, sfxSample.Length).ToArray());

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(40);
        var sfxWrite = cpu.ApuWrites.FindIndex(
            write => write.Register == 0x4012 && write.Value == sfxAddressRegister);
        var laterBgmTrigger = cpu.ApuWrites.FindIndex(
            sfxWrite + 1,
            write => write.Register == 0x4015 && write.Value == 0x1F);

        Assert.True(sfxWrite > 0, "the DPCM SFX must replace an already-playing BGM sample");
        Assert.Contains(
            cpu.ApuWrites.Take(sfxWrite),
            write => write.Register == 0x4012 && write.Value == bgmAddressRegister);
        Assert.DoesNotContain(
            cpu.ApuWrites.Skip(sfxWrite + 1).Take(laterBgmTrigger - sfxWrite - 1),
            write => write.Register == 0x4015 && write.Value == 0x1F);
        Assert.True(laterBgmTrigger > sfxWrite, "a later BGM DPCM trigger must play after the SFX releases DPCM");
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerLow")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxPointerHigh")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxLinger")));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxChannelEnable")));
        Assert.Equal(0x1F, cpu.Ram(build.RamAddress("audio.MusicChannelEnable")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Banked_music_play_and_stop_leave_the_entry_r7_hardware_and_shadow_unchanged()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  Music.Stop();
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(8);

        Assert.Equal(1, cpu.CurrentR7Bank);
        Assert.Equal(1, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
        Assert.Equal(new[] { 2, 1 }, cpu.R7BankWrites);
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.MusicOrderPointerHigh")));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void A_sound_effect_larger_than_one_bank_points_to_its_declaration()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        WriteFourBankVgm(Path.Combine(directory, "ping.nes.vgz"), FrameCount);
        const string source = """
            import RetroSharp.Portable2D;
            MusicAsset Theme = Music.Asset("banked.vgz");
            SfxAsset Ping = Sfx.Asset("ping.vgz");
            void Main() {
                Video.Init();
                Audio.Init();
                Music.Play(Theme);
                Sfx.Play(Ping);
                while (true) { Audio.Update(); Video.WaitVBlank(); }
            }
            """;

        var error = DiagnosticAssert.ThrowsAt(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
            DiagnosticCodes.ResourceLimitExceeded, "Sfx.Asset(\"ping.vgz\")");
        Assert.Contains("Ping", error.Message);
        Assert.Contains("Shorten", error.Message);
    }

    // With banked music stopped, R7 still holds the entry bank when Audio.Update reaches the SFX path, so only
    // selecting Audio.SfxBank makes a pooled effect readable at $A000..$BFFF.
    [Fact]
    public void Banked_sfx_plays_its_writes_from_the_r7_pool_while_banked_music_is_stopped()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        WriteVgmCommands(
            Path.Combine(directory, "ping.nes.vgz"),
            [
                0xB4, 0x15, 0x01,
                0xB4, 0x00, 0xBF,
                0xB4, 0x02, 0xA5,
                0xB4, 0x03, 0x09,
                0x61, 0xDF, 0x02,
                0x66,
            ],
            frames: 1);
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              SfxAsset Ping = Sfx.Asset("ping.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  Music.Stop();
                                  Sfx.Play(Ping);
                                  while (true) {
                                      Audio.Update();
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var sfxSegment = Assert.Single(build.Report.Segments, segment => segment.Owner == "sfx:sequence:Ping");
        Assert.NotEqual(1, sfxSegment.PhysicalBank);

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(40);

        AssertPlaysInOrder(cpu.ApuWrites, "Ping's pulse-1 writes", (0x4000, 0xBF), (0x4002, 0xA5), (0x4003, 0x09));
        Assert.Equal(0, cpu.Ram(build.RamAddress("audio.SfxActive")));
        Assert.Equal(1, cpu.CurrentR7Bank);
        Assert.Equal(1, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
        Assert.Equal(1, cpu.ResetCount);
    }

    private static void AssertPlaysInOrder(
        IReadOnlyList<NesApuWrite> writes,
        string description,
        params (ushort Register, byte Value)[] expected)
    {
        var position = 0;
        foreach (var target in expected)
        {
            var found = -1;
            for (var index = position; index < writes.Count; index++)
            {
                if (writes[index].Register == target.Register && writes[index].Value == target.Value)
                {
                    found = index;
                    break;
                }
            }

            Assert.True(found >= 0, $"Expected {description}: missing (${target.Register:X4} = ${target.Value:X2}) after write #{position} of {writes.Count}.");
            position = found + 1;
        }
    }

    /// <summary>
    /// A function the compiler shares holds the music update, which maps music banks into R7 and goes on running in the
    /// function: its body runs from code that stays mapped while R7 holds them, and the music plays.
    /// </summary>
    [Fact]
    public void A_shared_function_that_updates_banked_music_keeps_running_while_the_music_plays()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              void PlayAWhile() {
                                  for (u8 i = 0; i < 20; i++) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                  }
                              }
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  PlayAWhile();
                                  PlayAWhile();
                                  PlayAWhile();
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True(
            build.Report.R7Banks is not null && build.Report.SharedUserBodies.Any(body => body.Function == "PlayAWhile"),
            "The test needs banked music updated from a shared body.");
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(80);

        Assert.Contains(cpu.R7BankWrites, bank => bank != NesCartridgeLayout.PinnedR7Bank);
        Assert.Equal(NesCartridgeLayout.PinnedR7Bank, cpu.CurrentR7Bank);
        Assert.Equal(1, cpu.ResetCount);
    }

    /// <summary>
    /// In a code-banked build, a shared user body that updates banked music lives in an R6 bank ($8000-$9FFF),
    /// disjoint from R7 ($A000-$BFFF), so switching R7 to music banks never unmaps the executing body and both
    /// R6 and R7 stay synchronized with their RAM shadows (#4573).
    /// </summary>
    [Fact]
    public void A_shared_function_in_r6_that_updates_banked_music_keeps_running_while_the_music_plays()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              static class State { static u8 ticks; }
                              void PlayAWhile() {
                                  for (u8 i = 0; i < 20; i++) {
                                      Video.WaitVBlank();
                                      Audio.Update();
                                      State.ticks++;
                                  }
                              }
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  PlayAWhile();
                                  PlayAWhile();
                                  PlayAWhile();
                                  while (true) {
                                      Video.WaitVBlank();
                                  }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg with { R6BankProgramBytes = NesBankCrossing.SmallR6BankBytes });
        NesBankCrossing.AssertCodeBanked(build);
        Assert.NotNull(build.Report.R7Banks);
        var body = Assert.Single(build.Report.SharedUserBodies, entry => entry.Function == "PlayAWhile");
        var symbol = build.Report.CodeSymbols[body.Label];
        Assert.Equal(NesPrgResidence.ProgramR6, symbol.Residence);
        Assert.NotNull(symbol.Location.PhysicalBank);

        var ticksAddress = Assert.Single(build.Report.UserVariables, variable => variable.Name == "State::ticks").Address;
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(80);

        Assert.Equal(60, cpu.Ram(ticksAddress));
        Assert.Contains(cpu.R7BankWrites, bank => bank != NesCartridgeLayout.PinnedR7Bank);
        Assert.Equal(NesCartridgeLayout.PinnedR7Bank, cpu.CurrentR7Bank);
        Assert.Equal(cpu.CurrentR6Bank, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow));
        Assert.Equal(cpu.CurrentR7Bank, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Largest_board_exhaustion_preserves_the_first_music_owner_diagnostic()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        var declarations = string.Join(
            "\n",
            Enumerable.Range(0, 16).Select(index => $"MusicAsset Theme{index} = Music.Asset(\"banked.vgz\");"));
        var source = $$"""
                       {{declarations}}
                       void Main() {
                           Audio.Init();
                           Music.Play(Theme0);
                           Audio.Update();
                           return;
                       }
                       """;

        var exception = Assert.Throws<NesLinkCapacityException>(() =>
            ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]));

        RetroSharp.TestSupport.DiagnosticAssert.Program(exception, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(NesLinkConstraint.Mmc3R7BankCapacity, exception.Constraint);
        Assert.Contains("'music:sequence:Theme14'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("require", exception.Message, StringComparison.Ordinal);
        Assert.Contains("pool banks", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("selection exhausted", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Banked_music_reserves_pool_banks_before_banked_program_placement()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        var packedWorld = NesWorldPackPlacementTests.CreateSyntheticWorldPack(chunkColumns: 1);
        var source = """
                       MusicAsset BankedTheme = Music.Asset("banked.vgz");
                       void Main() {
                           u8 counter = 0;
                           counter++;
                           Video.Init();
                           Audio.Init();
                           Music.Play(BankedTheme);
                           while (true) {
                               Audio.Update();
                               Video.WaitVBlank();
                           }
                       }
                       """;

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            packedWorldOverride: packedWorld,
            programCapacity: NesBankCrossing.ProgramOutgrowsFixedPrg);
        NesBankCrossing.AssertCodeBanked(build);
        var musicBanks = Assert.IsType<NesR7BankReport>(build.Report.R7Banks).PhysicalBanks;
        var worldBanks = build.Report.Segments
            .Where(segment => segment.Owner == "worldpack:default")
            .Select(segment => segment.PhysicalBank)
            .Distinct()
            .ToArray();
        var programBanks = build.Report.Segments
            .Where(segment => segment.Owner.StartsWith("program:r6:", StringComparison.Ordinal))
            .Select(segment => segment.PhysicalBank)
            .Distinct()
            .ToArray();

        Assert.Equal("nes-mmc3-tvrom-codebank-v1", build.Report.SelectedProfile);
        Assert.NotEmpty(worldBanks);
        Assert.NotEmpty(programBanks);
        Assert.Empty(worldBanks.Intersect(musicBanks));
        Assert.Empty(musicBanks.Intersect(programBanks));
        Assert.True(worldBanks.Max() < musicBanks.Min());
        Assert.True(musicBanks.Max() < programBanks.Min());

        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(16);
        Assert.Equal(1, cpu.ResetCount);
        Assert.NotEmpty(cpu.ApuWrites);
        Assert.Equal(1, cpu.CurrentR7Bank);
        Assert.Equal(1, cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
    }

    private static MusicObservation Observe(byte[] rom, IReadOnlyList<int> musicBanks, int frames)
    {
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(frames);
        var firstBgmWrite = cpu.ApuWrites.FindIndex(write => write.Register == 0x4000 && write.Value == 0);
        Assert.True(firstBgmWrite >= 0, "banked BGM did not reach its first pulse write");
        var bgmWrites = cpu.ApuWrites
            .Skip(firstBgmWrite)
            .Select(write => (write.Register, write.Value))
            .ToArray();
        return new MusicObservation(
            bgmWrites,
            cpu.R7BankWrites.Where(musicBanks.Contains).Distinct().ToArray(),
            cpu.ResetCount,
            cpu.NmiCount,
            cpu.PpuWrites.Count(cpu.IsUnsafe),
            cpu.OamWrites.Count(cpu.IsUnsafe),
            cpu.CurrentR7Bank,
            cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R7Shadow));
    }

    private static (NesRomBuildResult Build, string Directory) CompileGeneratedBankedMusic()
    {
        var directory = CreateTempDirectory();
        WriteFourBankVgm(Path.Combine(directory, "banked.nes.vgz"), FrameCount);
        const string source = """
                              MusicAsset BankedTheme = Music.Asset("banked.vgz");
                              void Main() {
                                  Video.Init();
                                  Audio.Init();
                                  Music.Play(BankedTheme);
                                  while (true) {
                                      Audio.Update();
                                      Video.WaitVBlank();
                                  }
                              }
                              """;
        return (
            ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]),
            directory);
    }

    private static (ushort Register, byte Value)[] ExpectedApuLoop() =>
        Enumerable.Range(0, FrameCount)
            .SelectMany(frame => Registers.Select(register =>
                ((ushort)(0x4000 + register), Played(register, Value(frame, register)))))
            .ToArray();

    // What the APU receives of an authored write: its IRQs stay off (#3240).
    private static byte Played(byte register, byte value) => register switch
    {
        0x10 => (byte)(value & 0x7F),
        0x17 => (byte)(value | 0x40),
        _ => value,
    };

    private static byte Value(int frame, byte register) => register switch
    {
        0x03 => (byte)frame,
        0x07 => (byte)(frame >> 8),
        0x15 => (byte)(frame & 0x0F),
        _ => (byte)(frame + register),
    };


    private static void WriteFourBankVgm(string path, int frames)
    {
        var commands = new List<byte>(frames * (Registers.Length * 3 + 3) + 1);
        for (var frame = 0; frame < frames; frame++)
        {
            foreach (var register in Registers)
            {
                commands.AddRange([0xB4, register, Value(frame, register)]);
            }

            commands.AddRange([0x61, 0xDF, 0x02]);
        }

        commands.Add(0x66);
        var bytes = new byte[0xC0 + commands.Count];
        bytes[0] = (byte)'V';
        bytes[1] = (byte)'g';
        bytes[2] = (byte)'m';
        bytes[3] = (byte)' ';
        WriteUInt32(bytes, 0x04, checked((uint)(bytes.Length - 4)));
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, checked((uint)(frames * 735)));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, 0x84, 1_789_773);
        commands.CopyTo(bytes, 0xC0);

        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
    }

    // Writes the longest music of one register write a frame whose compiled data is at most maxBytes long, and
    // returns its length: a frame costs a few bytes, so the length lands within a few bytes of maxBytes.
    private static int WriteMusicOfAtMost(string path, int maxBytes)
    {
        int Length(int frames)
        {
            var commands = new List<byte>(frames * 6 + 1);
            for (var frame = 0; frame < frames; frame++)
            {
                commands.AddRange([0xB4, 0x00, (byte)frame, 0x61, 0xDF, 0x02]);
            }

            commands.Add(0x66);
            WriteVgmCommands(path, commands, frames);
            return NesMusicAssetCompiler.CompileStream("theme", path, VgmImporter.Import(path, VgmChip.Nes2A03)).Data.Length;
        }

        var (low, high) = (1, maxBytes);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            (low, high) = Length(middle) <= maxBytes ? (middle, high) : (low, middle - 1);
        }

        return Length(low);
    }

    private static void WriteFourBankDpcmVgm(
        string path,
        int frames,
        byte[] sample,
        byte dpcmLengthRegister = 1)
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
        for (var frame = 0; frame < frames; frame++)
        {
            foreach (var register in Registers)
            {
                var value = register switch
                {
                    0x12 => (byte)0,
                    0x13 => dpcmLengthRegister,
                    0x15 => (byte)0x1F,
                    _ => Value(frame, register),
                };
                commands.AddRange([0xB4, register, value]);
            }

            commands.AddRange([0x61, 0xDF, 0x02]);
        }

        commands.Add(0x66);
        WriteVgmCommands(path, commands, frames);
    }

    private static void WritePulseSfxVgm(string path)
    {
        var commands = new List<byte>
        {
            0xB4, 0x00, 0x82,
            0xB4, 0x01, 0x08,
            0xB4, 0x02, 0x40,
            0xB4, 0x03, 0x09,
            0x61, 0xDF, 0x02,
            0xB4, 0x00, 0x42,
            0x61, 0xDF, 0x02,
            0x66,
        };
        WriteVgmCommands(path, commands, frames: 2);
    }

    private static void WriteDpcmSfxVgm(string path, byte[] sample)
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
        commands.AddRange(
        [
            0xB4, 0x15, 0x1F,
            0xB4, 0x10, 0x0F,
            0xB4, 0x11, 0x35,
            0xB4, 0x12, 0x00,
            0xB4, 0x13, 0x01,
            0xB4, 0x15, 0x10,
            0x61, 0xDF, 0x02,
            0xB4, 0x15, 0x0F,
            0x61, 0xDF, 0x02,
            0x66,
        ]);
        WriteVgmCommands(path, commands, frames: 2);
    }

    private static void WriteVgmCommands(string path, List<byte> commands, int frames)
    {
        var bytes = new byte[0xC0 + commands.Count];
        bytes[0] = (byte)'V';
        bytes[1] = (byte)'g';
        bytes[2] = (byte)'m';
        bytes[3] = (byte)' ';
        WriteUInt32(bytes, 0x04, checked((uint)(bytes.Length - 4)));
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, checked((uint)(frames * 735)));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, 0x84, 1_789_773);
        commands.CopyTo(bytes, 0xC0);

        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
    }

    private static void WriteUInt32(byte[] bytes, int offset, uint value)
    {
        bytes[offset] = (byte)value;
        bytes[offset + 1] = (byte)(value >> 8);
        bytes[offset + 2] = (byte)(value >> 16);
        bytes[offset + 3] = (byte)(value >> 24);
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-nes-banked-music-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed record MusicObservation(
        IReadOnlyList<(ushort Register, byte Value)> BgmWrites,
        IReadOnlyList<int> SelectedMusicBanks,
        int ResetCount,
        long NmiCount,
        int UnsafePpuWrites,
        int UnsafeOamWrites,
        byte FinalR7Bank,
        byte FinalR7Shadow);
}
