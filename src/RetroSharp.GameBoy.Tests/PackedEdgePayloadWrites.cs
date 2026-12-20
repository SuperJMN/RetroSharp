namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using Xunit;

/// <summary>
/// The packed camera's edge preparations as they write their slots: each preparation, from the slot it selects to the
/// next, writes the edge slots' bytes, and the bytes past the last slot, only inside the payload whose length it stores
/// for the slot it selected (#3644). Tracing them needs the program not to change tiles, which patch prepared slots too.
/// </summary>
internal sealed class PackedEdgePayloadWrites
{
    private readonly GameBoyTestCpu cpu;
    private readonly IReadOnlyList<RuntimeRamRange> slots;
    private readonly ushort selectedSlot;
    private readonly ushort bankSession;
    private readonly ushort slot0;
    private readonly ushort slot1;

    private PackedEdgePayloadWrites(
        GameBoyTestCpu cpu,
        IReadOnlyList<RuntimeRamRange> slots,
        ushort selectedSlot,
        ushort bankSession,
        ushort slot0,
        ushort slot1)
    {
        this.cpu = cpu;
        this.slots = slots;
        this.selectedSlot = selectedSlot;
        this.bankSession = bankSession;
        this.slot0 = slot0;
        this.slot1 = slot1;
    }

    /// <summary>Traces the writes of the edge preparations of <paramref name="program"/>, whose scene is packed, on <paramref name="cpu"/>.</summary>
    public static PackedEdgePayloadWrites Watch(GameBoyTestCpu cpu, GameBoyVideoProgram program, GameBoyRomBuildResult build)
    {
        var staging = build.RamBlock("world_pack_staging");
        var pack = WorldPackSerializer.Deserialize(program.BackgroundImage.PackedMap!.Bytes);
        var visualSlotCount = pack.Descriptor.VisualIdBytes == 1 ? Portable2DGameBoyRam.PackedCameraBlock.VisualCacheSlotCount : 2;
        var slots = GameBoyWorldPackRuntimeLayout.Create(
            pack.Descriptor.VisualIdBytes,
            pack.Descriptor.CollisionIdBytes,
            staging.Address,
            visualSlotCount).EdgeSlots;
        var selectedSlot = build.RamAddress("packed camera.SelectedSlot");
        var bankSession = build.RamAddress("packed camera.EdgePreparationBankSession");
        var slot0 = build.RamAddress("packed camera.Slot0");
        var slot1 = build.RamAddress("packed camera.Slot1");
        var watcher = new PackedEdgePayloadWrites(cpu, slots, selectedSlot, bankSession, slot0, slot1);
        cpu.TracedWramBytes.Add(selectedSlot);
        cpu.TracedWramBytes.Add(bankSession);
        for (var slot = 0; slot < slots.Count; slot++)
        {
            cpu.TracedWramBytes.Add(watcher.PayloadLength(slot));
        }

        for (var address = slots[0].Start; address < slots[^1].EndExclusive; address++)
        {
            cpu.TracedWramBytes.Add((ushort)address);
        }

        return watcher;
    }

    /// <summary>Asserts each preparation traced so far wrote only inside its payload, and returns how many did.</summary>
    public int AssertInsidePayloads()
    {
        // A preparation selects its slot and opens its bank session; the boot's clear of the RAM writes both too, with 0.
        var preparations = cpu.WramByteWrites
            .Select((write, index) => (Write: write, Index: index))
            .Where(entry => entry.Write.Address == selectedSlot
                            && cpu.WramByteWrites.ElementAtOrDefault(entry.Index + 1) is { } next
                            && next.Address == bankSession
                            && next.Value == 1)
            .Select(entry => (Slot: (int)entry.Write.Value, entry.Index))
            .ToArray();
        var ends = preparations.Skip(1).Select(preparation => preparation.Index).Append(cpu.WramByteWrites.Count);
        foreach (var (preparation, end) in preparations.Zip(ends))
        {
            var writes = cpu.WramByteWrites.Skip(preparation.Index + 1).Take(end - preparation.Index - 1).ToArray();
            var length = writes.LastOrDefault(write => write.Address == PayloadLength(preparation.Slot)).Value;
            var payload = new RuntimeRamRange("payload", slots[preparation.Slot].Start, length);
            var outside = writes.Where(write => write.Address >= slots[0].Start && write.Address < slots[^1].EndExclusive && !payload.Contains(write.Address) && !IsPayloadLength(write.Address)).ToArray();
            Assert.True(
                outside.Length == 0,
                $"the preparation at cycle {cpu.WramByteWrites[preparation.Index].Cycles} into slot {preparation.Slot} " +
                $"stored a payload of {length} cells at 0x{payload.Start:X4}, and wrote {string.Join(", ", outside.Select(write => $"0x{write.Address:X4}"))}.");
        }

        return preparations.Length;
    }

    private ushort PayloadLength(int slot) => (ushort)((slot == 0 ? slot0 : slot1) + GameBoyPackedCameraRuntime.PayloadLengthOffset);

    private bool IsPayloadLength(ushort address) => Enumerable.Range(0, slots.Count).Any(slot => PayloadLength(slot) == address);
}
