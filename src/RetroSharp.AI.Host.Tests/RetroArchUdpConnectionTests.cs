namespace RetroSharp.AI.Host.Tests;

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Xunit;

public sealed class RetroArchUdpConnectionTests
{
    // The mode of cores that serve READ_CORE_RAM from their system RAM, from offset 0, such as Gambatte (Game Boy) and
    // PicoDrive (Master System) on RetroArch 1.22 (docs/AIMcpServer.md "RetroArch RAM addressing"): with --addressing auto,
    // recognizing the game reads its header there, and the game is served region-relative.
    [Fact]
    public async Task A_game_recognized_on_a_core_addressing_ram_from_its_region_start_is_read_and_written_in_chunks_there()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gb", regionBusStart: 0xC000));
        await using var server = new LoopbackRetroArchServer();
        server.WriteHeader(0x0000); // 0xC000 - 0xC000
        server.Memory[0x0104] = 0x42; // 0xC104

        var clock = new FakeAIHostClock();
        var options = new RetroArchUdpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            AddressingMode = RetroArchAddressingMode.Auto,
            WriteChunkSize = 36,
            WriteChunkDelay = TimeSpan.FromMilliseconds(4),
        };

        await using var connection = new RetroArchUdpConnection(options, clock);

        Assert.Equal("1.19.1", await connection.PingAsync());

        // The header read from the region start matches, so the bus addressing is not read.
        var recognized = await Catalog(manifest).RecognizeAsync(connection);
        var read = Assert.Single(recognized.Reads);
        Assert.True(read.Matches);
        var memory = read.Memory;
        Assert.Equal("region", memory.Addressing);
        Assert.Equal([0x42], await memory.Transport.ReadRamAsync(0xC104, 1));

        // Chunked write of 80 bytes -> 3 datagrams (36 + 36 + 8) with 0-based offsets 0x0200, 0x0224, 0x0248
        var payload = Enumerable.Range(0, 80).Select(i => (byte)i).ToArray();
        await memory.Transport.WriteRamAsync(0xC200, payload);
        Poll.Until(() => server.ReceivedCommands.Count(c => c.StartsWith("WRITE_CORE_RAM ", StringComparison.Ordinal)) == 3);

        Assert.Equal(payload, server.Memory[0x0200..0x0250]);
        var writeCmds = server.ReceivedCommands.Where(c => c.StartsWith("WRITE_CORE_RAM ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, writeCmds.Length);
        Assert.StartsWith("WRITE_CORE_RAM 200 ", writeCmds[0], StringComparison.Ordinal);
        Assert.StartsWith("WRITE_CORE_RAM 224 ", writeCmds[1], StringComparison.Ordinal);
        Assert.StartsWith("WRITE_CORE_RAM 248 ", writeCmds[2], StringComparison.Ordinal);
        Assert.Equal(3, clock.RecordedDelays.Count);
    }

    // A core that serves READ_CORE_RAM by bus address holds the header at the mailbox's bus address, where recognizing the
    // game finds it after the region-relative read; a game whose mailbox region starts at 0 skips region-relative
    // addressing (both READ_CORE_RAM offsets coincide), matching on bus in one read and falling through to core-memory
    // only when bus does not hold the header.
    [Fact]
    public async Task A_game_is_recognized_by_bus_address_on_a_bus_addressed_core_and_skips_region_when_its_region_starts_at_zero()
    {
        var gbManifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gb", regionBusStart: 0xC000));
        await using var gbServer = new LoopbackRetroArchServer();
        gbServer.WriteHeader(0xC000);
        gbServer.Memory[0xC010] = 0x77;

        await using var gbConnection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = gbServer.Port, AddressingMode = RetroArchAddressingMode.Auto },
            new FakeAIHostClock());

        var recognized = await Catalog(gbManifest).RecognizeAsync(gbConnection);
        Assert.Equal(["region", "bus"], recognized.Reads.Select(read => read.Memory.Addressing));
        Assert.NotNull(recognized.Match);
        var memory = recognized.Match.Memory;
        Assert.Equal("bus", memory.Addressing);
        Assert.Equal([0x77], await memory.Transport.ReadRamAsync(0xC010, 1));

        // NES manifest with region busStart == 0x0000 -> skips region (same offset as bus), tries bus then core-memory
        var nesManifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "nes", regionBusStart: 0x0000));
        await using var nesServer = new LoopbackRetroArchServer();
        nesServer.Memory[0x0020] = 0x5A;

        await using var nesConnection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = nesServer.Port, AddressingMode = RetroArchAddressingMode.Auto },
            new FakeAIHostClock());

        var unmatched = await Catalog(nesManifest).RecognizeAsync(nesConnection);
        Assert.Equal(["bus", "core-memory"], unmatched.Reads.Select(read => read.Memory.Addressing));
        Assert.All(unmatched.Reads, read => Assert.False(read.Matches));

        // Once the ROM writes its header in internal RAM, bus matches on the first read without touching core-memory.
        nesServer.WriteHeader(0x0000);
        var beforeCommands = nesServer.ReceivedCommands.Count;
        var nesRead = Assert.Single((await Catalog(nesManifest).RecognizeAsync(nesConnection)).Reads);
        Assert.Equal(("bus", true), (nesRead.Memory.Addressing, nesRead.Matches));
        Assert.Equal(1, nesServer.ReceivedCommands.Count - beforeCommands);
        Assert.Equal([0x5A], await nesRead.Memory.Transport.ReadRamAsync(0x0020, 1));
    }

    [Fact]
    public async Task A_late_reply_after_a_timeout_is_drained_and_a_reply_for_another_offset_skipped()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "nes", regionBusStart: 0x0000));
        var releaseFirstReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReplySent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readSeq = 0;

        await using var server = new LoopbackRetroArchServer(customHandler: async (cmd, ep, udp, ct) =>
        {
            if (cmd.StartsWith("READ_CORE_RAM 10 ", StringComparison.Ordinal))
            {
                var seq = Interlocked.Increment(ref readSeq);
                if (seq == 1)
                {
                    // Hold reply #1 until the client's first call has timed out, then send it late!
                    await releaseFirstReply.Task.WaitAsync(ct);
                    await udp.SendAsync(Encoding.ASCII.GetBytes("READ_CORE_RAM 10 01 01\n"), ep, ct);
                    firstReplySent.TrySetResult();
                    return true;
                }

                // On seq 2, prepend a stray reply for offset 0x20 before the real 0x10 reply!
                if (seq == 2)
                {
                    await udp.SendAsync(Encoding.ASCII.GetBytes("READ_CORE_RAM 20 FF FF\n"), ep, ct);
                }

                await udp.SendAsync(Encoding.ASCII.GetBytes($"READ_CORE_RAM 10 {seq:X2} {seq:X2}\n"), ep, ct);
                return true;
            }

            return false;
        });

        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions
            {
                Host = "127.0.0.1",
                Port = server.Port,
                AddressingMode = RetroArchAddressingMode.BusAddress,
                ReceiveTimeout = TimeSpan.FromMilliseconds(40),
            },
            new FakeAIHostClock());
        var transport = Memory(connection, manifest);

        // Read #1 times out
        await Assert.ThrowsAsync<AITransportException>(() => transport.ReadRamAsync(0x0010, 2));

        // Late reply #1 now arrives in the client socket's receive queue (synchronously on Linux loopback)
        releaseFirstReply.TrySetResult();
        await firstReplySent.Task;

        // Read #2 (with NO Ping in between!) must drain late 0x01 0x01, skip stray offset 0x20 reply, and receive fresh 0x02 0x02!
        Assert.Equal(new byte[] { 0x02, 0x02 }, await transport.ReadRamAsync(0x0010, 2));

        // Read #3 must receive fresh 0x03 0x03 (never 1 reply behind!)
        Assert.Equal(new byte[] { 0x03, 0x03 }, await transport.ReadRamAsync(0x0010, 2));
    }

    // RetroArch nightlies answer WRITE_CORE_RAM / WRITE_CORE_MEMORY with "<verb> <offset> <count>", once a frame, so
    // the answer can arrive after the next command's drain: here it is held until that command reaches the server. The
    // write itself is not applied, so each read returns the seeded byte, never the write's answer.
    [Theory]
    [InlineData(RetroArchAddressingMode.BusAddress, "WRITE_CORE_RAM")]
    [InlineData(RetroArchAddressingMode.CoreMemory, "WRITE_CORE_MEMORY")]
    public async Task A_late_write_answer_is_skipped_on_the_next_read_and_ping(RetroArchAddressingMode mode, string writeVerb)
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "nes", regionBusStart: 0x0000));
        string? heldWriteAnswer = null;

        await using var server = new LoopbackRetroArchServer(customHandler: async (cmd, ep, udp, ct) =>
        {
            if (cmd.StartsWith(writeVerb + " ", StringComparison.Ordinal))
            {
                var parts = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var offset = int.Parse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                heldWriteAnswer = $"{writeVerb} {offset:x} {parts.Length - 2}\n";
                return true;
            }

            if (heldWriteAnswer is not null)
            {
                await udp.SendAsync(Encoding.ASCII.GetBytes(heldWriteAnswer), ep, ct);
                heldWriteAnswer = null;
            }

            return false;
        });
        server.Memory[0x0D3E] = 0x5A;

        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = mode },
            new FakeAIHostClock());
        var transport = Memory(connection, manifest);

        await transport.WriteRamAsync(0x0D3E, new byte[] { 0x01 });
        Assert.Equal([0x5A], await transport.ReadRamAsync(0x0D3E, 1));

        await transport.WriteRamAsync(0x0D3E, new byte[] { 0x02 });
        Assert.Equal("1.19.1", await connection.PingAsync());
    }

    // #4726: an answer of -1, or of fewer bytes than asked, is the console's refusal of the read, kept on the error as it
    // answered, whichever verb reads the RAM; a malformed reply is no refusal.
    [Theory]
    [InlineData(RetroArchAddressingMode.BusAddress, "READ_CORE_RAM 10 -1", "READ_CORE_RAM 10 -1")]
    [InlineData(RetroArchAddressingMode.BusAddress, "READ_CORE_RAM 10 AB", "READ_CORE_RAM 10 AB")]
    [InlineData(RetroArchAddressingMode.BusAddress, "READ_CORE_RAM 10 ZZ 00", null)]
    [InlineData(RetroArchAddressingMode.BusAddress, "GARBAGE", null)]
    [InlineData(RetroArchAddressingMode.CoreMemory, "READ_CORE_MEMORY 10 -1 no memory map defined", "READ_CORE_MEMORY 10 -1 no memory map defined")]
    [InlineData(RetroArchAddressingMode.CoreMemory, "READ_CORE_MEMORY 10 AB", "READ_CORE_MEMORY 10 AB")]
    [InlineData(RetroArchAddressingMode.CoreMemory, "READ_CORE_MEMORY 10 ZZ 00", null)]
    [InlineData(RetroArchAddressingMode.CoreMemory, "GARBAGE", null)]
    public async Task An_error_or_malformed_reply_is_an_AITransportException_that_keeps_a_refusal_as_the_console_answered(
        RetroArchAddressingMode mode,
        string rawReply,
        string? refusal)
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "nes", regionBusStart: 0x0000));
        await using var server = new LoopbackRetroArchServer(forcedReadReply: rawReply);
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = mode },
            new FakeAIHostClock());

        var thrown = await Assert.ThrowsAsync<AITransportException>(() => Memory(connection, manifest).ReadRamAsync(0x0010, 2));

        Assert.Equal(refusal, thrown.Refusal?.Answer);
    }

    // #4458: the I/O registers, OAM and VRAM of a Game Boy look, 8,364 bytes of the CPU bus outside the manifest's RAM.
    private static readonly AIBusRange[] GameBoyLook = [new(0xFF40, 12), new(0xFE00, 160), new(0x8000, 8192)];

    // #4458: RetroArch answers every datagram waiting once a frame, so a look read one command at a time spans a frame a
    // command. Every request of the look reaches a console that answers once a frame before it answers any, each answer
    // fits one datagram that no link fragments, and the bytes are the console's, each answer matched to its request
    // when the network delivers them in another order.
    [Fact]
    public async Task A_look_at_the_bus_is_one_burst_answered_in_one_frame_in_datagrams_of_at_most_1300_bytes()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gb", regionBusStart: 0xC000));
        await using var server = new LoopbackRetroArchServer(betweenFrames: true);
        new Random(4458).NextBytes(server.Memory);
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.RegionZeroBased },
            new FakeAIHostClock());

        var reading = Memory(connection, manifest).ReadBusAsync(GameBoyLook);
        Poll.Until(() => server.ReceivedCommands.Count == 23 || reading.IsCompleted);
        Assert.Equal((23, false), (server.ReceivedCommands.Count, reading.IsCompleted));
        await server.FrameAsync(reordered: true);
        var read = await reading;

        Assert.Null(read.Refusal);
        Assert.Equal(GameBoyLook.Select(range => server.Memory[range.Start..(range.Start + range.Length)]), read.Ranges);
        Assert.Equal(8364, read.Ranges.Sum(bytes => bytes.Length));
        Assert.All(server.ReceivedCommands, command => Assert.StartsWith("READ_CORE_MEMORY ", command, StringComparison.Ordinal));
        Assert.Equal(23, server.SentReplies.Count);
        Assert.InRange(server.SentReplies.Max(Encoding.ASCII.GetByteCount), 1, 1300);
    }

    // #4458: a console that gives no memory outside its RAM, as PicoDrive answers READ_CORE_MEMORY, says so with its
    // reason, and the game's host does not ask it again on every look: it asks again once it resyncs, and when the console
    // runs another game. A lost answer is no refusal: it throws, and the next look asks again.
    [Fact]
    public async Task A_console_that_refuses_the_bus_is_asked_again_only_after_a_resync_or_another_game()
    {
        const string Refusal = "no memory map defined";
        var first = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gb", regionBusStart: 0xC000));
        var second = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gb", regionBusStart: 0xC000)
            .Replace($"\"buildId\": {TestFixtures.BuildId},", "\"buildId\": 4458,", StringComparison.Ordinal));
        var answering = true;
        await using var server = new LoopbackRetroArchServer(customHandler: async (cmd, ep, udp, ct) =>
        {
            if (!cmd.StartsWith("READ_CORE_MEMORY ", StringComparison.Ordinal))
            {
                return false;
            }

            if (answering)
            {
                await udp.SendAsync(Encoding.ASCII.GetBytes($"READ_CORE_MEMORY {cmd.Split(' ')[1].ToLowerInvariant()} -1 {Refusal}\n"), ep, ct);
            }

            return true;
        });
        var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 10);
        ram.ReadBytes(TestFixtures.MailboxAddress, 0x40).CopyTo(server.Memory, TestFixtures.MailboxAddress);
        var clock = new FakeAIHostClock();
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.BusAddress, ReceiveTimeout = TimeSpan.FromMilliseconds(200) },
            clock);
        await using var console = new AIConsole(
            new AIGameCatalog([new AIGameBundle(Path.Combine(Path.GetTempPath(), "first"), first), new AIGameBundle(Path.Combine(Path.GetTempPath(), "second"), second)]),
            connection,
            (bundle, memory) => new AIHostRuntime(bundle.Manifest, memory, new EpisodicMemoryStore(), bundle.Root, clock: clock));
        int Asked() => server.ReceivedCommands.Count(command => command.StartsWith("READ_CORE_MEMORY ", StringComparison.Ordinal));
        async Task<AIBusRead> LookAsync() => await console.Game!.Runtime.Session.ReadBusAsync(GameBoyLook);
        await console.ServiceStepAsync();
        Assert.Equal("first", console.Game!.Bundle.Name);

        // A lost answer throws, and leaves nothing remembered.
        answering = false;
        await Assert.ThrowsAsync<AITransportException>(LookAsync);
        answering = true;
        Poll.Until(() => Asked() == 23);

        var refused = await LookAsync();
        Assert.Equal((new AIBusRange(0xFF40, 12), $"READ_CORE_MEMORY ff40 -1 {Refusal}"), (refused.Refusal!.Range, refused.Refusal.Answer));
        Assert.Empty(refused.Ranges);
        Poll.Until(() => Asked() == 46);
        Assert.Equal(refused.Refusal, (await LookAsync()).Refusal);
        Assert.Equal(46, Asked());

        // The tick moves backwards, as when a state is reloaded: the host resyncs, and asks again.
        server.Memory[TestFixtures.TickAddress] = 1;
        await console.ServiceStepAsync();
        Assert.Equal(refused.Refusal, (await LookAsync()).Refusal);
        Poll.Until(() => Asked() == 69);

        // The console runs another game: its host asks again.
        server.Memory[TestFixtures.BuildIdAddress] = 4458 & 0xFF;
        server.Memory[TestFixtures.BuildIdAddress + 1] = 4458 >> 8;
        await console.ServiceStepAsync();
        Assert.Equal("second", console.Game!.Bundle.Name);
        Assert.Equal(refused.Refusal, (await LookAsync()).Refusal);
        Poll.Until(() => Asked() == 92);
        Assert.Equal(refused.Refusal, (await LookAsync()).Refusal);
        Assert.Equal(92, Asked());
    }

    // #4726: a RetroArch that closes a Game Boy game and opens a Master System game of the catalog on PicoDrive refuses the
    // Game Boy game's reads: the console recognizes its game again and serves the Master System game. A console that does
    // not answer, as one switched off, keeps the game it serves, and so does one that refuses a read of the game it still
    // runs, whose step reports that refusal.
    [Fact]
    public async Task A_console_whose_core_refuses_the_served_games_reads_serves_the_game_of_the_catalog_it_now_runs()
    {
        const ushort MasterSystemBuildId = 0x5151;
        var gameBoy = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: true, target: "gb", regionBusStart: 0xC000));
        var masterSystem = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "sms", regionBusStart: 0xC000)
            .Replace($"\"buildId\": {TestFixtures.BuildId},", $"\"buildId\": {MasterSystemBuildId},", StringComparison.Ordinal));
        var core = "gambatte";
        var answering = true;
        var dialogueRefused = false;

        // This Game Boy core gives its memory to READ_CORE_MEMORY alone; PicoDrive gives its RAM to READ_CORE_RAM alone.
        await using var server = new LoopbackRetroArchServer(customHandler: async (cmd, ep, udp, ct) =>
        {
            if (!answering)
            {
                return true;
            }

            var refused = (core, cmd.Split(' ')) switch
            {
                ("gambatte", ["READ_CORE_RAM", var at, _]) => $"READ_CORE_RAM {at.ToLowerInvariant()} -1",
                ("gambatte", ["READ_CORE_MEMORY", "C040", _]) when dialogueRefused => "READ_CORE_MEMORY c040 -1 no descriptor for address",
                ("picodrive", ["READ_CORE_MEMORY", var at, _]) => $"READ_CORE_MEMORY {at.ToLowerInvariant()} -1 no memory map defined",
                _ => null,
            };
            if (refused is not null)
            {
                await udp.SendAsync(Encoding.ASCII.GetBytes(refused + "\n"), ep, ct);
            }

            return refused is not null;
        });
        var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 10);
        ram.ReadBytes(TestFixtures.MailboxAddress, 0x40).CopyTo(server.Memory, TestFixtures.MailboxAddress);
        var clock = new FakeAIHostClock();
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.Auto, ReceiveTimeout = TimeSpan.FromMilliseconds(200) },
            clock);
        await using var console = new AIConsole(
            new AIGameCatalog([new AIGameBundle(Path.Combine(Path.GetTempPath(), "ember.gb"), gameBoy), new AIGameBundle(Path.Combine(Path.GetTempPath(), "ember.sms"), masterSystem)]),
            connection,
            (bundle, memory) => new AIHostRuntime(bundle.Manifest, memory, new EpisodicMemoryStore(), bundle.Root, clock: clock));
        await console.ServiceStepAsync();
        var served = console.Game!;
        Assert.Equal("ember.gb", served.Bundle.Name);

        // The console does not answer: the step fails with no refusal, and the Game Boy game stays served.
        answering = false;
        var lost = await Assert.ThrowsAsync<AITransportException>(() => console.ServiceStepAsync());
        Assert.Null(lost.Refusal);
        Assert.Same(served, console.Game);
        answering = true;
        await console.ServiceStepAsync();
        Assert.Same(served, console.Game);

        // The core refuses the game's dialogue mailbox, past its header: the console still runs the Game Boy game, which
        // it keeps serving, and the step reports the refusal.
        dialogueRefused = true;
        var refusedDialogue = await Assert.ThrowsAsync<AITransportException>(() => console.ServiceStepAsync());
        Assert.Equal("READ_CORE_MEMORY c040 -1 no descriptor for address", refusedDialogue.Refusal?.Answer);
        Assert.Same(served, console.Game);
        dialogueRefused = false;

        // RetroArch closes the Game Boy game and opens the Master System game on PicoDrive, whose RAM starts at 0xC000.
        Array.Clear(server.Memory);
        TestFixtures.InitializeValidMailbox(ram, tick: 10, buildIdOverride: MasterSystemBuildId);
        ram.ReadBytes(TestFixtures.MailboxAddress, 0x40).CopyTo(server.Memory, 0x0000);
        core = "picodrive";
        await console.ServiceStepAsync();

        Assert.Equal(("ember.sms", null), (console.Game?.Bundle.Name, console.Recognition));
        Assert.True(served.Ended.IsCancellationRequested);
        await console.ServiceStepAsync();
        Assert.True(console.Game!.Runtime.IsConnected);
    }

    // #4458: an answer of -1 and its reason, or of fewer bytes than asked (RetroArch ends a read at the end of the core's
    // memory descriptor), is the console's refusal of the range, kept as it answered.
    [Theory]
    [InlineData("READ_CORE_MEMORY fe00 -1 no descriptor for address")]
    [InlineData("READ_CORE_MEMORY fe00 00 01 02")]
    public async Task An_answer_of_minus_one_or_of_fewer_bytes_is_the_refusal_of_the_range(string answer)
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gb", regionBusStart: 0xC000));
        await using var server = new LoopbackRetroArchServer(customHandler: async (cmd, ep, udp, ct) =>
        {
            if (!cmd.StartsWith("READ_CORE_MEMORY FE00 ", StringComparison.Ordinal))
            {
                return false;
            }

            await udp.SendAsync(Encoding.ASCII.GetBytes(answer + "\n"), ep, ct);
            return true;
        });
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.BusAddress },
            new FakeAIHostClock());

        var read = await Memory(connection, manifest).ReadBusAsync(GameBoyLook);

        Assert.Equal(new AIBusRefusal(new AIBusRange(0xFE00, 160), answer), read.Refusal);
    }

    // #4535: FCEUmm exposes only internal 2 KiB RAM ($0000-$07FF) through READ_CORE_RAM (this model refuses any read
    // past 2 KiB with -1, whereas real FCEUmm answers FF for $0800-$1FFF and -1 for $6000+), while READ_CORE_MEMORY /
    // WRITE_CORE_MEMORY expose both internal RAM ($0000-$07FF) and cartridge PRG-RAM ($6000-$7FFF) at their 16-bit CPU
    // bus addresses. Auto falls through to core-memory and accesses both regions.
    [Fact]
    public async Task A_NES_game_in_PRG_RAM_is_recognized_through_core_memory_and_reads_and_writes_both_RAM_and_PRG_RAM()
    {
        var manifest = AIManifestLoader.LoadFromJson(NesPrgRamManifestJson());
        await using var server = new LoopbackRetroArchServer(
            coreRamSize: 0x0800,
            coreMemoryRanges: [(0x0000, 0x0800), (0x6000, 0x8000)],
            echoWrites: true);

        // Mailbox at $6869 in PRG-RAM, zero-page scalar at $0040 in internal RAM, PRG-RAM scalar at $6900.
        server.WriteHeader(0x6869);
        server.Memory[0x0040] = 0x2A;
        server.Memory[0x6900] = 0x34;
        server.Memory[0x6901] = 0x12;

        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions
            {
                Host = "127.0.0.1",
                Port = server.Port,
                AddressingMode = RetroArchAddressingMode.Auto,
                WriteChunkSize = 36,
                WriteChunkDelay = TimeSpan.FromMilliseconds(4),
            },
            new FakeAIHostClock());

        var recognized = await Catalog(manifest).RecognizeAsync(connection);
        Assert.Equal(["region", "bus", "core-memory"], recognized.Reads.Select(read => read.Memory.Addressing));
        Assert.NotNull(recognized.Match);
        var memory = recognized.Match.Memory;
        Assert.Equal("core-memory", memory.Addressing);

        // Multi-region state read spans both internal RAM ($0040) and PRG-RAM ($6900) in the same session.
        var snapshot = await new AIStateReader(manifest, memory.Transport).ReadAllResourcesAsync();
        Assert.Equal(0x2A, Assert.IsType<AIScalarValue>(snapshot.Resources["zpFlag"]).RawValue);
        Assert.Equal(0x1234, Assert.IsType<AIScalarValue>(snapshot.Resources["prgScore"]).RawValue);

        // Chunked write of 80 bytes into PRG-RAM ($6A00 -> 3 datagrams: 36 + 36 + 8) and write into internal RAM ($0050).
        var payload = Enumerable.Range(0, 80).Select(i => (byte)(i ^ 0x55)).ToArray();
        await memory.Transport.WriteRamAsync(0x6A00, payload);
        await memory.Transport.WriteRamAsync(0x0050, new byte[] { 0x99 });
        Poll.Until(() => server.ReceivedCommands.Count(c => c.StartsWith("WRITE_CORE_MEMORY ", StringComparison.Ordinal)) == 4);

        Assert.Equal(payload, server.Memory[0x6A00..0x6A50]);
        Assert.Equal(0x99, server.Memory[0x0050]);
        var writeCmds = server.ReceivedCommands.Where(c => c.StartsWith("WRITE_CORE_MEMORY ", StringComparison.Ordinal)).ToArray();
        Assert.StartsWith("WRITE_CORE_MEMORY 6A00 ", writeCmds[0], StringComparison.Ordinal);
        Assert.StartsWith("WRITE_CORE_MEMORY 6A24 ", writeCmds[1], StringComparison.Ordinal);
        Assert.StartsWith("WRITE_CORE_MEMORY 6A48 ", writeCmds[2], StringComparison.Ordinal);
        Assert.StartsWith("WRITE_CORE_MEMORY 50 ", writeCmds[3], StringComparison.Ordinal);
        Assert.Equal([0x99], await memory.Transport.ReadRamAsync(0x0050, 1));
    }

    // #4535: PicoDrive (Master System / Game Gear) has no libretro memory map, so READ_CORE_MEMORY answers
    // "-1 no memory map defined". Auto records that refusal cleanly when no game is running yet without hanging.
    [Fact]
    public async Task PicoDrive_refusing_core_memory_reports_refusal_cleanly_when_unmatched()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "sms", regionBusStart: 0xC000));
        await using var server = new LoopbackRetroArchServer(
            coreRamSize: 0x2000,
            coreMemoryRanges: [],
            coreMemoryRefusal: "no memory map defined");

        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.Auto },
            new FakeAIHostClock());

        var unmatched = await Catalog(manifest).RecognizeAsync(connection);
        Assert.Null(unmatched.Match);
        Assert.Equal(["region", "bus", "core-memory"], unmatched.Reads.Select(read => read.Memory.Addressing));
        Assert.Contains("no memory map defined", unmatched.Reads[2].Error, StringComparison.Ordinal);
    }

    // #4535: Explicit CoreMemory mode reads and writes through READ_CORE_MEMORY / WRITE_CORE_MEMORY without probing
    // READ_CORE_RAM, and stays compatible with RetroArch builds that send no reply to WRITE_CORE_MEMORY.
    [Fact]
    public async Task Explicit_core_memory_mode_reads_and_writes_silently_without_touching_core_ram()
    {
        var manifest = AIManifestLoader.LoadFromJson(NesPrgRamManifestJson());
        await using var server = new LoopbackRetroArchServer();
        server.WriteHeader(0x6869);
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.CoreMemory },
            new FakeAIHostClock());

        var recognized = await Catalog(manifest).RecognizeAsync(connection);
        var read = Assert.Single(recognized.Reads);
        Assert.Equal(("core-memory", true), (read.Memory.Addressing, read.Matches));

        await read.Memory.Transport.WriteRamAsync(0x6873, new byte[] { 0x42 });
        Assert.Equal([0x42], await read.Memory.Transport.ReadRamAsync(0x6873, 1));
        Assert.DoesNotContain(server.ReceivedCommands, c => c.StartsWith("READ_CORE_RAM ", StringComparison.Ordinal) || c.StartsWith("WRITE_CORE_RAM ", StringComparison.Ordinal));
    }

    private static string NesPrgRamManifestJson() =>
        """
        {
          "schemaVersion": "1.0",
          "target": "nes",
          "romFileName": "emberwick-ai.nes",
          "viewport": { "width": 256, "height": 240 },
          "endianness": "little",
          "addressSpace": {
            "widthBits": 16,
            "regions": [
              { "name": "RAM", "busStart": 0, "busStartHex": "0x0000", "size": 2048 },
              { "name": "PRG-RAM", "busStart": 24576, "busStartHex": "0x6000", "size": 8192 }
            ]
          },
          "protocol": {
            "magic": 161,
            "protocolVersion": 1,
            "buildId": 16917,
            "mailboxAddress": 26729,
            "mailboxSize": 57,
            "region": "PRG-RAM",
            "heartbeatTimeoutFrames": 180,
            "cmdResultCodes": { "none": 0, "applied": 1, "rejectedBusy": 2, "rejectedInvalid": 3 },
            "fields": {
              "magic": 26729,
              "protocolVersion": 26730,
              "buildId": 26731,
              "tick": 26733,
              "connected": 26735,
              "busy": 26736,
              "appliedCmdSeq": 26737,
              "cmdResult": 26738,
              "hostHeartbeat": 26739,
              "cmdSeq": 26740,
              "cmdActionId": 26741,
              "cmdArgsBase": 26742,
              "cmdArgsCapacity": 16,
              "eventHead": 26758,
              "eventCapacity": 8,
              "eventStride": 3,
              "eventBuffer": 26759,
              "hostGame": 26783,
              "hostGameEvent": 26785
            }
          },
          "resources": [
            {
              "name": "zpFlag",
              "readOnly": true,
              "storage": { "kind": "scalar", "type": "u8", "wireType": "u8", "region": "RAM", "address": 64, "size": 1 }
            },
            {
              "name": "prgScore",
              "readOnly": true,
              "storage": { "kind": "scalar", "type": "u16", "wireType": "u16", "region": "PRG-RAM", "address": 26880, "size": 2 }
            }
          ],
          "actors": [],
          "events": { "0": "None" },
          "newGameEvents": [],
          "assets": { "scenes": [], "fonts": [] },
          "prompts": []
        }
        """;

    // #4458: an answer is matched to its read by the address it echoes, so ranges that overlap, whose reads could start
    // at one address, are refused before anything is sent.
    // #4465: no network command returns the frame, but AI_SERVICE makes a RetroArch whose AI Service is on post it, a
    // PNG in JSON, to the URL its settings name: the connection's listener. The post is answered with nothing to show and
    // no button to press, which RetroArch takes in silence.
    [Fact]
    public async Task A_frame_is_the_png_RetroArch_posts_when_asked_with_AI_SERVICE_and_the_post_is_answered_with_nothing_to_show()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gg", regionBusStart: 0xC000));
        var framePort = TestFixtures.FreeTcpPort();
        var answers = new ConcurrentQueue<(HttpStatusCode Status, string Body)>();
        await using var server = PostingServer(framePort, () => RetroArchPostedFrame.Body(RetroArchPostedFrame.ImageBase64), answers);
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.RegionZeroBased, FramePort = framePort },
            new FakeAIHostClock());

        var read = await Memory(connection, manifest).ReadFrameAsync();

        var frame = read.Frame!;
        Assert.Null(read.Refusal);
        Assert.Equal((RetroArchPostedFrame.Width, RetroArchPostedFrame.Height, RetroArchPostedFrame.Colors), (frame.Width, frame.Height, frame.Pixels.Distinct().Count()));
        Assert.Equal(RetroArchPostedFrame.Sampled, new[] { frame.Pixels[0], frame.Pixels[(143 * 160) + 159], frame.Pixels[(72 * 160) + 80], frame.Pixels[(66 * 160) + 84] });
        Assert.Equal(["AI_SERVICE"], server.ReceivedCommands);
        Poll.Until(() => !answers.IsEmpty);
        Assert.Equal([(HttpStatusCode.OK, "{\"press\":\"\"}")], answers);
    }

    // A RetroArch whose AI Service is off answers AI_SERVICE with nothing; the look says which settings it needs, and
    // the next look asks again. A connection given no frame port sends nothing.
    [Fact]
    public async Task A_RetroArch_that_posts_nothing_and_a_connection_with_no_frame_port_refuse_the_frame_and_say_why()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gg", regionBusStart: 0xC000));
        var framePort = TestFixtures.FreeTcpPort();
        await using var server = new LoopbackRetroArchServer();
        await using var listening = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.RegionZeroBased, FramePort = framePort, ReceiveTimeout = TimeSpan.FromMilliseconds(60) },
            new FakeAIHostClock());
        await using var deaf = new RetroArchUdpConnection(new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.RegionZeroBased }, new FakeAIHostClock());

        var silent = await Memory(listening, manifest).ReadFrameAsync();
        var again = await Memory(listening, manifest).ReadFrameAsync();
        Poll.Until(() => server.ReceivedCommands.Count == 2);
        var unheard = await Memory(deaf, manifest).ReadFrameAsync();

        Assert.Null(silent.Frame);
        Assert.Equal(
            $"the RetroArch at 127.0.0.1:{server.Port} posted no frame within 60 ms of AI_SERVICE; its AI Service needs ai_service_enable = \"true\", ai_service_pause = \"false\" and ai_service_url = \"http://<this host>:{framePort}/\"",
            silent.Refusal);
        Assert.Equal(silent.Refusal, again.Refusal);
        Assert.Equal($"the host listens for no frame of the RetroArch at 127.0.0.1:{server.Port} (it was given no frame port)", unheard.Refusal);
        Assert.Equal(["AI_SERVICE", "AI_SERVICE"], server.ReceivedCommands);
    }

    // What reaches the listener and is no frame: a post whose body holds none says so to the look that waits; a post
    // that no look waits for, as the player's own AI Service hotkey sends, is answered and dropped; a request that is no
    // post, a post longer than any frame (4 MiB), refused before its body is read, and one from another address than the
    // console's, are refused.
    [Theory]
    [InlineData("""{ "label":"nothing" }""", "RetroArch's post is not a frame: it holds no \"image\"")]
    [InlineData("""{ "image":"AAAA" }""", "RetroArch's post is not a frame: its image is not a PNG")]
    // A PNG whose header is 4 bytes, one that declares 8000 by 8000 pixels, which an array could hold, over a few bytes of data, and one whose
    // chunk claims more bytes than any post holds.
    [InlineData("""{ "image":"iVBORw0KGgoAAAAESUhEUgAAAAj81WFSAAAAAElFTkSuQmCC" }""", "RetroArch's post is not a frame: its image has a header of 4 bytes")]
    [InlineData("""{ "image":"iVBORw0KGgoAAAANSUhEUgAAH0AAAB9ACAIAAACJkzqjAAAADElEQVR4nGNgoAwAAABAAAG3NHzvAAAAAElFTkSuQmCC" }""", "RetroArch's post is not a frame: its image declares 8000 by 8000 pixels, more than its data holds")]
    [InlineData("""{ "image":"iVBORw0KGgp////wSURBVA==" }""", "RetroArch's post is not a frame: its image is cut short")]
    public async Task A_post_that_holds_no_frame_is_refused_with_why_and_the_next_look_gets_its_frame(string body, string refusal)
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gg", regionBusStart: 0xC000));
        var framePort = TestFixtures.FreeTcpPort();
        var answers = new ConcurrentQueue<(HttpStatusCode Status, string Body)>();
        var bodies = new ConcurrentQueue<string>([body, RetroArchPostedFrame.Body(RetroArchPostedFrame.ImageBase64)]);
        await using var server = PostingServer(framePort, () => bodies.TryDequeue(out var next) ? next : "{}", answers);
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.RegionZeroBased, FramePort = framePort },
            new FakeAIHostClock());

        var read = await Memory(connection, manifest).ReadFrameAsync();
        var next = await Memory(connection, manifest).ReadFrameAsync();

        Assert.Null(read.Frame);
        Assert.Equal(refusal, read.Refusal);
        Assert.Equal((RetroArchPostedFrame.Width, RetroArchPostedFrame.Height), (next.Frame!.Width, next.Frame.Height));
    }

    [Fact]
    public async Task A_post_no_look_waits_for_is_answered_and_dropped_and_what_is_not_the_consoles_post_is_refused()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gg", regionBusStart: 0xC000));
        var (framePort, otherPort) = (TestFixtures.FreeTcpPort(), TestFixtures.FreeTcpPort());
        await using var server = new LoopbackRetroArchServer();
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.RegionZeroBased, FramePort = framePort, ReceiveTimeout = TimeSpan.FromMilliseconds(60) },
            new FakeAIHostClock());
        // A console at another address of the loopback network: this test's posts, from 127.0.0.1, are not its own.
        await using var elsewhere = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.2", Port = server.Port, FramePort = otherPort },
            new FakeAIHostClock());
        using var http = new HttpClient();
        var body = RetroArchPostedFrame.Body(RetroArchPostedFrame.ImageBase64);

        using var unasked = await http.PostAsync($"http://127.0.0.1:{framePort}/?output=image,png,png-a", new StringContent(body));
        var after = await Memory(connection, manifest).ReadFrameAsync();
        using var got = await http.GetAsync($"http://127.0.0.1:{framePort}/");
        // The head of such a post alone: the listener refuses it by the length it announces, with no byte of its body.
        using var huge = new TcpClient();
        await huge.ConnectAsync(IPAddress.Loopback, framePort);
        await huge.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"POST / HTTP/1.1\r\nHost: 127.0.0.1:{framePort}\r\nContent-Length: {(4 * 1024 * 1024) + 1}\r\n\r\n"));
        using var answered = new StreamReader(huge.GetStream(), Encoding.ASCII);
        var tooLong = await answered.ReadLineAsync();
        using var stranger = await http.PostAsync($"http://127.0.0.1:{otherPort}/", new StringContent(body));

        Assert.Equal((HttpStatusCode.OK, "{\"press\":\"\"}"), (unasked.StatusCode, await unasked.Content.ReadAsStringAsync()));
        Assert.Null(after.Frame);
        Assert.Equal((HttpStatusCode.MethodNotAllowed, HttpStatusCode.Forbidden), (got.StatusCode, stranger.StatusCode));
        Assert.StartsWith("HTTP/1.1 413 ", tooLong);
    }

    // A RetroArch that, on AI_SERVICE, posts the next 'body' to the frame port as RetroArch does, and records the answer.
    private static LoopbackRetroArchServer PostingServer(int framePort, Func<string> body, ConcurrentQueue<(HttpStatusCode Status, string Body)> answers) =>
        new(customHandler: (command, _, _, _) =>
        {
            if (command != "AI_SERVICE")
            {
                return Task.FromResult(false);
            }

            _ = Task.Run(async () =>
            {
                using var http = new HttpClient();
                using var content = new StringContent(body(), new MediaTypeHeaderValue("application/x-www-form-urlencoded"));
                using var answer = await http.PostAsync($"http://127.0.0.1:{framePort}/?output=image,png,png-a", content);
                answers.Enqueue((answer.StatusCode, await answer.Content.ReadAsStringAsync()));
            });
            return Task.FromResult(true);
        });

    [Fact]
    public async Task Overlapping_ranges_are_refused_before_any_datagram_is_sent()
    {
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false, target: "gb", regionBusStart: 0xC000));
        await using var server = new LoopbackRetroArchServer();
        await using var connection = new RetroArchUdpConnection(
            new RetroArchUdpOptions { Host = "127.0.0.1", Port = server.Port, AddressingMode = RetroArchAddressingMode.BusAddress },
            new FakeAIHostClock());

        await Assert.ThrowsAsync<ArgumentException>(() => Memory(connection, manifest).ReadBusAsync([new(0x8000, 800), new(0x8190, 10)]));
        Assert.Empty(server.ReceivedCommands);
    }

    private static AIGameCatalog Catalog(AIManifest manifest) => new([new AIGameBundle(Path.GetTempPath(), manifest)]);

    // The game's one memory on a connection whose addressing mode the options fix.
    private static IEmulatorMemoryTransport Memory(RetroArchUdpConnection connection, AIManifest manifest) =>
        Assert.Single(connection.Memories(manifest)).Transport;
}
