namespace RetroSharp.MasterSystem;

using RetroSharp.Z80Family;
using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// pad_read on the two-button Master System pad and the Game Gear's. Port $DC reads Up, Down, Left, Right, button 1 and
/// button 2 of player 1, active low. A is button 2 and B is button 1, as their places on the pad match the NES. Start is
/// Pause, which raises an NMI instead of being readable: every press the NMI counted since the last read is Start held
/// for that read. The Game Gear reads Start as port $00 bit 7, active low, held like the other buttons. The pad has no
/// Select, which is never held (ADR 0008). The read gives the buttons in the portable order, bit n for the button n of A,
/// B, Select, Start, Right, Left, Up, Down.
/// </summary>
internal sealed class MasterSystemInput(SmsBuilder builder, MasterSystemProfile profile)
{
    private const byte PadPort = 0xDC;
    private const byte PadMask = 0x3F;
    private const byte GameGearStartPort = 0x00;
    private const byte GameGearStartMask = 0x80;
    private const byte StartMask = 0x40;

    // Each bit of the pad's read (Up, Down, Left, Right, 1, 2, then Start in bit 6) and the portable button's bit it holds.
    private static readonly (int Pad, int Portable)[] PortableBits = [(0, 6), (1, 7), (2, 5), (3, 4), (4, 1), (5, 0), (6, 3)];

    /// <summary>The portable buttons the read can hold, bit n for the button n: the target's pad buttons.</summary>
    internal static int PadButtons { get; } = PortableBits.Aggregate(0, (buttons, bit) => buttons | (1 << bit.Portable));

    /// <summary>A = the buttons held now, in the portable order. Clobbers B and C.</summary>
    internal void EmitReadPad()
    {
        EmitReadPadBits();
        builder.LoadCFromA();
        builder.Emit(0x06, 0x00); // LD B,0
        foreach (var (pad, portable) in PortableBits)
        {
            var clear = builder.CreateLabel("pad_bit_clear");
            builder.Emit(0xCB, checked((byte)(0x41 + (8 * pad))));      // BIT pad,C
            builder.JumpRelative(0x28, clear);                          // JR Z
            builder.Emit(0xCB, checked((byte)(0xC0 + (8 * portable)))); // SET portable,B
            builder.Label(clear);
        }

        builder.LoadAFromB();
    }

    // A = the pad's six held bits as port $DC orders them, then Start in bit 6. Clobbers B and C.
    private void EmitReadPadBits()
    {
        // B = the held pad bits.
        builder.Emit(0xDB, PadPort); // IN A,($DC)
        builder.ComplementA();
        builder.AndImmediate(PadMask);
        builder.LoadBFromA();

        if (profile.ReadsStartFromPort)
        {
            // Start held is bit 7 low; it moves to bit 6.
            builder.Emit(0xDB, GameGearStartPort); // IN A,($00)
            builder.ComplementA();
            builder.AndImmediate(GameGearStartMask);
            builder.Emit(0x0F);                    // RRCA
            builder.Emit(0xB0);                    // OR B
            return;
        }

        // A Pause press since the last read holds Start for this read. After boot only the NMI writes the count and only
        // the read writes the count it consumed, so reading it once and storing that value as seen cannot lose a press:
        // one that lands in between differs from the stored value and shows on the next read.
        var noPause = builder.CreateLabel("input_no_pause");
        builder.LoadA(Layout.Interrupts.PauseCount);
        builder.LoadCFromA();
        builder.LoadA(Layout.Interrupts.PauseSeen);
        builder.SubtractAFromC();
        builder.JumpRelative(0x28, noPause); // JR Z
        builder.LoadAFromC();
        builder.StoreA(Layout.Interrupts.PauseSeen);
        builder.LoadAFromB();
        builder.OrImmediate(StartMask);
        builder.LoadBFromA();
        builder.Label(noPause);
        builder.LoadAFromB();
    }
}
