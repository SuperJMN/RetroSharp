namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// A music or sound effect asset compiled for the SN76489 PSG: a stream of events, each the count of
/// PSG bytes of one frame, the bytes, and the frames until the next event. <see cref="ChannelMask"/>
/// has a bit per channel (0-2 tone, 3 noise) the stream writes; <see cref="LoopEvent"/> is the index
/// of the event the stream continues at after its end, or null when it stops.
/// </summary>
internal sealed record MasterSystemAudioAsset(
    string Symbol,
    string Name,
    IReadOnlyList<byte[]> Events,
    int? LoopEvent,
    byte ChannelMask,
    VgmFrameStream SourceStream);

/// <summary>The music and sound effect assets a program declares, by handle symbol.</summary>
internal sealed class MasterSystemAudioAssets
{
    private readonly Dictionary<string, MasterSystemAudioAsset> music = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MasterSystemAudioAsset> soundEffects = new(StringComparer.Ordinal);

    internal IReadOnlyCollection<MasterSystemAudioAsset> Music => music.Values;

    internal IReadOnlyCollection<MasterSystemAudioAsset> SoundEffects => soundEffects.Values;

    internal MasterSystemAudioAsset MusicAsset(string symbol) =>
        music.TryGetValue(symbol, out var asset)
            ? asset
            : throw new InternalCompilerError($"Master System music asset '{symbol}' reached the audio emitter undeclared; the compiler rejects undeclared handles earlier.");

    internal MasterSystemAudioAsset SoundEffectAsset(string symbol) =>
        soundEffects.TryGetValue(symbol, out var asset)
            ? asset
            : throw new InternalCompilerError($"Master System SFX asset '{symbol}' reached the audio emitter undeclared; the compiler rejects undeclared handles earlier.");

    private readonly List<Diagnostic> warnings = [];

    /// <summary>What audio conversion lost or changed, one line per asset and loss.</summary>
    internal IReadOnlyList<Diagnostic> Warnings => warnings;

    private static IReadOnlyList<string> Platforms => PlatformAssetPathResolver.AudioPlatforms("sms");

    internal void AddMusic(SdkPluginMusicAssetResourceDeclaration declaration, string targetName, Func<string, string> pathOf)
    {
        var interpretation = declaration.Interpretation;
        if (music.ContainsKey(interpretation.HandleSymbol))
        {
            throw new InternalCompilerError($"Music asset '{interpretation.DisplayName}' is already declared.");
        }

        var declared = pathOf(declaration.ResolvedPath);
        MasterSystemAudioAsset Load(IReadOnlyList<string> candidates) => LoadAudio(
            candidates,
            interpretation.HandleSymbol,
            interpretation.DisplayName,
            loops: true);
        music.Add(
            interpretation.HandleSymbol,
            interpretation.SourceForm == SdkPluginMusicSourceForm.PortableEnvelope
                ? MusicEnvelope.Read(declared, Platforms, "Master System", Load)
                : Load(Portable2DAudioLogs.MusicLogs(declaration, declared, targetName, Platforms)));
    }

    internal void AddSoundEffect(SoundEffectAssetDeclaration declaration, string targetName, Func<string, string> pathOf)
    {
        var (symbol, name) = (declaration.Handle.Symbol, declaration.Handle.Name);
        if (soundEffects.ContainsKey(symbol))
        {
            throw new InternalCompilerError($"SFX asset '{name}' is already declared.");
        }

        var declared = pathOf(declaration.DeclaredPath);
        if (!VgmImporter.IsVgm(declared))
        {
            throw ResourceFiles.Error(declared, DiagnosticCodes.ResourceFileInvalid, $"Master System SFX asset '{name}' must use VGM/VGZ input.");
        }

        soundEffects.Add(
            symbol,
            LoadAudio(
                Portable2DAudioLogs.SoundEffectLogs(declaration, declared, targetName, Platforms),
                symbol,
                name,
                loops: false));
    }

    private MasterSystemAudioAsset LoadAudio(IReadOnlyList<string> candidates, string symbol, string name, bool loops) =>
        VgmImporter.Load(
            candidates,
            VgmChip.Sn76489,
            name,
            warnings,
            (path, stream) => MasterSystemPsgTraceCompiler.CompileAudible(symbol, name, path, stream, loops),
            (path, stream) => MasterSystemPsgTraceCompiler.TryCompileAudible(symbol, name, path, stream, loops));
}

/// <summary>
/// Compiles an SN76489 VGM trace into PSG events. The PSG takes a latch byte (%1ccrdddd: channel,
/// register, low data) and, for a tone, a data byte with the high six bits; the trace's bytes are
/// replayed through a model of the eight registers, and each frame keeps only the registers it
/// changed, written in canonical form: a tone as latch and data, a volume or the noise control as a
/// latch alone. A noise control write restarts the noise generator, so every one is kept.
/// </summary>
internal static class MasterSystemPsgTraceCompiler
{
    internal const int Registers = 8;
    internal const int NoiseControlRegister = 6;

