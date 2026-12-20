namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Music and sound effects on the SN76489 PSG. Each <c>Audio.Update</c> advances the music and the
/// sound effect by one frame: when an event is due, its bytes go to the PSG. The music
/// keeps a shadow of the eight PSG registers it last wrote. A sound effect owns the channels its
/// stream writes: while it plays, the music still advances and updates its shadow but does not write
/// those channels, and when the effect ends or stops each channel gets the music's shadow back (a
/// silent one when no music plays).
/// A stream lives in the fixed region or in data banks; one larger than a bank takes consecutive
/// banks, split between events, and each part but the last ends with <see cref="NextBank"/>.
/// The player's state is the library's RAM block (<see cref="Portable2DMasterSystemRam.AudioBlock"/>), and its streams
/// are the library's ROM data, which the machine places (#4827).
/// </summary>
internal sealed class Portable2DMasterSystemAudio(
    MasterSystemLoweringContext context,
    MasterSystemAudioAssets assets,
    Portable2DMasterSystemRam.AudioBlock state) : ISdkAudioPlayer
{
    private const string InitLabel = "audio_init";
    private const string UpdateLabel = "audio_update";
    private const string MusicPlayLabel = "music_play";
    private const string MusicStopLabel = "music_stop";
    private const string MusicSilenceLabel = "music_silence";
    private const string SfxPlayLabel = "sfx_play";
    private const string SfxStopLabel = "sfx_stop";
    private const string SfxReleaseLabel = "sfx_release";
    private const string RestoreLabel = "psg_restore";
    private const string SilenceTableLabel = "psg_silence";
    private const string ChannelBitsLabel = "psg_channel_bits";
    private const string StreamEventLabel = "stream_event";

    /// <summary>Where an event's count would be: the effect ends, or the music continues at its loop event.</summary>
    internal const byte EndOfStream = 0xFF;

    /// <summary>Where an event's count would be: the stream continues at the start of the next bank.</summary>
    internal const byte NextBank = 0xFE;

    private const int Channels = 4;
    private const int ToneChannels = 3;

    private readonly IZ80FamilyCodeBuilder builder = context.Builder;
    private readonly IMasterSystemHardwarePrimitives hardware = context.Hardware;

    /// <summary>Audio.Init: no music, no effect, every channel silent.</summary>
    public void EmitInit() => builder.JumpAbsolute(0xCD, InitLabel); // CALL

    /// <summary>Audio.Update: one frame of music, then one of the sound effect.</summary>
    public void EmitUpdate() => builder.JumpAbsolute(0xCD, UpdateLabel); // CALL

    public void EmitMusicStop() => builder.JumpAbsolute(0xCD, MusicStopLabel); // CALL

    /// <summary>
    /// The music and effect streams as data blobs: the events and the end, labelled at the loop
    /// event. A stream larger than a bank splits between events into bank-aligned parts, which take
    /// consecutive banks; each part but the last ends with <see cref="NextBank"/>.
    /// </summary>
    internal static IEnumerable<Z80FamilyRomDataBlob> Blobs(MasterSystemAudioAssets assets, int bankSize) =>
        assets.Music.Concat(assets.SoundEffects).SelectMany(asset => Blobs(asset, bankSize));

    internal static IEnumerable<Z80FamilyRomDataBlob> Blobs(MasterSystemAudioAsset asset, int bankSize)
    {
        var parts = new List<(string Label, List<byte> Bytes, Dictionary<string, int> Labels)>();
        void Start(string label) => parts.Add((label, [], new Dictionary<string, int> { [label] = 0 }));
        Start(EventsLabel(asset));
        for (var index = 0; index < asset.Events.Count; index++)
        {
            // Each part keeps a byte for its end: the next bank's marker or the stream's end.
            if (parts[^1].Bytes.Count + asset.Events[index].Length + 1 > bankSize)
            {
                parts[^1].Bytes.Add(NextBank);
                Start($"{EventsLabel(asset)}_bank{parts.Count}");
            }

            if (index == asset.LoopEvent)
            {
                parts[^1].Labels[LoopLabel(asset)] = parts[^1].Bytes.Count;
            }

            parts[^1].Bytes.AddRange(asset.Events[index]);
        }

        parts[^1].Bytes.Add(EndOfStream);
        return parts.Select(part =>
        {
            var bytes = part.Bytes.ToArray();
            return new Z80FamilyRomDataBlob(part.Label, bytes.Length, part.Labels, (_, _) => bytes, bankAligned: parts.Count > 1);
        });
    }

    private readonly IReadOnlyList<Z80FamilyRomDataBlob> blobs = Blobs(assets, context.Hardware.BankSize).ToList();

    // Whether some stream lives in a data bank, so the player maps each stream's bank to read it.
    private bool banked => blobs.Any(blob => hardware.IsDataBanked(blob.Label));

    /// <summary>Music.Play: HL = the stream, DE = its loop event.</summary>
    public void EmitMusicPlay(string symbol)
    {
        var asset = assets.MusicAsset(symbol);
        EmitStoreBank(EventsLabel(asset), state.MusicBank);
        EmitStoreBank(blobs.Single(blob => blob.Labels.ContainsKey(LoopLabel(asset))).Label, state.MusicLoopBank);
        builder.LoadHlLabel(EventsLabel(asset));
        builder.LoadDeLabel(LoopLabel(asset));
        builder.JumpAbsolute(0xCD, MusicPlayLabel); // CALL
    }

    /// <summary>Sfx.Play: HL = the stream, A = the channels it owns.</summary>
    public void EmitSfxPlay(string symbol)
    {
        var asset = assets.SoundEffectAsset(symbol);
        EmitStoreBank(EventsLabel(asset), state.SfxBank);
        builder.LoadHlLabel(EventsLabel(asset));
        builder.LoadAImmediate(asset.ChannelMask);
        builder.JumpAbsolute(0xCD, SfxPlayLabel); // CALL
    }

    public void EmitSfxStop() => builder.JumpAbsolute(0xCD, SfxStopLabel); // CALL

    /// <summary>The player routines, in the fixed region, and every audio stream, which may be in a data bank.</summary>
    internal void EmitRoutinesAndData()
    {
        EmitInitAndMusicControl();
        EmitUpdateRoutine();
        EmitSfxControl();
        EmitRestoreRoutine();
        EmitStreamEventRoutine();

        builder.Label(SilenceTableLabel);
        var silent = MasterSystemPsgTraceCompiler.SilentRegisters();
        for (var register = 0; register < MasterSystemPsgTraceCompiler.Registers; register++)
        {
            builder.Emit(MasterSystemPsgTraceCompiler.Encode(register, silent[register])[0]);
        }

        builder.Emit(new byte[ToneChannels]); // tone data bytes
        builder.Label(ChannelBitsLabel);
        builder.Emit(0x01, 0x02, 0x04, 0x08);

        foreach (var blob in blobs)
        {
            hardware.EmitRomDataBlobIfFixed(blob);
        }
    }

    // With streams in data banks, the bank of the blob a stream starts in, or the music loops in,
    // is recorded with it; every stream is then banked, since each part fits a bank.
    private void EmitStoreBank(string blobLabel, ushort bankAddress)
    {
        if (banked)
        {
            builder.LoadAImmediate((byte)(context.RomData.TryGetPlacement(blobLabel, out var bank, out _) ? bank : 0));
            builder.StoreA(bankAddress);
        }
    }

    // HL = the stream: A = the count of its next event, or its end, and HL past it. With streams in
    // data banks, stream_event reads it and follows NextBank to the next bank, which it records at
    // the address in DE and maps.
    private void EmitReadEventCount(ushort bankAddress)
    {
        if (banked)
        {
            builder.LoadDe(bankAddress);
            builder.JumpAbsolute(0xCD, StreamEventLabel); // CALL
        }
        else
        {
            builder.LoadAFromHl();
            builder.IncrementHl();
        }
    }

    private void EmitStreamEventRoutine()
    {
        if (!banked)
        {
            return;
        }

        builder.Label(StreamEventLabel);
        builder.LoadAFromHl();
        builder.IncrementHl();
        builder.CompareImmediate(NextBank);
        builder.Emit(0xC0);                       // RET NZ
        builder.Emit(0x1A);                       // LD A,(DE)
        builder.Emit(0x3C);                       // INC A
        builder.Emit(0x12);                       // LD (DE),A
        hardware.EmitSelectSlot2BankFromA();
        builder.LoadHl(hardware.Slot2WindowAddress);
        builder.JumpRelative(0x18, StreamEventLabel); // JR
    }

    private void EmitSelectStreamBank(ushort bankAddress)
    {
        if (banked)
        {
            hardware.EmitSelectStoredSlot2Bank(bankAddress);
        }
    }

    private void EmitRestoreFlowBank()
    {
        if (banked)
        {
            hardware.EmitRestoreFlowBank();
        }
    }

    // audio_init clears music and effect and silences every channel through the music shadow.
    // music_play starts a stream on its first event; music_stop ends the music. Both reset the
    // shadow to silence and write it to the channels no effect owns.
    private void EmitInitAndMusicControl()
    {
        builder.Label(InitLabel);
        builder.XorA();
        builder.StoreA(state.SfxMask);
        builder.JumpRelative(0x18, MusicStopLabel); // JR

        builder.Label(MusicPlayLabel);
        builder.StoreHlAbsolute(state.MusicPointer);
        builder.Emit(0xED, 0x53, (byte)(state.MusicLoop & 0xFF), (byte)(state.MusicLoop >> 8)); // LD (loop),DE
        builder.LoadAImmediate(1);
        builder.StoreA(state.MusicWait); // the first event plays on the next update
        builder.StoreA(state.MusicActive);
        builder.JumpRelative(0x18, MusicSilenceLabel); // JR

        builder.Label(MusicStopLabel);
        builder.XorA();
        builder.StoreA(state.MusicActive);
        builder.Label(MusicSilenceLabel);
        builder.LoadHlLabel(SilenceTableLabel);
        builder.LoadDe(state.ShadowLatches);
        builder.LoadBc(Portable2DMasterSystemRam.AudioBlock.ShadowLength);
        builder.Emit(0xED, 0xB0); // LDIR
        builder.LoadA(state.SfxMask);
        builder.Emit(0x2F); // CPL
        builder.AndImmediate((1 << Channels) - 1);
        builder.JumpAbsolute(RestoreLabel);
    }

    private void EmitUpdateRoutine()
    {
        var musicEvent = $"{UpdateLabel}_music_event";
        var musicBody = $"{UpdateLabel}_music_body";
        var musicByte = $"{UpdateLabel}_music_byte";
        var musicData = $"{UpdateLabel}_music_data";
        var musicOut = $"{UpdateLabel}_music_out";
        var musicSkip = $"{UpdateLabel}_music_skip";
        var musicWait = $"{UpdateLabel}_music_wait";
        var channelBit = $"{UpdateLabel}_channel_bit";
        var sfx = $"{UpdateLabel}_sfx";
        var sfxWait = $"{UpdateLabel}_sfx_wait";
        var sfxEnd = $"{UpdateLabel}_sfx_end";

        builder.Label(UpdateLabel);
        builder.LoadA(state.MusicActive);
        builder.Emit(0xB7);                 // OR A
        builder.JumpRelative(0x28, sfx);    // JR Z: no music
        builder.LoadHl(state.MusicWait);
        builder.Emit(0x35);                 // DEC (HL)
        builder.JumpRelative(0x20, sfx);    // JR NZ: no event due
        EmitSelectStreamBank(state.MusicBank);
        builder.LoadHlAbsolute(state.MusicPointer);

        // The event: a count of PSG bytes (or the end, which continues at the loop event), the
        // bytes, and the frames until the next event.
        builder.Label(musicEvent);
        EmitReadEventCount(state.MusicBank);
        builder.CompareImmediate(EndOfStream);
        builder.JumpRelative(0x20, musicBody); // JR NZ
        builder.LoadHlAbsolute(state.MusicLoop);
        if (banked)
        {
            builder.LoadA(state.MusicLoopBank);
            builder.StoreA(state.MusicBank);
            hardware.EmitSelectSlot2BankFromA();
        }

        builder.JumpRelative(0x18, musicEvent); // JR
        builder.Label(musicBody);
        builder.Emit(0xB7);                     // OR A
        builder.JumpRelative(0x28, musicWait);  // JR Z: an empty event
        builder.LoadBFromA();

        // B = bytes left, C = channel of the last latch, D = nonzero while an effect owns it.
        builder.Label(musicByte);
        builder.LoadAFromHl();
        builder.IncrementHl();
        builder.Emit(0xB7);                       // OR A
        builder.JumpAbsolute(0xF2, musicData);    // JP P: a data byte
        builder.Emit(0xE5);                       // PUSH HL
        builder.LoadEFromA();
        builder.Emit(0x0F, 0x0F, 0x0F, 0x0F);     // RRCA x4
        builder.AndImmediate(MasterSystemPsgTraceCompiler.Registers - 1); // register
        builder.AddAImmediate((byte)(state.ShadowLatches & 0xFF));
        builder.LoadLFromA();
        builder.LoadHImmediate(ShadowPage);
        builder.Emit(0x73);                       // LD (HL),E: the register's shadow
        builder.LoadAFromE();
        builder.Emit(0x07, 0x07, 0x07);           // RLCA x3: bits 6-5 to 1-0
        builder.AndImmediate(Channels - 1);
        builder.LoadCFromA();
        builder.LoadHlLabel(ChannelBitsLabel);
        builder.Emit(0x85);                       // ADD A,L
        builder.LoadLFromA();
        builder.JumpRelative(0x30, channelBit);   // JR NC
        builder.Emit(0x24);                       // INC H
        builder.Label(channelBit);
        builder.LoadA(state.SfxMask);
        builder.Emit(0xA6);                       // AND (HL)
        builder.LoadDFromA();
        builder.Emit(0xE1);                       // POP HL
        builder.LoadAFromE();
        builder.JumpRelative(0x18, musicOut);     // JR

        // A tone's data byte: the high bits of the channel the last latch named.
        builder.Label(musicData);
        builder.Emit(0xE5);                       // PUSH HL
        builder.LoadEFromA();
        builder.LoadAFromC();
        builder.AddAImmediate((byte)(state.ShadowData & 0xFF));
        builder.LoadLFromA();
        builder.LoadHImmediate(ShadowPage);
        builder.Emit(0x73);                       // LD (HL),E
        builder.Emit(0xE1);                       // POP HL
        builder.LoadAFromE();

        builder.Label(musicOut);
        builder.Emit(0x14, 0x15);                 // INC D; DEC D: Z when the music owns the channel
        builder.JumpRelative(0x20, musicSkip);    // JR NZ: the effect has it
        hardware.EmitPsgByteFromA();
        builder.Label(musicSkip);
        builder.DecrementBJumpIfNotZero(musicByte);

        builder.Label(musicWait);
        builder.LoadAFromHl();
        builder.IncrementHl();
        builder.StoreA(state.MusicWait);
        builder.StoreHlAbsolute(state.MusicPointer);
        EmitRestoreFlowBank();

        // The effect writes its bytes as they are; at its end its channels go back to the music.
        builder.Label(sfx);
        builder.LoadA(state.SfxMask);
        builder.Emit(0xB7);                       // OR A
        builder.Emit(0xC8);                       // RET Z: no effect
        builder.LoadHl(state.SfxWait);
        builder.Emit(0x35);                       // DEC (HL)
        builder.Emit(0xC0);                       // RET NZ
        EmitSelectStreamBank(state.SfxBank);
        builder.LoadHlAbsolute(state.SfxPointer);
        EmitReadEventCount(state.SfxBank);
        builder.CompareImmediate(EndOfStream);
        builder.JumpRelative(0x28, sfxEnd);       // JR Z
        builder.Emit(0xB7);                       // OR A
        builder.JumpRelative(0x28, sfxWait);      // JR Z: an empty event
        builder.LoadBFromA();
        hardware.EmitLoadPsgPortToC();
        builder.Emit(0xED, 0xB3);                 // OTIR
        builder.Label(sfxWait);
        builder.LoadAFromHl();
        builder.IncrementHl();
        builder.StoreA(state.SfxWait);
        builder.StoreHlAbsolute(state.SfxPointer);
        EmitRestoreFlowBank();
        builder.Emit(0xC9);                       // RET
        builder.Label(sfxEnd);
        EmitRestoreFlowBank();
        builder.LoadA(state.SfxMask);
        builder.JumpAbsolute(SfxReleaseLabel);
    }

    // sfx_play: A = the channels of the new effect, HL = its stream. Channels the previous effect
    // owned and the new one does not go back to the music. sfx_stop and sfx_release give every
    // channel of the effect back.
    private void EmitSfxControl()
    {
        builder.Label(SfxPlayLabel);
        builder.LoadBFromA();
        builder.LoadA(state.SfxMask);
        builder.LoadCFromA();
        builder.LoadAFromB();
        builder.Emit(0x2F); // CPL
        builder.AndAFromC();
        builder.Emit(0xE5);                       // PUSH HL
        builder.Emit(0xC5);                       // PUSH BC
        builder.JumpAbsolute(0xCD, RestoreLabel); // CALL
        builder.Emit(0xC1);                       // POP BC
        builder.Emit(0xE1);                       // POP HL
        builder.LoadAFromB();
        builder.StoreA(state.SfxMask);
        builder.StoreHlAbsolute(state.SfxPointer);
        builder.LoadAImmediate(1);
        builder.StoreA(state.SfxWait);
        builder.Emit(0xC9);                       // RET

        builder.Label(SfxStopLabel);
        builder.LoadA(state.SfxMask);
        builder.Label(SfxReleaseLabel);
        builder.PushAf();
        builder.XorA();
        builder.StoreA(state.SfxMask);
        builder.PopAf();
        builder.JumpAbsolute(RestoreLabel);
    }

    // A = channel mask. Writes the music shadow of each channel in the mask: its tone (latch and
    // data byte) or noise control, then its volume.
    private void EmitRestoreRoutine()
    {
        builder.Label(RestoreLabel);
        builder.LoadCFromA();
        for (var channel = 0; channel < Channels; channel++)
        {
            var next = $"{RestoreLabel}_after_{channel}";
            builder.Emit(0xCB, (byte)(0x41 | (channel << 3))); // BIT channel,C
            builder.JumpRelative(0x28, next);                   // JR Z
            builder.LoadA((ushort)(state.ShadowLatches + (channel * 2)));
            hardware.EmitPsgByteFromA();
            if (channel < ToneChannels)
            {
                builder.LoadA((ushort)(state.ShadowData + channel));
                hardware.EmitPsgByteFromA();
            }

            builder.LoadA((ushort)(state.ShadowLatches + (channel * 2) + 1));
            hardware.EmitPsgByteFromA();
            builder.Label(next);
        }

        builder.Emit(0xC9); // RET
    }

    // The page of the music's shadow, which the block's alignment keeps whole.
    private byte ShadowPage => (byte)(state.ShadowLatches >> 8);

    private static string EventsLabel(MasterSystemAudioAsset asset) => $"audio_{asset.Symbol}_events";

    private static string LoopLabel(MasterSystemAudioAsset asset) => $"audio_{asset.Symbol}_loop";
}
