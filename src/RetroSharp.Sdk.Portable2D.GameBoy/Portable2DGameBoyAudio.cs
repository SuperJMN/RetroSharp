namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's Game Boy audio driver: it plays the APU traces of the program's music and sound effects
/// (<see cref="GameBoyMusicAssetCompiler"/>), from the ROM streams the extension adds and the target places, and keeps its
/// state in the library's <c>audio</c> RAM block. The extension lowers the six audio calls through it and emits its
/// routines where the fixed bank's service routines go.
/// </summary>
internal sealed class Portable2DGameBoyAudio : ISdkAudioPlayer
{
    /// <summary>The packed camera's routine that ticks the audio while a commit waits (<see cref="EmitWaitAudioTick"/>).</summary>
    internal const string WaitAudioTickLabel = "worldpack_wait_audio_tick";

    private const byte MusicActiveOn = 2;
    private const string MusicPlayLabel = "audio_play_music";
    private const string SoundEffectPlayLabel = "audio_play_sfx";
    private const string SfxReleaseLabel = "audio_sfx_release";
    private const string UpdateHelperLabel = "audio_update_fixed_helper";

    private readonly GameBoyLoweringContext context;
    private readonly IZ80FamilyCodeBuilder builder;
    private readonly IGameBoyHardwarePrimitives hardware;
    private readonly Portable2DGameBoyAudioAssets assets;
    private readonly IReadOnlyList<SdkAudioCall> operations;
    private readonly Portable2DGameBoyRam ram;
    private readonly Portable2DGameBoyRam.AudioBlock audio;

    internal Portable2DGameBoyAudio(
        GameBoyLoweringContext context,
        Portable2DGameBoyAudioAssets assets,
        IReadOnlyList<SdkAudioCall> operations,
        Portable2DGameBoyRam ram)
    {
        this.context = context;
        builder = context.Builder;
        hardware = context.Hardware;
        this.assets = assets;
        this.operations = operations;
        this.ram = ram;
        audio = ram.Audio.Required();
    }

    /// <summary>Adds the ROM streams of the program's music, then of its sound effects, in load order.</summary>
    internal static void AddStreams(GameBoyRomDataContext romData, Portable2DGameBoyAudioAssets assets)
    {
        foreach (var (symbol, asset) in assets.Music)
        {
            romData.AddStream(MusicLabel(symbol), asset.Data, $"bgm:{asset.Name}");
        }

        foreach (var (symbol, asset) in assets.SoundEffects)
        {
            romData.AddStream(SoundEffectLabel(symbol), asset.Data, $"sfx:{asset.Name}");
        }
    }

    private static string MusicLabel(string symbol) => $"music_{symbol}";

    private static string SoundEffectLabel(string symbol) => $"sfx_{symbol}";

    /// <summary>Whether the driver has routines in the fixed bank (<see cref="EmitRoutines"/>).</summary>
    internal bool HasRoutines => UsesUpdateHelper || UsesMusicPlayRoutine || UsesSoundEffectPlayRoutine || UsesSoundEffectRoutines;

    internal bool Updates => operations.Contains(SdkAudioCall.Update);

    public void EmitInit()
    {
        EmitInitializeAudio();
        hardware.EmitRestoreProgramBank();
    }

    // With the packed camera, its wait routine ticks the audio; a banked program reaches the driver's banked streams
    // through a fixed-bank helper, which brings the program's bank back.
    public void EmitUpdate()
    {
        if (ram.PackedCamera is not null)
        {
            builder.Call(WaitAudioTickLabel);
            return;
        }

        if (UsesUpdateHelper)
        {
            builder.Call(UpdateHelperLabel);
            return;
        }

        EmitUpdateAudio();
        hardware.EmitRestoreProgramBank();
    }

    public void EmitMusicStop()
    {
        EmitStopMusic();
        hardware.EmitRestoreProgramBank();
    }

    // The release switches no bank.
    public void EmitSfxStop() => EmitStopSoundEffect();

    /// <summary>The driver's routines: the effects' release, the play routines and the banked program's update helper.</summary>
    internal void EmitRoutines()
    {
        EmitSoundEffectRoutines();
        EmitMusicPlayRoutine();
        EmitSoundEffectPlayRoutine();
        if (UsesUpdateHelper && ram.PackedCamera is null)
        {
            builder.Label(UpdateHelperLabel);
            EmitUpdateAudio();
            hardware.EmitRestoreProgramBank();
            builder.Return();
        }
    }

