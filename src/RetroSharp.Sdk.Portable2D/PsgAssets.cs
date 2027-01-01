namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Each Sega audio event stores one frame's write count, its writes (PSG bytes or
/// YM2612 port, register and value triples) and the wait in frames. <see cref="ChannelMask"/>
/// has a bit per channel (0-2 tone, 3 noise) the stream writes; <see cref="LoopEvent"/> is the index
/// of the event the stream continues at after its end, or null when it stops.
/// </summary>
public sealed record PsgAsset(
    string Symbol,
    string Name,
    IReadOnlyList<byte[]> Events,
    int? LoopEvent,
    byte ChannelMask,
    VgmFrameStream SourceStream);

/// <summary>The music and sound effect assets a program declares, by handle symbol.</summary>
public sealed class PsgAssets(string? fmPlatform = null)
{
    private readonly Dictionary<string, PsgAsset> music = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PsgAsset> soundEffects = new(StringComparer.Ordinal);

    internal bool HasFm => music.Values.Any(asset => asset.SourceStream.Chip == VgmChip.Ym2612);

    public IEnumerable<PsgAsset> Streams => music.Values.Concat(soundEffects.Values);

    internal PsgAsset MusicAsset(string symbol) =>
        music.TryGetValue(symbol, out var asset)
            ? asset
            : throw new InternalCompilerError($"PSG music asset '{symbol}' reached the audio emitter undeclared; the compiler rejects undeclared handles earlier.");

    internal PsgAsset SoundEffectAsset(string symbol) =>
        soundEffects.TryGetValue(symbol, out var asset)
            ? asset
            : throw new InternalCompilerError($"PSG SFX asset '{symbol}' reached the audio emitter undeclared; the compiler rejects undeclared handles earlier.");

    private readonly List<Diagnostic> warnings = [];

    /// <summary>What audio conversion lost or changed, one line per asset and loss.</summary>
    public IReadOnlyList<Diagnostic> Warnings => warnings;

    private static IReadOnlyList<string> Platforms => PlatformAssetPathResolver.AudioPlatforms("sms");

    public void AddMusic(SdkPluginMusicAssetResourceDeclaration declaration, string targetName, Func<string, string> pathOf)
    {
        var interpretation = declaration.Interpretation;
        if (music.ContainsKey(interpretation.HandleSymbol))
        {
            throw new InternalCompilerError($"Music asset '{interpretation.DisplayName}' is already declared.");
        }

        var declared = pathOf(declaration.ResolvedPath);
        if (fmPlatform != null && VgmImporter.IsVgm(declared) &&
            PlatformAssetPathResolver.TryResolveVariant(declared, fmPlatform, out var variant))
        {
            var stream = VgmImporter.Import(variant, VgmChip.Ym2612);
            music.Add(interpretation.HandleSymbol, PsgTraceCompiler.Compile(
                interpretation.HandleSymbol, interpretation.DisplayName, variant, stream, loops: true));
            return;
        }

        if (fmPlatform != null && VgmImporter.IsSpc(declared))
        {
            PsgAsset CompileFm(string path, VgmFrameStream stream) =>
                PsgTraceCompiler.Compile(interpretation.HandleSymbol, interpretation.DisplayName, path, stream, loops: true);
            music.Add(interpretation.HandleSymbol, VgmImporter.Load(
                [declared], VgmChip.Ym2612, interpretation.DisplayName, warnings, CompileFm, CompileFm));
            return;
        }

        PsgAsset Load(IReadOnlyList<string> candidates) => LoadAudio(
            candidates,
            interpretation.HandleSymbol,
            interpretation.DisplayName,
            loops: true);
        music.Add(
            interpretation.HandleSymbol,
            interpretation.SourceForm == SdkPluginMusicSourceForm.PortableEnvelope
                ? MusicEnvelope.Read(declared, Platforms, targetName, Load)
                : Load(Portable2DAudioLogs.MusicLogs(declaration, declared, targetName, Platforms)));
    }

    public void AddSoundEffect(SoundEffectAssetDeclaration declaration, string targetName, Func<string, string> pathOf)
    {
        var (symbol, name) = (declaration.Handle.Symbol, declaration.Handle.Name);
        if (soundEffects.ContainsKey(symbol))
        {
            throw new InternalCompilerError($"SFX asset '{name}' is already declared.");
        }

        var declared = pathOf(declaration.DeclaredPath);
        if (!VgmImporter.IsVgm(declared))
        {
            throw ResourceFiles.Error(declared, DiagnosticCodes.ResourceFileInvalid, $"{targetName} SFX asset '{name}' must use VGM/VGZ input.");
        }

        soundEffects.Add(
            symbol,
            LoadAudio(
                Portable2DAudioLogs.SoundEffectLogs(declaration, declared, targetName, Platforms),
                symbol,
                name,
                loops: false));
    }