    private const int MaxWait = byte.MaxValue;

    internal static MasterSystemAudioAsset CompileAudible(string symbol, string name, string path, VgmFrameStream stream, bool loops)
    {
        var asset = Compile(symbol, name, path, stream, loops);
        return asset.ChannelMask != 0
            ? asset
            : throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"Master System audio asset '{name}' writes no PSG channel.");
    }

    internal static MasterSystemAudioAsset? TryCompileAudible(string symbol, string name, string path, VgmFrameStream stream, bool loops)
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
    internal static MasterSystemAudioAsset Compile(string symbol, string name, string path, VgmFrameStream stream, bool loops)
    {
        // Music always loops, from the VGM loop point or else from its start, as on Game Boy and NES.
        var loopFrame = loops ? Math.Min(stream.LoopFrame, stream.DurationFrames - 1) : (int?)null;
        var mask = ChannelMask(stream);
        var frames = CanonicalFrames(stream, loopFrame, loops ? (byte)0 : mask);
        if (frames.Count == 0)
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceContentInvalid, $"Master System audio asset '{name}' contains no SN76489 write.");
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
            AddEvent(events, bytes, next - frame);
        }

        return new MasterSystemAudioAsset(symbol, name, events, loopEvent, mask, stream);
    }

    // A bit per channel some latch byte of the stream names. Noise clocked by tone 2 (noise control
    // rate 3) also needs channel 2, so an effect with that noise owns both.
    private static byte ChannelMask(VgmFrameStream stream)
    {
        var latches = stream.Frames
            .SelectMany(frame => frame.Writes)
            .Where(write => (write.Value & 0x80) != 0)
            .Select(write => write.Value)
            .ToArray();
        var mask = latches.Aggregate(0, (channels, latch) => channels | (1 << ((latch >> 5) & 3)));
        if (latches.Any(latch => ((latch >> 4) & 7) == NoiseControlRegister && (latch & 3) == 3))
        {
            mask |= 1 << 2;
        }

        return (byte)mask;
    }

    // An event: its PSG bytes and the frames until the next. A wait longer than 255 frames continues
    // through empty events.
    private static void AddEvent(List<byte[]> events, byte[] bytes, int frames)
    {
        while (frames > MaxWait)
        {
            events.Add([(byte)bytes.Length, .. bytes, MaxWait]);
            bytes = [];
            frames -= MaxWait;
        }

        events.Add([(byte)bytes.Length, .. bytes, (byte)frames]);
    }

    // The PSG bytes of every frame that changes a register, in frame order. The loop frame writes
    // every register, and the first frame that writes anything also writes every register of the
    // channels in claimedChannels.
    private static List<(int Index, byte[] Bytes)> CanonicalFrames(VgmFrameStream stream, int? loopFrame, byte claimedChannels)
    {
        var chip = new int[Registers];
        var written = SilentRegisters();
        var latched = 0;
        var result = new List<(int, byte[])>();
        var frames = stream.Frames.ToDictionary(frame => frame.Index);
        var lastFrame = stream.Frames.Count == 0 ? -1 : stream.Frames[^1].Index;
        Array.Copy(written, chip, Registers);
        for (var index = 0; index <= Math.Max(lastFrame, loopFrame ?? -1); index++)
        {
            var noiseWritten = false;
            VgmFrame? frame = null;
            if (frames.TryGetValue(index, out frame))
            {
                foreach (var write in frame.Writes)
                {
                    latched = Apply(chip, latched, write.Value, ref noiseWritten);
                }
            }

            var fullState = index == loopFrame;
            var claims = result.Count == 0 && frame is not null ? claimedChannels : 0;
            var bytes = new List<byte>();
            for (var register = 0; register < Registers; register++)
            {
                var changed = chip[register] != written[register]
                    || (register == NoiseControlRegister && noiseWritten);
                if (changed || fullState || (claims & (1 << (register >> 1))) != 0)
                {
                    bytes.AddRange(Encode(register, chip[register]));
                    written[register] = chip[register];
                }
            }

            if (bytes.Count != 0)
            {
                result.Add((index, bytes.ToArray()));
            }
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

    internal static bool IsTone(int register) => register is 0 or 2 or 4;

    // A tone as latch and data byte; a volume or the noise control as one latch byte.
    internal static byte[] Encode(int register, int value) =>
        IsTone(register)
            ? [(byte)(0x80 | (register << 4) | (value & 0x0F)), (byte)((value >> 4) & 0x3F)]
            : [(byte)(0x80 | (register << 4) | (value & 0x0F))];

    /// <summary>Every tone at 0, every volume at 15 (off), and noise control 0 (periodic noise).</summary>
    internal static int[] SilentRegisters() => [0, 0x0F, 0, 0x0F, 0, 0x0F, 0, 0x0F];
}