    /// <summary>
    /// The packed camera's wait routine, which a commit calls while it waits for its window: it ticks the program's
    /// audio and counts the tick, keeping BC, DE, HL and the visible bank, or returns at once in a program that updates
    /// no audio.
    /// </summary>
    internal static void EmitWaitAudioTick(GameBoyLoweringContext context, Portable2DGameBoyRam.PackedCameraBlock packed, Portable2DGameBoyAudio? audio)
    {
        var builder = context.Builder;
        var hardware = context.Hardware;
        builder.Label(WaitAudioTickLabel);
        if (audio is not { Updates: true })
        {
            builder.Return();                           // the wait flag remains disabled
            return;
        }

        builder.Emit(0xC5);                             // PUSH BC
        builder.Emit(0xD5);                             // PUSH DE
        builder.PushHl();
        if (hardware.UsesMbc1)
        {
            builder.LoadA(hardware.ActualVisibleBankAddress);
            builder.Emit(0xF5);                         // PUSH AF
        }

        builder.LoadAImmediate(1);
        builder.StoreA(packed.WaitAudioEnabled);
        builder.StoreA(packed.WaitAudioTicked);
        audio.EmitUpdateAudio();
        builder.LoadA(packed.AudioTickCount);
        builder.AddAImmediate(1);
        builder.StoreA(packed.AudioTickCount);
        if (hardware.UsesMbc1)
        {
            builder.Emit(0xF1);                         // POP AF
            hardware.EmitSelectRomBankFromA();
        }

        builder.PopHl();
        builder.Emit(0xD1);                             // POP DE
        builder.Emit(0xC1);                             // POP BC
        builder.Return();
    }

    // A banked program updates banked streams from the fixed bank.
    private bool UsesUpdateHelper => hardware.UsesBankedProgram && hardware.UsesBankedStreams && Updates;

    private void EmitInitializeAudio()
    {
        EmitEnableApuForPlayback();

        builder.LoadAImmediate(0);
        builder.StoreA(audio.MusicActive);
        builder.StoreA(audio.MusicTick);
        builder.StoreA(audio.MusicDataPointerLow);
        builder.StoreA(audio.MusicDataPointerHigh);
        builder.StoreA(audio.MusicCurrentPointerLow);
        builder.StoreA(audio.MusicCurrentPointerHigh);
        builder.StoreA(audio.MusicDataBank);
        builder.StoreA(audio.MusicCurrentBank);
        builder.StoreA(audio.SfxActive);
        builder.StoreA(audio.SfxTick);
        builder.StoreA(audio.SfxDataPointerLow);
        builder.StoreA(audio.SfxDataPointerHigh);
        builder.StoreA(audio.SfxCurrentPointerLow);
        builder.StoreA(audio.SfxCurrentPointerHigh);
        builder.StoreA(audio.SfxDataBank);
        builder.StoreA(audio.SfxCurrentBank);
    }

    // A play passes its asset to the program's one routine for its kind (#4491): HL = the asset's data, E = its bank in
    // a banked-stream layout and D = an effect's channel mask. The routine brings the program's bank back.
    public void EmitMusicPlay(string themeId)
    {
        var label = MusicLabel(themeId);
        if (hardware.UsesBankedStreams)
        {
            var (bank, address) = Placement(label);
            builder.LoadHl(address);
            builder.Emit(0x1E, bank);                   // LD E,bank
        }
        else
        {
            builder.LoadHlLabel(label);
        }

        builder.Call(MusicPlayLabel);
    }

    public void EmitSfxPlay(string soundId)
    {
        var label = SoundEffectLabel(soundId);
        var channelMask = assets.SoundEffect(soundId).ChannelMask;
        if (hardware.UsesBankedStreams)
        {
            var (bank, address) = Placement(label);
            builder.LoadHl(address);
            builder.Emit(0x11, bank, channelMask);      // LD DE,mask:bank
        }
        else
        {
            builder.LoadHlLabel(label);
            builder.Emit(0x16, channelMask);            // LD D,mask
        }

        builder.Call(SoundEffectPlayLabel);
    }

    private (byte Bank, ushort Address) Placement(string label) =>
        context.RomData.TryGetPlacement(label, out var bank, out var address)
            ? (checked((byte)bank), address)
            : throw new InternalCompilerError($"The Game Boy placed no bank for the audio stream '{label}' the library added.");

    private bool UsesMusicPlayRoutine => operations.Contains(SdkAudioCall.MusicPlay);

    private bool UsesSoundEffectPlayRoutine => operations.Contains(SdkAudioCall.SfxPlay);

