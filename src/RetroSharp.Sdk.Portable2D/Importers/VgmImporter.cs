namespace RetroSharp.Sdk.Portable2D;

using System.Globalization;
using System.IO.Compression;
using RetroSharp.Core;
using SoulConverter;

public enum VgmChip
{
    GameBoyDmg,
    Nes2A03,
    Sn76489,
    Ym2612,
}

public sealed record VgmRegisterWrite(ushort Address, byte Value);

public sealed record VgmDpcmMemoryBlock(ushort Address, byte[] Data);

public sealed record VgmFrame(int Index, IReadOnlyList<VgmRegisterWrite> Writes);

public sealed record VgmFrameStream(
    VgmChip Chip,
    int ChipClockHz,
    int FrameRate,
    int DurationFrames,
    int LoopFrame,
    IReadOnlyList<VgmFrame> Frames,
    IReadOnlyList<VgmDpcmMemoryBlock> DpcmBlocks)
{
    // Unsigned mono PCM, one buffer per audible video frame.
    public const int DacRate = 16_000;
    public const int DacFrameSize = (DacRate + 59) / 60; // maximum buffer length
    public static int DacFrameStart(int frame) => checked((int)(((long)frame * DacRate + 59) / 60));
    public static int DacFrameLength(int frame) => DacFrameStart(frame + 1) - DacFrameStart(frame);

    public IReadOnlyDictionary<int, byte[]> DacFrames { get; init; } = new Dictionary<int, byte[]>();

    public VgmFrameStream(
        VgmChip chip,
        int chipClockHz,
        int frameRate,
        int durationFrames,
        int loopFrame,
        IReadOnlyList<VgmFrame> frames)
        : this(chip, chipClockHz, frameRate, durationFrames, loopFrame, frames, [])
    {
    }
}

public static class VgmImporter
{
    /// <summary>The I/O port a Master System program writes the PSG through.</summary>
    public const ushort Sn76489Port = 0x7F;

    private const int SampleRate = 44_100;
    private const int FrameRate = 60;
    private const int HeaderSize = 0x40;

    internal static bool IsSpc(string path) => Path.GetExtension(path).Equals(".spc", StringComparison.OrdinalIgnoreCase);

    public static bool IsVgm(string path) =>
        Path.GetExtension(path).Equals(".vgm", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path).Equals(".vgz", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Picks and compiles an audio asset for <paramref name="targetChip"/> from <paramref name="candidates"/> (ADR 0006):
    /// a log that already declares <paramref name="targetChip"/> plays natively (with silent or invalid logs failing as
    /// authoring errors); otherwise <see cref="VgmConverter"/> converts another supported chip's log on the fly in memory.
    /// A converted log that leaves <paramref name="targetChip"/> silent gives way to the next candidate, and every
    /// conversion records provenance, skipped silent logs and <see cref="SoulConverter"/> warnings as RS2007 diagnostics.
    /// </summary>
    public static T Load<T>(
        IReadOnlyList<string> candidates,
        VgmChip targetChip,
        string assetName,
        ICollection<Diagnostic> warnings,
        Func<string, VgmFrameStream, T> compileNative,
        Func<string, VgmFrameStream, T?> tryCompileConverted)
        where T : class
    {
        if (candidates.Count == 0)
        {
            throw new InternalCompilerError($"Audio asset '{assetName}' reached VgmImporter.Load with no candidate log.");
        }

        var targetName = ChipName(targetChip);
        var skipped = new List<string>();
        foreach (var path in candidates)
        {
            var bytes = ReadBytes(path);
            var spc = IsSpc(path);
            var chips = spc ? [] : DeclaredChips(bytes, path);
            if (chips.Contains(targetChip))
            {
                // A silent or invalid native log is an authoring error, not a reason to try another chip.
                return compileNative(path, ImportBytes(bytes, path, targetChip));
            }

            if (!spc && chips.Count == 0)
            {
                continue;
            }

            ConversionResult converted;
            try
            {
                if (spc && VgmConverter.DetectChip(bytes, path) != SoundChip.SnesDsp)
                    throw new VgmFormatException($"Expected an SPC snapshot in '{Path.GetFileName(path)}'.");
                converted = VgmConverter.Convert(
                    bytes,
                    ToSoulChip(targetChip),
                    new ConversionOptions { SourceName = Path.GetFileName(path) });
            }
            catch (UnsupportedChipException error)
            {
                throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, error.Message);
            }
            catch (VgmFormatException error)
            {
                throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, error.Message);
            }

            var sourceName = spc ? "SNES SPC" : ChipName(FromSoulChip(converted.Source));
            var asset = converted.IsSilent ? null : tryCompileConverted(path, ImportBytes(converted.Vgm, path, targetChip));
            if (asset is null)
            {
                if (spc)
                {
                    throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid,
                        $"SPC music asset '{assetName}' plays nothing on the {targetName}.");
                }
                skipped.Add($"{sourceName} trace '{Path.GetFileName(path)}'");
                continue;
            }

