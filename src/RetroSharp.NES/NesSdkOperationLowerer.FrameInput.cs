namespace RetroSharp.NES;

internal sealed partial class NesSdkOperationLowerer
{
    private const ushort ControllerPortAddress = 0x4016;

    // The bit of each button in the order the controller shifts them out at $4016 (A, B, Select, Start, Up, Down, Left,
    // Right), in the portable order of pad_read: A, B, Select, Start, Right, Left, Up, Down from bit 0.
    private static readonly byte[] ControllerReadBits = [0x01, 0x02, 0x04, 0x08, 0x40, 0x80, 0x20, 0x10];

    /// <summary>
    /// pad_read: A = the buttons held now, in the portable order. While DMC samples play, a fetch can corrupt a
    /// read of $4016, so in a program that has any the read takes snapshots until two in a row agree, three tries at most,
    /// and clobbers X. A program with packed columns reads this way without samples too, which it does not need.
    /// </summary>
    internal void EmitReadPadToA()
    {
        if (!usePackedColumns && !playsDpcmSamples)
        {
            EmitControllerSnapshot(NesRuntimeMemoryLayout.Pad.Read);
            builder.LoadAZeroPage(NesRuntimeMemoryLayout.Pad.Read);
            return;
        }

        var retry = builder.CreateLabel("nes_input_stable_retry");
        var stable = builder.CreateLabel("nes_input_stable");
        builder.LoadXImmediate(3);
        builder.Label(retry);
        EmitControllerSnapshot(NesRuntimeMemoryLayout.Pad.Read);
        EmitControllerSnapshot(NesRuntimeMemoryLayout.Pad.Check);
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.Pad.Read);
        builder.CompareZeroPage(NesRuntimeMemoryLayout.Pad.Check);
        builder.BranchRelative(0xF0, stable);
        builder.DecrementX();
        builder.JumpIf(0xD0, retry);
        builder.Label(stable);
        builder.LoadAZeroPage(NesRuntimeMemoryLayout.Pad.Check);
    }

    // The controller's buttons, latched and shifted out at $4016, into destination.
    private void EmitControllerSnapshot(byte destination)
    {
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(ControllerPortAddress);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(ControllerPortAddress);
        builder.StoreAZeroPage(destination);

        foreach (var bit in ControllerReadBits)
        {
            var skip = builder.CreateLabel("input_button_skip");
            builder.LoadAAbsolute(ControllerPortAddress);
            builder.AndImmediate(0x01);
            builder.BranchRelative(0xF0, skip);
            builder.LoadAZeroPage(destination);
            builder.OrImmediate(bit);
            builder.StoreAZeroPage(destination);
            builder.Label(skip);
        }
    }
}
