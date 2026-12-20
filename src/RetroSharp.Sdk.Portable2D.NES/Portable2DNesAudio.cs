namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's NES audio driver: it plays the APU traces of the program's music and sound effects
/// (<see cref="NesMusicAssetCompiler"/>), from the ROM streams the extension submits (<see cref="NesAudioRomData"/>), and
/// keeps its state in the library's <c>audio</c> and <c>audio_state</c> RAM blocks. The extension lowers the six audio
/// calls through it and emits its routines and bank tables where the fixed bank's referenced subroutines go. When the
/// extension submitted the streams as R7 bank segments it plays them through MMC3 R7, from the banks they were placed in.
/// </summary>
internal sealed class Portable2DNesAudio : ISdkAudioPlayer
{
    private const string ApuBodySubroutineLabel = "nes_apu_body";

    private readonly NesLoweringContext context;
    private readonly Portable2DNesAudioAssets assets;
    private readonly Portable2DNesRam.AudioBlock zeroPage;
    private readonly Portable2DNesRam.AudioStateBlock state;
    private readonly Lazy<NesMusicSequencePlacement?> musicSequencePlacement;
    private readonly bool countsTicks;
    private bool apuBodySubroutineReferenced;

    /// <param name="banked">Whether the extension submitted the streams as R7 bank segments, linked once they are placed.</param>
    /// <param name="countsTicks">Whether each update counts itself, which a program with a packed camera does.</param>
    internal Portable2DNesAudio(NesLoweringContext context, Portable2DNesAudioAssets assets, Portable2DNesRam ram, bool banked, bool countsTicks)
    {
        this.context = context;
        this.assets = assets;
        zeroPage = ram.Audio.Required();
        state = ram.AudioState.Required();
        musicSequencePlacement = new(() => banked ? NesAudioRomData.Link(assets, context.RomData) : null);
        this.countsTicks = countsTicks;
    }

    private INesCodeBuilder builder => context.Builder;

    private NesMusicSequencePlacement? MusicSequencePlacement => musicSequencePlacement.Value;

    public void EmitInit()
    {
        builder.LoadAImmediate(0x0F);
        builder.StoreAAbsolute(0x4015);
        builder.LoadAImmediate(0x40);
        builder.StoreAAbsolute(0x4017);
        EmitStateInitialization();
    }

    /// <summary>The boot's audio state, for a program that declares music or sound effects: boot has zeroed the RAM.</summary>
    internal void EmitBootState()
    {
        if (assets.Any)
        {
            EmitStateInitialization();
        }
    }

    /// <summary>The routine the updates call, when one did.</summary>
    internal void EmitRoutines()
    {
        if (apuBodySubroutineReferenced)
        {
            builder.MeasureFixedBankRoutines("audio routines", EmitApuBodySubroutine);
        }
    }

    /// <summary>The banks of each banked music's order entries, which its updates read.</summary>
    internal void EmitData()
    {
        if (MusicSequencePlacement is { } placement)
        {
            builder.MeasureFixedBankRoutines("audio routines", () => NesAudioRomData.EmitMusicSequenceBankTables(builder, placement));
        }
    }

    private void EmitStateInitialization()
    {
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.StoreAAbsolute(state.MusicLoopPointerLow);
        builder.StoreAAbsolute(state.MusicLoopPointerHigh);
        if (MusicSequencePlacement is not null)
        {
            builder.StoreAAbsolute(state.MusicOrderBank);
            builder.StoreAAbsolute(state.MusicLoopBank);
            builder.StoreAAbsolute(state.MusicOrderSegmentIndex);
            builder.StoreAAbsolute(state.MusicLoopSegmentIndex);
        }
        if (assets.SoundEffectAssetsInLoadOrder.Count > 0)
        {
            builder.StoreAAbsolute(state.SfxActive);
            builder.StoreAZeroPage(zeroPage.SfxPointerLow.ZeroPage());
            builder.StoreAZeroPage(zeroPage.SfxPointerHigh.ZeroPage());
            builder.StoreAAbsolute(state.SfxLinger);
            builder.StoreAAbsolute(state.SfxChannelEnable);
            builder.LoadAImmediate(0x0F);
            builder.StoreAAbsolute(state.MusicChannelEnable);
        }
    }

