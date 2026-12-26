namespace RetroSharp.Timeline;

using System.Text.Json.Nodes;
using RetroSharp.AI.Host;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// One run of the timeline tool. The ROM runs on its target's <see cref="TimelineMachine"/>, and the AI host is attached
/// to its RAM through the <see cref="HeadlessMachine"/> over it, with its clock, so every frame is one frame of the host's
/// time and a call that waits for the ROM runs frames. After each frame the run prints, one JSON line each, what changed in it, stamped with the frame since
/// power-on and the ROM's mailbox tick: the held buttons, every field (the manifest's resources as
/// <see cref="AIStateReader"/> decodes them, the dialogue mailbox and its rows as text, each watched symbol), the
/// unsafe video writes and the resets; and, each time the host is served (after each frame and after each call), the ROM
/// events and synthetic events it logged, drained through a cursor of the run's own as a client waiting on the host gets
/// them. The host's
/// <see cref="AIHostTrace"/> writes its lines to the same output, so they fall between the frames they happened in.
/// </summary>
internal sealed class TimelineRun
{
    private readonly TimelineMachine machine;
    private readonly AIManifest manifest;
    private readonly TimelineOptions options;
    private readonly IReadOnlyList<(string Name, ushort Address, int Length)> watches;
    private readonly TextWriter output;
    private readonly HeadlessMachine headless;
    private readonly HeadlessEmulatorTransport transport;
    private readonly AIStateReader state;

    // The host's view of the dialogue mailbox, read through a session of the tool's own with no trace, so its reads
    // add no host line and leave the host's session alone.
    private readonly AIGameSession dialogue;
    private readonly Dictionary<string, string> fields = new(StringComparer.Ordinal);
    // The buttons the steps hold, and those the last input line printed.
    private readonly HashSet<string> holding = new(StringComparer.Ordinal);
    private IReadOnlySet<string> held = new HashSet<string>();
    // The last frame's unsafe video writes.
    private IReadOnlyList<UnsafeVideoWrite> writes = [];
    private int resets;
    // Whether the host is owed its service after the last frame run: paid as the next step starts, so the frames it runs
    // while it waits for the game hold that step's buttons and count among its frames.
    private bool serveOwed;

    private TimelineRun(
        TimelineMachine machine,
        AIManifest manifest,
        TimelineOptions options,
        IReadOnlyList<(string Name, ushort Address, int Length)> watches,
        TextWriter output)
    {
        this.machine = machine;
        this.manifest = manifest;
        this.options = options;
        this.watches = watches;
        this.output = output;
        headless = new HeadlessMachine(machine.ByteAt, machine.SetByteAt, holding, RunFrame, machine.BusAt) { AfterFrame = Report };
        transport = headless.Console(bus: true);
        state = new AIStateReader(manifest, transport);
        dialogue = new AIGameSession(manifest, transport);
    }

    private FrameSteppingClock Clock => headless.Clock;

    // The frames run since power-on.
    private int Frames => headless.Frames;

    internal static async Task RunAsync(
        TimelineOptions options,
        AIGameBundle bundle,
        IReadOnlyDictionary<string, DebuggerSymbol> symbols,
        IReadOnlyList<TimelineStep> steps,
        byte[] rom,
        TextWriter output)
    {
        var manifest = bundle.Manifest;
        var machine = TimelineMachine.For(manifest.Target, rom)
            ?? throw new InvalidDataException(
                $"{bundle.Root}: the timeline runs {string.Join(", ", TimelineMachine.Targets)} ROMs; this game bundle is for '{manifest.Target}'.");
        var watches = options.Watches.Select(watch => Watch(options, machine, symbols, watch)).ToArray();
        // No step waits for events: the run drains them every frame.
        var catalog = new AIToolCatalog(manifest, includeWaitEvent: false);
        catalog.RequireTools(steps.OfType<TimelineStep.Call>().Select(call => call.Tool), options.Timeline);

        var run = new TimelineRun(machine, manifest, options, watches, output);
        using var trace = new AIHostTrace(output);
        await using var runtime = new AIHostRuntime(
            manifest, run.transport, new EpisodicMemoryStore(clock: run.Clock), bundle.Root, clock: run.Clock, trace: trace);
        var cursor = runtime.CreateEventCursor();
        foreach (var step in steps.TakeWhile(_ => run.Frames < options.Frames))
        {
            switch (step)
            {
                case TimelineStep.Call call:
                    await run.ServeOwedAsync(runtime, cursor);
                    var outcome = await AIToolExecutor.InvokeAsync(
                        () => AIToolExecutor.ExecuteAsync(runtime, cursor, catalog.FindTool(call.Tool)!, (JsonObject)call.Arguments.DeepClone(), catalog.FindTool));
                    // A look's picture is not printed: its caption says what it shows.
                    run.Write("call", new JsonObject { ["name"] = call.Tool, ["result"] = outcome.Payload });
                    await run.ServeAsync(runtime, cursor);
                    break;
                case TimelineStep.Hold hold:
                    run.holding.Clear();
                    run.holding.UnionWith(hold.Buttons);
                    await run.FramesAsync(runtime, cursor, hold.Frames);
                    break;
            }
        }

        run.holding.Clear();
        await run.FramesAsync(runtime, cursor, options.Frames - run.Frames);
        await run.ServeOwedAsync(runtime, cursor);
    }