            void Warn(string message) =>
                warnings.Add(Diagnostics.ResourceWarning(assetName, DiagnosticCodes.AudioTranscoded, message));

            Warn($"{assetName}: no {targetName} variant; converted from the {sourceName} trace '{Path.GetFileName(path)}'.");
            foreach (var trace in skipped)
            {
                Warn($"{assetName}: the {trace} plays nothing on the {targetName} and was skipped.");
            }

            foreach (var warning in converted.Warnings)
            {
                Warn($"{assetName}: {warning.Message.TrimEnd('.')}.");
            }

            return asset;
        }

        throw ResourceFiles.Error(
            candidates[0],
            DiagnosticCodes.ResourceContentInvalid,
            $"Audio asset '{assetName}' has no SN76489, NES 2A03 or Game Boy DMG trace that plays on the {targetName}.");
    }

    public static VgmFrameStream Import(string path, VgmChip chip) =>
        ImportBytes(ReadBytes(path), path, chip);

    private static VgmFrameStream ImportBytes(byte[] bytes, string path, VgmChip chip)
    {
        ValidateHeader(bytes, path);

        var commandOffset = CommandOffset(bytes, path);
        var chipClockHz = ReadChipClock(bytes, chip, path);
        var totalSamples = ReadUInt32(bytes, 0x18);
        var loopSamples = ReadUInt32(bytes, 0x20);
        var loopFrame = loopSamples == 0 || loopSamples > totalSamples
            ? 0
            : SampleToFrame(totalSamples - loopSamples);

        var frames = new SortedDictionary<int, List<VgmRegisterWrite>>();
        var dpcmBlocks = new List<VgmDpcmMemoryBlock>();
        var dac = new DacReader(path);
        var nesDpcmDataBankOffset = 0;
        var position = commandOffset;
        var samples = 0L;
        while (position < bytes.Length)
        {
            var commandOffsetForError = position;
            var command = bytes[position++];
            switch (command)
            {
                case 0x66:
                    var stream = BuildStream(chip, chipClockHz, totalSamples, loopFrame, frames, dpcmBlocks);
                    return chip == VgmChip.Ym2612 ? dac.Finish(stream, samples) : stream;
                case 0x61:
                    samples = checked(samples + ReadUInt16(bytes, ref position, commandOffsetForError, path));
                    break;
                case 0x62:
                    samples += 735;
                    break;
                case 0x63:
                    samples += 882;
                    break;
                case >= 0x70 and <= 0x7F:
                    samples += (command & 0x0F) + 1;
                    break;
                case 0x67:
                    ReadDataBlock(bytes, ref position, commandOffsetForError, path, chip, dpcmBlocks, ref nesDpcmDataBankOffset, dac);
                    break;
                case 0xE0 when chip == VgmChip.Ym2612:
                    RequireBytes(bytes, position, 4, commandOffsetForError, path);
                    dac.Seek(ReadUInt32(bytes, position));
                    position += 4;
                    break;
                case >= 0x80 and <= 0x8F when chip == VgmChip.Ym2612:
                    dac.Play(samples);
                    samples += command & 15;
                    break;
                case 0xB3:
                    ReadTargetWrite(bytes, ref position, commandOffsetForError, path, chip, VgmChip.GameBoyDmg, samples, frames);
                    break;
                case 0xB4:
                    ReadTargetWrite(bytes, ref position, commandOffsetForError, path, chip, VgmChip.Nes2A03, samples, frames);
                    break;
                case 0x52 or 0x53 when chip == VgmChip.Ym2612:
                    RequireBytes(bytes, position, 2, commandOffsetForError, path);
                    var register = bytes[position++];
                    var value = bytes[position++];
                    if (command == 0x52 && register == 0x2A)
                    {
                        dac.Write(samples, value);
                        break;
                    }
                    if (command == 0x52 && register == 0x2B && (value & 0x80) == 0)
                        dac.Write(samples, 128);
                    AddWrite(frames, samples, new VgmRegisterWrite((ushort)(((command - 0x52) << 8) | register), value));
                    break;
                case 0x50:
                    ReadPsgWrite(bytes, ref position, commandOffsetForError, path, chip, samples, frames);
                    break;
                case 0x4F when chip == VgmChip.Sn76489:
                    // Game Gear stereo panning: the Master System PSG is mono.
                    RequireBytes(bytes, position, 1, commandOffsetForError, path);
                    position++;
                    break;
                default:
                    throw UnsupportedCommand(command, commandOffsetForError, path, chip);
            }
        }

        throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' ended before the end-of-data command 0x66.");
    }

    private static IReadOnlyList<VgmChip> DeclaredChips(byte[] bytes, string path)
    {
        ValidateHeader(bytes, path);
        // A clock field past the start of the commands is command data, not header.
        var commandOffset = CommandOffset(bytes, path);
        // Only the chips supported by the transcoder participate in fallback.
        return Enum.GetValues<VgmChip>()
            .Where(chip => chip != VgmChip.Ym2612)
            .Where(chip => ClockOffset(chip) + 4 <= commandOffset && (ReadUInt32(bytes, ClockOffset(chip)) & 0x3FFF_FFFF) != 0)
            .ToArray();
    }

    private static SoundChip ToSoulChip(VgmChip chip) => chip switch
    {
        VgmChip.GameBoyDmg => SoundChip.GameBoyDmg,
        VgmChip.Nes2A03 => SoundChip.Nes2A03,
        VgmChip.Sn76489 => SoundChip.Sn76489,
        VgmChip.Ym2612 => SoundChip.MegaDriveYm2612,
        _ => throw new ArgumentOutOfRangeException(nameof(chip), chip, null),
    };

    private static VgmChip FromSoulChip(SoundChip chip) => chip switch
    {
        SoundChip.GameBoyDmg => VgmChip.GameBoyDmg,
        SoundChip.Nes2A03 => VgmChip.Nes2A03,
        SoundChip.Sn76489 => VgmChip.Sn76489,
        _ => throw new ArgumentOutOfRangeException(nameof(chip), chip, null),
    };

    private static byte[] ReadBytes(string path)
    {
        using var stream = InputFiles.OpenRead(path);
        if (Path.GetExtension(path).Equals(".vgz", StringComparison.OrdinalIgnoreCase) || LooksLikeGzip(stream))
        {
            stream.Position = 0;
            using var gzip = new GZipStream(stream, CompressionMode.Decompress);
            using var output = new MemoryStream();
            try
            {
                gzip.CopyTo(output);
            }
            catch (InvalidDataException error)
            {
                throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' is not a valid gzip stream: {error.Message}");
            }

            return output.ToArray();
        }

        stream.Position = 0;
        using var plain = new MemoryStream();
        stream.CopyTo(plain);
        return plain.ToArray();
    }

    private static bool LooksLikeGzip(Stream stream)
    {
        if (stream.Length < 2)
        {
            return false;
        }

        var first = stream.ReadByte();
        var second = stream.ReadByte();
        return first == 0x1F && second == 0x8B;
    }

    private static void ValidateHeader(byte[] bytes, string path)
    {
        if (bytes.Length < HeaderSize ||
            bytes[0] != (byte)'V' ||
            bytes[1] != (byte)'g' ||
            bytes[2] != (byte)'m' ||
            bytes[3] != (byte)' ')
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' does not start with the 'Vgm ' signature.");
        }
    }

    private static int CommandOffset(byte[] bytes, string path)
    {
        var relative = ReadUInt32(bytes, 0x34);
        var offset = relative == 0 ? HeaderSize : checked(0x34 + (int)relative);
        if (offset < HeaderSize || offset >= bytes.Length)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' has invalid command data offset 0x{offset:X}.");
        }

        return offset;
    }

    private static int ReadChipClock(byte[] bytes, VgmChip chip, string path)
    {
        var clock = ReadUInt32(bytes, ClockOffset(chip));
        if (chip == VgmChip.Sn76489)
        {
            // Bit 30 asks for a second PSG, and bit 31 with it for the T6W28; the Master System has
            // one SN76489.
            if ((clock & 0xC000_0000) != 0)
            {
                throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"VGM file '{Path.GetFileName(path)}' needs a dual or T6W28 PSG, which the Master System does not have.");
            }

            clock &= 0x3FFF_FFFF;
            RequireSegaPsg(bytes, path);
        }

        if (clock == 0)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"VGM file '{Path.GetFileName(path)}' does not declare a {ChipName(chip)} clock.");
        }

        if (clock > int.MaxValue || (chip == VgmChip.Ym2612 && clock >= 0x4000_0000))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"VGM file '{Path.GetFileName(path)}' declares an unsupported {ChipName(chip)} clock value {clock.ToString(CultureInfo.InvariantCulture)}.");
        }

        return (int)clock;
    }

    // VGM 1.10 states the noise feedback pattern and shift register width of the PSG; the PSG in the
    // Sega VDP uses feedback $0009 and a 16-bit register. Older files leave them out.
    private static void RequireSegaPsg(byte[] bytes, string path)
    {
        const uint SegaFeedback = 0x0009;
        const int SegaShiftWidth = 16;
        if (ReadUInt32(bytes, 0x08) < 0x110)
        {
            return;
        }

        var feedback = ReadUInt32(bytes, 0x28) & 0xFFFF;
        var shiftWidth = bytes.Length > 0x2A ? bytes[0x2A] : 0;
        if ((feedback != 0 && feedback != SegaFeedback) || (shiftWidth != 0 && shiftWidth != SegaShiftWidth))
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"VGM file '{Path.GetFileName(path)}' was logged for an SN76489 with noise feedback ${feedback:X4} and a {shiftWidth}-bit shift register; the Master System PSG uses $0009 and 16 bits.");
        }
    }

    private static void ReadTargetWrite(
        byte[] bytes,
        ref int position,
        int commandOffset,
        string path,
        VgmChip requestedChip,
        VgmChip commandChip,
        long samples,
        SortedDictionary<int, List<VgmRegisterWrite>> frames)
    {
        RequireBytes(bytes, position, 2, commandOffset, path);
        var register = bytes[position++];
        var value = bytes[position++];

        if (requestedChip != commandChip)
        {
            throw UnsupportedCommand((byte)(commandChip == VgmChip.GameBoyDmg ? 0xB3 : 0xB4), commandOffset, path, requestedChip);
        }

        var address = MapRegister(commandChip, register, path);
        if (address is null)
        {
            return;
        }

        AddWrite(frames, samples, new VgmRegisterWrite(address.Value, value));
    }

    private static void AddWrite(SortedDictionary<int, List<VgmRegisterWrite>> frames, long samples, VgmRegisterWrite write)
    {
        var frame = SampleToFrame(samples);
        if (!frames.TryGetValue(frame, out var writes))
        {
            writes = [];
            frames.Add(frame, writes);
        }

        writes.Add(write);
    }

    // The SN76489 has one write port, so every write keeps its order and goes to the PSG port.
    private static void ReadPsgWrite(
        byte[] bytes,
        ref int position,
        int commandOffset,
        string path,
        VgmChip requestedChip,
        long samples,
        SortedDictionary<int, List<VgmRegisterWrite>> frames)
    {
        RequireBytes(bytes, position, 1, commandOffset, path);
        var value = bytes[position++];
        if (requestedChip != VgmChip.Sn76489)
        {
            throw UnsupportedCommand(0x50, commandOffset, path, requestedChip);
        }

        AddWrite(frames, samples, new VgmRegisterWrite(Sn76489Port, value));
    }

    private static ushort? MapRegister(VgmChip chip, byte register, string path)
    {
        return chip switch
        {
            VgmChip.GameBoyDmg => register switch
            {
                <= 0x16 => (ushort)(0xFF10 + register),
                >= 0x20 and <= 0x2F => (ushort)(0xFF10 + register),
                _ => throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"VGM file '{Path.GetFileName(path)}' contains unsupported Game Boy DMG register 0x{register:X2}."),
            },
            VgmChip.Nes2A03 => register switch
            {
                <= 0x0F => (ushort)(0x4000 + register),
                >= 0x10 and <= 0x13 => (ushort)(0x4000 + register),
                0x15 or 0x17 => (ushort)(0x4000 + register),
                _ => throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"VGM file '{Path.GetFileName(path)}' contains unsupported NES 2A03 register 0x{register:X2}."),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(chip), chip, null),
        };
    }

    private static void ReadDataBlock(
        byte[] bytes,
        ref int position,
        int commandOffset,
        string path,
        VgmChip requestedChip,
        List<VgmDpcmMemoryBlock> dpcmBlocks,
        ref int nesDpcmDataBankOffset,
        DacReader dac)
    {
        RequireBytes(bytes, position, 6, commandOffset, path);
        if (bytes[position++] != 0x66)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' has malformed data block at 0x{commandOffset:X}: missing 0x66 marker.");
        }

        var type = bytes[position++];
        var size = ReadUInt32(bytes, position);
        position += 4;
        if (size > bytes.Length - position)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' has data block at 0x{commandOffset:X} that extends past the end of the file.");
        }

        if (requestedChip == VgmChip.Ym2612 && type == 0)
            dac.Append(bytes.AsSpan(position, (int)size));

        if (requestedChip == VgmChip.Nes2A03)
        {
            ReadNesDpcmDataBlock(bytes, position, type, (int)size, commandOffset, path, dpcmBlocks, ref nesDpcmDataBankOffset);
        }

        position += (int)size;
    }

    private static void ReadNesDpcmDataBlock(
        byte[] bytes,
        int position,
        byte type,
        int size,
        int commandOffset,
        string path,
        List<VgmDpcmMemoryBlock> dpcmBlocks,
        ref int nesDpcmDataBankOffset)
    {
        switch (type)
        {
            case 0x07:
                {
                    if (size == 0)
                    {
                        return;
                    }

                    var address = checked(0xC000 + nesDpcmDataBankOffset);
                    if (address > ushort.MaxValue || address + size > 0x10000)
                    {
                        throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"VGM file '{Path.GetFileName(path)}' has NES DPCM data at 0x{commandOffset:X} that exceeds the 64 KiB CPU address range.");
                    }

                    var data = new byte[size];
                    Array.Copy(bytes, position, data, 0, size);
                    dpcmBlocks.Add(new VgmDpcmMemoryBlock((ushort)address, data));
                    nesDpcmDataBankOffset = checked(nesDpcmDataBankOffset + size);
                    break;
                }
            case 0xC2:
                {
                    if (size < 2)
                    {
                        throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' has malformed NES APU RAM data block at 0x{commandOffset:X}: missing start address.");
                    }

                    var dataSize = size - 2;
                    if (dataSize == 0)
                    {
                        return;
                    }

                    var rawAddress = (ushort)(bytes[position] | (bytes[position + 1] << 8));
                    // NES C2 RAM-write blocks address the APU's 16 KiB DPCM window either with
                    // absolute CPU addresses ($C000..$FFFF), as the shipped NES VGM assets do, or
                    // with offsets 0..$3FFF; both land in $C000..$FFFF.
                    var address = rawAddress < 0x4000
                        ? checked((ushort)(0xC000 + rawAddress))
                        : rawAddress;
                    var data = new byte[dataSize];
                    Array.Copy(bytes, position + 2, data, 0, dataSize);
                    dpcmBlocks.Add(new VgmDpcmMemoryBlock(address, data));
                    break;
                }
        }
    }

    private static VgmFrameStream BuildStream(
        VgmChip chip,
        int chipClockHz,
        uint totalSamples,
        int loopFrame,
        SortedDictionary<int, List<VgmRegisterWrite>> frames,
        IReadOnlyList<VgmDpcmMemoryBlock> dpcmBlocks)
    {
        var frameList = frames
            .Select(pair => new VgmFrame(pair.Key, pair.Value))
            .ToArray();
        var durationFrames = Math.Max(SampleToFrame(totalSamples), frameList.Length == 0 ? 1 : frameList[^1].Index + 1);
        return new VgmFrameStream(chip, chipClockHz, FrameRate, durationFrames, loopFrame, frameList, dpcmBlocks.ToArray());
    }

    private static int SampleToFrame(long samples)
    {
        var frame = checked((samples * FrameRate + SampleRate / 2) / SampleRate);
        if (frame > int.MaxValue)
        {
            throw new InternalCompilerError("VGM stream duration exceeds the frame stream limit.");
        }

        return (int)frame;
    }

    private static uint ReadUInt32(byte[] bytes, int offset)
    {
        if (offset + 4 > bytes.Length)
        {
            return 0;
        }

        return (uint)(bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24));
    }

    private static ushort ReadUInt16(byte[] bytes, ref int position, int commandOffset, string path)
    {
        RequireBytes(bytes, position, 2, commandOffset, path);
        var result = (ushort)(bytes[position] | (bytes[position + 1] << 8));
        position += 2;
        return result;
    }

    private static void RequireBytes(byte[] bytes, int position, int count, int commandOffset, string path)
    {
        if (position + count > bytes.Length)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"VGM file '{Path.GetFileName(path)}' command at 0x{commandOffset:X} extends past the end of the file.");
        }
    }

    private static CompilerDiagnosticException UnsupportedCommand(byte command, int offset, string path, VgmChip chip) =>
        ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"VGM file '{Path.GetFileName(path)}' contains unsupported VGM command 0x{command:X2} at 0x{offset:X} for {ChipName(chip)} import.");

    // Where the VGM header states each chip's clock.
    private static int ClockOffset(VgmChip chip) => chip switch
    {
        VgmChip.GameBoyDmg => 0x80,
        VgmChip.Nes2A03 => 0x84,
        VgmChip.Sn76489 => 0x0C,
        VgmChip.Ym2612 => 0x2C,
        _ => throw new ArgumentOutOfRangeException(nameof(chip), chip, null),
    };

    public static string ChipName(VgmChip chip)
    {
        return chip switch
        {
            VgmChip.GameBoyDmg => "Game Boy DMG",
            VgmChip.Nes2A03 => "NES 2A03",
            VgmChip.Sn76489 => "SN76489 PSG",
            VgmChip.Ym2612 => "YM2612",
            _ => chip.ToString(),
        };
    }
}
