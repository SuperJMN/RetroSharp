namespace RetroSharp.MasterSystem.Testing;

using Zafiro.MasterSystem.Debug.Core;
using Zafiro.MasterSystem.Debug.Emulator;

/// <summary>
/// Judges every write a debug session makes to VRAM, CRAM and the VDP registers by
/// <see cref="MasterSystemVideoWriteSafety"/>, with the display state before that write: write
/// watchpoints over the three spaces stop the run on each one, and register 1 turns the display on
/// and off. A stop changes no timing. The owner of the run passes every stop to
/// <see cref="Observe"/> and resumes the run.
/// </summary>
public sealed class MasterSystemVideoWriteWatch
{
    private readonly int vram;
    private readonly int cram;
    private readonly int registers;
    private readonly List<BusAccess> unsafeWrites = [];
    private readonly Action<BusAccess, bool>? onWrite;
    private bool displayOn;

    public MasterSystemVideoWriteWatch(SmsDebugSession session, bool gameGear, Action<BusAccess, bool>? onWrite = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        this.onWrite = onWrite;
        vram = session.SetWatchpoint(0, 0x4000, "vram").Id;
        cram = session.SetWatchpoint(0, gameGear ? 64 : 32, "cram").Id;
        registers = session.SetWatchpoint(0, 11, "vdp").Id;
        displayOn = session.ReadVdpState().DisplayEnabled;
    }

    /// <summary>Whether the display is on, as register 1's last write left it.</summary>
    public bool DisplayOn => displayOn;

    /// <summary>The writes on an active line with the display on, in order.</summary>
    public IReadOnlyList<BusAccess> UnsafeWrites => unsafeWrites;

    /// <summary>Whether the run stopped on a write to the VDP, which it then judges.</summary>
    public bool Observe(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Reason != "watchpoint" || (result.WatchpointId != vram && result.WatchpointId != cram && result.WatchpointId != registers))
        {
            return false;
        }

        var write = result.Access ?? throw new InvalidOperationException("A VDP watchpoint stopped without its access.");
        onWrite?.Invoke(write, displayOn);
        if (!MasterSystemVideoWriteSafety.IsSafe(write, displayOn))
        {
            unsafeWrites.Add(write);
        }

        displayOn = MasterSystemVideoWriteSafety.DisplayAfter(write, displayOn);
        return true;
    }
}
