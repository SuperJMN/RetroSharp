namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed record NesCompiledMusicAsset(
    string Name,
    byte[] Data,
    int OrderStartOffset,
    int LoopOrderOffset,
    IReadOnlyList<NesApuTraceOrderEntry> OrderEntries,
    IReadOnlyList<NesDpcmSampleBlock> DpcmBlocks,
    VgmFrameStream SourceStream,
    string SourcePath);

internal sealed record NesCompiledSoundEffectAsset(
    string Name,
    byte[] Data,
    int LingerFrames,
    byte ChannelMask,
    IReadOnlyList<NesDpcmSampleBlock> DpcmBlocks)
{
    internal SourceSpan Span { get; init; }
}

internal readonly record struct NesApuTraceOrderEntry(int BodyOffset, byte Wait);

internal readonly record struct NesDpcmSampleBlock(ushort SourceAddress, byte[] Data);

internal static class NesMusicAssetCompiler
{
    private const byte ApuTraceMarker = 0x03;
    private const int ApuTraceHeaderLength = 5;
    private const ushort DpcmSampleStartAddress = 0xC000;
    private const ushort DpcmVectorStartAddress = 0xFFFA;
    private static readonly ushort[] Pulse1StateRegisters = [0x4000, 0x4001, 0x4002];
    private static readonly ushort[] Pulse2StateRegisters = [0x4004, 0x4005, 0x4006];
    private static readonly ushort[] TriangleStateRegisters = [0x4008, 0x4009, 0x400A];
    private static readonly ushort[] NoiseStateRegisters = [0x400C, 0x400D, 0x400E];
    private static readonly ushort[] DpcmStateRegisters = [0x4010, 0x4011, 0x4012, 0x4013];
    private static readonly ushort[] NoStateRegisters = [];