    public void EmitMusicPlay(string themeId)
    {
        if (!assets.MusicAssets.TryGetValue(themeId, out var asset))
        {
            throw new InternalCompilerError($"NES music asset '{themeId}' reached the audio emitter undeclared; the compiler rejects undeclared handles earlier.");
        }

        EmitMusicPlayChannelEnable();
        if (MusicSequencePlacement is { } placement)
        {
            EmitBankedMusicPlay(placement.Asset(asset.Name));
            return;
        }

        var label = NesAudioRomData.MusicDataLabel(asset.Name);
        builder.LoadAImmediateLabelLowByte(label, asset.OrderStartOffset);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.LoadAImmediateLabelHighByte(label, asset.OrderStartOffset);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.LoadAImmediateLabelLowByte(label, asset.LoopOrderOffset);
        builder.StoreAAbsolute(state.MusicLoopPointerLow);
        builder.LoadAImmediateLabelHighByte(label, asset.LoopOrderOffset);
        builder.StoreAAbsolute(state.MusicLoopPointerHigh);
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(zeroPage.MusicTick.ZeroPage());
    }

    public void EmitSfxPlay(string soundId)
    {
        if (!assets.SoundEffectAssets.TryGetValue(soundId, out var asset))
        {
            throw new InternalCompilerError($"NES SFX asset '{soundId}' reached the audio emitter undeclared; the compiler rejects undeclared handles earlier.");
        }

        // Replacing an effect first releases every channel owned by the old effect. This prevents a
        // narrower replacement from inheriting register/channel-enable state from its predecessor.
        var replacementReadyLabel = builder.CreateLabel("nes_sfx_replacement_ready");
        EmitSoundEffectTerminalTransition(replacementReadyLabel);
        builder.Label(replacementReadyLabel);

        // Point the cursor at the effect's first frame body and mark it active. The next audio-update
        // tick plays it. This must not touch the music order/body/tick state, otherwise the background
        // music desyncs on every trigger.
        if (MusicSequencePlacement is { } placement)
        {
            var sfx = placement.SoundEffect(asset.Name);
            builder.LoadAImmediate(checked((byte)(sfx.Start.CpuAddress & 0xFF)));
            builder.StoreAZeroPage(zeroPage.SfxPointerLow.ZeroPage());
            builder.LoadAImmediate(checked((byte)(sfx.Start.CpuAddress >> 8)));
            builder.StoreAZeroPage(zeroPage.SfxPointerHigh.ZeroPage());
            builder.LoadAImmediate(sfx.Start.PhysicalBank);
            builder.StoreAAbsolute(state.SfxBank);
        }
        else
        {
            var label = NesAudioRomData.SoundEffectDataLabel(asset.Name);
            builder.LoadAImmediateLabelLowByte(label);
            builder.StoreAZeroPage(zeroPage.SfxPointerLow.ZeroPage());
            builder.LoadAImmediateLabelHighByte(label);
            builder.StoreAZeroPage(zeroPage.SfxPointerHigh.ZeroPage());
        }
        builder.LoadAImmediate(asset.LingerFrames);
        builder.StoreAAbsolute(state.SfxLinger);
        builder.LoadAImmediate(asset.ChannelMask & 0x0F);
        builder.StoreAAbsolute(state.SfxChannelEnable);
        builder.LoadAImmediate(asset.ChannelMask);
        builder.StoreAAbsolute(state.SfxActive);
        EmitPrepareSoundEffectChannels(asset.ChannelMask);
    }

    public void EmitMusicStop()
    {
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicTick.ZeroPage());
        if (assets.SoundEffectAssetsInLoadOrder.Count == 0)
        {
            builder.StoreAAbsolute(0x4015);
            return;
        }

