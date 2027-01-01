namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;

internal sealed partial class MegaDriveAudio(Cartridge rom, PsgAssets assets, RamBlockFields storage) : PsgPlayer(assets)
{
    internal MegaDriveAudio(Cartridge rom, PsgAssets assets) : this(rom, assets, new("audio")) { }

    internal MegaDriveRuntime Runtime => new("audio", storage, EmitInit, EmitRoutinesAndData);
    private readonly RamField music = storage.Field(4);
    private readonly RamField loop = storage.Field(4);
    private readonly RamField effect = storage.Field(4);
    private readonly RamField dac = storage.Field(4, used: assets.Streams.Any(HasSamples));
    private readonly RamField musicWait = storage.Field(1);
    private readonly RamField effectWait = storage.Field(1);
    private const int Psg = 1, Fm = 2; // active is zero while stopped
    private readonly RamField active = storage.Field(1);
    private readonly RamField mask = storage.Field(1);
    private readonly RamField shadow = storage.Field(ShadowLength);

    private void EmitRoutinesAndData()
    {
        EmitPlayer();
        if (HasDac) EmitDacData();
        Label(SilenceTableLabel);
        rom.Data(SilentShadow());
        foreach (var asset in Streams)
        {
            Label(EventsLabel(asset));
            for (int i = 0; i < asset.Events.Count; i++)
            {
                if (i == asset.LoopEvent) Label(LoopLabel(asset));
                rom.Data(asset.Events[i]);
            }
            rom.Data([EndOfStream]);
        }
        rom.AlignWord();
    }

    protected override void Label(string name) => rom.Label(name);
    protected override void Call(string routine) => rom.Reference(0x4EB9, routine);

    protected override void LoadMusic(PsgAsset asset)
    {
        if (HasDac)
        {
            if (HasSamples(asset))
            {
                rom.Reference(0x41F9, DacLabel(asset));
                rom.Instruction(0x21C8, dac);
            }
            else rom.Instruction(0x42B8, dac); // CLR.L dac
        }
        rom.Reference(0x41F9, EventsLabel(asset)); // LEA stream,A0
        rom.Reference(0x43F9, LoopLabel(asset));
        if (HasFm) rom.Word(0x7000 | (asset.SourceStream.Chip == VgmChip.Ym2612 ? Fm : Psg));
    }

    protected override void LoadEffect(PsgAsset asset)
    {
        rom.Reference(0x41F9, EventsLabel(asset));
        rom.Word(0x7000 | asset.ChannelMask);
    }

    protected override void EmitMusicControl()
    {
        Label(InitLabel);
        if (HasFm)
        {
            // Reserve the sound bus for the 68000 and bring the YM2612 out of reset.
            rom.Instruction(0x33FC, 0x100); rom.Instruction(0xA1, 0x1100);
            rom.Instruction(0x33FC, 0x100); rom.Instruction(0xA1, 0x1200);
            var pending = rom.Here();
            rom.Instruction(0x0839, 0); rom.Instruction(0xA1, 0x1100);
            rom.Branch(0x6600, pending);
            if (HasDac) InstallDacDriver();
        }
        rom.Instruction(0x4238, mask);
        rom.Branch(0x6000, MusicStopLabel);
        Label(MusicPlayLabel);
        rom.Instruction(0x21C8, music); // MOVE.L A0,music
        rom.Instruction(0x21C9, loop);
        rom.Instruction(0x11FC, 1); rom.Word(musicWait);
        if (HasFm) rom.Instruction(0x11C0, active);
        else { rom.Instruction(0x11FC, Psg); rom.Word(active); }
        rom.Branch(0x6000, MusicSilenceLabel);
        Label(MusicStopLabel);
        if (HasDac) rom.Instruction(0x42B8, dac);
        rom.Instruction(0x4238, active);
        Label(MusicSilenceLabel);
        if (HasDac) StopDac();
        if (HasFm) SilenceFm();
        rom.Reference(0x41F9, SilenceTableLabel);
        rom.Instruction(0x43F8, shadow);
        rom.Word(0x7000 | (ShadowLength - 1));
        var copy = rom.Here();
        rom.Word(0x12D8); // MOVE.B (A0)+,(A1)+
        rom.Dbcc(0x51C8, copy);
        SilenceMusic();
    }

    protected override void MusicEvent(Action emitByte)
    {
        if (HasDac) RequestSoundBus();
        Event(active, musicWait, music, null, emitByte);
        if (HasDac) PlayDacFrame();
    }

    protected override void EffectEvent(string release)
    {
        Event(mask, effectWait, effect, release, () => ToPort(0x13D8)); // MOVE.B (A0)+,PSG
        rom.Word(0x4E75);
    }

