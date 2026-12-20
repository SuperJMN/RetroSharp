namespace RetroSharp.NES.Tests;

using Xunit;

public sealed class FourSlotFixedCollectionCanaryTests
{
    [Fact]
    public void Four_slot_fixed_collection_canary_preserves_independent_state_cross_target()
    {
        var sourcePath = TestRepository.File("samples/four-slot-fixed-collection/four-slot.rcs");
        var source = File.ReadAllText(sourcePath);
        var sampleDirectory = TestRepository.Path("samples/four-slot-fixed-collection");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            source,
            sampleDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom) { CaptureRamSnapshots = true };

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
        AssertShowsTheFourSlots(cpu.OamDmaTransfers.Skip(firstShown).Select(transfer => (transfer.RamSnapshot, transfer.SourceSnapshot)).ToArray(), variables.ToDictionary(pair => pair.Key, pair => (int)pair.Value.Address));
        Assert.InRange(cpu.ResetCount, 0, 1);
        Assert.DoesNotContain(
            cpu.PpuWrites,
            cpu.IsUnsafe);
        Assert.DoesNotContain(
            cpu.OamWrites,
            cpu.IsUnsafe);

        var framesBefore = cpu.NmiCount;
        RunAdditionalFrames(cpu, 3);
        Assert.True(cpu.NmiCount > framesBefore);
        Assert.DoesNotContain("actor0", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("actor1", source, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("countof(enemies.slots)", source, StringComparison.Ordinal);
    }

    // What each published sprite table shows once the game has placed its slots: one marker for each
    // live slot where the source placed it, (24 + slot, 32 + slot), mirrored while it faces left, and
    // no other sprite. The NES places an 8x8 piece one line above its top, at its left edge, and mirrors
    // it with attribute bit 6.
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
                .Select(slot => (32 + slot - 1, 24 + slot, ram[variables[$"enemies.slots[{slot}].facingLeft"]] != 0 ? 0x40 : 0))
                .Order()
                .ToArray();
            var shown = oam.Chunk(4)
                .Take(64)
                .Where(piece => piece[0] < 239)
                .Select(piece => ((int)piece[0], (int)piece[3], piece[2] & 0x40))
                .Order()
                .ToArray();
            Assert.Equal(4, expected.Length);
            Assert.Equal(expected, shown);
            Assert.Single(oam.Chunk(4).Take(64).Where(piece => piece[0] < 239).Select(piece => piece[1]).Distinct());
            mirrored += shown.Count(piece => piece.Item3 != 0);
        }

        Assert.InRange(mirrored, 1, (transfers.Count * 4) - 1);
    }

    private static int Byte(
        NesTestCpu cpu,
        IReadOnlyDictionary<string, NesRuntimeUserVariable> variables,
        string name) => cpu.Ram(Assert.Contains(name, variables).Address);

    private static void RunAdditionalFrames(NesTestCpu cpu, int frames)
    {
        var target = cpu.PhysicalFrames + frames;
        cpu.RunFrames(target);
    }
}