    // A watched symbol, refused unless all its bytes are RAM the run reads: a code label, or a name of RAM the machine
    // keeps elsewhere (the echo of work RAM), is no field. A code label in a bank lies in ROM, outside that RAM too.
    private static (string Name, ushort Address, int Length) Watch(
        TimelineOptions options, TimelineMachine machine, IReadOnlyDictionary<string, DebuggerSymbol> symbols, (string Name, int Length) watch)
    {
        if (!symbols.TryGetValue(watch.Name, out var symbol))
        {
            throw new InvalidDataException($"{options.Symbols}: no symbol '{watch.Name}'.");
        }

        var address = symbol.Address;
        if (!Enumerable.Range(address, watch.Length).All(machine.IsRam))
        {
            throw new InvalidDataException(
                $"{options.Symbols}: '{watch.Name}' (${address:X4}-${address + watch.Length - 1:X4}) is outside the RAM the run reads, {machine.Ram}.");
        }

        return (watch.Name, checked((ushort)address), watch.Length);
    }

    // Runs a step's frames, up to the run's last, and after each one serves the host (ServeAsync), but for the last, whose
    // service the next step pays (serveOwed). The frames the host runs while it waits for the game count among the step's,
    // so the step ends at the frame it was given.
    private async Task FramesAsync(AIHostRuntime runtime, AIEventCursor cursor, int count)
    {
        var end = Math.Min(Frames + count, options.Frames);
        await ServeOwedAsync(runtime, cursor);
        while (Frames < end)
        {
            Clock.Step(1);
            serveOwed = true;
            if (Frames < end)
            {
                await ServeOwedAsync(runtime, cursor);
            }
        }
    }

    private async Task ServeOwedAsync(AIHostRuntime runtime, AIEventCursor cursor)
    {
        if (serveOwed)
        {
            serveOwed = false;
            await ServeAsync(runtime, cursor);
        }
    }

    // Serves the host, as the MCP server's background loop does after each frame and as soon as a call frees the session,
    // and prints what it logged: until the ROM's mailbox is live the host cannot reach it, and waits as that loop does. The
    // service step is what logs events in a run (the ROM's, the phrases it answers, its perception's observations), so what
    // it logged belongs to the frame just run, or, for what the ROM emitted while a call held the session, to the frame the
    // call returned in.
    private async Task ServeAsync(AIHostRuntime runtime, AIEventCursor cursor)
    {
        await runtime.ServeFrameAsync();
        var drained = runtime.DrainEvents(cursor);
        foreach (var recorded in drained.Events)
        {
            Write("rom_event", AIToolExecutor.BuildGameEventJson(recorded));
        }

        foreach (var synthetic in drained.SyntheticEvents)
        {
            Write("synthetic_event", AIToolExecutor.BuildSyntheticJson(runtime, synthetic));
        }
    }

