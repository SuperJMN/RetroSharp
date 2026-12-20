namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Z80Family;
using System.Linq;
using RetroSharp.GameBoy;
using Xunit;

/// <summary>
/// Internal control flow that cannot go through a far transfer, such as a relative loop inside an SDK helper,
/// must stay in one switchable program bank wherever the program boundary happens to fall.
/// </summary>
public sealed class GameBoyInternalBankJumpTests
{
    private const int BankSize = 0x4000;
    private const int HeaderSize = 0x150;           // GbBuilder offset 0 is ROM address $0150.
    private const int FixedPayload = BankSize - HeaderSize;
    private const ushort OddCount = 0xC000;
    private const ushort EvenCount = 0xC001;
    private const ushort Marker = 0xC002;

    private const int Placements = 40;

    // Every placement of the loop from well before to past the end of bank 1, so the fixture
    // does not depend on one exact program size.
    public static TheoryData<int, bool> LoopPlacements()
    {
        var data = new TheoryData<int, bool>();
        foreach (var distance in Enumerable.Range(0, Placements))
        {
            data.Add(distance, false);
            data.Add(distance, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LoopPlacements))]
    public void Loop_near_a_bank_boundary_runs_both_paths_in_one_bank(int distanceToBankEnd, bool absoluteJumps)
    {
        var rom = LoopRom(distanceToBankEnd, absoluteJumps, out _);

        var cpu = new GameBoyTestCpu(rom) { EnforceProgramBankCoherence = true };
        cpu.RunUntilWramEquals(Marker, 0xAA, maxInstructions: 100_000);

        Assert.Equal(2, cpu.Wram(OddCount));
        Assert.Equal(2, cpu.Wram(EvenCount));
        Assert.Empty(cpu.ProgramBankIncoherences);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Some_placements_split_the_loop_and_keep_it_in_one_bank(bool absoluteJumps)
    {
        var kept = Enumerable.Range(0, Placements).Count(distance => LoopStartsBank2(distance, absoluteJumps));

        Assert.InRange(kept, 1, Placements - 1);
    }

    [Fact]
    public void A_kept_span_continues_right_away_and_leaves_its_padding_unexecuted()
    {
        var distance = Enumerable.Range(0, Placements).First(distance => LoopStartsBank2(distance, absoluteJumps: false));
        var rom = LoopRom(distance, absoluteJumps: false, out _);

        // The stub follows the filler at once, so no NOP run precedes it, and the loop starts bank 2.
        Assert.Equal(0xF5, rom[HeaderSize + FixedPayload + BankSize - 6 - distance]);   // PUSH AF
        Assert.Equal(0x78, rom[HeaderSize + FixedPayload + BankSize]);                  // LD A,B
    }

    // #1718: the loop starts at the end of the fixed region and runs on into bank 2, so its jump
    // back enters the fixed region with bank 2 mapped. A branch from there into bank 1 must still
    // land in bank 1, never at the same address in bank 2.
    [Theory]
    [InlineData(5, false)]                              // JR Z,even crosses into bank 1
    [InlineData(8, false)]                              // so do JR Z,even and JR next
    [InlineData(6, true)]                               // JP Z,even crosses
    [InlineData(10, true)]                              // so do JP Z,even and JP next
    public void A_branch_at_the_end_of_the_fixed_region_reaches_its_bank_from_any_bank(int distanceToFixedStub, bool absoluteJumps)
    {
        var builder = FixedEndLoopProgram(distanceToFixedStub, absoluteJumps);
        var rom = Rom(builder);
        Assert.True(builder.LabelOffset("loop") < FixedPayload, "The loop no longer starts in the fixed region.");
        Assert.True(builder.LabelOffset("back") >= FixedPayload + BankSize, "The loop no longer runs on into bank 2.");

        var cpu = new GameBoyTestCpu(rom);
        cpu.RunUntilWramEquals(Marker, 0xAA, maxInstructions: 200_000);

        Assert.Equal(2, cpu.Wram(OddCount));
        Assert.Equal(2, cpu.Wram(EvenCount));
    }

    [Fact]
    public void Internal_span_larger_than_a_bank_names_its_unit_and_reason()
    {
        var builder = new GbBuilder();
        builder.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: FixedPayload, bankSize: BankSize);
        builder.Mbc1!.EmitContinuationHelper();
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.Unit = "subroutine Huge";
        builder.Label("top");
        foreach (var _ in Enumerable.Range(0, BankSize / 2))
        {
            builder.Emit(0x00, 0x00);
        }

        builder.JumpAbsolute(0xC2, "top");          // JP NZ,top outside the main flow, which may cross banks

        var exception = Assert.ThrowsAny<InvalidOperationException>(() => builder.Build());

        Assert.Contains("subroutine Huge", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'top'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("larger than", exception.Message, StringComparison.Ordinal);
    }

    // Counts odd and even loop counters with a conditional forward branch and a backward loop,
    // like the packed camera edge copy, after filling bank 1 up to the given distance from its end.
    private static byte[] LoopRom(int distanceToBankEnd, bool absoluteJumps, out GbBuilder builder) =>
        Rom(builder = LoopProgram(distanceToBankEnd, absoluteJumps));

    // Whether the loop, which the placement keeps in one bank, left bank 1 to start bank 2.
    private static bool LoopStartsBank2(int distanceToBankEnd, bool absoluteJumps)
    {
        LoopRom(distanceToBankEnd, absoluteJumps, out var builder);
        return builder.LabelOffset("loop") == FixedPayload + BankSize;
    }

    // The program in a ROM of four banks.
    private static byte[] Rom(GbBuilder builder)
    {
        var rom = new byte[HeaderSize + FixedPayload + BankSize * 3];
        builder.Build().CopyTo(rom, HeaderSize);
        rom[0x100] = 0xC3;                              // JP $0150
        rom[0x101] = 0x50;
        rom[0x102] = 0x01;
        rom[0x147] = 0x01;                              // MBC1
        rom[0x148] = 0x01;                              // 64 KiB, four banks
        return rom;
    }

    private static GbBuilder LoopProgram(int distanceToBankEnd, bool absoluteJumps)
    {
        var builder = new GbBuilder();
        builder.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: FixedPayload, bankSize: BankSize);
        builder.Emit(0x3E, 0x01);                       // LD A,1: MBC1 maps bank 1 at boot
        builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        builder.JumpAbsoluteIntoSelectedBank(0xC3, "start");
        builder.Mbc1!.EmitContinuationHelper();
        builder.Emit(new byte[FixedPayload - builder.Length]);
        builder.Label("start");                         // bank 1, address $4000
        builder.Emit(0x11, 0x00, 0x00);                 // LD DE,0
        builder.Emit(0x06, 4);                          // LD B,4
        builder.Emit(new byte[BankSize - 6 - distanceToBankEnd - (builder.Length - FixedPayload)]);
        builder.Label("loop");
        builder.Emit(0x78);                             // LD A,B
        builder.Emit(0xE6, 0x01);                       // AND 1
        Jump(0x28, 0xCA, "even");                       // JR/JP Z,even
        builder.Emit(0x14);                             // INC D
        Jump(0x18, 0xC3, "next");                       // JR/JP next
        builder.Label("even");
        builder.Emit(0x1C);                             // INC E
        builder.Label("next");
        builder.Emit(0x05);                             // DEC B
        Jump(0x20, 0xC2, "loop");                       // JR/JP NZ,loop
        builder.Emit(0x7A);                             // LD A,D
        builder.StoreA(OddCount);
        builder.Emit(0x7B);                             // LD A,E
        builder.StoreA(EvenCount);
        builder.Emit(0x3E, 0xAA);                       // LD A,$AA
        builder.StoreA(Marker);
        builder.Label("done");
        builder.JumpRelative(0x18, "done");             // JR done
        return builder;

        // Outside the main flow, an absolute jump cannot cross banks either.
        void Jump(byte relative, byte absolute, string label) => JumpEither(builder, absoluteJumps, relative, absolute, label);
    }