    private void Event(int playing, int wait, int pointer, string? release, Action emitByte)
    {
        rom.Instruction(0x4A38, playing);
        var done = rom.Branch(0x6700);
        rom.Instruction(0x5338, wait); // SUBQ.B #1,wait
        rom.Branch(0x6600, done);
        rom.Instruction(0x2078, pointer); // MOVEA.L pointer,A0
        var read = rom.Here();
        rom.Word(0x7000);
        rom.Word(0x1018);
        rom.Instruction(0x0C00, EndOfStream);
        var body = rom.Branch(0x6600);
        if (release == null)
        {
            rom.Instruction(0x2078, loop);
            rom.Branch(0x6000, read);
        }
        else
        {
            LoadEffectMask();
            rom.Branch(0x6000, release);
        }
        Label(body);
        rom.Word(0x5340); // SUBQ.W #1,D0
        var empty = rom.Branch(0x6B00);
        rom.Word(0x3F02); // keep D2 across the byte loop
        rom.Word(0x3400);
        string? fmDone = null;
        if (HasFm && release == null)
        {
            rom.Instruction(0x0C38, Fm); rom.Word(active);
            var psg = rom.Branch(0x6600);
            FmBase();
            rom.Word(0x7200);
            var write = rom.Here();
            rom.Word(0x1218); // MOVE.B (A0)+,D1: bank offset
            WaitReady();
            rom.Instruction(0x1398, 0x1000); // MOVE.B (A0)+,(0,A1,D1.W)
            rom.Instruction(0x1398, 0x1001);
            rom.Dbcc(0x51CA, write);
            fmDone = rom.Branch(0x6000);
            Label(psg);
        }
        var next = rom.Here();
        emitByte();
        rom.Dbcc(0x51CA, next);
        if (fmDone != null) Label(fmDone);
        rom.Word(0x341F);
        Label(empty);
        rom.Instruction(0x11D8, wait);
        rom.Instruction(0x21C8, pointer);
        Label(done);
    }

    private void SilenceFm()
    {
        FmBase();
        // Key-off alone leaves a release tail. Disconnect both outputs until
        // FM plays again. PMS 1 distinguishes mute from the emulator's zero
        // (default stereo) and has no effect while disconnected.
        rom.Word(0x7001);
        rom.Instruction(0x0C38, Fm); rom.Word(active);
        var muted = rom.Branch(0x6600);
        rom.Word(0x70C0); // Default stereo before the log sets its own pan.
        Label(muted);
        foreach (int bank in new[] { 0, 1 })
        {
            for (int slot = 0; slot < 3; slot++)
            {
                WaitReady();
                rom.Instruction(0x12BC, 0x28); // key off
                rom.Instruction(0x137C, bank * 4 + slot); rom.Word(1);
                WaitReady();
                rom.Instruction(0x137C, 0xB4 + slot); rom.Word(bank * 2);
                rom.Instruction(0x1340, bank * 2 + 1); // MOVE.B D0,(d16,A1)
            }
        }
    }

    private void FmBase()
    {
        rom.Instruction(0x43F9, 0xA0); rom.Word(0x4000); // LEA $A04000,A1
    }

    private void WaitReady()
    {
        var busy = rom.Here();
        rom.Word(0x4A11); // TST.B (A1)
        rom.Branch(0x6B00, busy);
    }

    // D0 holds the byte. A latch selects the register and leaves its channel in D1
    // for the tone data byte that follows it.
    protected override void ShadowByte()
    {
        rom.Instruction(0x43F8, shadow);
        rom.Word(0x1018); // MOVE.B (A0)+,D0
        var data = rom.Branch(0x6A00);
        rom.Word(0x3200);
        rom.Word(0xE809); // LSR.B #4,D1
        rom.Instruction(0x0241, Registers - 1);
        rom.Instruction(0x1380, 0x1000); // MOVE.B D0,(A1,D1.W)
        rom.Word(0xE249); // LSR.W #1,D1
        var ready = rom.Branch(0x6000);
        Label(data);
        rom.Instruction(0x1380, 0x1000 | Registers);
        Label(ready);
    }

    protected override void SkipIfOwned(string next)
    {
        rom.Instruction(0x0338, mask); // BTST D1,mask
        rom.Branch(0x6600, next);
    }

    private void ToPort(int opcode)
    {
        rom.Instruction(opcode, Cartridge.PsgPort >> 16);
        rom.Word(Cartridge.PsgPort);
    }

    protected override void WriteByte() => ToPort(0x13C0);
    protected override void LoadPreviousAndNewMasks() => rom.Word(0x1200); // save new mask in D1
    protected override void Complement() => rom.Word(0x4600);
    protected override void IntersectPrevious() => rom.Instruction(0xC038, mask);
    protected override void KeepChannels() => rom.Instruction(0x0200, (1 << Channels) - 1);
    protected override void LoadEffectMask() => rom.Instruction(0x1038, mask);
    protected override void ClearEffectKeepingMask() => rom.Instruction(0x4238, mask);
    protected override void JumpToRestore() => rom.Reference(0x4EF9, RestoreLabel);

    protected override void RestoreAndStartEffect()
    {
        Call(RestoreLabel);
        rom.Instruction(0x11C1, mask);
        rom.Instruction(0x21C8, effect);
        rom.Instruction(0x11FC, 1); rom.Word(effectWait);
        rom.Word(0x4E75);
    }

    protected override void RestoreChannels(Action emit)
    {
        emit();
        rom.Word(0x4E75);
    }

    protected override void SkipUnlessSelected(int channel, string next)
    {
        rom.Instruction(0x0800, channel);
        rom.Branch(0x6700, next);
    }

    protected override void WriteShadow(int offset)
    {
        rom.Instruction(0x13F8, shadow + offset);
        rom.Instruction(Cartridge.PsgPort >> 16, Cartridge.PsgPort);
    }
}
