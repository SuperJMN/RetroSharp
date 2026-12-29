namespace RetroSharp.FrameBudget;

using System.Runtime.InteropServices;
using RetroSharp.MasterSystem.Testing;
using Zafiro.MasterSystem.Debug.Core;
using Zafiro.MasterSystem.Debug.Emulator;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;
using static RetroSharp.MasterSystem.Testing.MasterSystemTestMachine;

/// <summary>
/// The Master System or Game Gear, on the in-process emulator of the Zafiro debugger. Its runtime
/// waits for a frame by clearing the RAM flag <c>FramePending</c> and halting until the frame
/// interrupt sets it, so a wait starts when the flag goes to 0 and ends when it goes back to 1. The
/// emulator runs to each change at full speed; a profiled step runs one instruction at a time. Both
/// models share the same 262-line, 228-T-state-per-line NTSC frame. Cycles are T-states. A return to
/// the reset vector after power-on is a reset. <see cref="MasterSystemVideoWriteWatch"/> judges every
/// write to the VDP of the whole run by the Master System tests' rule, and its display state after each
/// one, the only writes that change it, is the display's state.
/// </summary>
internal sealed class MasterSystemFrameTarget(bool gameGear) : FrameTarget
{
    private static readonly string WaitStarts = $"[0x{Layout.Interrupts.FramePending:X4}] == 0";
    private static readonly string WaitEnds = $"[0x{Layout.Interrupts.FramePending:X4}] == 1";

    /// <summary>The RAM flag the runtime's frame interrupt sets and its frame wait clears.</summary>
    internal const ushort FramePending = Layout.Interrupts.FramePending;

    internal override string Id => gameGear ? "gg" : "sms";

    internal override string Unit => "t-states";

    internal override double FrameCycles => LinesPerFrame * 228;

    internal override double LineCycles => 228;

    internal override int VBlankLine => 192;

    /// <summary>Optional observer invoked at each completed step with the live debug session (tests only).</summary>
    internal Action<SmsDebugSession, RecordedStep>? StepObserver { get; init; }

    /// <summary>Optional observer invoked on every VDP write alongside the display-on state before that write (tests only).</summary>
    internal Action<BusAccess, bool>? VideoWriteObserver { get; init; }

    internal override int? WindowStart(int address) => address switch
    {
        < 0x8000 => 0x0000,
        < 0xC000 => 0x8000,
        _ => null,
    };

    internal override FrameBudgetSafety Run(byte[] rom, StepRecorder recorder, CodeOwners? owners)
    {
        var session = new SmsDebugSession { RunTimeLimit = null };
        session.LoadRomBytes(rom, system: gameGear ? "gg" : "sms", fm: false);
        var resets = new Resets(session.SetBreakpoint(0x0000).Id);
        var video = new MasterSystemVideoWriteWatch(session, gameGear, VideoWriteObserver);
        recorder.Display(video.DisplayOn);
        recorder.SetPicture(() =>
        {
            // The frame the VDP drew and, around it on the Master System, the border: register 7's sprite color.
            byte[] border = gameGear ? [] : session.ReadMemory(16 + (session.ReadVdpState().Registers[7] & 0x0F), 1, "cram").Bytes;
            return PictureHash.Of([.. MemoryMarshal.AsBytes<uint>(session.ScreenPixels()), .. border]);
        });
        recorder.SetHold(held => session.SetController(string.Join(' ', held.Select(PadButton).OfType<string>())));
        recorder.SetMemory(address => session.ReadMemory(address, 1).Bytes[0], (address, value) => session.WriteMemory(address, [(byte)value]));
        recorder.SetVBlanks(() =>
        {
            var state = session.GetState();
            if (state.Cycles / 228 % LinesPerFrame != state.Vdp!.Scanline)
            {
                throw new InvalidOperationException(
                    $"The emulator is on line {state.Vdp.Scanline} after {state.Cycles} T-states, not on the line its T-states " +
                    "count from power-on: the tool can no longer count its vertical blanks from them.");
            }

            return VBlanksBegun(state.Cycles);
        });
        if (StepObserver is { } observer)
        {
            recorder.SetStepObserver(step => observer(session, step));
        }

        var signal = $"FramePending at ${Layout.Interrupts.FramePending:X4}";
        RunUntil(session, WaitEnds, recorder, signal, resets, video);
        while (!recorder.Done)
        {
            if (recorder.Profiling && owners is not null)
            {
                Profile(session, recorder, owners, resets, video);
            }
            else
            {
                RunUntil(session, WaitStarts, recorder, signal, resets, video);
            }

            var entry = session.GetState();
            RunUntil(session, WaitEnds, recorder, signal, resets, video);
            // The wait halts until the next frame interrupt, however late its step: it always waits.
            recorder.FrameWait(entry.Cycles, DisplayLine(entry.Vdp!.Scanline), session.GetState().Cycles, waited: true);
        }

        return FrameBudgetSafety.Of(resets.Count, video.UnsafeWrites.Select(Describe));
    }