    /// <summary>A 2A03 VGM/VGZ log, packed into the stream the NES music player plays.</summary>
    internal static NesCompiledMusicAsset CompileStream(string name, string path, VgmFrameStream stream) =>
        TryCompileStream(name, path, stream)
        ?? throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, "NES VGM trace must contain at least one supported 2A03 register write.");

    internal static NesCompiledMusicAsset? TryCompileStream(string name, string path, VgmFrameStream stream) =>
        TryCompileVgmTrace(name, path, AsPlayed(stream), triggerHydrationMask: 0);

    /// <summary>
    /// A 2A03 VGM log as the NES plays it, music or effect: every <c>$4017</c> write keeps the frame IRQ
    /// inhibited (bit 6) and every <c>$4010</c> write the DMC IRQ off (bit 7), since an MMC3 program runs with
    /// interrupts enabled and only the mapper may raise one. Neither bit changes the sound. A log that sets up no
    /// sample starts none (bit 4 of <c>$4015</c>): the DMC would fetch whatever lies at <c>$C000</c>, and a fetch can
    /// corrupt a pad read, which a program without samples does not guard.
    /// </summary>
    internal static VgmFrameStream AsPlayed(VgmFrameStream stream)
    {
        var channels = HasConfiguredDpcmTrigger(stream.Frames) ? 0xFF : 0xEF;
        return stream with
        {
            Frames = stream.Frames
                .Select(frame => frame with { Writes = frame.Writes.Select(write => AsPlayed(write, channels)).ToArray() })
                .ToArray(),
        };
    }

    private static VgmRegisterWrite AsPlayed(VgmRegisterWrite write, int channels) => write.Address switch
    {
        0x4017 => write with { Value = (byte)(write.Value | 0x40) },
        0x4010 => write with { Value = (byte)(write.Value & 0x7F) },
        0x4015 => write with { Value = (byte)(write.Value & channels) },
        _ => write,
    };

    internal static bool HasConfiguredDpcmTrigger(IReadOnlyList<VgmFrame> frames)
    {
        var addressConfigured = false;
        var lengthConfigured = false;
        foreach (var write in frames.SelectMany(frame => frame.Writes))
        {
            addressConfigured |= write.Address == 0x4012;
            lengthConfigured |= write.Address == 0x4013;
            if (write.Address == 0x4015 &&
                (write.Value & 0x10) != 0 &&
                addressConfigured &&
                lengthConfigured)
            {
                return true;
            }
        }

        return false;
    }

    internal static NesCompiledMusicAsset WithTriggerHydration(NesCompiledMusicAsset asset, byte channelMask) =>
        channelMask == 0
            ? asset
            : TryCompileVgmTrace(asset.Name, asset.SourcePath, asset.SourceStream, channelMask)
              ?? throw ResourceFiles.Error(asset.SourcePath, DiagnosticCodes.ResourceContentInvalid, "NES VGM trace must contain at least one supported 2A03 register write.");

    private static NesCompiledMusicAsset? TryCompileVgmTrace(string name, string path, VgmFrameStream stream, byte triggerHydrationMask)
    {
        var frames = OptimizeFrameWrites(stream.Frames, stream.LoopFrame, triggerHydrationMask);
        if (frames.Count == 0)
        {
            return null;
        }

        var loopGroupIndex = stream.LoopFrame <= 0
            ? 0
            : frames.FindIndex(group => group.Index >= stream.LoopFrame);
        if (loopGroupIndex < 0)
        {
            loopGroupIndex = 0;
        }

        var pool = new List<byte>();
        var bodyOffsets = new Dictionary<string, int>();
        var orderEntries = new List<NesApuTraceOrderEntry>(frames.Count);
        for (var i = 0; i < frames.Count; i++)
        {
            var body = BuildApuTraceGroupBody(path, frames[i]);
            var key = Convert.ToHexString(body);
            if (!bodyOffsets.TryGetValue(key, out var bodyOffset))
            {
                bodyOffset = ApuTraceHeaderLength + pool.Count;
                if (bodyOffset > ushort.MaxValue)
                {
                    throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, "NES VGM trace pool exceeds the 64 KiB pointer range.");
                }

                bodyOffsets[key] = bodyOffset;
                pool.AddRange(body);
            }

            var nextFrame = i + 1 < frames.Count ? frames[i + 1].Index : stream.DurationFrames;
            orderEntries.Add(new NesApuTraceOrderEntry(
                bodyOffset,
                AssetValueValidation.CheckedFrameDelta(
                    path,
                    frames[i].Index,
                    nextFrame,
                    "NES VGM trace contains an inter-frame delay longer than 255 frames.")));
        }

        var orderStartOffset = ApuTraceHeaderLength + pool.Count;
        var loopOrderOffset = orderStartOffset + loopGroupIndex * 3;
        if (orderStartOffset + orderEntries.Count * 3 + 3 > ushort.MaxValue)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, "NES VGM trace order stream exceeds the 64 KiB pointer range.");
        }

        var data = new List<byte>(ApuTraceHeaderLength + pool.Count + orderEntries.Count * 3 + 3)
        {
            ApuTraceMarker,
            (byte)(orderStartOffset & 0xFF),
            (byte)(orderStartOffset >> 8),
            (byte)(loopOrderOffset & 0xFF),
            (byte)(loopOrderOffset >> 8),
        };
        data.AddRange(pool);
        foreach (var entry in orderEntries)
        {
            data.Add((byte)(entry.BodyOffset & 0xFF));
            data.Add((byte)(entry.BodyOffset >> 8));
            data.Add(entry.Wait);
        }

        data.Add(0);
        data.Add(0);
        data.Add(0);
        return new NesCompiledMusicAsset(
            name,
            data.ToArray(),
            orderStartOffset,
            loopOrderOffset,
            orderEntries,
            CompileDpcmBlocks(path, stream.DpcmBlocks, frames),
            stream,
            path);
    }

    private static List<VgmFrame> OptimizeFrameWrites(
        IReadOnlyList<VgmFrame> frames,
        int loopFrame,
        byte triggerHydrationMask)
    {
        var result = new List<VgmFrame>(frames.Count);
        var lastValues = new Dictionary<ushort, byte>();
        var sourceValues = new Dictionary<ushort, byte>();
        var loopCacheReset = loopFrame <= 0;
        foreach (var frame in frames)
        {
            if (!loopCacheReset && frame.Index >= loopFrame)
            {
                lastValues.Clear();
                loopCacheReset = true;
            }

            var optimizedWrites = new List<VgmRegisterWrite>(frame.Writes.Count);
            var emittedSinceTrigger = new HashSet<ushort>();
            for (var i = 0; i < frame.Writes.Count; i++)
            {
                var write = frame.Writes[i];
                var triggerStateRegisters = StateRegistersForTrigger(write, triggerHydrationMask);
                foreach (var register in triggerStateRegisters)
                {
                    if (emittedSinceTrigger.Contains(register) ||
                        !sourceValues.TryGetValue(register, out var value))
                    {
                        continue;
                    }

                    optimizedWrites.Add(new VgmRegisterWrite(register, value));
                    lastValues[register] = value;
                }

                sourceValues[write.Address] = write.Value;
                if (IsNesApuTriggerRegister(write.Address))
                {
                    optimizedWrites.Add(write);
                    lastValues[write.Address] = write.Value;
                    emittedSinceTrigger.ExceptWith(triggerStateRegisters);
                    continue;
                }

                if (!IsLastWriteToRegisterInFrame(frame.Writes, i))
                {
                    continue;
                }

                if (lastValues.TryGetValue(write.Address, out var previousValue) &&
                    previousValue == write.Value)
                {
                    continue;
                }

                lastValues[write.Address] = write.Value;
                optimizedWrites.Add(write);
                emittedSinceTrigger.Add(write.Address);
            }

            if (optimizedWrites.Count > 0)
            {
                result.Add(new VgmFrame(frame.Index, optimizedWrites));
            }
        }

        return result;
    }

    private static IReadOnlyList<ushort> StateRegistersForTrigger(VgmRegisterWrite write, byte channelMask)
    {
        return write.Address switch
        {
            0x4003 when (channelMask & 0x01) != 0 => Pulse1StateRegisters,
            0x4007 when (channelMask & 0x02) != 0 => Pulse2StateRegisters,
            0x400B when (channelMask & 0x04) != 0 => TriangleStateRegisters,
            0x400F when (channelMask & 0x08) != 0 => NoiseStateRegisters,
            0x4015 when (channelMask & 0x10) != 0 && (write.Value & 0x10) != 0 => DpcmStateRegisters,
            _ => NoStateRegisters,
        };
    }

    private static bool IsLastWriteToRegisterInFrame(IReadOnlyList<VgmRegisterWrite> writes, int index)
    {
        var address = writes[index].Address;
        for (var i = index + 1; i < writes.Count; i++)
        {
            if (writes[i].Address == address)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsNesApuTriggerRegister(ushort address)
    {
        return IsToneLengthRegister(address) || address == 0x4015;
    }

    // A write to a tone voice's length register starts its note; every other write only sets it up.
    internal static bool IsToneLengthRegister(ushort address)
    {
        return address is 0x4003 or 0x4007 or 0x400B or 0x400F;
    }

    internal static IReadOnlyList<NesDpcmSampleBlock> CompileDpcmBlocks(string path, IReadOnlyList<VgmDpcmMemoryBlock> blocks, IReadOnlyList<VgmFrame> frames)
    {
        var ranges = DpcmSampleRanges(frames);
        if (ranges.Count == 0)
        {
            return [];
        }

        var dpcmBlocks = new List<NesDpcmSampleBlock>(ranges.Count);
        foreach (var (startAddress, endAddress) in ranges)
        {
            if (startAddress < DpcmSampleStartAddress || endAddress > DpcmVectorStartAddress)
            {
                throw ResourceFiles.Error(
                    path,
                    DiagnosticCodes.ResourceContentInvalid,
                    $"NES DPCM sample range ${startAddress:X4}-${endAddress - 1:X4} must fit in PRG ROM between $C000 and $FFF9.");
            }

            var data = ReadDpcmRange(path, blocks, startAddress, endAddress);
            dpcmBlocks.Add(new NesDpcmSampleBlock((ushort)startAddress, data));
        }

        return dpcmBlocks;
    }

    private static List<(int StartAddress, int EndAddress)> DpcmSampleRanges(IReadOnlyList<VgmFrame> frames)
    {
        var ranges = new List<(int StartAddress, int EndAddress)>();
        var addressRegister = 0;
        var lengthRegister = 0;
        var addressConfigured = false;
        var lengthConfigured = false;
        foreach (var frame in frames)
        {
            foreach (var write in frame.Writes)
            {
                switch (write.Address)
                {
                    case 0x4012:
                        addressRegister = write.Value;
                        addressConfigured = true;
                        break;
                    case 0x4013:
                        lengthRegister = write.Value;
                        lengthConfigured = true;
                        break;
                    case 0x4015 when (write.Value & 0x10) != 0 && addressConfigured && lengthConfigured:
                        {
                            var startAddress = DpcmSampleStartAddress + addressRegister * 64;
                            var byteCount = lengthRegister * 16 + 1;
                            ranges.Add((startAddress, startAddress + byteCount));
                            break;
                        }
                }
            }
        }

        if (ranges.Count == 0)
        {
            return ranges;
        }

        ranges.Sort((left, right) => left.StartAddress.CompareTo(right.StartAddress));
        var merged = new List<(int StartAddress, int EndAddress)>();
        foreach (var range in ranges)
        {
            if (merged.Count == 0 || range.StartAddress > merged[^1].EndAddress)
            {
                merged.Add(range);
            }
            else
            {
                var previous = merged[^1];
                merged[^1] = (previous.StartAddress, Math.Max(previous.EndAddress, range.EndAddress));
            }
        }

        return merged;
    }

    private static byte[] ReadDpcmRange(string path, IReadOnlyList<VgmDpcmMemoryBlock> blocks, int startAddress, int endAddress)
    {
        var data = new byte[endAddress - startAddress];
        var written = new bool[data.Length];
        foreach (var block in blocks)
        {
            var blockStart = block.Address;
            var blockEnd = blockStart + block.Data.Length;
            var copyStart = Math.Max(startAddress, blockStart);
            var copyEnd = Math.Min(endAddress, blockEnd);
            if (copyStart >= copyEnd)
            {
                continue;
            }

            Array.Copy(block.Data, copyStart - blockStart, data, copyStart - startAddress, copyEnd - copyStart);
            Array.Fill(written, true, copyStart - startAddress, copyEnd - copyStart);
        }

        if (written.Any(isWritten => !isWritten))
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"NES DPCM sample range ${startAddress:X4}-${endAddress - 1:X4} is not covered by VGM DPCM data blocks.");
        }

        return data;
    }

    private static byte[] BuildApuTraceGroupBody(string path, VgmFrame frame)
    {
        if (frame.Writes.Count > byte.MaxValue)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, "NES VGM trace contains more than 255 register writes in one frame.");
        }

        var body = new List<byte>(1 + frame.Writes.Count * 2)
        {
            (byte)frame.Writes.Count,
        };
        foreach (var write in frame.Writes)
        {
            if (write.Address is < 0x4000 or > 0x4017)
            {
                throw new InternalCompilerError($"NES VGM trace event address {write.Address:X4} reached the NES music compiler; the VGM importer admits only 2A03 registers.");
            }

            body.Add((byte)(write.Address - 0x4000));
            body.Add(write.Value);
        }

        return body.ToArray();
    }

}

