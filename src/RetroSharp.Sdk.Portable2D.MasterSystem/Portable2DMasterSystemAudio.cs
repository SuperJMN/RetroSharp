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
    PsgAssets assets,
    Portable2DMasterSystemRam.AudioBlock state) : PsgPlayer(assets)
{
    private const string ChannelBitsLabel = "psg_channel_bits";
    private const string StreamEventLabel = "stream_event";

    /// <summary>Where an event's count would be: the stream continues at the start of the next bank.</summary>
    internal const byte NextBank = 0xFE;

    private readonly IZ80FamilyCodeBuilder builder = context.Builder;
    private readonly IMasterSystemHardwarePrimitives hardware = context.Hardware;

    protected override void Label(string name) => builder.Label(name);
    protected override void Call(string routine) => builder.JumpAbsolute(0xCD, routine);

    /// <summary>
    /// The music and effect streams as data blobs: the events and the end, labelled at the loop
    /// event. A stream larger than a bank splits between events into bank-aligned parts, which take
    /// consecutive banks; each part but the last ends with <see cref="NextBank"/>.
    /// </summary>
    internal static IEnumerable<Z80FamilyRomDataBlob> Blobs(PsgAssets assets, int bankSize) =>
        assets.Streams.SelectMany(asset => Blobs(asset, bankSize));

    internal static IEnumerable<Z80FamilyRomDataBlob> Blobs(PsgAsset asset, int bankSize)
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
    protected override void LoadMusic(PsgAsset asset)
    {
        EmitStoreBank(EventsLabel(asset), state.MusicBank);
        EmitStoreBank(blobs.Single(blob => blob.Labels.ContainsKey(LoopLabel(asset))).Label, state.MusicLoopBank);
        builder.LoadHlLabel(EventsLabel(asset));
        builder.LoadDeLabel(LoopLabel(asset));
    }

    /// <summary>Sfx.Play: HL = the stream, A = the channels it owns.</summary>
    protected override void LoadEffect(PsgAsset asset)
    {
        EmitStoreBank(EventsLabel(asset), state.SfxBank);
        builder.LoadHlLabel(EventsLabel(asset));
        builder.LoadAImmediate(asset.ChannelMask);
    }

    /// <summary>The player routines, in the fixed region, and every audio stream, which may be in a data bank.</summary>
    internal void EmitRoutinesAndData()
    {
        EmitPlayer();
        EmitStreamEventRoutine();

        builder.Label(SilenceTableLabel);
        builder.Emit(SilentShadow());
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
    protected override void EmitMusicControl()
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
        builder.LoadBc(ShadowLength);
        builder.Emit(0xED, 0xB0); // LDIR
        SilenceMusic();
    }

    private const string Sfx = UpdateLabel + "_sfx";

    protected override void MusicEvent(Action emitByte)
    {
        var musicEvent = $"{UpdateLabel}_music_event";
        var musicBody = $"{UpdateLabel}_music_body";
        var musicByte = $"{UpdateLabel}_music_byte";
        var musicWait = $"{UpdateLabel}_music_wait";
        builder.LoadA(state.MusicActive);
        builder.Emit(0xB7);                 // OR A
        builder.JumpRelative(0x28, Sfx);    // JR Z: no music
        builder.LoadHl(state.MusicWait);
        builder.Emit(0x35);                 // DEC (HL)
        builder.JumpRelative(0x20, Sfx);    // JR NZ: no event due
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
        emitByte();
        builder.DecrementBJumpIfNotZero(musicByte);

        builder.Label(musicWait);
        builder.LoadAFromHl();
        builder.IncrementHl();
        builder.StoreA(state.MusicWait);
        builder.StoreHlAbsolute(state.MusicPointer);
        EmitRestoreFlowBank();
    }

    protected override void ShadowByte()
    {
        var musicData = $"{UpdateLabel}_music_data";
        var musicOut = $"{UpdateLabel}_music_out";
        var channelBit = $"{UpdateLabel}_channel_bit";
        builder.LoadAFromHl();
        builder.IncrementHl();
        builder.Emit(0xB7);                       // OR A
        builder.JumpAbsolute(0xF2, musicData);    // JP P: a data byte
        builder.Emit(0xE5);                       // PUSH HL
        builder.LoadEFromA();
        builder.Emit(0x0F, 0x0F, 0x0F, 0x0F);     // RRCA x4
        builder.AndImmediate(Registers - 1); // register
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
    }

    protected override void SkipIfOwned(string next)
    {
        builder.Emit(0x14, 0x15);                 // INC D; DEC D: Z when the music owns the channel
        builder.JumpRelative(0x20, next);    // JR NZ: the effect has it
    }

    protected override void WriteByte() => hardware.EmitPsgByteFromA();

    protected override void EffectEvent(string release)
    {
        var sfxWait = $"{UpdateLabel}_sfx_wait";
        var sfxEnd = $"{UpdateLabel}_sfx_end";
        // The effect writes its bytes as they are; at its end its channels go back to the music.
        builder.Label(Sfx);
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
        builder.JumpAbsolute(release);
    }

    protected override void LoadPreviousAndNewMasks()
    {
        builder.LoadBFromA();
        builder.LoadA(state.SfxMask);
        builder.LoadCFromA();
        builder.LoadAFromB();
    }

    protected override void Complement() => builder.Emit(0x2F); // CPL
    protected override void IntersectPrevious() => builder.AndAFromC();
    protected override void KeepChannels() => builder.AndImmediate((1 << Channels) - 1);
    protected override void LoadEffectMask() => builder.LoadA(state.SfxMask);
    protected override void JumpToRestore() => builder.JumpAbsolute(RestoreLabel);

    protected override void RestoreAndStartEffect()
    {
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
    }

    protected override void ClearEffectKeepingMask()
    {
        builder.PushAf();
        builder.XorA();
        builder.StoreA(state.SfxMask);
        builder.PopAf();
    }

    protected override void RestoreChannels(Action emit)
    {
        builder.LoadCFromA();
        emit();
        builder.Emit(0xC9); // RET
    }

    protected override void SkipUnlessSelected(int channel, string next)
    {
        builder.Emit(0xCB, (byte)(0x41 | (channel << 3))); // BIT channel,C
        builder.JumpRelative(0x28, next);
    }

    protected override void WriteShadow(int offset)
    {
        builder.LoadA((ushort)(state.ShadowLatches + offset));
        hardware.EmitPsgByteFromA();
    }

    // The page of the music's shadow, which the block's alignment keeps whole.
    private byte ShadowPage => (byte)(state.ShadowLatches >> 8);
}
