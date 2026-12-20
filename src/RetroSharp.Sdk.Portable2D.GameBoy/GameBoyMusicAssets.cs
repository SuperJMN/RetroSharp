namespace RetroSharp.Sdk.Portable2D.GameBoy;

using System.Numerics;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal sealed record GameBoyCompiledMusicAsset(string Name, byte[] Data);

// ChannelMask: bit 0-3 = channel 1-4, set for each channel the effect starts a note on.
internal sealed record GameBoyCompiledSoundEffectAsset(string Name, byte[] Data, byte ChannelMask);

internal static class GameBoyMusicAssetCompiler
{
    private const byte ApuTraceMarker = 0x02;
    private const int ApuTraceHeaderLength = 5;
    private const int BankSize = 0x4000;
    private const int MaximumRunWrites = 0x0F;

    internal static GameBoyCompiledMusicAsset CompileLog(string name, string path, VgmFrameStream log) =>
        TryCompileLog(name, path, log)
        ?? throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"Game Boy music log '{Path.GetFileName(path)}' must contain at least one event.");

    internal static GameBoyCompiledMusicAsset? TryCompileLog(string name, string path, VgmFrameStream log)
    {
        var frameGroups = KeptWritesByFrame(log);
        if (frameGroups.Count == 0)
        {
            return null;
        }

        var loopGroupIndex = frameGroups.FindIndex(group => group.Frame >= log.LoopFrame);
        if (loopGroupIndex < 0)
        {
            loopGroupIndex = 0;
        }

        // Group-pool layout: identical per-frame group bodies are pooled once and referenced from an
        // order stream of (bodyOffset, waitAfter) entries; musical repetition makes most frames reuse a
        // handful of bodies.
        //
        //   [0]    marker 0x02
        //   [1..2] orderStartOffset (u16, from data start)
        //   [3..4] loopOrderOffset  (u16, from data start)
        //   [5..]  pool: concatenated unique group bodies (runs ended by a zero byte, see BuildApuTraceGroupBody)
        //   order: { bodyOffsetLo, bodyOffsetHi, waitAfter } per frame, bodyOffset 0 = loop end
        //
        // A banked asset starts a bank, so the data's 16 KiB boundaries are its banks' ends: no body
        // straddles one, so the runtime reads a body without a bank check per byte (#4509).
        var pool = new List<byte>();
        var bodyOffsets = new Dictionary<string, int>();
        var orderEntries = new List<(int BodyOffset, byte Wait)>(frameGroups.Count);

        var durationFrame = log.DurationFrames;
        for (var i = 0; i < frameGroups.Count; i++)
        {
            var body = BuildApuTraceGroupBody(path, frameGroups[i]);
            var key = Convert.ToHexString(body);
            if (!bodyOffsets.TryGetValue(key, out var bodyOffset))
            {
                bodyOffset = ApuTraceHeaderLength + pool.Count;
                var bankRoom = BankSize - bodyOffset % BankSize;
                if (body.Length > bankRoom)
                {
                    pool.AddRange(new byte[bankRoom]);
                    bodyOffset += bankRoom;
                }

                if (bodyOffset > ushort.MaxValue)
                {
                    throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, $"Game Boy music log '{Path.GetFileName(path)}' pool exceeds the 32 KiB ROM-only music runtime limit.");
                }

                bodyOffsets[key] = bodyOffset;
                pool.AddRange(body);
            }

            var nextFrame = i + 1 < frameGroups.Count ? frameGroups[i + 1].Frame : durationFrame;
            orderEntries.Add((
                bodyOffset,
                AssetValueValidation.CheckedFrameDelta(
                    path,
                    frameGroups[i].Frame,
                    nextFrame,
                    "Game Boy music log contains an inter-frame delay longer than 255 frames; split the capture or add compression/banked ROM support first.")));
        }

        var orderStartOffset = ApuTraceHeaderLength + pool.Count;
        var loopOrderOffset = orderStartOffset + loopGroupIndex * 3;
        if (orderStartOffset + orderEntries.Count * 3 + 3 > ushort.MaxValue)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, $"Game Boy music log '{Path.GetFileName(path)}' order stream exceeds the 32 KiB ROM-only music runtime limit.");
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
        foreach (var (bodyOffset, wait) in orderEntries)
        {
            data.Add((byte)(bodyOffset & 0xFF));
            data.Add((byte)(bodyOffset >> 8));
            data.Add(wait);
        }

        // Loop sentinel: a body offset of 0 points at the header marker, never a real body.
        data.Add(0);
        data.Add(0);
        data.Add(0);
        return new GameBoyCompiledMusicAsset(name, data.ToArray());
    }

    // A body is a list of runs ended by a zero byte: a header, the run's channel bits in its high nibble and its count
    // (1-15) in its low one, then count (register offset, value) pairs. A run's writes belong to one channel (bit 0-3 =
    // channel 1-4, wave RAM with channel 3), whose ownership the runtime tests once per run, or are global (bits 0:
    // NR50-NR52). Each channel's writes keep their order and each
    // global write keeps its place; between two global writes, each channel's writes make one run, so only the order
    // between independent channels within the frame changes.
    private static byte[] BuildApuTraceGroupBody(string path, ApuTraceFrameGroup group)
    {
        var runs = new List<(byte Bits, List<VgmRegisterWrite> Writes)>();
        var channelWrites = Enumerable.Range(0, 4).Select(_ => new List<VgmRegisterWrite>()).ToArray();
        foreach (var write in group.Events)
        {
            var bits = ChannelBits(write.Address);
            if (bits != 0)
            {
                channelWrites[BitOperations.Log2(bits)].Add(write);
                continue;
            }

            AddChannelRuns(runs, channelWrites);
            if (runs is [.., (0, var globalWrites)])
            {
                globalWrites.Add(write);
            }
            else
            {
                runs.Add((0, [write]));
            }
        }

        AddChannelRuns(runs, channelWrites);
        var body = new List<byte>(1 + group.Events.Count * 2 + runs.Count);
        foreach (var (bits, writes) in runs)
        {
            foreach (var chunk in writes.Chunk(MaximumRunWrites))
            {
                body.Add((byte)(bits << 4 | chunk.Length));
                foreach (var write in chunk)
                {
                    body.Add((byte)(write.Address & 0xFF));
                    body.Add(write.Value);
                }
            }
        }

        body.Add(0);
        if (body.Count > BankSize)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceLimitExceeded, $"Game Boy music log '{Path.GetFileName(path)}' writes more registers in one frame than one 16 KiB ROM bank holds.");
        }

        return body.ToArray();
    }

    private static void AddChannelRuns(List<(byte Bits, List<VgmRegisterWrite> Writes)> runs, List<VgmRegisterWrite>[] channelWrites)
    {
        for (var channel = 0; channel < channelWrites.Length; channel++)
        {
            if (channelWrites[channel].Count > 0)
            {
                runs.Add(((byte)(1 << channel), [.. channelWrites[channel]]));
                channelWrites[channel].Clear();
            }
        }
    }

    // The bit of the channel an APU register belongs to: bit 0-3 for channel 1-4, the wave RAM with channel 3, and 0
    // for NR50-NR52 and the unused registers after them.
    internal static byte ChannelBits(ushort address) => address switch
    {
        < 0xFF15 => 0x01,
        < 0xFF1A => 0x02,
        < 0xFF1F => 0x04,
        < 0xFF24 => 0x08,
        >= 0xFF30 => 0x04,
        _ => 0,
    };

    // Each frame's writes, without a write that repeats the value its register already holds (unless the
    // write itself acts, such as a trigger), and only the frames left with a write. The loop starts from
    // the state the song had at its start, so the writes are compared afresh from the loop frame on.
    private static List<ApuTraceFrameGroup> KeptWritesByFrame(VgmFrameStream log)
    {
        var groups = new List<ApuTraceFrameGroup>();
        var lastValues = new Dictionary<ushort, byte>();
        var loopReached = false;
        foreach (var frame in log.Frames)
        {
            if (!loopReached && frame.Index >= log.LoopFrame)
            {
                lastValues.Clear();
                loopReached = true;
            }

            var writes = new List<VgmRegisterWrite>(frame.Writes.Count);
            foreach (var write in frame.Writes)
            {
                if (!IsSideEffectfulApuWrite(write.Address, write.Value) &&
                    lastValues.TryGetValue(write.Address, out var lastValue) &&
                    lastValue == write.Value)
                {
                    continue;
                }

                lastValues[write.Address] = write.Value;
                writes.Add(write);
            }

            if (writes.Count > 0)
            {
                groups.Add(new ApuTraceFrameGroup(frame.Index, writes));
            }
        }

        return groups;
    }

    private static bool IsSideEffectfulApuWrite(ushort address, byte value)
    {
        if (address == 0xFF26)
        {
            return true;
        }

        return IsNoteStart(address, value);
    }

    // A channel sounds only once its NRx4 is written with the trigger bit; every other write only sets it up.
    internal static bool IsNoteStart(ushort address, byte value) =>
        (value & 0x80) != 0 && address is 0xFF14 or 0xFF19 or 0xFF1E or 0xFF23;

    private sealed record ApuTraceFrameGroup(int Frame, IReadOnlyList<VgmRegisterWrite> Events);
}

