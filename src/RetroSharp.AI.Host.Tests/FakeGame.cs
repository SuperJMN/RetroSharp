namespace RetroSharp.AI.Host.Tests;

using System.Text.Json.Nodes;

/// <summary>
/// A stand-in for <c>AI.Poll</c>: one frame runs on each host delay, advancing the tick, showing whether the game is busy
/// and answering a command, which it rejects while busy. Its hero stands still, apart from the companion, so a running game that declares them
/// (<c>perception</c>) makes a <c>player_idle</c> observation. A game with its dialogue box and bark row (<c>ui</c>) takes a
/// new bark at its next frame in play and shows it for its frames, as <c>AIBark.Update</c> does.
/// </summary>
internal sealed class FakeGame : IAsyncDisposable
{
    private readonly AIToolCatalog catalog;
    private int rebootIn = -1;
    private int headerMissingFor;

    private readonly bool ui;

    private FakeGame(bool perception, AIHostTrace? trace, bool ui)
    {
        this.ui = ui;
        TestFixtures.InitializeValidMailbox(Ram, tick: 10, appliedCmdSeq: 0);
        Ram.WriteUInt16(TestFixtures.HeroXAddress, 300);
        Ram.WriteUInt16(TestFixtures.HeroYAddress, 100);
        Ram.WriteUInt16(TestFixtures.CompanionXAddress, 100);
        Ram.WriteUInt16(TestFixtures.CompanionYAddress, 100);
        Transport = new SwitchableTransport(Ram);
        Runtime = new AIHostRuntime(
            TestFixtures.LoadEmberManifest(includeDialogue: ui, includeBark: ui, includePerception: perception),
            Transport,
            new EpisodicMemoryStore(clock: Clock),
            Path.GetTempPath(),
            sessionOptions: new AIGameSessionOptions { CommandTimeout = TimeSpan.FromMilliseconds(45) },
            clock: Clock,
            trace: trace);
        catalog = new AIToolCatalog(Runtime.Manifest, roleFilter: null, includeWaitEvent: false);
        FollowTool = catalog.Tools.Single(tool => tool.Action?.Name == "Follow").Name;
        Clock.OnDelay = delay => RunFrames(TestFixtures.FramesFor(delay));
    }

    public FakeAIHostClock Clock { get; } = new();

    public InMemoryEmulatorTransport Ram { get; } = new();

    public SwitchableTransport Transport { get; }

    public AIHostRuntime Runtime { get; }

    /// <summary>The client's tool for the companion's <c>Follow</c> action.</summary>
    public string FollowTool { get; }

    public bool Busy { get; set; }

    /// <summary>The ROM runs no frame: its tick stays where it is, as in a crashed emulator or a debugger's pause.</summary>
    public bool Stalled { get; set; }

    /// <summary>The next frame loads an earlier save state: the tick moves backwards.</summary>
    public bool LoadSaveStateOnNextFrame { get; set; }

    public List<byte> Applied { get; } = [];

    public static async Task<FakeGame> StartAsync(bool perception = false, AIHostTrace? trace = null, bool ui = false)
    {
        var game = new FakeGame(perception, trace, ui);
        await game.Runtime.ConnectAsync();
        return game;
    }

    /// <summary>After <paramref name="frames"/> frames the ROM reboots: the header is missing for the frames given, then written afresh.</summary>
    public void RebootAfter(int frames, int headerMissingFrames)
    {
        rebootIn = frames;
        headerMissingFor = headerMissingFrames;
    }

    public Task<AICommandResult> FollowAsync() => Runtime.Session.ExecuteActionAsync("CompanionActions", "Follow");

    /// <summary>A tool call of <paramref name="client"/>, or of a client that never waited, as the MCP server makes it.</summary>
    public Task<AIToolOutcome> CallAsync(string tool, JsonObject arguments, AIEventCursor? client = null) =>
        AIToolExecutor.InvokeAsync(() => AIToolExecutor.ExecuteAsync(Runtime, client ?? Runtime.CreateEventCursor(), catalog.FindTool(tool)!, arguments, catalog.FindTool));

    public void RunFrames(int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            RunFrame();
        }
    }

    public void RunFrame()
    {
        if (Stalled)
        {
            return;
        }

        if (LoadSaveStateOnNextFrame)
        {
            LoadSaveStateOnNextFrame = false;
            Ram.WriteUInt16(TestFixtures.TickAddress, 1);
            return;
        }

        if (rebootIn > 0 && --rebootIn == 0)
        {
            Ram.WriteByte(TestFixtures.MagicAddress, 0);
        }

        if (rebootIn == 0)
        {
            if (--headerMissingFor > 0)
            {
                return;
            }

            rebootIn = -1;
            TestFixtures.InitializeValidMailbox(Ram, tick: 0);
        }

        TestFixtures.AdvanceTick(Ram);
        Ram.WriteByte(TestFixtures.BusyAddress, Busy ? (byte)1 : (byte)0);
        if (ui && !Busy)
        {
            ShowBarkFrame();
        }

        var seq = Ram.ReadByte(TestFixtures.CmdSeqAddress);
        if (seq == Ram.ReadByte(TestFixtures.AppliedCmdSeqAddress))
        {
            return;
        }

        if (!Busy)
        {
            Applied.Add(Ram.ReadByte(TestFixtures.CmdActionIdAddress));
        }

        Ram.WriteByte(TestFixtures.CmdResultAddress, Busy ? (byte)2 : (byte)1);
        Ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, seq);
    }

    // The bark row's frame: a new bark is taken, else the one shown counts a frame down.
    private void ShowBarkFrame()
    {
        var barkSeq = Ram.ReadByte(TestFixtures.BarkSeqAddress);
        if (Ram.ReadByte(TestFixtures.BarkAppliedSeqAddress) != barkSeq)
        {
            Ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, barkSeq);
            Ram.WriteByte(TestFixtures.BarkFramesAddress, Ram.ReadByte(TestFixtures.BarkDurationAddress));
        }
        else if (Ram.ReadByte(TestFixtures.BarkFramesAddress) > 0)
        {
            Ram.WriteByte(TestFixtures.BarkFramesAddress, (byte)(Ram.ReadByte(TestFixtures.BarkFramesAddress) - 1));
        }
    }

    public async Task ServeAsync(int steps)
    {
        for (var i = 0; i < steps; i++)
        {
            RunFrame();
            await Runtime.ServiceStepAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Runtime.DisposeAsync();
        await Ram.DisposeAsync();
    }

    internal sealed class SwitchableTransport(InMemoryEmulatorTransport inner) : IEmulatorMemoryTransport
    {
        public bool Offline { get; set; }

        /// <summary>What runs before each read of the RAM, given the read's first address and its length.</summary>
        public Action<ushort, int>? OnRead { get; set; }

        public Task<string> PingAsync(CancellationToken cancellationToken = default) => inner.PingAsync(cancellationToken);

        public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default)
        {
            OnRead?.Invoke(cpuAddress, length);
            return Offline ? throw new AITransportException("RetroArch is gone.") : inner.ReadRamAsync(cpuAddress, length, cancellationToken);
        }

        public Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) =>
            Offline ? throw new AITransportException("RetroArch is gone.") : inner.WriteRamAsync(cpuAddress, data, cancellationToken);

        public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default) =>
            Offline ? throw new AITransportException("RetroArch is gone.") : inner.ReadBusAsync(ranges, cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
