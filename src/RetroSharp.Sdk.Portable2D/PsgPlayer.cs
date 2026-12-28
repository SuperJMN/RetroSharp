namespace RetroSharp.Sdk.Portable2D;

/// <summary>SN76489 playback shared by the Sega targets. Only the instruction selection,
/// addressing and stream banking depend on the machine.</summary>
public abstract class PsgPlayer(PsgAssets assets) : ISdkAudioPlayer
{
    protected bool HasFm => assets.HasFm;
    protected IEnumerable<PsgAsset> Streams => assets.Streams;

    protected const string InitLabel = "audio_init";
    protected const string UpdateLabel = "audio_update";
    protected const string MusicPlayLabel = "music_play";
    protected const string MusicStopLabel = "music_stop";
    protected const string MusicSilenceLabel = "music_silence";
    protected const string SfxPlayLabel = "sfx_play";
    protected const string SfxStopLabel = "sfx_stop";
    protected const string SfxReleaseLabel = "sfx_release";
    protected const string RestoreLabel = "psg_restore";
    protected const string SilenceTableLabel = "psg_silence";

    /// <summary>Where an event's count would be: the effect ends, or the music continues at its loop event.</summary>
    public const byte EndOfStream = 0xFF;

    protected const int Channels = 4;
    protected const int Registers = PsgTraceCompiler.Registers;
    protected const int ToneChannels = 3;
    protected const int ShadowLength = Registers + ToneChannels;

    protected static byte[] SilentShadow()
    {
        var silent = PsgTraceCompiler.SilentRegisters();
        var shadow = new byte[ShadowLength];
        for (int i = 0; i < Registers; i++) shadow[i] = PsgTraceCompiler.Encode(i, silent[i])[0];
        return shadow;
    }

    protected static string EventsLabel(PsgAsset asset) => $"audio_{asset.Symbol}_events";

    protected static string LoopLabel(PsgAsset asset) => $"audio_{asset.Symbol}_loop";

    public void EmitInit() => Call(InitLabel);
    public void EmitUpdate() => Call(UpdateLabel);
    public void EmitMusicStop() => Call(MusicStopLabel);
    public void EmitSfxStop() => Call(SfxStopLabel);

    public void EmitMusicPlay(string symbol)
    {
        LoadMusic(assets.MusicAsset(symbol));
        Call(MusicPlayLabel);
    }

    public void EmitSfxPlay(string symbol)
    {
        LoadEffect(assets.SoundEffectAsset(symbol));
        Call(SfxPlayLabel);
    }

    protected void EmitPlayer()
    {
        EmitMusicControl();
        Label(UpdateLabel);
        // Keep advancing the music shadow even for channels the effect owns.
        MusicEvent(() =>
        {
            ShadowByte();
            SkipIfOwned(MusicSkip);
            WriteByte();
            Label(MusicSkip);
        });
        EffectEvent(SfxReleaseLabel);

        Label(SfxPlayLabel);
        // Return only channels the replacement does not take.
        LoadPreviousAndNewMasks();
        Complement();
        IntersectPrevious();
        RestoreAndStartEffect();

        Label(SfxStopLabel);
        LoadEffectMask();
        Label(SfxReleaseLabel);
        ClearEffectKeepingMask();
        JumpToRestore();

        Label(RestoreLabel);
        RestoreChannels(() =>
        {
            for (int channel = 0; channel < Channels; channel++)
            {
                var next = $"{RestoreLabel}_after_{channel}";
                SkipUnlessSelected(channel, next);
                WriteShadow(channel * 2);
                if (channel < ToneChannels) WriteShadow(Registers + channel);
                WriteShadow(channel * 2 + 1);
                Label(next);
            }
        });
    }

    // Starting or stopping music resets its shadow, leaving an active effect alone.
    protected void SilenceMusic()
    {
        LoadEffectMask();
        Complement();
        KeepChannels();
        JumpToRestore();
    }

    private const string MusicSkip = UpdateLabel + "_music_skip";
    protected abstract void Label(string name);
    protected abstract void Call(string routine);
    protected abstract void LoadMusic(PsgAsset asset);
    protected abstract void LoadEffect(PsgAsset asset);
    protected abstract void EmitMusicControl();
    protected abstract void MusicEvent(Action emitByte);
    protected abstract void ShadowByte();
    protected abstract void SkipIfOwned(string next);
    protected abstract void WriteByte();
    protected abstract void EffectEvent(string release);
    protected abstract void LoadPreviousAndNewMasks();
    protected abstract void Complement();
    protected abstract void IntersectPrevious();
    protected abstract void RestoreAndStartEffect();
    protected abstract void LoadEffectMask();
    protected abstract void ClearEffectKeepingMask();
    protected abstract void KeepChannels();
    protected abstract void JumpToRestore();
    protected abstract void RestoreChannels(Action emit);
    protected abstract void SkipUnlessSelected(int channel, string next);
    protected abstract void WriteShadow(int offset);
}
