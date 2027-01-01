namespace RetroSharp.Sdk.Frontend.Tests;

using System.IO.Compression;
using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class VgmImporterTests
{
    [Fact]
    public void Plays_direct_DAC_and_concatenated_banks_with_subframe_waits()
    {
        var path = WriteVgm("sample.md.vgm", 0x2C, 7_670_454, 0x52,
            [0x2B, 0x80, 0x52, 0x2A, 42, 0x74,
             0x67, 0x66, 0, 2, 0, 0, 0, 1, 2,
             0x67, 0x66, 0, 1, 0, 0, 0, 3,
             0xE0, 1, 0, 0, 0, 0x85, 0x8A, 0x52, 0x2A, 128]);

        var stream = VgmImporter.Import(path, VgmChip.Ym2612);

        Assert.Equal(new VgmRegisterWrite(0x2B, 128), Assert.Single(Assert.Single(stream.Frames).Writes));
        var samples = Assert.Single(stream.DacFrames).Value;
        Assert.Equal(267, samples.Length);
        Assert.Equal(new byte[] { 42, 42, 2, 2, 3, 3, 3, 3 }, samples[..8]);
        Assert.All(samples[8..], b => Assert.Equal(128, b));
    }

    [Fact]
    public void Keeps_the_DAC_level_across_video_frames_until_disabled()
    {
        var path = WriteVgm("sample.md.vgm", 0x2C, 7_670_454, 0x52,
            [0x2B, 128, 0x52, 0x2A, 90, 0x62, 0x74, 0x52, 0x2B, 0]);

        var stream = VgmImporter.Import(path, VgmChip.Ym2612);

        Assert.All(stream.DacFrames[0], b => Assert.Equal(90, b));
        Assert.Equal(90, stream.DacFrames[1][0]);
        Assert.Equal(90, stream.DacFrames[1][1]);
        Assert.Equal(128, stream.DacFrames[1][2]);
    }

    [Fact]
    public void One_second_of_DAC_playback_holds_exactly_sixteen_thousand_samples()
    {
        var path = WriteVgm("sample.md.vgm", 0x2C, 7_670_454, 0x52,
            [0x2B, 128, 0x52, 0x2A, 42, 0x61, 0x44, 0xAC, 0x52, 0x2A, 128]);

        var stream = VgmImporter.Import(path, VgmChip.Ym2612);

        Assert.Equal(60, stream.DacFrames.Count);
        Assert.Equal(16_000, stream.DacFrames.Values.Sum(buffer => buffer.Length));
        Assert.Equal(266, stream.DacFrames[59].Length);
    }

    [Theory]
    [InlineData(0x85)]
    [InlineData(0xE0)]
    public void Rejects_DAC_reads_and_seeks_outside_the_bank(byte command)
    {
        var path = WriteVgm("bad.md.vgm", 0x2C, 7_670_454, command, [1, 0, 0, 0]);
        DiagnosticAssert.ThrowsInFile(() => VgmImporter.Import(path, VgmChip.Ym2612),
            DiagnosticCodes.ResourceContentInvalid, path);
    }

    [Fact]
    public void Imports_game_boy_dmg_writes_from_vgm()
    {
        var path = WriteVgm("stage.vgm", chipClockOffset: 0x80, chipClockHz: 4_194_304, 0xB3, [0x14, 0x87]);

        var stream = VgmImporter.Import(path, VgmChip.GameBoyDmg);

        Assert.Equal(4_194_304, stream.ChipClockHz);
        Assert.Collection(
            stream.Frames,
            frame =>
            {
                Assert.Equal(0, frame.Index);
                var write = Assert.Single(frame.Writes);
                Assert.Equal(0xFF24, write.Address);
                Assert.Equal(0x87, write.Value);
            });
    }

    [Fact]
    public void Imports_nes_2a03_writes_from_vgz_and_quantizes_waits_to_frames()
    {
        var vgm = BuildVgm(chipClockOffset: 0x84, chipClockHz: 1_789_773, 0xB4, [0x00, 0x30], waitSamples: 735, [0x04, 0x7F]);
        var path = WriteGzip("stage.vgz", vgm);

        var stream = VgmImporter.Import(path, VgmChip.Nes2A03);

        Assert.Equal(1_789_773, stream.ChipClockHz);
        Assert.Collection(
            stream.Frames,
            frame =>
            {
                Assert.Equal(0, frame.Index);
                var write = Assert.Single(frame.Writes);
                Assert.Equal(0x4000, write.Address);
                Assert.Equal(0x30, write.Value);
            },
            frame =>
            {
                Assert.Equal(1, frame.Index);
                var write = Assert.Single(frame.Writes);
                Assert.Equal(0x4004, write.Address);
                Assert.Equal(0x7F, write.Value);
            });
    }

    [Fact]
    public void Imports_nes_dpcm_ram_blocks_and_register_writes()
    {
        var vgm = BuildVgm(
            chipClockOffset: 0x84,
            chipClockHz: 1_789_773,
            0xB4,
            [0x10, 0x0F],
            waitSamples: 0,
            dataBlockType: 0xC2,
            dataBlock: [0x00, 0xE0, 0xAA, 0xBB],
            [0x00, 0x30]);
        var path = WriteGzip("dpcm.vgz", vgm);

        var stream = VgmImporter.Import(path, VgmChip.Nes2A03);

        var frame = Assert.Single(stream.Frames);
        Assert.Collection(
            frame.Writes,
            write =>
            {
                Assert.Equal(0x4010, write.Address);
                Assert.Equal(0x0F, write.Value);
            },
            write =>
            {
                Assert.Equal(0x4000, write.Address);
                Assert.Equal(0x30, write.Value);
            });
        var block = Assert.Single(stream.DpcmBlocks);
        Assert.Equal(0xE000, block.Address);
        Assert.Equal([0xAA, 0xBB], block.Data);
    }

    [Fact]
    public void Imports_nes_dpcm_ram_blocks_relative_to_the_cpu_dpcm_window()
    {
        var vgm = BuildVgm(
            chipClockOffset: 0x84,
            chipClockHz: 1_789_773,
            0xB4,
            [0x10, 0x0F],
            waitSamples: 0,
            dataBlockType: 0xC2,
            dataBlock: [0x00, 0x00, 0xAA, 0xBB],
            [0x12, 0x00],
            [0x13, 0x01],
            [0x15, 0x10]);
        var path = WriteGzip("relative-dpcm.vgz", vgm);

        var stream = VgmImporter.Import(path, VgmChip.Nes2A03);

        var block = Assert.Single(stream.DpcmBlocks);
        Assert.Equal(0xC000, block.Address);
        Assert.Equal([0xAA, 0xBB], block.Data);
    }

    [Fact]
    public void Imports_nes_dmc_register_writes_from_vgm()
    {
        var vgm = BuildVgm(
            chipClockOffset: 0x84,
            chipClockHz: 1_789_773,
            0xB4,
            [0x10, 0x0F],
            waitSamples: 0,
            dataBlockType: 0xC2,
            dataBlock: [0x00, 0xE0, 0xAA, 0xBB],
            [0x12, 0x80],
            [0x13, 0x01],
            [0x15, 0x1F]);
        var path = WriteGzip("dmc.vgz", vgm);

        var stream = VgmImporter.Import(path, VgmChip.Nes2A03);

        var frame = Assert.Single(stream.Frames);
        Assert.Collection(
            frame.Writes,
            write =>
            {
                Assert.Equal(0x4010, write.Address);
                Assert.Equal(0x0F, write.Value);
            },
            write =>
            {
                Assert.Equal(0x4012, write.Address);
                Assert.Equal(0x80, write.Value);
            },
            write =>
            {
                Assert.Equal(0x4013, write.Address);
                Assert.Equal(0x01, write.Value);
            },
            write =>
            {
                Assert.Equal(0x4015, write.Address);
                Assert.Equal(0x1F, write.Value);
            });
    }

    [Fact]
    public void Unsupported_chip_write_fails_with_clear_message()
    {
        var path = WriteVgm("ym.vgm", chipClockOffset: 0x80, chipClockHz: 4_194_304, 0x52, [0x22, 0x33]);

        var exception = DiagnosticAssert.ThrowsInFile(() => VgmImporter.Import(path, VgmChip.GameBoyDmg), DiagnosticCodes.ResourceContentInvalid, path);

        Assert.Contains("unsupported VGM command 0x52", exception.Message);
    }

    [Fact]
    public void Imports_sn76489_writes_in_order_through_the_psg_port()
    {
        var vgm = BuildVgm(chipClockOffset: 0x0C, chipClockHz: 3_579_545, 0x50, [0x8E], waitSamples: 735, [0x1A], [0x90]);
        var path = WriteGzip("psg.vgz", vgm);

        var stream = VgmImporter.Import(path, VgmChip.Sn76489);

        Assert.Equal(3_579_545, stream.ChipClockHz);
        Assert.Collection(
            stream.Frames,
            frame => Assert.Equal([new VgmRegisterWrite(VgmImporter.Sn76489Port, 0x8E)], frame.Writes),
            frame => Assert.Equal(
                [new VgmRegisterWrite(VgmImporter.Sn76489Port, 0x1A), new VgmRegisterWrite(VgmImporter.Sn76489Port, 0x90)],
                frame.Writes));
    }

    [Fact]
    public void A_dual_psg_vgm_is_rejected_for_the_single_sn76489()
    {
        var path = WriteVgm("dual.vgm", chipClockOffset: 0x0C, chipClockHz: unchecked((int)0x8036_9E99), 0x50, [0x9F]);

        var exception = Assert.Throws<CompilerDiagnosticException>(() => VgmImporter.Import(path, VgmChip.Sn76489));

        Assert.Contains("dual or T6W28 PSG", exception.Message);
    }

    [Fact]
    public void A_psg_write_in_a_nes_import_fails_with_clear_message()
    {
        var path = WriteVgm("psg-in-nes.vgm", chipClockOffset: 0x84, chipClockHz: 1_789_773, 0x50, [0x9F]);

        var exception = Assert.Throws<CompilerDiagnosticException>(() => VgmImporter.Import(path, VgmChip.Nes2A03));

        Assert.Contains("unsupported VGM command 0x50", exception.Message);
    }

    [Theory]
    [InlineData(VgmChip.Nes2A03, VgmChip.GameBoyDmg)]
    [InlineData(VgmChip.Nes2A03, VgmChip.Sn76489)]
    [InlineData(VgmChip.GameBoyDmg, VgmChip.Nes2A03)]
    [InlineData(VgmChip.GameBoyDmg, VgmChip.Sn76489)]
    [InlineData(VgmChip.Sn76489, VgmChip.GameBoyDmg)]
    [InlineData(VgmChip.Sn76489, VgmChip.Nes2A03)]
    public void Loads_and_converts_between_every_pair_of_supported_chips(VgmChip source, VgmChip target)
    {
        var path = WriteAudibleVgm(source, "tone.vgm");
        var warnings = new List<Diagnostic>();

        var stream = VgmImporter.Load(
            [path],
            target,
            "Theme",
            warnings,
            (_, native) => native,
            (_, converted) => converted);

        Assert.Equal(target, stream.Chip);
        Assert.NotEmpty(stream.Frames);
        Assert.Contains(
            warnings,
            warning => warning.Code == DiagnosticCodes.AudioTranscoded
                && warning.Message == $"Theme: no {VgmImporter.ChipName(target)} variant; converted from the {VgmImporter.ChipName(source)} trace 'tone.vgm'.");
    }

    [Fact]
    public void Native_log_plays_without_conversion_warnings_even_when_other_variants_exist()
    {
        var native = WriteAudibleVgm(VgmChip.GameBoyDmg, "theme.gb.vgm");
        var fallback = WriteAudibleVgm(VgmChip.Nes2A03, "theme.nes.vgm");
        var warnings = new List<Diagnostic>();

        var stream = VgmImporter.Load(
            [native, fallback],
            VgmChip.GameBoyDmg,
            "Theme",
            warnings,
            (_, log) => log,
            (_, converted) => converted);

        Assert.Equal(VgmChip.GameBoyDmg, stream.Chip);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Skips_a_silent_converted_candidate_and_falls_back_to_the_next_chip()
    {
        // NES log that writes only DMC registers: silent on Game Boy, so it falls back to the SMS log.
        var silentNes = WriteVgm("fx.nes.vgm", chipClockOffset: 0x84, chipClockHz: 1_789_773, 0xB4, [0x10, 0x0F], [0x15, 0x10]);
        var audibleSms = WriteAudibleVgm(VgmChip.Sn76489, "fx.sms.vgm");
        var warnings = new List<Diagnostic>();

        var stream = VgmImporter.Load(
            [silentNes, audibleSms],
            VgmChip.GameBoyDmg,
            "Boom",
            warnings,
            (_, log) => log,
            (_, converted) => converted);

        Assert.Equal(VgmChip.GameBoyDmg, stream.Chip);
        Assert.NotEmpty(stream.Frames);
        Assert.Contains(warnings, warning => warning.Message.Contains("converted from the SN76489 PSG trace 'fx.sms.vgm'", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.Message.Contains("NES 2A03 trace 'fx.nes.vgm' plays nothing on the Game Boy DMG and was skipped", StringComparison.Ordinal));
    }

    [Fact]
    public void A_truncated_snapshot_reports_the_binary_asset_that_cannot_be_read()
    {
        var path = Path.Combine(CreateTempDirectory(), "bad.spc");
        File.WriteAllBytes(path, "SNES-SPC700 Sound File Data"u8.ToArray());

        var error = DiagnosticAssert.ThrowsInFile(
            () => VgmImporter.Load([path], VgmChip.Nes2A03, "Theme", [], (_, log) => log, (_, converted) => converted),
            DiagnosticCodes.ResourceFileInvalid,
            path);

        Assert.Contains("incomplete SPC", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_asset_with_only_an_unsupported_chip_log()
    {
        // YM2612 clock at 0x2C, none of GB/NES/SMS declared.
        var path = WriteVgm("genesis.vgm", chipClockOffset: 0x2C, chipClockHz: 7_670_454, 0x52, [0x22, 0x00]);

        var error = DiagnosticAssert.ThrowsInFile(
            () => VgmImporter.Load([path], VgmChip.GameBoyDmg, "Genesis", [], (_, log) => log, (_, converted) => converted),
            DiagnosticCodes.ResourceContentInvalid,
            path);

        Assert.Contains("has no SN76489, NES 2A03 or Game Boy DMG trace that plays on the Game Boy DMG", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_nes_expansion_chip_log_during_conversion_with_a_located_diagnostic()
    {
        // NES log declaring 2A03 clock with an FDS expansion write (register 0x20).
        var path = WriteVgm("fds.vgm", chipClockOffset: 0x84, chipClockHz: 1_789_773, 0xB4, [0x20, 0x01]);

        var error = DiagnosticAssert.ThrowsInFile(
            () => VgmImporter.Load([path], VgmChip.GameBoyDmg, "FdsTheme", [], (_, log) => log, (_, converted) => converted),
            DiagnosticCodes.ResourceContentInvalid,
            path);

        Assert.Contains("FDS", error.Message, StringComparison.Ordinal);
    }

    private static string WriteAudibleVgm(VgmChip chip, string fileName) => chip switch
    {
        VgmChip.Nes2A03 => WriteVgm(
            fileName,
            chipClockOffset: 0x84,
            chipClockHz: 1_789_773,
            0xB4,
            [0x15, 0x01],
            [0x00, 0xBF],
            [0x02, 0xFD],
            [0x03, 0x08]),
        VgmChip.GameBoyDmg => WriteVgm(
            fileName,
            chipClockOffset: 0x80,
            chipClockHz: 4_194_304,
            0xB3,
            [0x16, 0x80],
            [0x14, 0x77],
            [0x15, 0xFF],
            [0x01, 0x80],
            [0x02, 0xF0],
            [0x03, 0xD6],
            [0x04, 0x86]),
        VgmChip.Sn76489 => WriteVgm(
            fileName,
            chipClockOffset: 0x0C,
            chipClockHz: 3_579_545,
            0x50,
            [0x8E],
            [0x0F],
            [0x90]),
        _ => throw new ArgumentOutOfRangeException(nameof(chip), chip, null),
    };

    private static string WriteVgm(string fileName, int chipClockOffset, int chipClockHz, byte command, params byte[][] commandPayloads)
    {
        var bytes = BuildVgm(chipClockOffset, chipClockHz, command, commandPayloads);
        var path = Path.Combine(CreateTempDirectory(), fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string WriteGzip(string fileName, byte[] bytes)
    {
        var path = Path.Combine(CreateTempDirectory(), fileName);
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(bytes);
        return path;
    }

    private static byte[] BuildVgm(int chipClockOffset, int chipClockHz, byte command, params byte[][] commandPayloads)
    {
        return BuildVgm(chipClockOffset, chipClockHz, command, commandPayloads[0], waitSamples: 0, commandPayloads.Skip(1).ToArray());
    }

    private static byte[] BuildVgm(
        int chipClockOffset,
        int chipClockHz,
        byte command,
        byte[] firstPayload,
        int waitSamples = 0,
        params byte[][] remainingPayloads)
    {
        return BuildVgm(chipClockOffset, chipClockHz, command, firstPayload, waitSamples, dataBlockType: null, dataBlock: null, remainingPayloads);
    }

    private static byte[] BuildVgm(
        int chipClockOffset,
        int chipClockHz,
        byte command,
        byte[] firstPayload,
        int waitSamples,
        byte? dataBlockType,
        byte[]? dataBlock,
        params byte[][] remainingPayloads)
    {
        var commands = new List<byte> { command };
        commands.AddRange(firstPayload);
        if (dataBlockType.HasValue)
        {
            commands.Add(0x67);
            commands.Add(0x66);
            commands.Add(dataBlockType.Value);
            var block = dataBlock ?? [];
            commands.AddRange(BitConverter.GetBytes(block.Length));
            commands.AddRange(block);
        }

        if (waitSamples > 0)
        {
            commands.Add(0x61);
            commands.Add((byte)(waitSamples & 0xFF));
            commands.Add((byte)(waitSamples >> 8));
        }

        foreach (var payload in remainingPayloads)
        {
            commands.Add(command);
            commands.AddRange(payload);
        }

        commands.Add(0x66);

        var bytes = new byte[0xC0 + commands.Count];
        bytes[0] = (byte)'V';
        bytes[1] = (byte)'g';
        bytes[2] = (byte)'m';
        bytes[3] = (byte)' ';
        WriteUInt32(bytes, 0x08, 0x00000161);
        WriteUInt32(bytes, 0x18, (uint)Math.Max(waitSamples, 735));
        WriteUInt32(bytes, 0x34, 0x8C);
        WriteUInt32(bytes, chipClockOffset, (uint)chipClockHz);
        commands.CopyTo(bytes, 0xC0);
        WriteUInt32(bytes, 0x04, (uint)(bytes.Length - 4));
        return bytes;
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
        var directory = TestTemp.NewDirectory("vgm-importer-tests").FullName;
        return directory;
    }
}