        builder.StoreAAbsolute(state.MusicChannelEnable);
        var noDpcmLabel = builder.CreateLabel("nes_music_stop_no_sfx_dpcm");
        var doneLabel = builder.CreateLabel("nes_music_stop_channels_done");
        builder.LoadAAbsolute(state.SfxActive);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.BranchRelative(0xF0, noDpcmLabel); // BEQ no active SFX
        builder.LoadAAbsolute(state.SfxChannelEnable);
        builder.AndZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.AndImmediate(0x0F);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.AndImmediate(0x10);
        builder.BranchRelative(0xF0, noDpcmLabel); // BEQ SFX does not own DPCM
        builder.LoadAAbsolute(0x4015);
        builder.AndImmediate(0x10);
        builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.JumpAbsolute(doneLabel);
        builder.Label(noDpcmLabel);
        builder.LoadAAbsolute(state.SfxActive);
        builder.BranchRelative(0xD0, doneLabel); // BNE tone-only SFX value is ready in scratch
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.Label(doneLabel);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAAbsolute(0x4015);
    }

    private void EmitMusicPlayChannelEnable()
    {
        builder.LoadAImmediate(0x0F);
        if (assets.SoundEffectAssetsInLoadOrder.Count == 0)
        {
            builder.StoreAAbsolute(0x4015);
            return;
        }

        builder.StoreAAbsolute(state.MusicChannelEnable);
        var directLabel = builder.CreateLabel("nes_music_play_channels_direct");
        var noDpcmLabel = builder.CreateLabel("nes_music_play_no_sfx_dpcm");
        var doneLabel = builder.CreateLabel("nes_music_play_channels_done");
        builder.LoadAAbsolute(state.SfxActive);
        builder.BranchRelative(0xF0, directLabel); // BEQ no active SFX
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.XorImmediate(0x0F);
        builder.AndImmediate(0x0F);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.LoadAAbsolute(state.SfxChannelEnable);
        builder.AndZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.AndImmediate(0x0F);
        builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.AndImmediate(0x10);
        builder.BranchRelative(0xF0, noDpcmLabel); // BEQ SFX does not own DPCM
        builder.LoadAAbsolute(0x4015);
        builder.AndImmediate(0x10);
        builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.Label(noDpcmLabel);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAAbsolute(0x4015);
        builder.JumpAbsolute(doneLabel);
        builder.Label(directLabel);
        builder.LoadAImmediate(0x0F);
        builder.StoreAAbsolute(0x4015);
        builder.Label(doneLabel);
    }

    public void EmitSfxStop()
    {
        var endLabel = builder.CreateLabel("nes_sfx_stop_end");
        EmitSoundEffectTerminalTransition(endLabel);
        builder.Label(endLabel);
    }

    public void EmitUpdate()
    {
        if (countsTicks)
        {
            builder.IncrementAbsolute(state.TickCount);
        }
        if (MusicSequencePlacement is not null)
        {
            EmitBankedAudioUpdate();
            return;
        }

        var hasSfx = assets.SoundEffectAssetsInLoadOrder.Count > 0;
        var doneLabel = builder.CreateLabel("nes_audio_done");
        var processOrderLabel = builder.CreateLabel("nes_audio_process_order");
        var hasActiveMusicLabel = builder.CreateLabel("nes_audio_active");
        var tickExpiredLabel = builder.CreateLabel("nes_audio_tick_expired");
        var hasBodyLabel = builder.CreateLabel("nes_audio_has_body");
        var tickNonZeroLabel = builder.CreateLabel("nes_audio_tick_nonzero");

        builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.BranchRelative(0xD0, hasActiveMusicLabel); // BNE hasActiveMusicLabel (LDA sets Z)
        builder.JumpAbsolute(doneLabel);
        builder.Label(hasActiveMusicLabel);

        builder.LoadAZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.BranchRelative(0xF0, processOrderLabel); // BEQ processOrderLabel (LDA sets Z)
        builder.DecrementZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.LoadAZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.BranchRelative(0xF0, tickExpiredLabel); // BEQ tickExpiredLabel (LDA sets Z)
        builder.JumpAbsolute(doneLabel);
        builder.Label(tickExpiredLabel);

        builder.Label(processOrderLabel);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.IncrementY();
        builder.LoadAIndirectY(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicBodyPointerHigh.ZeroPage());
        builder.LoadAZeroPage(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.OrZeroPage(zeroPage.MusicBodyPointerHigh.ZeroPage());
        builder.BranchRelative(0xD0, hasBodyLabel); // BNE hasBodyLabel (ORA sets Z)
        builder.LoadAAbsolute(state.MusicLoopPointerLow);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.LoadAAbsolute(state.MusicLoopPointerHigh);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.JumpAbsolute(processOrderLabel);

        builder.Label(hasBodyLabel);
        builder.IncrementY();
        builder.LoadAIndirectY(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicTick.ZeroPage());
        EmitAdvanceMusicOrderPointer();
        EmitPlayApuBody(sfxPath: false);

        builder.LoadAZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.BranchRelative(0xD0, tickNonZeroLabel); // BNE tickNonZeroLabel (LDA sets Z)
        builder.JumpAbsolute(processOrderLabel);
        builder.Label(tickNonZeroLabel);

        builder.Label(doneLabel);

        if (hasSfx)
        {
            var endLabel = builder.CreateLabel("nes_audio_end");
            EmitSoundEffectUpdate(endLabel);
            builder.Label(endLabel);
        }
    }

    private void EmitBankedMusicPlay(NesLinkedMusicAsset asset)
    {
        builder.LoadAImmediate((byte)asset.OrderStart.CpuAddress);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.LoadAImmediate((byte)(asset.OrderStart.CpuAddress >> 8));
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.LoadAImmediate((byte)asset.LoopOrder.CpuAddress);
        builder.StoreAAbsolute(state.MusicLoopPointerLow);
        builder.LoadAImmediate((byte)(asset.LoopOrder.CpuAddress >> 8));
        builder.StoreAAbsolute(state.MusicLoopPointerHigh);
        builder.LoadAImmediate(asset.OrderStart.PhysicalBank);
        builder.StoreAAbsolute(state.MusicOrderBank);
        builder.LoadAImmediate(asset.LoopOrder.PhysicalBank);
        builder.StoreAAbsolute(state.MusicLoopBank);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(state.MusicOrderSegmentIndex);
        builder.LoadAImmediate(asset.LoopOrderSegmentIndex);
        builder.StoreAAbsolute(state.MusicLoopSegmentIndex);
        var bankTable = NesAudioRomData.MusicSequenceBankTableLabel(asset.Name);
        builder.LoadAImmediateLabelLowByte(bankTable);
        builder.StoreAAbsolute(state.MusicOrderBankTableLow);
        builder.LoadAImmediateLabelHighByte(bankTable);
        builder.StoreAAbsolute(state.MusicOrderBankTableHigh);
        builder.LoadAImmediate(0);
        builder.StoreAZeroPage(zeroPage.MusicTick.ZeroPage());
    }

    private void EmitBankedAudioUpdate()
    {
        var hasSfx = assets.SoundEffectAssetsInLoadOrder.Count > 0;
        var doneLabel = builder.CreateLabel("nes_banked_audio_done");
        var restoreR7Label = builder.CreateLabel("nes_banked_audio_restore_r7");
        var processOrderLabel = builder.CreateLabel("nes_banked_audio_process_order");
        var hasActiveMusicLabel = builder.CreateLabel("nes_banked_audio_active");
        var tickExpiredLabel = builder.CreateLabel("nes_banked_audio_tick_expired");
        var hasBodyLabel = builder.CreateLabel("nes_banked_audio_has_body");
        var tickNonZeroLabel = builder.CreateLabel("nes_banked_audio_tick_nonzero");

        builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R7Shadow);
        builder.StoreAAbsolute(state.MusicEntryR7Bank);
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.BranchRelative(0xD0, hasActiveMusicLabel); // BNE hasActiveMusicLabel
        builder.JumpAbsolute(doneLabel);
        builder.Label(hasActiveMusicLabel);

        builder.LoadAZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.BranchRelative(0xF0, processOrderLabel); // BEQ processOrderLabel
        builder.DecrementZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.LoadAZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.BranchRelative(0xF0, tickExpiredLabel); // BEQ tickExpiredLabel
        builder.JumpAbsolute(doneLabel);
        builder.Label(tickExpiredLabel);

        builder.Label(processOrderLabel);
        EmitSelectR7(state.MusicOrderBank);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAAbsolute(state.MusicBodyBank);
        builder.IncrementY();
        builder.LoadAIndirectY(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.IncrementY();
        builder.LoadAIndirectY(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicBodyPointerHigh.ZeroPage());
        builder.LoadAZeroPage(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.OrZeroPage(zeroPage.MusicBodyPointerHigh.ZeroPage());
        builder.BranchRelative(0xD0, hasBodyLabel); // BNE hasBodyLabel
        builder.LoadAAbsolute(state.MusicLoopPointerLow);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.LoadAAbsolute(state.MusicLoopPointerHigh);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.LoadAAbsolute(state.MusicLoopBank);
        builder.StoreAAbsolute(state.MusicOrderBank);
        builder.LoadAAbsolute(state.MusicLoopSegmentIndex);
        builder.StoreAAbsolute(state.MusicOrderSegmentIndex);
        builder.JumpAbsolute(processOrderLabel);

        builder.Label(hasBodyLabel);
        builder.IncrementY();
        builder.LoadAIndirectY(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicTick.ZeroPage());
        EmitAdvanceBankedMusicOrderPointer();
        EmitSelectR7(state.MusicBodyBank);
        EmitPlayApuBody(sfxPath: false);

        builder.LoadAZeroPage(zeroPage.MusicTick.ZeroPage());
        builder.BranchRelative(0xD0, tickNonZeroLabel); // BNE tickNonZeroLabel
        builder.JumpAbsolute(processOrderLabel);
        builder.Label(tickNonZeroLabel);
        builder.Label(doneLabel);

        if (hasSfx)
        {
            EmitSoundEffectUpdate(restoreR7Label, selectBankedR7: true);
        }

        builder.Label(restoreR7Label);
        EmitSelectR7(state.MusicEntryR7Bank);
    }

    private void EmitAdvanceBankedMusicOrderPointer()
    {
        var noCarryLabel = builder.CreateLabel("nes_banked_audio_order_no_carry");
        var doneLabel = builder.CreateLabel("nes_banked_audio_order_advanced");
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.ClearCarry();
        builder.AddImmediate(NesMusicSequenceLinker.BankedOrderEntrySize);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.BranchRelative(0x90, noCarryLabel); // BCC noCarryLabel
        builder.IncrementZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.Label(noCarryLabel);
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.CompareImmediate((NesR7Window.CpuAddress + NesMusicSequenceLinker.BankSize) >> 8);
        builder.BranchRelative(0xD0, doneLabel); // BNE doneLabel

        builder.LoadAImmediate(NesR7Window.CpuAddress & 0xFF);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.LoadAImmediate(NesR7Window.CpuAddress >> 8);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.IncrementAbsolute(state.MusicOrderSegmentIndex);
        builder.LoadAAbsolute(state.MusicOrderBankTableLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAAbsolute(state.MusicOrderBankTableHigh);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadYAbsolute(state.MusicOrderSegmentIndex);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(state.MusicOrderBank);
        builder.Label(doneLabel);
    }

    private void EmitSelectR7(ushort bankAddress)
    {
        builder.MapsR7Away();
        builder.LoadAAbsolute(bankAddress);
        builder.CallSubroutine(context.Hardware.Mmc3SelectR7Label);
    }

    // Compact one-shot APU SFX engine, ticked right after the music engine each audio-update tick.
    // It walks one frame body per tick from a zero-page cursor, keeping state fully independent from
    // the music sequencer (it never touches the music order/body/tick pointers, which previously
    // corrupted the background music). A 0xFF marker byte ends the effect.
    private void EmitSoundEffectUpdate(string endLabel, bool selectBankedR7 = false)
    {
        var stopLabel = builder.CreateLabel("nes_sfx_stop");
        var playFrameLabel = builder.CreateLabel("nes_sfx_play");
        var noCarryLabel = builder.CreateLabel("nes_sfx_no_carry");

        builder.LoadAAbsolute(state.SfxActive);
        if (selectBankedR7)
        {
            var activeLabel = builder.CreateLabel("nes_sfx_active");
            builder.BranchRelative(0xD0, activeLabel); // BNE activeLabel (LDA sets Z)
            builder.JumpAbsolute(endLabel);
            builder.Label(activeLabel);
            EmitSelectR7(state.SfxBank);
        }
        else
        {
            builder.BranchRelative(0xF0, endLabel); // BEQ endLabel (no effect playing; LDA sets Z)
        }

        builder.LoadAZeroPage(zeroPage.SfxPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.LoadAZeroPage(zeroPage.SfxPointerHigh.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicBodyPointerHigh.ZeroPage());

        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.CompareImmediate(0xFF);
        builder.BranchRelative(0xD0, playFrameLabel); // BNE playFrameLabel (has a frame body)

        // Register frames exhausted: keep the effect's channels owned (music still muted) for LingerFrames
        // more ticks so the note rings out fully, then release the channel.
        builder.LoadAAbsolute(state.SfxLinger);
        builder.BranchRelative(0xF0, stopLabel); // BEQ stopLabel (linger done; LDA sets Z)
        builder.DecrementAbsolute(state.SfxLinger);
        builder.JumpAbsolute(endLabel);

        // Play this frame's body (X = $FF, so the effect writes its owned channels directly).
        // The shared body player returns Y = bytes consumed (1 + 2 * writeCount), which advances the
        // cursor to the next frame body.
        builder.Label(playFrameLabel);
        EmitPlayApuBody(sfxPath: true);
        builder.TransferYToA();
        builder.ClearCarry();
        builder.AddZeroPage(zeroPage.SfxPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.SfxPointerLow.ZeroPage());
        builder.BranchRelative(0x90, noCarryLabel); // BCC noCarryLabel
        builder.IncrementZeroPage(zeroPage.SfxPointerHigh.ZeroPage());
        builder.Label(noCarryLabel);
        builder.JumpAbsolute(endLabel);

        builder.Label(stopLabel);
        EmitSoundEffectTerminalTransition(endLabel);
    }

    private void EmitSoundEffectTerminalTransition(string endLabel)
    {
        builder.LoadAAbsolute(state.SfxActive);
        builder.BranchRelative(0xF0, endLabel); // BEQ endLabel: inactive stop is a no-op

        // Snapshot whether DPCM is actually still running. Preserving an authored enable-shadow bit
        // here could restart a completed sample when $4015 is written during channel release.
        builder.LoadAAbsolute(0x4015);
        builder.AndImmediate(0x10);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.LoadAAbsolute(state.SfxActive);
        builder.XorImmediate(0x1F);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.AndZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);

        var releaseChannelsLabel = builder.CreateLabel("nes_sfx_release_channels");
        var clearStateLabel = builder.CreateLabel("nes_sfx_clear_state");
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.BranchRelative(0xF0, releaseChannelsLabel); // BEQ standalone SFX
        builder.LoadAAbsolute(state.MusicChannelEnable);
        builder.AndImmediate(0x0F);
        builder.AndZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);

        // First disable the owned channels to clear their length/DPCM state, then re-enable only the
        // BGM's tone-channel mask. No old tone registers or DPCM address/length state are restored.
        builder.Label(releaseChannelsLabel);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAAbsolute(0x4015);
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.BranchRelative(0xF0, clearStateLabel); // BEQ no BGM channels to re-enable
        builder.LoadAAbsolute(state.MusicChannelEnable);
        builder.AndImmediate(0x0F);
        builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAAbsolute(0x4015);

        builder.Label(clearStateLabel);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(state.SfxActive);
        builder.StoreAZeroPage(zeroPage.SfxPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.SfxPointerHigh.ZeroPage());
        builder.StoreAAbsolute(state.SfxLinger);
        builder.StoreAAbsolute(state.SfxChannelEnable);
    }

    private void EmitPrepareSoundEffectChannels(byte channelMask)
    {
        var musicActiveLabel = builder.CreateLabel("nes_sfx_prepare_music");
        var doneLabel = builder.CreateLabel("nes_sfx_prepare_done");
        var toneMask = channelMask & 0x0F;
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.BranchRelative(0xD0, musicActiveLabel); // BNE active BGM
        if (toneMask != 0)
        {
            builder.LoadAImmediate(toneMask);
            builder.StoreAAbsolute(0x4015);
        }
        builder.JumpAbsolute(doneLabel);

        builder.Label(musicActiveLabel);
        builder.LoadAAbsolute(0x4015);
        builder.AndImmediate(0x10 & ~channelMask);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.LoadAAbsolute(state.MusicChannelEnable);
        builder.AndImmediate(0x0F & ~channelMask);
        builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAAbsolute(0x4015); // disable and clear the channels being preempted
        if (toneMask != 0)
        {
            builder.OrImmediate(toneMask);
            builder.StoreAAbsolute(0x4015); // tone channels are ready for the SFX's next trigger
        }
        builder.Label(doneLabel);
    }

    // Plays the APU trace body pointed to by MusicBodyPointer via the shared subroutine. For music,
    // X carries the active SFX channel mask so writes to owned voices can be suppressed. The SFX path
    // uses $FF as a sentinel and writes its own voice registers directly.
    private void EmitPlayApuBody(bool sfxPath)
    {
        if (sfxPath)
        {
            builder.LoadXImmediate(0xFF);
        }
        else if (assets.SoundEffectAssetsInLoadOrder.Count > 0)
        {
            builder.LoadXAbsolute(state.SfxActive);
        }
        else
        {
            builder.LoadXImmediate(0);
        }

        builder.CallSubroutine(ApuBodySubroutineLabel);
        apuBodySubroutineReferenced = true;
    }

    private void EmitApuBodySubroutine()
    {
        var muteSfxChannel = assets.SoundEffectAssetsInLoadOrder.Count > 0;
        var commandLoopLabel = builder.CreateLabel("nes_apu_body_loop");
        var hasCommandsLabel = builder.CreateLabel("nes_apu_body_has_commands");
        var afterBodyLabel = builder.CreateLabel("nes_apu_body_after");

        builder.Label(ApuBodySubroutineLabel);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.StoreAZeroPage(zeroPage.MusicCommandCount.ZeroPage());
        builder.IncrementY();
        builder.LoadAZeroPage(zeroPage.MusicCommandCount.ZeroPage());
        builder.BranchRelative(0xD0, hasCommandsLabel); // BNE hasCommandsLabel
        builder.JumpAbsolute(afterBodyLabel); // empty frame body

        builder.Label(hasCommandsLabel);
        builder.Label(commandLoopLabel);
        builder.LoadAIndirectY(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.IncrementY();
        builder.LoadAIndirectY(zeroPage.MusicBodyPointerLow.ZeroPage());
        builder.IncrementY();
        EmitNesApuRegisterWrite(muteSfxChannel);
        builder.DecrementZeroPage(zeroPage.MusicCommandCount.ZeroPage());
        builder.BranchRelative(0xF0, afterBodyLabel); // BEQ afterBodyLabel
        builder.JumpAbsolute(commandLoopLabel);

        builder.Label(afterBodyLabel);
        builder.Return();
    }

    private void EmitAdvanceMusicOrderPointer()
    {
        var noCarryLabel = builder.CreateLabel("nes_audio_order_no_carry");
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.ClearCarry();
        builder.AddImmediate(3);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerLow.ZeroPage());
        builder.BranchRelative(0x90, noCarryLabel); // BCC noCarryLabel
        builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
        builder.Label(noCarryLabel);
    }

    private void EmitNesApuRegisterWrite(bool muteSfxChannel)
    {
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreYZeroPage(NesLoweringMemory.Runtime.ByteScratch);

        string? doneLabel = null;
        if (muteSfxChannel)
        {
            var musicPathLabel = builder.CreateLabel("nes_apu_music_path");
            var musicPulse1Label = builder.CreateLabel("nes_apu_music_pulse1");
            var musicPulse2Label = builder.CreateLabel("nes_apu_music_pulse2");
            var musicTriangleLabel = builder.CreateLabel("nes_apu_music_triangle");
            var musicNoiseLabel = builder.CreateLabel("nes_apu_music_noise");
            var musicDpcmLabel = builder.CreateLabel("nes_apu_music_dpcm");
            var musicGlobalLabel = builder.CreateLabel("nes_apu_music_global");
            var musicUnsupportedGlobalLabel = builder.CreateLabel("nes_apu_music_unsupported_global");
            var musicChannelEnableLabel = builder.CreateLabel("nes_apu_music_channel_enable");
            var musicChannelEnableDirectLabel = builder.CreateLabel("nes_apu_music_channel_enable_direct");
            var musicChannelEnableNoDpcmLabel = builder.CreateLabel("nes_apu_music_channel_enable_no_dpcm");
            var sfxPathLabel = builder.CreateLabel("nes_apu_sfx_path");
            var sfxGlobalLabel = builder.CreateLabel("nes_apu_sfx_global");
            var sfxFrameCounterLabel = builder.CreateLabel("nes_apu_sfx_frame_counter");
            var sfxChannelEnableLabel = builder.CreateLabel("nes_apu_sfx_channel_enable");
            var sfxChannelEnableStandaloneLabel = builder.CreateLabel("nes_apu_sfx_channel_enable_standalone");
            var sfxChannelEnableNoDpcmLabel = builder.CreateLabel("nes_apu_sfx_channel_enable_no_dpcm");
            var writeHardwareLabel = builder.CreateLabel("nes_apu_write");
            doneLabel = builder.CreateLabel("nes_apu_write_done");

            builder.CompareXImmediate(0xFF);
            builder.BranchRelative(0xD0, musicPathLabel); // BNE musicPathLabel
            builder.JumpAbsolute(sfxPathLabel);

            // BGM writes continue to advance while an SFX is active, but only non-owned channels
            // reach hardware. A later authored trigger therefore starts normally after ownership is
            // released; no stale note is restored at the transition.
            builder.Label(musicPathLabel);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.CompareImmediate(0x04);
            builder.BranchRelative(0x90, musicPulse1Label); // BCC pulse 1
            builder.CompareImmediate(0x08);
            builder.BranchRelative(0x90, musicPulse2Label); // BCC pulse 2
            builder.CompareImmediate(0x0C);
            builder.BranchRelative(0x90, musicTriangleLabel); // BCC triangle
            builder.CompareImmediate(0x10);
            builder.BranchRelative(0x90, musicNoiseLabel); // BCC noise
            builder.CompareImmediate(0x14);
            builder.BranchRelative(0x90, musicDpcmLabel); // BCC DPCM
            builder.JumpAbsolute(musicGlobalLabel);

            EmitSkipOwnedMusicChannel(musicPulse1Label, 0x01, writeHardwareLabel, doneLabel);
            EmitSkipOwnedMusicChannel(musicPulse2Label, 0x02, writeHardwareLabel, doneLabel);
            EmitSkipOwnedMusicChannel(musicTriangleLabel, 0x04, writeHardwareLabel, doneLabel);
            EmitSkipOwnedMusicChannel(musicNoiseLabel, 0x08, writeHardwareLabel, doneLabel);
            EmitSkipOwnedMusicChannel(musicDpcmLabel, 0x10, writeHardwareLabel, doneLabel);

            builder.Label(musicGlobalLabel);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.CompareImmediate(0x15);
            builder.BranchRelative(0xF0, musicChannelEnableLabel); // BEQ $4015
            builder.CompareImmediate(0x17);
            builder.BranchRelative(0xD0, musicUnsupportedGlobalLabel); // BNE unsupported global register
            builder.JumpAbsolute(writeHardwareLabel); // BGM owns $4017
            builder.Label(musicUnsupportedGlobalLabel);
            builder.JumpAbsolute(doneLabel);

            // A BGM $4015 write owns every non-SFX bit. Preserve the SFX tone enables and the actual
            // DPCM-active status rather than restarting an already-finished SFX sample.
            builder.Label(musicChannelEnableLabel);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.AndImmediate(0x1F);
            builder.StoreAAbsolute(state.MusicChannelEnable);
            builder.CompareXImmediate(0);
            builder.BranchRelative(0xF0, musicChannelEnableDirectLabel); // BEQ no active SFX
            builder.TransferXToA();
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.XorImmediate(0x1F);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.LoadAAbsolute(state.MusicChannelEnable);
            builder.AndZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.LoadAAbsolute(state.SfxChannelEnable);
            builder.AndZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.AndImmediate(0x0F);
            builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.AndImmediate(0x10);
            builder.BranchRelative(0xF0, musicChannelEnableNoDpcmLabel); // BEQ SFX does not own DPCM
            builder.LoadAAbsolute(0x4015);
            builder.AndImmediate(0x10);
            builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.Label(musicChannelEnableNoDpcmLabel);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.StoreAAbsolute(0x4015);
            builder.JumpAbsolute(doneLabel);
            builder.Label(musicChannelEnableDirectLabel);
            builder.LoadAAbsolute(state.MusicChannelEnable);
            builder.StoreAAbsolute(0x4015);
            builder.JumpAbsolute(doneLabel);

            // SFX voice registers are direct. Its $4015 writes are merged with the BGM's non-owned
            // channels; $4017 remains standalone-only because it is global frame-sequencer state.
            builder.Label(sfxPathLabel);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.CompareImmediate(0x14);
            builder.BranchRelative(0xB0, sfxGlobalLabel); // BCS global register
            builder.JumpAbsolute(writeHardwareLabel);
            builder.Label(sfxGlobalLabel);
            builder.CompareImmediate(0x15);
            builder.BranchRelative(0xF0, sfxChannelEnableLabel); // BEQ $4015
            builder.CompareImmediate(0x17);
            builder.BranchRelative(0xD0, doneLabel); // BNE unsupported global register
            builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
            builder.BranchRelative(0xD0, sfxFrameCounterLabel); // BNE active BGM owns $4017
            builder.JumpAbsolute(writeHardwareLabel);
            builder.Label(sfxFrameCounterLabel);
            builder.JumpAbsolute(doneLabel);

            builder.Label(sfxChannelEnableLabel);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.AndImmediate(0x1F);
            builder.StoreAAbsolute(state.SfxChannelEnable);
            builder.LoadAZeroPage(zeroPage.MusicOrderPointerHigh.ZeroPage());
            builder.BranchRelative(0xF0, sfxChannelEnableStandaloneLabel); // BEQ no BGM
            builder.LoadAAbsolute(state.SfxActive);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.XorImmediate(0x1F);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.LoadAAbsolute(state.MusicChannelEnable);
            builder.AndZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
            builder.AndImmediate(0x0F);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.LoadAAbsolute(state.SfxChannelEnable);
            builder.AndZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
            builder.AndImmediate(0x10);
            builder.BranchRelative(0xD0, sfxChannelEnableNoDpcmLabel); // BNE SFX owns DPCM
            builder.LoadAAbsolute(0x4015);
            builder.AndImmediate(0x10);
            builder.OrZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.StoreAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.Label(sfxChannelEnableNoDpcmLabel);
            builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
            builder.StoreAAbsolute(0x4015);
            builder.JumpAbsolute(doneLabel);
            builder.Label(sfxChannelEnableStandaloneLabel);
            builder.LoadAAbsolute(state.SfxChannelEnable);
            builder.StoreAAbsolute(0x4015);
            builder.JumpAbsolute(doneLabel);

            builder.Label(writeHardwareLabel);
        }

        builder.LoadAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAImmediate(0x40);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadYImmediate(0);
        builder.LoadAZeroPage(NesLoweringMemory.Runtime.TransferLow);
        builder.StoreAIndirectY(NesLoweringMemory.Runtime.IndexScratch);

        if (doneLabel is not null)
        {
            builder.Label(doneLabel);
        }

        builder.LoadYZeroPage(NesLoweringMemory.Runtime.ByteScratch);
    }

    private void EmitSkipOwnedMusicChannel(string label, byte channelBit, string writeHardwareLabel, string doneLabel)
    {
        var ownedLabel = builder.CreateLabel("nes_apu_music_channel_owned");
        builder.Label(label);
        builder.TransferXToA();
        builder.AndImmediate(channelBit);
        builder.BranchRelative(0xD0, ownedLabel); // BNE channel is owned by SFX
        builder.JumpAbsolute(writeHardwareLabel);
        builder.Label(ownedLabel);
        builder.JumpAbsolute(doneLabel);
    }

}
