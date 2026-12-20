namespace RetroSharp.MasterSystem.Testing;

using RetroSharp.FunctionalAcceptance;

/// <summary>
/// The audio runtime bytes a functional machine watches: <paramref name="MusicActive"/>, which
/// <c>Audio.Update</c> reads once per call and which is written nonzero when music starts and zero
/// when it stops, and <paramref name="EffectChannels"/>, written with the channels of an effect when
/// it starts and zero when it ends or stops.
/// </summary>
public sealed record MasterSystemAudioAddresses(ushort MusicActive, ushort EffectChannels);

/// <summary>
/// Runs a functional scenario on the headless Master System. Gameplay ticks and state signals are
/// read from work RAM at addresses the program under test declares. Portable button names map to
/// the pad as the target maps them: A to button 2, B to button 1, Start to Pause, and Select, which
/// the pad lacks, to nothing. With audio addresses, it also observes the audio service and its
/// progress.
/// </summary>
public sealed class MasterSystemFunctionalRomMachineFactory(
    ushort gameplayTickAddress,
    IReadOnlyDictionary<string, ushort> stateSignalAddresses,
    bool gameGear = false,
    MasterSystemAudioAddresses? audio = null) : IFunctionalRomMachineFactory
{
    public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) =>
        new MasterSystemFunctionalRomMachine(new MasterSystemTestMachine(exactRom.ToArray(), gameGear), gameplayTickAddress, stateSignalAddresses, audio);
}

public sealed class MasterSystemFunctionalRomMachine : IFunctionalRomMachine
{
    private static readonly FunctionalAudioPlaybackObservation NoDpcm = new(Active: false, Starts: 0, Completions: 0, Restarts: 0);

    private readonly MasterSystemTestMachine machine;
    private readonly ushort gameplayTickAddress;
    private readonly IReadOnlyDictionary<string, ushort> stateSignalAddresses;
    private readonly MasterSystemAudioAddresses? audio;
    private readonly Playback music = new();
    private readonly Playback effect = new();
    private long gameplayTicks;
    private byte lastTickByte;
    private long audioServiceTicks;
    private long registerEventCount;
    private IReadOnlyList<FunctionalAudioRegisterEvent> registerEvents = [];

    public MasterSystemFunctionalRomMachine(
        MasterSystemTestMachine machine,
        ushort gameplayTickAddress,
        IReadOnlyDictionary<string, ushort> stateSignalAddresses,
        MasterSystemAudioAddresses? audio = null)
    {
        this.machine = machine;
        this.gameplayTickAddress = gameplayTickAddress;
        this.stateSignalAddresses = stateSignalAddresses;
        this.audio = audio;
        if (audio is not null)
        {
            machine.WatchReads(audio.MusicActive);
            machine.TraceWritesTo(audio.MusicActive, audio.EffectChannels);
        }
    }

    public FunctionalFrameObservation ObserveInitial()
    {
        lastTickByte = machine.Peek(gameplayTickAddress);
        return Observe(0);
    }

    public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
    {
        machine.Held.Clear();
        machine.Held.UnionWith(heldInputs.Select(MasterSystemTestMachine.PadButton).OfType<string>());
        machine.RunFrame();
        var tick = machine.Peek(gameplayTickAddress);
        // The program's tick counter is one byte; the observation counts it cumulatively.
        gameplayTicks += (byte)(tick - lastTickByte);
        lastTickByte = tick;
        if (audio is not null)
        {
            ObserveAudio(audio);
        }

        return Observe(frame);
    }

    public void Dispose()
    {
    }

    // Each service reads the music flag once. Each write to a playback byte starts it (nonzero),
    // restarting it when it already played, or ends it (zero). The frame's PSG writes are its
    // register events.
    private void ObserveAudio(MasterSystemAudioAddresses addresses)
    {
        audioServiceTicks += machine.LastFrameWatchedReads;
        foreach (var write in machine.LastFrameTracedWrites)
        {
            (write.Address == addresses.MusicActive ? music : effect).Write(write.Value);
        }

        registerEvents = machine.LastFramePsgAccesses.Select(write => new FunctionalAudioRegisterEvent("psg", write.Address, write.Value)).ToArray();
        registerEventCount += registerEvents.Count;
    }

    private FunctionalFrameObservation Observe(int frame) => new(
        frame,
        gameplayTicks,
        audioServiceTicks,
        machine.ResetCount,
        StateSignals: stateSignalAddresses.ToDictionary(signal => signal.Key, signal => (long)machine.Peek(signal.Value)),
        AudioProgress: audio is null
            ? null
            : new FunctionalAudioProgressObservation(
                registerEventCount,
                registerEvents,
                music.Observe(machine.Peek(audio.MusicActive) != 0),
                effect.Observe(machine.Peek(audio.EffectChannels) != 0),
                NoDpcm));

    // The lifecycle counts come from the writes; whether it plays now is the byte in RAM.
    private sealed class Playback
    {
        private bool active;
        private long starts;
        private long completions;
        private long restarts;

        public FunctionalAudioPlaybackObservation Observe(bool activeInRam) => new(activeInRam, starts, completions, restarts);

        public void Write(byte value)
        {
            if (value != 0)
            {
                starts++;
                restarts += active ? 1 : 0;
                active = true;
            }
            else if (active)
            {
                completions++;
                active = false;
            }
        }
    }
}