    // Starts the theme whose data HL points at, in bank E in a banked-stream layout.
    private void EmitMusicPlayRoutine()
    {
        if (!UsesMusicPlayRoutine)
        {
            return;
        }

        builder.Label(MusicPlayLabel);
        builder.Emit(0x7D);                             // LD A,L
        builder.StoreA(audio.MusicDataPointerLow);
        builder.Emit(0x7C);                             // LD A,H
        builder.StoreA(audio.MusicDataPointerHigh);
        if (hardware.UsesBankedStreams)
        {
            builder.Emit(0x7B);                         // LD A,E
            builder.StoreA(audio.MusicDataBank); // the trace reset selects it
        }

        // A preceding standalone SFX may have authored NR52/NR51/NR50 state, including powering the
        // APU down. Every music start establishes a known audible baseline before replaying its data.
        EmitEnableApuForPlayback();
        if (UsesSoundEffectRoutines)
        {
            // An effect's end must not give back a channel state of the previous song: zero channel registers
            // restore a channel with its DAC off and no note.
            var clearLabel = builder.CreateLabel("music_play_clear_channel_shadow");
            builder.LoadHl(audio.ChannelShadow);
            builder.Emit(0xAF);                         // XOR A
            builder.Emit(0x06, 0x20);                   // LD B,$20: NR10-$2F
            builder.Label(clearLabel);
            builder.StoreAToHlIncrement();              // LD (HL+),A
            builder.Emit(0x05);                         // DEC B
            builder.JumpRelative(0x20, clearLabel);     // JR NZ,clearLabel
        }

        builder.LoadAImmediate(MusicActiveOn);
        builder.StoreA(audio.MusicActive);
        builder.LoadAImmediate(0);
        builder.StoreA(audio.MusicTick);
        EmitResetApuTracePointerToStart();
        hardware.EmitRestoreProgramBank();
        builder.Emit(0xC9);                             // RET
    }

    // Starts the effect whose data HL points at, in bank E in a banked-stream layout, on the channels of mask D.
    private void EmitSoundEffectPlayRoutine()
    {
        if (!UsesSoundEffectPlayRoutine)
        {
            return;
        }

        builder.Label(SoundEffectPlayLabel);

        // Standalone effects own the complete DMG APU and may follow a previous effect that powered
        // it down. Overlay effects leave the active BGM's global state untouched.
        var apuReadyLabel = builder.CreateLabel("sfx_play_apu_ready");
        builder.LoadA(audio.MusicActive);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, apuReadyLabel);      // JP NZ,apuReadyLabel
        EmitEnableApuForPlayback();                     // keeps every register but A
        builder.Label(apuReadyLabel);

        builder.Emit(0x7D);                             // LD A,L
        builder.StoreA(audio.SfxDataPointerLow);
        builder.Emit(0x7C);                             // LD A,H
        builder.StoreA(audio.SfxDataPointerHigh);
        if (hardware.UsesBankedStreams)
        {
            builder.Emit(0x7B);                         // LD A,E
            builder.StoreA(audio.SfxDataBank); // the trace reset selects it
        }