// Game Boy SFX retain their complete authored DMG APU trace. A standalone fanfare can therefore use
// every channel, global routing/power state, and wave RAM. Over active BGM an effect owns only the
// channels its trace starts a note on (a write to NR14/NR24/NR34/NR44 with the trigger bit), which
// ChannelMask records; the runtime drops its other writes so the music keeps those channels.
internal static class GameBoySoundEffectAssetCompiler
{
    internal static void RequireVgm(string path)
    {
        if (!VgmImporter.IsVgm(path))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"Game Boy SFX asset '{Path.GetFileName(path)}' must use VGM/VGZ input.");
        }
    }

    internal static GameBoyCompiledSoundEffectAsset CompileLog(string name, string path, VgmFrameStream log) =>
        TryCompileLog(name, path, log)
        ?? throw ResourceFiles.Error(
            path,
            DiagnosticCodes.ResourceContentInvalid,
            $"Game Boy SFX asset '{Path.GetFileName(path)}' starts no note: it must write NR14, NR24, NR34 or NR44 with the trigger bit (bit 7) at least once.");

    internal static GameBoyCompiledSoundEffectAsset? TryCompileLog(string name, string path, VgmFrameStream log)
    {
        var channelMask = StartedChannels(log.Frames);
        if (channelMask == 0)
        {
            return null;
        }

        var asset = GameBoyMusicAssetCompiler.CompileLog(name, path, log);
        return new GameBoyCompiledSoundEffectAsset(name, asset.Data, channelMask);
    }

    private static byte StartedChannels(IReadOnlyList<VgmFrame> frames)
    {
        byte mask = 0;
        foreach (var write in frames.SelectMany(frame => frame.Writes))
        {
            if (GameBoyMusicAssetCompiler.IsNoteStart(write.Address, write.Value))
            {
                mask |= GameBoyMusicAssetCompiler.ChannelBits(write.Address);
            }
        }

        return mask;
    }
}
