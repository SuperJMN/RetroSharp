namespace RetroSharp.TestSupport;

// SN76489 VGM files: one frame (735 samples at 44.1 kHz) per entry, with an optional loop.
internal static class PsgVgm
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