    // A frame with the steps' buttons held.
    private void RunFrame()
    {
        try
        {
            writes = machine.RunFrame(holding);
        }
        // The ROM went wild, or reached code the compiler does not emit.
        catch (MachineFaultException exception)
        {
            throw new TimelineStoppedException($"Frame {Frames + 1}: the ROM stopped the machine: {exception.Message}", exception);
        }
    }

    // After each frame: what changed in it.
    private void Report()
    {
        if (!held.SetEquals(holding))
        {
            held = new HashSet<string>(holding, StringComparer.Ordinal);
            Write("input", new JsonObject { ["buttons"] = new JsonArray([.. TimelineStep.ButtonNames.Where(held.Contains).Select(button => JsonValue.Create(button))]) });
        }

        // --field keeps the fields it names; a watched symbol is named already.
        var kept = Fields().Where(field => options.Fields.Count == 0 || options.Fields.Any(prefix => field.Name.StartsWith(prefix, StringComparison.Ordinal)));
        foreach (var (name, value) in kept.Concat(Watched()))
        {
            var text = value?.ToJsonString() ?? "null";
            if (fields.TryGetValue(name, out var last) && last == text)
            {
                continue;
            }

            fields[name] = text;
            Write("field", new JsonObject { ["name"] = name, ["value"] = value });
        }

        foreach (var write in writes)
        {
            Write("unsafe_write", new JsonObject { ["memory"] = write.Memory, ["address"] = $"${write.Address:X4}", ["line"] = write.Line });
        }

        for (; resets < machine.Resets; resets++)
        {
            Write("reset", []);
        }
    }

    // The fields of the frame by name: the resources' leaves, the dialogue mailbox and its rows as text.
    private IEnumerable<(string Name, JsonNode? Value)> Fields()
    {
        foreach (var (name, value) in state.ReadAllResourcesAsync().GetAwaiter().GetResult().Resources)
        {
            foreach (var leaf in Leaves(name, value.ToJsonNode()))
            {
                yield return leaf;
            }
        }

        if (manifest.Ui?.Dialogue is { } ui)
        {
            var snapshot = dialogue.ReadDialogueStateAsync().GetAwaiter().GetResult();
            yield return ("dialogue.state", snapshot.State);
            yield return ("dialogue.reqKind", snapshot.ReqKind);
            yield return ("dialogue.viewKind", snapshot.ViewKind);
            yield return ("dialogue.page", snapshot.PageIndex);
            yield return ("dialogue.pageCount", snapshot.PageCount);
            yield return ("dialogue.optionCount", snapshot.OptionCount);
            for (var row = 0; row < ui.Fields.Rows.Count; row++)
            {
                var bytes = transport.ReadRamAsync(ui.Fields.Rows[row], ui.Cols).GetAwaiter().GetResult();
                yield return ($"dialogue.rows[{row}]", AITextFormatter.DecodeAscii(bytes).TrimEnd());
            }
        }
    }

    // The watched symbols' bytes, by name.
    private IEnumerable<(string Name, JsonNode? Value)> Watched()
    {
        foreach (var (name, address, length) in watches)
        {
            var bytes = transport.ReadRamAsync(address, length).GetAwaiter().GetResult();
            yield return (name, Convert.ToHexString(bytes));
        }
    }

    private static IEnumerable<(string Name, JsonNode? Value)> Leaves(string name, JsonNode? node) => node switch
    {
        JsonObject fields => fields.SelectMany(field => Leaves($"{name}.{field.Key}", field.Value)),
        JsonArray elements => elements.SelectMany((element, index) => Leaves($"{name}[{index}]", element)),
        _ => [(name, node?.DeepClone())],
    };

    private void Write(string name, JsonObject fields)
    {
        var tick = transport.ReadRamAsync(manifest.Protocol.Fields.Tick, 2).GetAwaiter().GetResult();
        var line = new JsonObject { ["frame"] = Frames, ["tick"] = tick[0] | (tick[1] << 8), ["event"] = name };
        foreach (var (key, value) in fields.ToArray())
        {
            fields.Remove(key);
            line[key] = value;
        }

        output.WriteLine(line.ToJsonString());
    }
}

/// <summary>The ROM stopped the machine in a frame: the run ends there, with what it printed until then.</summary>
internal sealed class TimelineStoppedException(string message, Exception inner) : Exception(message, inner);
