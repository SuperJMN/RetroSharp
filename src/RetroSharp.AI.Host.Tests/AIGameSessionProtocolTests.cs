namespace RetroSharp.AI.Host.Tests;

using System.Text.Json;
using Xunit;

public sealed class AIGameSessionProtocolTests
{
    [Fact]
    public async Task ConnectAsync_verifies_header_in_single_mailbox_read_and_detects_mismatches()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 42);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        var snapshot = (await session.ConnectAsync()).Mailbox;

        Assert.Equal(1, ram.ReadCallCount);
        Assert.Equal((ushort)42, snapshot.Tick);
        Assert.Equal(TestFixtures.BuildId, snapshot.BuildId);

        // Wrong buildId detected immediately via RAM read alone
        ram.WriteUInt16(TestFixtures.BuildIdAddress, 0x9999);
        await using var badBuildSession = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        var buildEx = await Assert.ThrowsAsync<AIProtocolException>(() => badBuildSession.ConnectAsync());
        Assert.Equal(AIProtocolMismatchKind.BuildIdMismatch, buildEx.MismatchKind);

        // Wrong protocolVersion
        ram.WriteUInt16(TestFixtures.BuildIdAddress, TestFixtures.BuildId);
        ram.WriteByte(TestFixtures.ProtocolVersionAddress, 9);
        await using var badVerSession = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        var verEx = await Assert.ThrowsAsync<AIProtocolException>(() => badVerSession.ConnectAsync());
        Assert.Equal(AIProtocolMismatchKind.ProtocolVersionMismatch, verEx.MismatchKind);

        // Wrong magic
        ram.WriteByte(TestFixtures.ProtocolVersionAddress, 1);
        ram.WriteByte(TestFixtures.MagicAddress, 0x00);
        await using var badMagicSession = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        var magicEx = await Assert.ThrowsAsync<AIProtocolException>(() => badMagicSession.ConnectAsync());
        Assert.Equal(AIProtocolMismatchKind.MagicMismatch, magicEx.MismatchKind);
    }

    [Fact]
    public async Task Heartbeat_increments_and_wraps_only_hostHeartbeat_byte()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        ram.WriteByte(TestFixtures.HostHeartbeatAddress, 0xFE);

        var clock = new FakeAIHostClock();
        await using var session = new AIGameSession(manifest, ram, clock: clock);
        await session.ConnectAsync(); // writes 0xFF
        Assert.Equal((byte)0xFF, ram.ReadByte(TestFixtures.HostHeartbeatAddress));

        ram.ClearWrites();
        await session.SendHeartbeatAsync(); // wraps to 0x00
        Assert.Equal((byte)0x00, ram.ReadByte(TestFixtures.HostHeartbeatAddress));
        var write = Assert.Single(ram.Writes);
        Assert.Equal(TestFixtures.HostHeartbeatAddress, write.Address);
        Assert.Equal([0x00], write.Data);
    }

    [Fact]
    public async Task PollAsync_drains_event_ring_across_wrap_around_without_writing_rom_ram_and_reports_drops()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 100, eventHead: 253);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();
        ram.ClearWrites();

        // Emit 6 events wrapping eventHead: 253 -> 254 -> 255 -> 0 -> 1 -> 2 -> 3
        for (byte i = 0; i < 6; i++)
        {
            TestFixtures.EmitRomEvent(ram, eventId: (byte)((i % 4) + 1), arg0: i, arg1: (byte)(i + 10));
        }

        ram.WriteUInt16(TestFixtures.TickAddress, 110);
        ram.ResetReadCount();
        var poll = await session.PollAsync();

        // Single contiguous mailbox read and ZERO writes to ROM RAM (no eventTail written!)
        Assert.Equal(1, ram.ReadCallCount);
        Assert.Empty(ram.Writes);
        Assert.False(poll.Resynced);
        Assert.Equal(0, poll.DroppedEventCount);
        Assert.Equal(6, poll.Events.Count);
        for (byte i = 0; i < 6; i++)
        {
            Assert.Equal(unchecked((byte)(253 + i)), poll.Events[i].Sequence);
            Assert.Equal(i, poll.Events[i].Arg0);
            Assert.Equal((byte)(i + 10), poll.Events[i].Arg1);
        }

        Assert.Equal("HeroHurt", poll.Events[0].Name);
        Assert.Equal("HeroDied", poll.Events[1].Name);
        Assert.Equal("NewGame", poll.Events[2].Name);
        Assert.Equal("ChestOpened", poll.Events[3].Name);

        // Overflow ring: emit 11 events into 8-slot ring -> 3 dropped, 8 newest drained in order (arg0 = 3..10)
        for (byte i = 0; i < 11; i++)
        {
            TestFixtures.EmitRomEvent(ram, eventId: 1, arg0: i, arg1: 0);
        }

        ram.WriteUInt16(TestFixtures.TickAddress, 120);
        var overflowPoll = await session.PollAsync();
        Assert.Equal(3, overflowPoll.DroppedEventCount);
        Assert.Equal(8, overflowPoll.Events.Count);
        Assert.Equal(new[] { 3, 4, 5, 6, 7, 8, 9, 10 }, overflowPoll.Events.Select(e => (int)e.Arg0).ToArray());
    }

    [Fact]
    public async Task PollAsync_resynchronizes_on_backward_tick_jump_and_ignores_normal_u16_wrap()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 65530, appliedCmdSeq: 5, eventHead: 10);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();

        var saveState = ram.SaveSnapshot();

        // Advance across u16 wrap-around (65530 -> 4): must NOT resync
        ram.WriteUInt16(TestFixtures.TickAddress, 4);
        var normalWrap = await session.PollAsync();
        Assert.False(normalWrap.Resynced);
        Assert.Empty(normalWrap.SyntheticEvents);

        // Advance to tick 500 and show a bark
        ram.WriteUInt16(TestFixtures.TickAddress, 500);
        await session.PollAsync();
        await session.ShowBarkAsync("Bark before load");
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.BarkSeqAddress));
        ram.WriteByte(TestFixtures.BarkAppliedSeqAddress, 1);

        // Load earlier save-state (tick jumps backward 500 -> 65530)
        ram.RestoreSnapshot(saveState);
        ram.WriteByte(TestFixtures.EventHeadAddress, 22);
        ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, 2);

        var resyncPoll = await session.PollAsync();

        Assert.True(resyncPoll.Resynced);
        var synthetic = Assert.Single(resyncPoll.SyntheticEvents);
        Assert.Equal(AISyntheticEventKind.StateReloaded, synthetic.Kind);
        Assert.Equal("state_reloaded", synthetic.Name);
        Assert.Empty(resyncPoll.Events);

        // The reloaded state holds its own bark sequence: the next bark follows it, not the one shown before the load.
        Assert.Equal(AIBarkStatus.Shown, (await session.ShowBarkAsync("Back again")).Status);
        Assert.Equal((byte)1, ram.ReadByte(TestFixtures.BarkSeqAddress));
    }

    [Fact]
    public async Task ExecuteActionAsync_validates_encodes_little_endian_commits_in_atomic_order_and_maps_results()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 10, appliedCmdSeq: 7);

        var clock = new FakeAIHostClock();
        byte romResultToWrite = 1; // Applied
        var ackOnPoll = true;
        clock.OnDelay = _ =>
        {
            if (ackOnPoll)
            {
                ram.WriteByte(TestFixtures.CmdResultAddress, romResultToWrite);
                ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, ram.ReadByte(TestFixtures.CmdSeqAddress));
            }
        };

        await using var session = new AIGameSession(manifest, ram, clock: clock);
        await session.ConnectAsync();
        ram.ClearWrites();

        // 1. Applied with enum member names & signed/unsigned 16-bit LE values
        var castResult = await session.ExecuteActionAsync("CompanionActions", "Cast", new Dictionary<string, object?>
        {
            ["target"] = 0xBEEF,
            ["offset"] = -1234,
            ["mood"] = "Angry",
        });

        Assert.Equal(AICommandStatus.Applied, castResult.Status);
        Assert.Equal((byte)8, castResult.CommandSeq);

        // Verify strict atomic write order: cmdArgs -> cmdActionId -> cmdSeq (last!)
        Assert.Equal(3, ram.Writes.Count);
        Assert.Equal(TestFixtures.CmdArgsBaseAddress, ram.Writes[0].Address);
        Assert.Equal([0xEF, 0xBE, 0x2E, 0xFB, 0xFF, 0xFF], ram.Writes[0].Data);
        Assert.Equal(TestFixtures.CmdActionIdAddress, ram.Writes[1].Address);
        Assert.Equal([2], ram.Writes[1].Data);
        Assert.Equal(TestFixtures.CmdSeqAddress, ram.Writes[2].Address);
        Assert.Equal([8], ram.Writes[2].Data);

        // 2. Busy: the host holds the command
        romResultToWrite = 2;
        var busyResult = await session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 4,
            ["delta"] = -5,
            ["sprint"] = false,
            ["dir"] = "South",
        });
        Assert.Equal(AICommandStatus.Held, busyResult.Status);
        Assert.Equal((byte)9, busyResult.CommandSeq);

        // 3. RejectedInvalid
        romResultToWrite = 3;
        var invalidResult = await session.ExecuteActionAsync(actionId: 1, new Dictionary<string, object?>
        {
            ["tx"] = 4,
            ["delta"] = 0,
            ["sprint"] = true,
            ["dir"] = 1,
        });
        Assert.Equal(AICommandStatus.RejectedInvalid, invalidResult.Status);

        // 4. None (0) and Unknown (99) are not misreported as RejectedInvalid
        romResultToWrite = 0;
        var noneResult = await session.ExecuteActionAsync(actionId: 1, new Dictionary<string, object?>
        {
            ["tx"] = 1,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "North",
        });
        Assert.Equal(AICommandStatus.None, noneResult.Status);

        romResultToWrite = 99;
        var unknownResult = await session.ExecuteActionAsync(actionId: 1, new Dictionary<string, object?>
        {
            ["tx"] = 1,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "North",
        });
        Assert.Equal(AICommandStatus.Unknown, unknownResult.Status);

        // 5. JsonElement arguments accepted uniformly for bool, enum string label, and integers
        romResultToWrite = 1;
        using var jsonDoc = JsonDocument.Parse("""{"tx":7,"delta":-1,"sprint":true,"dir":"East"}""");
        var jsonArgs = jsonDoc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        var jsonResult = await session.ExecuteActionAsync("CompanionActions", "MoveTo", jsonArgs);
        Assert.Equal(AICommandStatus.Applied, jsonResult.Status);
        Assert.Equal(new byte[] { 7, 0xFF, 1, 1 }, ram.ReadBytes(TestFixtures.CmdArgsBaseAddress, 4));

        // 6. Timeout (driven deterministically by FakeAIHostClock)
        ackOnPoll = false;
        var timeoutResult = await session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 1,
            ["delta"] = 1,
            ["sprint"] = false,
            ["dir"] = "North",
        });
        Assert.Equal(AICommandStatus.Timeout, timeoutResult.Status);
    }

    [Fact]
    public async Task Timed_out_command_refuses_to_overwrite_in_flight_args_until_rom_acknowledges()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var backing = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(backing, tick: 10, appliedCmdSeq: 0);

        var dispatches = new List<(byte Seq, byte ActionId, byte[] Args)>();
        var romPollingEnabled = false;

        void RunOneRomPoll()
        {
            if (!romPollingEnabled)
            {
                return;
            }

            var seq = backing.ReadByte(TestFixtures.CmdSeqAddress);
            var applied = backing.ReadByte(TestFixtures.AppliedCmdSeqAddress);
            if (seq != applied)
            {
                var actionId = backing.ReadByte(TestFixtures.CmdActionIdAddress);
                var args = backing.ReadBytes(TestFixtures.CmdArgsBaseAddress, 6);
                dispatches.Add((seq, actionId, args));
                backing.WriteByte(TestFixtures.CmdResultAddress, 1);
                backing.WriteByte(TestFixtures.AppliedCmdSeqAddress, seq);
            }
        }

        await using var transport = new HookedTransport(backing, onWrite: RunOneRomPoll);
        var clock = new FakeAIHostClock();
        await using var session = new AIGameSession(manifest, transport, clock: clock);
        await session.ConnectAsync();

        // 1. ROM is paused: MoveTo(tx:7, delta:-1, sprint:true, dir:East) times out while cmdSeq=1 remains in RAM
        var timedOut = await session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 7,
            ["delta"] = -1,
            ["sprint"] = true,
            ["dir"] = "East",
        });
        Assert.Equal(AICommandStatus.Timeout, timedOut.Status);
        Assert.Equal((byte)1, timedOut.CommandSeq);

        // 2. While cmdSeq=1 is still unacknowledged, sending Cast MUST NOT touch cmdArgs/cmdActionId/cmdSeq!
        backing.ClearWrites();
        var blocked = await session.ExecuteActionAsync("CompanionActions", "Cast", new Dictionary<string, object?>
        {
            ["target"] = 0x1234,
            ["offset"] = -2,
            ["mood"] = "Fierce",
        });
        Assert.Equal(AICommandStatus.PendingCommandInFlight, blocked.Status);
        Assert.Equal((byte)1, blocked.CommandSeq);
        Assert.Empty(backing.Writes);

        // 3. ROM unpauses and polls -> dispatches seq=1 MoveTo with its ORIGINAL intact args!
        romPollingEnabled = true;
        RunOneRomPoll();
        var first = Assert.Single(dispatches);
        Assert.Equal((byte)1, first.Seq);
        Assert.Equal((byte)1, first.ActionId);
        Assert.Equal(new byte[] { 7, 0xFF, 1, 1 }, first.Args[..4]);

        // 4. Subsequent PollAsync accepts late acknowledgment without false resync
        backing.WriteUInt16(TestFixtures.TickAddress, 15);
        var poll = await session.PollAsync();
        Assert.False(poll.Resynced);

        // 5. Now Cast dispatches cleanly as seq=2 with exact Cast args
        var castResult = await session.ExecuteActionAsync("CompanionActions", "Cast", new Dictionary<string, object?>
        {
            ["target"] = 0x1234,
            ["offset"] = -2,
            ["mood"] = "Fierce",
        });
        Assert.Equal(AICommandStatus.Applied, castResult.Status);
        Assert.Equal((byte)2, castResult.CommandSeq);
        Assert.Equal(2, dispatches.Count);
        Assert.Equal((byte)2, dispatches[1].ActionId);
        Assert.Equal(new byte[] { 0x34, 0x12, 0xFE, 0xFF, 0x2C, 0x01 }, dispatches[1].Args);
    }

    [Fact]
    public async Task ExecuteActionAsync_realigns_cmdSeq_after_save_state_resync()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 100, appliedCmdSeq: 12);

        var clock = new FakeAIHostClock();
        clock.OnDelay = _ =>
        {
            ram.WriteByte(TestFixtures.CmdResultAddress, 1);
            ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, ram.ReadByte(TestFixtures.CmdSeqAddress));
        };

        await using var session = new AIGameSession(manifest, ram, clock: clock);
        await session.ConnectAsync();

        ram.WriteUInt16(TestFixtures.TickAddress, 20);
        ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, 3);
        var poll = await session.PollAsync();
        Assert.True(poll.Resynced);

        var result = await session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 1,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "North",
        });
        Assert.Equal(AICommandStatus.Applied, result.Status);
        Assert.Equal((byte)4, result.CommandSeq);
    }

    [Fact]
    public async Task ExecuteActionAsync_rejects_invalid_and_wrong_case_enum_arguments_without_writing_ram()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();
        ram.ClearWrites();

        await Assert.ThrowsAsync<AIActionValidationException>(() => session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 300,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "North",
        }));

        await Assert.ThrowsAsync<AIActionValidationException>(() => session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 1,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "north", // exact ordinal match required (no case-insensitive guessing)
        }));

        await Assert.ThrowsAsync<AIActionValidationException>(() => session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 1,
        }));

        Assert.Empty(ram.Writes);
    }

    [Fact]
    public async Task PollAsync_recovers_with_state_reloaded_after_temporary_buildId_reset()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 50, appliedCmdSeq: 4, eventHead: 9);

        await using var session = new AIGameSession(manifest, ram, clock: new FakeAIHostClock());
        await session.ConnectAsync();

        ram.WriteUInt16(TestFixtures.BuildIdAddress, 0);
        await Assert.ThrowsAsync<AIProtocolException>(() => session.PollAsync());

        TestFixtures.InitializeValidMailbox(ram, tick: 1, appliedCmdSeq: 0, eventHead: 0);
        var recovered = await session.PollAsync();
        Assert.True(recovered.Resynced);
        Assert.Single(recovered.SyntheticEvents, e => e.Kind == AISyntheticEventKind.StateReloaded);
    }

    // #4419: the session's game clock counts frames the ROM's u16 tick advanced across wraps and command reads, stops
    // when the tick freezes, and starts tick deltas afresh without jumping on resyncs.
    [Fact]
    public async Task Game_clock_accumulates_frames_across_wrap_and_commands_stops_when_tick_freezes_and_resyncs_afresh()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson());
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 65530, appliedCmdSeq: 0);

        var clock = new FakeAIHostClock();
        clock.OnDelay = _ =>
        {
            TestFixtures.AdvanceTick(ram, 6);
            ram.WriteByte(TestFixtures.CmdResultAddress, 1);
            ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, ram.ReadByte(TestFixtures.CmdSeqAddress));
        };

        await using var session = new AIGameSession(manifest, ram, clock: clock);
        await session.ConnectAsync();
        Assert.Equal((0L, TimeSpan.Zero), (session.GameFrames, session.GameTime));

        // Normal u16 wrap (65530 -> 4): +10 frames.
        ram.WriteUInt16(TestFixtures.TickAddress, 4);
        Assert.False((await session.PollAsync()).Resynced);
        Assert.Equal(10L, session.GameFrames);

        // Stopped tick (4 -> 4) while wall clock advances: 0 frames added.
        clock.Advance(TimeSpan.FromSeconds(5));
        await session.PollAsync();
        Assert.Equal(10L, session.GameFrames);

        // Command mailbox read advances tick (+6 frames -> 16, then +14 -> 30 frames = exact 500 ms).
        var applied = await session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 1,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "North",
        });
        Assert.Equal(AICommandStatus.Applied, applied.Status);
        Assert.Equal(16L, session.GameFrames);

        TestFixtures.AdvanceTick(ram, 14);
        await session.PollAsync();
        Assert.Equal((30L, TimeSpan.FromMilliseconds(500)), (session.GameFrames, session.GameTime));

        // Backward tick jump resync (24 -> 2): baseline starts afresh, 0 frames added.
        ram.WriteUInt16(TestFixtures.TickAddress, 2);
        Assert.True((await session.PollAsync()).Resynced);
        Assert.Equal(30L, session.GameFrames);

        // Subsequent forward frames count from the new baseline (2 -> 32: +30 frames -> 60 frames = exact 1 s).
        ram.WriteUInt16(TestFixtures.TickAddress, 32);
        Assert.False((await session.PollAsync()).Resynced);
        Assert.Equal((60L, TimeSpan.FromSeconds(1)), (session.GameFrames, session.GameTime));

        // Resync on appliedCmdSeq divergence (even with higher tick) also adds 0 frames.
        ram.WriteUInt16(TestFixtures.TickAddress, 500);
        ram.WriteByte(TestFixtures.AppliedCmdSeqAddress, 99);
        Assert.True((await session.PollAsync()).Resynced);
        Assert.Equal(60L, session.GameFrames);

        // Mailbox read while checking a timed-out in-flight command also advances GameFrames.
        clock.OnDelay = null;
        var timedOut = await session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 1,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "North",
        });
        Assert.Equal(AICommandStatus.Timeout, timedOut.Status);
        TestFixtures.AdvanceTick(ram, 12);
        var inFlight = await session.ExecuteActionAsync("CompanionActions", "MoveTo", new Dictionary<string, object?>
        {
            ["tx"] = 2,
            ["delta"] = 0,
            ["sprint"] = false,
            ["dir"] = "North",
        });
        Assert.Equal(AICommandStatus.PendingCommandInFlight, inFlight.Status);
        Assert.Equal(72L, session.GameFrames);
    }

    private sealed class HookedTransport(InMemoryEmulatorTransport inner, Action onWrite) : IEmulatorMemoryTransport
    {
        public Task<string> PingAsync(CancellationToken cancellationToken = default) => inner.PingAsync(cancellationToken);

        public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default) =>
            inner.ReadRamAsync(cpuAddress, length, cancellationToken);

        public async Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            await inner.WriteRamAsync(cpuAddress, data, cancellationToken);
            onWrite();
        }

        public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default) =>
            inner.ReadBusAsync(ranges, cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