    private PsgAsset LoadAudio(IReadOnlyList<string> candidates, string symbol, string name, bool loops) =>
        VgmImporter.Load(
            candidates,
            VgmChip.Sn76489,
            name,
            warnings,
            (path, stream) => PsgTraceCompiler.CompileAudible(symbol, name, path, stream, loops),
            (path, stream) => PsgTraceCompiler.TryCompileAudible(symbol, name, path, stream, loops));
}

/// <summary>
/// Compiles an SN76489 VGM trace into PSG events. The PSG takes a latch byte (%1ccrdddd: channel,
/// register, low data) and, for a tone, a data byte with the high six bits; the trace's bytes are
/// replayed through a model of the eight registers, and each frame keeps only the registers it
/// changed, written in canonical form: a tone as latch and data, a volume or the noise control as a
/// latch alone. A noise control write restarts the noise generator, so every one is kept.
/// </summary>
internal static class PsgTraceCompiler
{
    public const int Registers = 8;
    public const int NoiseControlRegister = 6;

    private const int MaxWait = byte.MaxValue;

    internal static PsgAsset CompileAudible(string symbol, string name, string path, VgmFrameStream stream, bool loops)
    {
        var asset = Compile(symbol, name, path, stream, loops);
        return asset.ChannelMask != 0
            ? asset
            : throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"PSG audio asset '{name}' writes no PSG channel.");
    }

    internal static PsgAsset? TryCompileAudible(string symbol, string name, string path, VgmFrameStream stream, bool loops)
    {
        if (stream.Frames.Count == 0)
        {
            return null;
        }

        var asset = Compile(symbol, name, path, stream, loops);
        return asset.ChannelMask == 0 ? null : asset;
    }

    /// <summary>
    /// The events of a stream. Music starts on a silent PSG and loops: it writes every register again
    /// at its loop frame, so the registers are right however playback reached it. A sound effect
    /// starts on the music's channels, so its first event writes every register of the channels it
    /// owns (a volume-only effect thus starts its tone at 0); it starts at its first write, since
    /// silence before it would only hold the channels muted.
    /// </summary>
    internal static PsgAsset Compile(string symbol, string name, string path, VgmFrameStream stream, bool loops)
    {
        // Music always loops, from the VGM loop point or else from its start, as on Game Boy and NES.
        var loopFrame = loops ? Math.Min(stream.LoopFrame, stream.DurationFrames - 1) : (int?)null;
        byte mask = 0;
        var fm = stream.Chip == VgmChip.Ym2612;
        var frames = fm
            ? FmFrames(stream, path, loopFrame ?? 0)
            : CanonicalFrames(stream, loopFrame, out mask);
        if (frames.Count == 0)
        {
            var chip = fm ? "YM2612" : "SN76489";
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"{(fm ? "FM" : "PSG")} audio asset '{name}' contains no {chip} write.");
        }

        // Playback reads the first event on its first update. An effect starts at its first write;
        // music whose first write comes later reaches it through a leading empty event.
        var events = new List<byte[]>();
        int? loopEvent = null;
        if (loops && frames[0].Index > 0)
        {
            AddEvent(events, [], frames[0].Index);
        }

        for (var index = 0; index < frames.Count; index++)
        {
            var (frame, bytes) = frames[index];
            if (frame == loopFrame)
            {
                loopEvent = events.Count;
            }

            var next = index + 1 < frames.Count ? frames[index + 1].Index : frame + Math.Max(1, stream.DurationFrames - frame);
            AddEvent(events, bytes, next - frame, fm ? 3 : 1);
        }

        return new PsgAsset(symbol, name, events, loopEvent, mask, stream);
    }

    // A wait longer than 255 frames continues through empty events.
    private static void AddEvent(List<byte[]> events, byte[] bytes, int frames, int stride = 1)
    {
        while (frames > MaxWait)
        {
            events.Add([(byte)(bytes.Length / stride), .. bytes, MaxWait]);
            bytes = [];
            frames -= MaxWait;
        }

        events.Add([(byte)(bytes.Length / stride), .. bytes, (byte)frames]);
    }

    // A native FM log supplies its own loop state. Keep every write in order, even
    // repeated key changes. A wait spanning the loop point needs an event there.
    private static List<(int Index, byte[] Bytes)> FmFrames(VgmFrameStream stream, string path, int loopFrame)
    {
        var result = new List<(int Index, byte[] Bytes)>();
        foreach (var frame in stream.Frames)
        {
            if (frame.Writes.Count >= PsgPlayer.EndOfStream)
                throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, "A YM2612 frame supports at most 254 writes.");
            var bytes = new List<byte>(frame.Writes.Count * 3);
            foreach (var write in frame.Writes)
            {
                bytes.Add((byte)((write.Address >> 8) * 2)); // bank port offset
                bytes.Add((byte)write.Address);
                bytes.Add(write.Value);
            }
            result.Add((frame.Index, bytes.ToArray()));
        }
        if (result.Count > 0 && result.All(frame => frame.Index != loopFrame))
        {
            result.Add((loopFrame, []));
            result.Sort((a, b) => a.Index.CompareTo(b.Index));
        }
        return result;
    }

    // Decide channel ownership from the registers that actually play. A data byte
    // can change the noise clock after the latch, even in the same frame.
    private static List<(int Index, byte[] Bytes)> CanonicalFrames(VgmFrameStream stream, int? loopFrame, out byte mask)
    {
        mask = 0;
        var chip = SilentRegisters();
        var written = SilentRegisters();
        var latched = 0;
        var result = new List<(int, byte[])>();
        (int Index, int[] Values)? firstEffect = null;
        var frames = stream.Frames.ToDictionary(frame => frame.Index);
        var lastFrame = stream.Frames.Count == 0 ? -1 : stream.Frames[^1].Index;
        for (var index = 0; index <= Math.Max(lastFrame, loopFrame ?? -1); index++)
        {
            var noiseWritten = false;
            if (frames.TryGetValue(index, out var frame))
            {
                foreach (var write in frame.Writes)
                {
                    latched = Apply(chip, latched, write.Value, ref noiseWritten);
                    mask |= (byte)(1 << (latched >> 1));
                }

                if (noiseWritten && (chip[NoiseControlRegister] & 3) == 3) mask |= 1 << 2;
                if (loopFrame == null && firstEffect == null && frame.Writes.Count != 0)
                {
                    // The initial event sets every channel the effect will use, even
                    // one first touched later. Finish it once the mask is complete.
                    firstEffect = (index, [.. chip]);
                    chip.CopyTo(written, 0);
                    continue;
                }
            }

            var bytes = new List<byte>();
            for (var register = 0; register < Registers; register++)
            {
                if (index == loopFrame || chip[register] != written[register] || (register == NoiseControlRegister && noiseWritten))
                {
                    bytes.AddRange(Encode(register, chip[register]));
                    written[register] = chip[register];
                }
            }

            if (bytes.Count != 0) result.Add((index, bytes.ToArray()));
        }

        if (firstEffect is { } first)
        {
            var bytes = new List<byte>();
            for (int register = 0; register < Registers; register++)
                if ((mask & (1 << (register >> 1))) != 0) bytes.AddRange(Encode(register, first.Values[register]));
            result.Insert(0, (first.Index, bytes.ToArray()));
        }
        return result;
    }

    // Applies one PSG byte to the register model; returns the register a following data byte
    // updates.
    private static int Apply(int[] chip, int latched, byte value, ref bool noiseWritten)
    {
        if ((value & 0x80) != 0)
        {
            latched = (value >> 4) & 7;
            chip[latched] = IsTone(latched)
                ? (chip[latched] & 0x3F0) | (value & 0x0F)
                : value & (latched == NoiseControlRegister ? 0x07 : 0x0F);
        }
        else
        {
            chip[latched] = IsTone(latched)
                ? (chip[latched] & 0x00F) | ((value & 0x3F) << 4)
                : value & (latched == NoiseControlRegister ? 0x07 : 0x0F);
        }

        noiseWritten |= latched == NoiseControlRegister;
        return latched;
    }

    public static bool IsTone(int register) => register is 0 or 2 or 4;

    // A tone as latch and data byte; a volume or the noise control as one latch byte.
    public static byte[] Encode(int register, int value) =>
        IsTone(register)
            ? [(byte)(0x80 | (register << 4) | (value & 0x0F)), (byte)((value >> 4) & 0x3F)]
            : [(byte)(0x80 | (register << 4) | (value & 0x0F))];

    /// <summary>Every tone at 0, every volume at 15 (off), and noise control 0 (periodic noise).</summary>
    public static int[] SilentRegisters() => [0, 0x0F, 0, 0x0F, 0, 0x0F, 0, 0x0F];
}