    /// <summary>
    /// The vertical blanks begun by a T-state since power-on: the emulator counts T-states and lines from the top
    /// border's first line at power-on, which a run checks at each frame wait, and a vertical blank begins at each first
    /// line under the active ones.
    /// </summary>
    internal static long VBlanksBegun(long cycle) =>
        (cycle + ((LinesPerFrame - ActiveLines - FirstActiveLine) * 228L)) / (LinesPerFrame * 228L);

    private static string Describe(BusAccess write) => write.Space switch
    {
        "vram" => $"VRAM ${write.Address:X4} on line {DisplayLine(write.Scanline)}",
        "cram" => $"CRAM ${write.Address:X2} on line {DisplayLine(write.Scanline)}",
        _ => $"VDP register {write.Address} on line {DisplayLine(write.Scanline)}",
    };

    // One instruction at a time until the step's frame wait starts, charging each to its label.
    private static void Profile(SmsDebugSession session, StepRecorder recorder, CodeOwners owners, Resets resets, MasterSystemVideoWriteWatch video)
    {
        var state = session.GetState();
        for (var instruction = 0; ; instruction++)
        {
            var address = state.Cpu!.PC;
            var bank = address is >= 0x8000 and < 0xC000 ? state.RomBanks[2] : (int?)null;
            var result = session.RunUntilCondition(WaitStarts, 1);
            recorder.Charge(owners.At(address, bank), result.CyclesExecuted);
            if (result.Reason == "condition")
            {
                return;
            }

            Stopped(session, result, recorder, resets, video);

            if (instruction > FramesWithoutWait * 60_000)
            {
                throw NoFrameWait(recorder, $"FramePending at ${Layout.Interrupts.FramePending:X4}");
            }

            state = result.State;
        }
    }

    // A stop on a VDP write, which the watch judges and which may turn the display on or off, or else
    // perhaps on the reset vector.
    private static void Stopped(SmsDebugSession session, RunResult result, StepRecorder recorder, Resets resets, MasterSystemVideoWriteWatch video)
    {
        if (!video.Observe(result))
        {
            resets.Stopped(session, result);
        }

        recorder.Display(video.DisplayOn);
    }

    // Runs on through every stop until the condition holds: a run stops on each write to the VDP, and
    // only the frames without a wait bound it. A stop before any instruction is the breakpoint the
    // next run resumes past, so two in a row mean the emulator no longer advances.
    private static void RunUntil(SmsDebugSession session, string condition, StepRecorder recorder, string signal, Resets resets, MasterSystemVideoWriteWatch video)
    {
        var start = session.GetState().Cycles;
        var stalled = false;
        while (true)
        {
            var result = session.RunUntilCondition(condition, 5_000_000);
            if (result.Reason == "condition")
            {
                return;
            }

            if (result.InstructionsExecuted == 0)
            {
                if (stalled)
                {
                    throw new InvalidOperationException(
                        $"The emulator stopped twice without running an instruction ({result.Reason}) at ${result.State.Cpu?.PC:X4} while waiting for {signal}.");
                }

                stalled = true;
            }
            else
            {
                stalled = false;
            }

            Stopped(session, result, recorder, resets, video);

            if (result.State.Cycles - start > FramesWithoutWait * LinesPerFrame * 228L)
            {
                throw NoFrameWait(recorder, signal);
            }
        }
    }

    // Counts the stops on the reset vector's breakpoint, except the one at power-on, before any
    // instruction ran; the next run resumes past it.
    private sealed class Resets(int breakpoint)
    {
        internal int Count { get; private set; }

        internal void Stopped(SmsDebugSession session, RunResult result)
        {
            if (result.Reason == "breakpoint" && result.BreakpointId == breakpoint && session.GetState().Cycles > 0)
            {
                Count++;
            }
        }
    }
}