        // SfxActive is the mask of the channels the effect owns (bit 0-3 = channel 1-4), non-zero while it plays. The
        // channels of an effect it cuts that it does not own go back now; the release keeps D.
        builder.Emit(0x7A);                             // LD A,D
        builder.Emit(0x2F);                             // CPL
        builder.LoadBFromA();
        builder.LoadA(audio.SfxActive);
        builder.Emit(0xA0);                             // AND B
        builder.JumpAbsolute(0xCD, SfxReleaseLabel);    // CALL
        builder.Emit(0x7A);                             // LD A,D
        builder.StoreA(audio.SfxActive);
        builder.LoadAImmediate(0);
        builder.StoreA(audio.SfxTick);
        EmitResetSfxApuTracePointerToStart();
        hardware.EmitRestoreProgramBank();
        builder.Emit(0xC9);                             // RET
    }

    private void EmitStopMusic()
    {
        builder.LoadAImmediate(0);
        builder.StoreA(audio.MusicActive);
        EmitSilenceApuChannels();
    }

    private void EmitStopSoundEffect()
    {
        if (!UsesSoundEffectRoutines)
        {
            return;                                 // no effect can be playing
        }

        var endLabel = builder.CreateLabel("sfx_stop_end");
        EmitSoundEffectTerminalTransition(endLabel);
        builder.Label(endLabel);
    }

    internal void EmitUpdateAudio()
    {
        var endLabel = builder.CreateLabel("audio_update_end");
        var sfxLabel = builder.CreateLabel("audio_update_sfx");

        builder.LoadA(audio.MusicActive);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, sfxLabel);       // JP Z,sfxLabel
        EmitUpdateApuTrace(sfxLabel);

        builder.Label(sfxLabel);
        if (UsesSoundEffectRoutines)
        {
            EmitUpdateSoundEffectApuTrace(endLabel);
        }

        builder.Label(endLabel);
    }

    private void EmitUpdateApuTrace(string endLabel)
    {
        var processLabel = builder.CreateLabel("audio_update_apu_process");
        var loopLabel = builder.CreateLabel("audio_update_apu_loop");

        builder.LoadA(audio.MusicTick);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, processLabel);   // JP Z,processLabel
        builder.SubtractAImmediate(1);
        builder.StoreA(audio.MusicTick);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, endLabel);       // JP NZ,endLabel

        // Read the next order entry: { bodyOffset (u16 from data start), waitAfter }.
        builder.Label(processLabel);
        EmitLoadMusicCurrentPointerToHl();          // HL -> order entry
        builder.LoadAFromHl();                      // body offset low
        builder.LoadEFromA();
        EmitAdvanceMusicHl();
        builder.LoadAFromHl();                      // body offset high
        builder.LoadDFromA();
        builder.Emit(0xB3);                         // OR E: body offset zero is the loop sentinel
        builder.JumpAbsolute(0xCA, loopLabel);      // JP Z,loopLabel
        EmitAdvanceMusicHl();                       // HL -> waitAfter
        builder.LoadAFromHl();
        builder.StoreA(audio.MusicTick);
        EmitAdvanceMusicHl();                       // HL -> next order entry
        EmitStoreHlToMusicCurrentPointer();

        // The pooled body never straddles a bank, so its bank leaves the order stream's (MusicCurrentBank) alone.
        EmitLoadMusicDataOffsetToHl(cursorBankAddress: null);
        EmitMusicRuns(endLabel);

        builder.Label(loopLabel);
        EmitResetApuTracePointerToLoop();
        builder.JumpAbsolute(endLabel);
    }

    // Plays the body HL points at, run by run (GameBoyMusicAssetCompiler.BuildApuTraceGroupBody). With effects
    // declared, the music shadows each write at shadow page : register offset, so an effect's end can give the channel
    // back, and holds back the chip's writes of a run while an effect owns its channel; no effect owns a global run
    // (bits 0), whose NR50-NR52 shadow bytes nothing reads. NR51 goes through EmitSoundPanningWrite where the program
    // holds it.
    private void EmitMusicRuns(string endLabel)
    {
        var runLabel = builder.CreateLabel("music_run");
        var globalLabel = builder.CreateLabel("music_run_global");
        builder.Label(runLabel);
        EmitReadRunHeader(endLabel);                // B = count, A = channel bits, Z for a global run
        if (HoldsSoundPanning)
        {
            builder.JumpAbsolute(0xCA, globalLabel); // JP Z: NR50-NR52
        }

        if (UsesSoundEffectRoutines)
        {
            var heldLabel = builder.CreateLabel("music_run_held");
            builder.LoadEFromA();
            builder.LoadA(audio.SfxActive);
            builder.Emit(0xA3);                     // AND E
            builder.Emit(0x16, audio.ShadowPage); // LD D,page
            builder.JumpAbsolute(0xC2, heldLabel);  // JP NZ: an effect owns the channel
            EmitRunWriteLoop(runLabel, shadow: true, chip: true);
            builder.Label(heldLabel);
            EmitRunWriteLoop(runLabel, shadow: true, chip: false);
        }
        else
        {
            EmitRunWriteLoop(runLabel);
        }

        if (HoldsSoundPanning)
        {
            builder.Label(globalLabel);
            EmitGlobalRunWriteLoop(runLabel);
        }
    }

    // B = the count of the run HL points at and A = its channel bits, zero (Z) for a global run, HL past its header; a
    // zero count ends the body.
    private void EmitReadRunHeader(string endLabel)
    {
        builder.LoadAFromHlIncrement();             // LD A,(HL+): channel bits (bits 7-4) | count (bits 3-0)
        builder.LoadEFromA();
        builder.AndImmediate(0x0F);
        builder.JumpAbsolute(0xCA, endLabel);       // JP Z: the body ends
        builder.LoadBFromA();
        builder.LoadAFromE();
        builder.Emit(0xCB, 0x37);                   // SWAP A
        builder.AndImmediate(0x0F);
    }

    // Writes the run's B (register offset, value) pairs HL points at, to the chip with LDH (C),A, to the shadow with
    // LD (DE),A (D = the shadow page), or to both, then goes on with the next run. Keeps D.
    private void EmitRunWriteLoop(string nextLabel, bool shadow = false, bool chip = true)
    {
        var loopLabel = builder.CreateLabel("apu_run_write");
        builder.Label(loopLabel);
        builder.LoadAFromHlIncrement();             // LD A,(HL+): register offset
        if (chip)
        {
            builder.LoadCFromA();
        }

        if (shadow)
        {
            builder.LoadEFromA();
        }

        builder.LoadAFromHlIncrement();             // LD A,(HL+): value
        if (shadow)
        {
            builder.Emit(0x12);                     // LD (DE),A
        }

        if (chip)
        {
            builder.Emit(0xE2);                     // LDH (C),A
        }

        builder.Emit(0x05);                         // DEC B
        builder.JumpRelative(0x20, loopLabel);      // JR NZ,loopLabel
        builder.JumpAbsolute(nextLabel);
    }

    // Writes a global run (NR50-NR52) to the chip, NR51 through EmitSoundPanningWrite, in a program that holds the
    // sound panning.
    private void EmitGlobalRunWriteLoop(string nextLabel)
    {
        var loopLabel = builder.CreateLabel("apu_global_run_write");
        builder.Label(loopLabel);
        builder.LoadAFromHlIncrement();             // LD A,(HL+): register offset
        builder.LoadCFromA();
        builder.LoadAFromHlIncrement();             // LD A,(HL+): value
        builder.LoadDFromA();
        EmitTraceRegisterWriteFromD();
        builder.Emit(0x05);                         // DEC B
        builder.JumpAbsolute(0xC2, loopLabel);      // JP NZ,loopLabel
        builder.JumpAbsolute(nextLabel);
    }

    // A program that declares sound effects arbitrates each channel between them and the music: the music shadows
    // its channels, and the routines the arbitration calls are emitted once in the fixed region.
    private bool UsesSoundEffectRoutines => assets.SoundEffects.Count > 0;

    private void EmitSoundEffectRoutines()
    {
        if (!UsesSoundEffectRoutines)
        {
            return;
        }

        // Gives the channels in A (bit 0-3 = channel 1-4) of an effect back. Over BGM each gets its shadowed
        // registers in order, so NRx4 comes last with the shadowed trigger bit and re-establishes the music's
        // note there; the BGM's next note re-writes them anyway. The wave RAM goes first, with channel 3's DAC
        // off. A standalone effect must not restore channel state shadowed by music that has stopped: every
        // sound channel is silenced, and global APU state is left for the next playback start to reset. Uses
        // A, B, C, E and HL.
        var restoreLabel = builder.CreateLabel("sfx_release_restore");
        var registersLabel = builder.CreateLabel("sfx_release_registers");
        var channelLoopLabel = builder.CreateLabel("sfx_release_channel_loop");
        var registerLoopLabel = builder.CreateLabel("sfx_release_register_loop");
        var skipChannelLabel = builder.CreateLabel("sfx_release_skip_channel");
        var nextChannelLabel = builder.CreateLabel("sfx_release_next_channel");
        builder.Label(SfxReleaseLabel);
        builder.Emit(0xB7);                         // OR A
        builder.Emit(0xC8);                         // RET Z: no channel to give back
        builder.LoadBFromA();
        builder.LoadA(audio.MusicActive);
        builder.Emit(0xB7);                         // OR A
        builder.JumpRelative(0x20, restoreLabel);   // JR NZ,restoreLabel
        EmitSilenceApuChannels();                   // A = 0
        builder.Emit(0xC9);                         // RET

        builder.Label(restoreLabel);
        builder.LoadAFromB();
        builder.AndImmediate(ChannelBit(3));
        builder.JumpRelative(0x28, registersLabel); // JR Z: the effect leaves the wave channel to the music
        builder.Emit(0xAF);                         // XOR A
        hardware.StoreHighRamA(0x1A);               // NR30: DAC off while wave RAM is written
        EmitWriteWaveRamShadow();
        builder.Label(registersLabel);
        builder.Emit(0x0E, 0x10);                   // LD C,$10 (NR10)
        builder.LoadHImmediate(audio.ShadowPage);
        builder.Label(channelLoopLabel);
        builder.Emit(0x1E, 5);                      // LD E,5: NRx0-NRx4
        builder.Emit(0xCB, 0x38);                   // SRL B: carry = the effect owned this channel
        builder.JumpRelative(0x30, skipChannelLabel); // JR NC: a channel the music kept
        builder.Label(registerLoopLabel);
        builder.Emit(0x69);                         // LD L,C
        builder.LoadAFromHl();
        builder.Emit(0xE2);                         // LDH (C),A
        builder.Emit(0x0C);                         // INC C
        builder.Emit(0x1D);                         // DEC E
        builder.JumpRelative(0x20, registerLoopLabel); // JR NZ,registerLoopLabel
        builder.JumpRelative(0x18, nextChannelLabel); // JR nextChannelLabel
        builder.Label(skipChannelLabel);
        builder.LoadAFromC();
        builder.AddAImmediate(5);
        builder.LoadCFromA();
        builder.Label(nextChannelLabel);
        builder.LoadAFromC();
        builder.CompareImmediate(0x24);             // NR50 ends the channel registers
        builder.JumpRelative(0x20, channelLoopLabel); // JR NZ,channelLoopLabel
        builder.Emit(0xC9);                         // RET
    }

    private static byte ChannelBit(int channel) => (byte)(1 << (channel - 1));

    // Copies the music's shadowed wave RAM to the chip. Uses A, C and HL.
    private void EmitWriteWaveRamShadow()
    {
        var loopLabel = builder.CreateLabel("apu_wave_shadow_loop");
        builder.LoadHl(audio.WaveRamShadow);
        builder.Emit(0x0E, 0x30);                   // LD C,$30
        builder.Label(loopLabel);
        builder.LoadAFromHlIncrement();             // LD A,(HL+)
        builder.Emit(0xE2);                         // LDH (C),A
        builder.Emit(0x0C);                         // INC C
        builder.LoadAFromC();
        builder.CompareImmediate(0x40);
        builder.JumpRelative(0x20, loopLabel);      // JR NZ,loopLabel
    }

    private void EmitUpdateSoundEffectApuTrace(string endLabel)
    {
        var processLabel = builder.CreateLabel("sfx_update_apu_process");
        var stopLabel = builder.CreateLabel("sfx_update_stop");

        builder.LoadA(audio.SfxActive);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, endLabel);       // JP Z,endLabel

        builder.LoadA(audio.SfxTick);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, processLabel);   // JP Z,processLabel
        builder.SubtractAImmediate(1);
        builder.StoreA(audio.SfxTick);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, endLabel);       // JP NZ,endLabel

        builder.Label(processLabel);
        EmitLoadSfxCurrentPointerToHl();            // HL -> order entry
        builder.LoadAFromHl();                      // body offset low
        builder.LoadEFromA();
        EmitAdvanceSfxHl();
        builder.LoadAFromHl();                      // body offset high
        builder.LoadDFromA();
        builder.Emit(0xB3);                         // OR E: body offset zero is the one-shot sentinel
        builder.JumpAbsolute(0xCA, stopLabel);      // JP Z,stopLabel
        EmitAdvanceSfxHl();                         // HL -> waitAfter
        builder.LoadAFromHl();
        builder.StoreA(audio.SfxTick);
        EmitAdvanceSfxHl();                         // HL -> next order entry
        EmitStoreHlToSfxCurrentPointer();

        EmitLoadSfxDataOffsetToHl(cursorBankAddress: null);
        EmitSoundEffectRuns(endLabel);

        builder.Label(stopLabel);
        EmitSoundEffectTerminalTransition(endLabel);
    }

    private void EmitSoundEffectTerminalTransition(string endLabel)
    {
        builder.LoadA(audio.SfxActive);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, endLabel);       // JP Z,endLabel: inactive stop is a no-op
        builder.JumpAbsolute(0xCD, SfxReleaseLabel); // CALL: give every channel of the effect back
        builder.LoadAImmediate(0);
        builder.StoreA(audio.SfxActive);
        builder.StoreA(audio.SfxTick);
        builder.StoreA(audio.SfxCurrentPointerLow);
        builder.StoreA(audio.SfxCurrentPointerHigh);
        builder.StoreA(audio.SfxCurrentBank);
        builder.JumpAbsolute(endLabel);
    }

    // Plays the effect's body HL points at, run by run. A standalone effect owns the complete APU; over BGM it writes
    // only the runs of the channels it owns (SfxActive), so its set-up of other channels and NR50-NR52 are dropped.
    private void EmitSoundEffectRuns(string endLabel)
    {
        var runLabel = builder.CreateLabel("sfx_run");
        var writeLabel = builder.CreateLabel("sfx_run_write");
        var skipLabel = builder.CreateLabel("sfx_run_skip");
        builder.Label(runLabel);
        EmitReadRunHeader(endLabel);                // B = count, A = channel bits
        builder.LoadEFromA();
        builder.LoadA(audio.MusicActive);
        builder.Emit(0xB7);                         // OR A
        builder.JumpRelative(0x28, writeLabel);     // JR Z: a standalone effect owns the complete APU
        builder.LoadA(audio.SfxActive);
        builder.Emit(0xA3);                         // AND E
        builder.JumpAbsolute(0xCA, skipLabel);      // JP Z: the BGM keeps this channel or the global registers
        builder.Label(writeLabel);
        if (HoldsSoundPanning)
        {
            var globalLabel = builder.CreateLabel("sfx_run_global");
            builder.LoadAFromE();
            builder.Emit(0xB7);                     // OR A
            builder.JumpAbsolute(0xCA, globalLabel); // JP Z: NR50-NR52
            EmitRunWriteLoop(runLabel);
            builder.Label(globalLabel);
            EmitGlobalRunWriteLoop(runLabel);
        }
        else
        {
            EmitRunWriteLoop(runLabel);
        }

        builder.Label(skipLabel);
        builder.Emit(0x58);                         // LD E,B
        builder.Emit(0x16, 0x00);                   // LD D,0
        builder.AddHlDe();
        builder.AddHlDe();                          // HL past the run's B pairs
        builder.JumpAbsolute(runLabel);
    }

    private void EmitEnableApuForPlayback()
    {
        builder.LoadAImmediate(0x80);
        hardware.StoreHighRamA(0x26);               // NR52: enable APU
        EmitSoundPanningWrite(() => builder.LoadAImmediate(0xFF)); // NR51: route channels
        builder.LoadAImmediate(0x77);
        hardware.StoreHighRamA(0x24);               // NR50: balanced master volume
    }

    // Whether a world's commit or the boot can hold the LCD off for Camera.Follow (#1507, #2370), which routes no
    // channel to the speakers until the follow shows the world (#1509).
    private bool HoldsSoundPanning => context.Video.HoldsDisplay;

    // NR51 = the value loadValue puts in A. In a program whose commits can hold the LCD off, the value is also the
    // routing the follow's show restores, and while a commit holds the LCD off it reaches only that: a music or an
    // effect that starts, or a trace that routes its channels, before the world shows sounds from the show on, with no
    // note hanging meanwhile (#1509). Keeps every register but A.
    private void EmitSoundPanningWrite(Action loadValue)
    {
        loadValue();
        if (!HoldsSoundPanning)
        {
            hardware.StoreHighRamA(0x25);           // NR51
            return;
        }

        var activation = ram.WorldActivation.Required();
        var held = builder.CreateLabel("apu_panning_held");
        builder.StoreA(activation.SavedSoundPanning);
        builder.LoadA(activation.HoldsDisplay);
        builder.Emit(0xB7);                         // OR A
        var write = builder.CreateLabel("apu_panning_write");
        builder.JumpRelative(0x28, write);          // JR Z: no follow holds the LCD off
        hardware.LoadHighRamA(0x40);                // LCDC
        builder.Emit(0xCB, 0x7F);                   // BIT 7,A
        builder.JumpRelative(0x28, held);           // JR Z: a commit holds the LCD off
        builder.Label(write);
        loadValue();
        hardware.StoreHighRamA(0x25);               // NR51
        builder.Label(held);
    }

    // LDH (C),D for a trace's register write, NR51 through EmitSoundPanningWrite. Keeps D and C.
    private void EmitTraceRegisterWriteFromD()
    {
        if (!HoldsSoundPanning)
        {
            builder.LoadAFromD();
            builder.Emit(0xE2);                     // LDH (C),A
            return;
        }

        var other = builder.CreateLabel("apu_trace_write_other");
        var done = builder.CreateLabel("apu_trace_write_done");
        builder.LoadAFromC();
        builder.CompareImmediate(0x25);
        builder.JumpRelative(0x20, other);          // JR NZ: not NR51
        EmitSoundPanningWrite(builder.LoadAFromD);
        builder.JumpRelative(0x18, done);           // JR
        builder.Label(other);
        builder.LoadAFromD();
        builder.Emit(0xE2);                         // LDH (C),A
        builder.Label(done);
    }

    private void EmitSilenceApuChannels()
    {
        hardware.StoreHighRamA(0x12);               // NR12: silence CH1 envelope
        hardware.StoreHighRamA(0x17);               // NR22: silence CH2 envelope
        hardware.StoreHighRamA(0x1A);               // NR30: disable CH3
        hardware.StoreHighRamA(0x21);               // NR42: silence CH4 envelope
    }

    // HL = the theme's data, its first bank selected in a banked-stream layout.
    private void EmitLoadMusicPointerToHl() =>
        EmitLoadBankedPointerToHl(
            audio.MusicDataBank,
            audio.MusicDataPointerLow,
            audio.MusicDataPointerHigh);

    private void EmitLoadMusicCurrentPointerToHl() =>
        EmitLoadBankedPointerToHl(
            audio.MusicCurrentBank,
            audio.MusicCurrentPointerLow,
            audio.MusicCurrentPointerHigh);

    // DE = the header's u16 at byte index (1: the order start, 3: the loop order) of the data HL points at. The
    // header lies in the data's first bank.
    private void EmitReadTraceHeaderWordToDe(int index)
    {
        for (var i = 0; i < index; i++)
        {
            builder.Emit(0x23);                     // INC HL
        }

        builder.LoadAFromHlIncrement();             // LD A,(HL+)
        builder.LoadEFromA();
        builder.LoadAFromHl();
        builder.LoadDFromA();
    }

    private void EmitResetApuTracePointerToStart()
    {
        EmitLoadMusicPointerToHl();
        EmitReadTraceHeaderWordToDe(1);             // the order start
        EmitLoadMusicDataOffsetToHl(audio.MusicCurrentBank);
        EmitStoreHlToMusicCurrentPointer();
    }

    private void EmitResetSfxApuTracePointerToStart()
    {
        EmitLoadSfxPointerToHl();
        EmitReadTraceHeaderWordToDe(1);             // the order start
        EmitLoadSfxDataOffsetToHl(audio.SfxCurrentBank);
        EmitStoreHlToSfxCurrentPointer();
    }

    private void EmitResetApuTracePointerToLoop()
    {
        EmitLoadMusicPointerToHl();
        EmitReadTraceHeaderWordToDe(3);             // the loop order
        EmitLoadMusicDataOffsetToHl(audio.MusicCurrentBank);
        EmitStoreHlToMusicCurrentPointer();
    }

    private void EmitStoreHlToMusicCurrentPointer()
    {
        builder.Emit(0x7D);                         // LD A,L
        builder.StoreA(audio.MusicCurrentPointerLow);
        builder.Emit(0x7C);                         // LD A,H
        builder.StoreA(audio.MusicCurrentPointerHigh);
    }

    // HL = the effect's data, its first bank selected in a banked-stream layout.
    private void EmitLoadSfxPointerToHl() =>
        EmitLoadBankedPointerToHl(
            audio.SfxDataBank,
            audio.SfxDataPointerLow,
            audio.SfxDataPointerHigh);

    private void EmitLoadSfxCurrentPointerToHl() =>
        EmitLoadBankedPointerToHl(
            audio.SfxCurrentBank,
            audio.SfxCurrentPointerLow,
            audio.SfxCurrentPointerHigh);

    private void EmitLoadBankedPointerToHl(ushort bankAddress, ushort lowAddress, ushort highAddress)
    {
        if (hardware.UsesBankedStreams)
        {
            builder.LoadA(bankAddress);
            hardware.EmitSelectRomBankFromA();
        }

        EmitLoadWordToHl(lowAddress, highAddress);
    }

    private void EmitLoadWordToHl(ushort lowAddress, ushort highAddress)
    {
        builder.LoadA(lowAddress);
        builder.LoadLFromA();
        builder.LoadA(highAddress);
        builder.Emit(0x67);                         // LD H,A
    }

    private void EmitStoreHlToSfxCurrentPointer()
    {
        builder.Emit(0x7D);                         // LD A,L
        builder.StoreA(audio.SfxCurrentPointerLow);
        builder.Emit(0x7C);                         // LD A,H
        builder.StoreA(audio.SfxCurrentPointerHigh);
    }

    // HL = the theme's data at offset DE, its bank selected and stored at cursorBankAddress for a cursor that
    // advances across banks (EmitAdvanceMusicHl).
    private void EmitLoadMusicDataOffsetToHl(ushort? cursorBankAddress) =>
        EmitLoadTraceDataOffsetToHl(
            audio.MusicDataPointerLow,
            audio.MusicDataPointerHigh,
            audio.MusicDataBank,
            cursorBankAddress);

    private void EmitLoadSfxDataOffsetToHl(ushort? cursorBankAddress) =>
        EmitLoadTraceDataOffsetToHl(
            audio.SfxDataPointerLow,
            audio.SfxDataPointerHigh,
            audio.SfxDataBank,
            cursorBankAddress);

    private void EmitLoadTraceDataOffsetToHl(
        ushort dataPointerLow,
        ushort dataPointerHigh,
        ushort dataBankAddress,
        ushort? cursorBankAddress)
    {
        EmitLoadWordToHl(dataPointerLow, dataPointerHigh);
        builder.AddHlDe();
        if (!hardware.UsesBankedStreams)
        {
            return;
        }

        // Resolve HL = dataPointer + DE into the banked window (0x4000..0x7FFF). Packed single-bank assets
        // never cross 0x8000 so ((H - 0x40) & 0xFF) >> 6 is 0 and H is unchanged; multi-bank assets start at
        // 0x4000 so ((H - 0x40) & 0xFF) >> 6 yields the bank delta 0..3 for any 16-bit offset DE.
        builder.LoadA(dataBankAddress);
        builder.LoadCFromA();
        builder.Emit(0x7C);                         // LD A,H
        builder.SubtractAImmediate(0x40);
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.AddAFromC();
        if (cursorBankAddress is { } cursorBank)
        {
            builder.StoreA(cursorBank);
        }

        hardware.EmitSelectRomBankFromA();
        builder.Emit(0x7C);                         // LD A,H
        builder.AndImmediate(0x3F);
        builder.OrImmediate(0x40);
        builder.Emit(0x67);                         // LD H,A
    }

    // Advances the order stream's cursor (HL) and its bank (MusicCurrentBank).
    private void EmitAdvanceMusicHl() => EmitAdvanceTraceHl(audio.MusicCurrentBank);

    private void EmitAdvanceSfxHl() => EmitAdvanceTraceHl(audio.SfxCurrentBank);

    private void EmitAdvanceTraceHl(ushort cursorBankAddress)
    {
        builder.Emit(0x23);                         // INC HL
        if (!hardware.UsesBankedStreams)
        {
            return;
        }

        // Crossing 0x8000 means the cursor walked past its 16 KiB window: rewind HL to 0x4000 and
        // advance the cursor's own bank so sequential reads continue transparently.
        var endLabel = builder.CreateLabel("audio_bank_advance_end");
        builder.Emit(0x7C);                         // LD A,H
        builder.CompareImmediate(0x80);
        builder.JumpAbsolute(0xC2, endLabel);       // JP NZ,endLabel
        builder.LoadHImmediate(0x40);
        builder.LoadA(cursorBankAddress);
        builder.AddAImmediate(1);
        builder.StoreA(cursorBankAddress);
        hardware.EmitSelectRomBankFromA();
        builder.Label(endLabel);
    }
}
