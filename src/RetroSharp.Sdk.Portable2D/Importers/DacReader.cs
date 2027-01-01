namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

// The VGM holds each value until the next write. Measure both the audio
// and video clocks from the origin to preserve the fractional phase.
internal sealed class DacReader(string path)
{
    private const int Rate = VgmFrameStream.DacRate;
    private readonly List<byte> pcmData = [];
    private readonly Dictionary<int, byte[]> frames = [];
    private int position;
    private byte level = 128;
    private long next;

    public void Append(ReadOnlySpan<byte> bytes) => pcmData.AddRange(bytes);

    public void Seek(uint offset)
    {
        if (offset > pcmData.Count) throw InvalidOffset();
        position = (int)offset;
    }

    public void Play(long sample)
    {
        if (position >= pcmData.Count) throw InvalidOffset();
        Write(sample, pcmData[position++]);
    }

    private Exception InvalidOffset() => ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid,
        "YM2612 DAC playback runs outside the PCM data.");

    public void Write(long sample, byte value)
    {
        var end = (sample * Rate + 44_099) / 44_100;
        if (level != 128)
        {
            while (next < end)
            {
                // Bound expansion of malformed logs containing very long waits.
                if (next >= 16 * 1024 * 1024)
                    throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, "YM2612 DAC timeline exceeds 16 MiB.");
                var index = (int)(next * 60 / Rate);
                if (!frames.TryGetValue(index, out var buffer))
                {
                    frames[index] = buffer = new byte[VgmFrameStream.DacFrameLength(index)];
                    Array.Fill(buffer, (byte)128);
                }
                var start = (int)next - VgmFrameStream.DacFrameStart(index);
                var count = (int)Math.Min(end - next, buffer.Length - start);
                buffer.AsSpan(start, count).Fill(level);
                next += count;
            }
        }
        next = end;
        level = value;
    }

    public VgmFrameStream Finish(VgmFrameStream stream, long samples)
    {
        Write(Math.Max(samples, stream.DurationFrames * 735L), 128);
        return frames.Count == 0 ? stream : stream with
        {
            DacFrames = frames,
            DurationFrames = Math.Max(stream.DurationFrames, frames.Keys.Max() + 1),
        };
    }
}