    // The same counting loop, starting the given distance before the fixed region's continuation
    // stub, with a bank of padding after its branches so that its jump back comes from bank 2.
    private static GbBuilder FixedEndLoopProgram(int distanceToFixedStub, bool absoluteJumps)
    {
        var builder = new GbBuilder();
        builder.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: FixedPayload, bankSize: BankSize);
        builder.Emit(0x3E, 0x01);                       // LD A,1: MBC1 maps bank 1 at boot
        builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        builder.StoreA(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        builder.JumpAbsolute("start");
        builder.Mbc1!.EmitContinuationHelper();
        builder.Label("start");
        builder.Mbc1!.EnableFixedBankContinuationStub();
        builder.Emit(0x11, 0x00, 0x00);                 // LD DE,0
        builder.Emit(0x06, 4);                          // LD B,4
        builder.Emit(new byte[FixedPayload - 6 - distanceToFixedStub - builder.Length]);
        builder.Label("loop");
        builder.Emit(0x78);                             // LD A,B
        builder.Emit(0xE6, 0x01);                       // AND 1
        JumpEither(builder, absoluteJumps, 0x28, 0xCA, "even");
        builder.Emit(0x14);                             // INC D
        JumpEither(builder, absoluteJumps, 0x18, 0xC3, "next");
        builder.Label("even");
        builder.Emit(0x1C);                             // INC E
        builder.Label("next");
        builder.Emit(new byte[BankSize / 2]);
        builder.Emit(new byte[BankSize / 2]);
        builder.Label("back");
        builder.Emit(0x05);                             // DEC B
        builder.JumpAbsolute(0xC2, "loop");             // JP NZ,loop
        builder.Emit(0x7A);                             // LD A,D
        builder.StoreA(OddCount);
        builder.Emit(0x7B);                             // LD A,E
        builder.StoreA(EvenCount);
        builder.Emit(0x3E, 0xAA);                       // LD A,$AA
        builder.StoreA(Marker);
        builder.Label("done");
        builder.JumpRelative(0x18, "done");             // JR done
        return builder;
    }

    private static void JumpEither(GbBuilder builder, bool absolute, byte relativeOpcode, byte absoluteOpcode, string label)
    {
        if (absolute)
        {
            builder.JumpAbsolute(absoluteOpcode, label);
        }
        else
        {
            builder.JumpRelative(relativeOpcode, label);
        }
    }
}