// NES SFX are compiled as compact per-frame APU traces: one body group per frame
// ([count, (registerOffset, value)*count]), gap frames encoded as an empty [0] group, and a single
// 0xFF sentinel byte to stop playback. The owned voices' writes ($4000-$4013) are retained
// together with channel-enable and frame-counter writes ($4015/$4017). The channel mask
// records exactly which voices the effect sounds so the runtime can grant those voices to the SFX
// without pausing the BGM sequencer or disturbing its other channels. A tone voice sounds only once
// its length register ($4003/$4007/$400B/$400F) is written, so a voice the trace merely sets up, as
// an emulator log's start-up writes do, stays with the BGM and its writes are dropped.
// After the last register frame the runtime lingers (still owning the affected channels) for
// LingerFrames so the sound rings out fully, matching the source effect's length without storing an
// empty body per ring frame.
internal static class NesSoundEffectAssetCompiler
{
    private const byte EndOfEffectMarker = 0xFF;

    // Fallback ring-out length (frames) when the source trace has no explicit note-off ($4015 write
    // that clears every channel used by the effect) to derive the effect length from.
    private const int DefaultLingerFrames = 24;

    internal static void RequireVgm(string path)
    {
        if (!VgmImporter.IsVgm(path))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"NES SFX asset '{Path.GetFileName(path)}' must use VGM/VGZ input.");
        }
    }

    internal static NesCompiledSoundEffectAsset CompileStream(string name, string path, VgmFrameStream stream) =>
        TryCompileStream(name, path, stream)
        ?? throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, "NES SFX VGM trace must start at least one pulse, triangle, or noise note ($4003/$4007/$400B/$400F) or DMC sample.");

    internal static NesCompiledSoundEffectAsset? TryCompileStream(string name, string path, VgmFrameStream rawStream)
    {
        var stream = NesMusicAssetCompiler.AsPlayed(rawStream);
        var channelMask = SfxChannelMask(stream.Frames, out var lastSoundFrame);
        if (lastSoundFrame < 0)
        {
            return null;
        }

        var noteOffFrame = FindNoteOffFrame(stream.Frames, lastSoundFrame, channelMask);
        var lastFrame = noteOffFrame ?? lastSoundFrame;
        var frameWrites = CollectSfxFrameWrites(path, stream.Frames, lastFrame, channelMask);
        var data = new List<byte>();
        for (var frame = 0; frame <= lastFrame; frame++)
        {
            if (frameWrites.TryGetValue(frame, out var writes) && writes.Count > 0)
            {
                data.Add((byte)writes.Count);
                foreach (var write in writes)
                {
                    data.Add((byte)(write.Address - 0x4000));
                    data.Add(write.Value);
                }
            }
            else
            {
                data.Add(0);
            }
        }

        data.Add(EndOfEffectMarker);
        return new NesCompiledSoundEffectAsset(
            name,
            data.ToArray(),
            noteOffFrame.HasValue ? 0 : DefaultLingerFrames,
            channelMask,
            NesMusicAssetCompiler.CompileDpcmBlocks(path, stream.DpcmBlocks, stream.Frames));
    }

    private static byte SfxChannelMask(IReadOnlyList<VgmFrame> frames, out int lastSoundFrame)
    {
        byte mask = 0;
        byte triggered = 0;
        byte controlMuted = 0;
        lastSoundFrame = -1;
        var usesDpcm = NesMusicAssetCompiler.HasConfiguredDpcmTrigger(frames);
        foreach (var write in frames.SelectMany(frame => frame.Writes))
        {
            if (NesMusicAssetCompiler.IsToneLengthRegister(write.Address))
            {
                var bit = ToneChannelBit(write.Address);
                triggered |= bit;
                if ((controlMuted & bit) == 0)
                {
                    mask |= bit;
                }
            }
            else if (write.Address is 0x4000 or 0x4004 or 0x400C)
            {
                var bit = ToneChannelBit(write.Address);
                // Constant volume 0 (bit 4 set, volume nibble 0) mutes the voice; envelope mode or a
                // nonzero constant volume is audible once a length write has started the voice.
                if ((write.Value & 0x1F) == 0x10)
                {
                    controlMuted |= bit;
                }
                else
                {
                    controlMuted = (byte)(controlMuted & ~bit);
                    if ((triggered & bit) != 0)
                    {
                        mask |= bit;
                    }
                }
            }
            else if (write.Address == 0x4008)
            {
                if ((write.Value & 0x7F) == 0)
                {
                    controlMuted |= 0x04;
                }
                else
                {
                    controlMuted = (byte)(controlMuted & ~0x04);
                    if ((triggered & 0x04) != 0)
                    {
                        mask |= 0x04;
                    }
                }
            }
        }

        foreach (var frame in frames)
        {
            foreach (var write in frame.Writes)
            {
                if (write.Address is >= 0x4000 and <= 0x400F && (mask & ToneChannelBit(write.Address)) != 0)
                {
                    lastSoundFrame = Math.Max(lastSoundFrame, frame.Index);
                }
                else if (usesDpcm &&
                         (write.Address is >= 0x4010 and <= 0x4013 ||
                          write.Address == 0x4015 && (write.Value & 0x10) != 0))
                {
                    mask |= 0x10;
                    lastSoundFrame = Math.Max(lastSoundFrame, frame.Index);
                }
            }
        }

        return mask;
    }

    private static byte ToneChannelBit(ushort address) => checked((byte)(1 << ((address - 0x4000) / 4)));

    // Include the first authored channel-disable after the last tone/noise register write. It owns
    // the ring-out duration, so no synthetic linger is needed when it exists.
    private static int? FindNoteOffFrame(
        IReadOnlyList<VgmFrame> frames,
        int lastSoundFrame,
        byte channelMask)
    {
        foreach (var frame in frames)
        {
            if (frame.Index <= lastSoundFrame)
            {
                continue;
            }

            foreach (var write in frame.Writes)
            {
                if (write.Address == 0x4015 && (write.Value & channelMask) == 0)
                {
                    return frame.Index;
                }
            }
        }

        return null;
    }

    // Builds per-frame SFX write lists. Within a frame only the last write to each register is kept
    // (plus channel trigger writes); values unchanged since the previous emitted frame are dropped so
    // gap frames stay empty and the APU holds the running notes between updates.
    private static Dictionary<int, List<VgmRegisterWrite>> CollectSfxFrameWrites(
        string path,
        IReadOnlyList<VgmFrame> frames,
        int lastFrame,
        byte channelMask)
    {
        var result = new Dictionary<int, List<VgmRegisterWrite>>();
        var lastValues = new Dictionary<ushort, byte>();
        var dpcmAddressConfigured = false;
        var dpcmLengthConfigured = false;
        foreach (var frame in frames)
        {
            if (frame.Index > lastFrame)
            {
                break;
            }

            var kept = new List<VgmRegisterWrite>(frame.Writes.Count);
            for (var i = 0; i < frame.Writes.Count; i++)
            {
                var write = frame.Writes[i];
                if (!IsSfxRegister(write.Address, channelMask))
                {
                    continue;
                }

                dpcmAddressConfigured |= write.Address == 0x4012;
                dpcmLengthConfigured |= write.Address == 0x4013;

                if (!IsSfxTriggerRegister(write.Address) && !IsLastWriteToRegisterInFrame(frame.Writes, i))
                {
                    continue;
                }

                if (!IsSfxTriggerRegister(write.Address) &&
                    lastValues.TryGetValue(write.Address, out var previousValue) &&
                    previousValue == write.Value)
                {
                    continue;
                }

                var value = write.Address == 0x4015
                    ? checked((byte)(write.Value & (0x0F | (channelMask & 0x10))))
                    : write.Value;
                if (write.Address == 0x4015 && (!dpcmAddressConfigured || !dpcmLengthConfigured))
                {
                    value &= 0x0F;
                }
                lastValues[write.Address] = value;
                kept.Add(write with { Value = value });
            }

            if (kept.Count > 0)
            {
                if (kept.Count > byte.MaxValue - 1)
                {
                    throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, "NES SFX VGM frame contains too many APU register writes.");
                }

                result[frame.Index] = kept;
            }
        }

        return result;
    }

    private static bool IsLastWriteToRegisterInFrame(IReadOnlyList<VgmRegisterWrite> writes, int index)
    {
        var address = writes[index].Address;
        for (var i = index + 1; i < writes.Count; i++)
        {
            if (writes[i].Address == address)
            {
                return false;
            }
        }

        return true;
    }

    // Retain the owned 2A03 sound channels plus their global enable/frame-sequencer controls.
    private static bool IsSfxRegister(ushort address, byte channelMask)
    {
        return address is 0x4015 or 0x4017 ||
               address is >= 0x4000 and <= 0x400F && (channelMask & ToneChannelBit(address)) != 0 ||
               address is >= 0x4010 and <= 0x4013 && (channelMask & 0x10) != 0;
    }

    private static bool IsSfxTriggerRegister(ushort address)
    {
        return NesMusicAssetCompiler.IsToneLengthRegister(address) || address is 0x4015 or 0x4017;
    }
}
