namespace RetroSharp.GameBoy.Tests;

using Xunit;

public sealed class FourSlotFixedCollectionCanaryTests
{
    [Fact]
    public void Four_slot_fixed_collection_canary_preserves_independent_state_cross_target()
    {
        var sourcePath = TestRepository.File("samples/four-slot-fixed-collection/four-slot.rcs");
        var source = File.ReadAllText(sourcePath);
        var sampleDirectory = TestRepository.Path("samples/four-slot-fixed-collection");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            sampleDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            Marks = build.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            CaptureWramSnapshots = true,
        };

        for (var frame = 1; frame <= 60; frame++)
        {
            cpu.RunFrames(frame);
            if (Byte(cpu, variables, "completedComparisons") == 12
                && Enumerable.Range(0, 4).All(slot => Byte(cpu, variables, $"enemies.slots[{slot}].live") == 1))
            {
                break;
            }
        }

        Assert.Equal(12, Byte(cpu, variables, "completedComparisons"));
        Assert.Equal(4, Byte(cpu, variables, "completedContactTotal"));
        Assert.Equal(10, Byte(cpu, variables, "completedStateTotal"));
        Assert.Equal(10, Byte(cpu, variables, "completedTickTotal"));
        for (var slot = 0; slot < 4; slot++)
        {
            Assert.Equal(1, Byte(cpu, variables, $"enemies.slots[{slot}].live"));
        }

        var firstShown = cpu.OamDmaTransfers.Count;
        cpu.RunFrames(240);
        AssertShowsTheFourSlots(cpu.OamDmaTransfers.Skip(firstShown).Select(transfer => (transfer.WramSnapshot, transfer.SourceSnapshot)).ToArray(), variables.ToDictionary(pair => pair.Key, pair => (int)pair.Value.Address - 0xC000));
        Assert.InRange(cpu.ResetCount, 0, 1);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);

        var waitsBefore = cpu.VBlankWaitCompletions;
        cpu.RunAdditionalFrames(3);
        Assert.True(cpu.VBlankWaitCompletions > waitsBefore);
        Assert.DoesNotContain("actor0", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("actor1", source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("countof(enemies.slots)", source, StringComparison.Ordinal);
    }

    // What each published sprite table shows once the game has placed its slots: one marker for each
    // live slot where the source placed it, (24 + slot, 32 + slot), mirrored while it faces left, and
    // no other sprite. Game Boy places an 8x8 piece by its top left corner plus (8, 16) and mirrors it
    // with attribute bit 5.
    // The pool's Draw rotates which band shows which slot, so the markers are compared as a set. Each
    // slot turns round on every step, so the markers must be seen both mirrored and not.
    private static void AssertShowsTheFourSlots(
        IReadOnlyList<(byte[] Ram, byte[] Oam)> transfers,
        IReadOnlyDictionary<string, int> variables)
    {
        Assert.True(transfers.Count >= 200, $"only {transfers.Count} sprite tables were published");
        var mirrored = 0;
        foreach (var (ram, oam) in transfers)
        {
            var expected = Enumerable.Range(0, 4)
                .Where(slot => ram[variables[$"enemies.slots[{slot}].live"]] != 0)
                .Select(slot => (32 + slot + 16, 24 + slot + 8, ram[variables[$"enemies.slots[{slot}].facingLeft"]] != 0 ? 0x20 : 0))
                .Order()
                .ToArray();
            var shown = oam.Chunk(4)
                .Take(40)
                .Where(piece => piece[0] is > 0 and < 160 && piece[1] is > 0 and < 168)
                .Select(piece => ((int)piece[0], (int)piece[1], piece[3] & 0x20))
                .Order()
                .ToArray();
            Assert.Equal(4, expected.Length);
            Assert.Equal(expected, shown);
            Assert.Single(oam.Chunk(4).Take(40).Where(piece => piece[0] is > 0 and < 160 && piece[1] is > 0 and < 168).Select(piece => piece[2]).Distinct());
            mirrored += shown.Count(piece => piece.Item3 != 0);
        }

        Assert.InRange(mirrored, 1, (transfers.Count * 4) - 1);
    }

    private static int Byte(
        GameBoyTestCpu cpu,
        IReadOnlyDictionary<string, GameBoyRuntimeUserVariable> variables,
        string name) => cpu.Wram(Assert.Contains(name, variables).Address);
}
