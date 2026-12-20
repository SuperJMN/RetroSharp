namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Z80Family;
using System.Linq;
using RetroSharp.GameBoy;
using Xunit;

/// <summary>
/// A main-flow jump taken across switchable program banks must not disturb registers that
/// are live across it, such as a value expression's result held in HL at its merge label.
/// </summary>
public sealed class GameBoyProgramBankJumpTests
{
    private const int BankSize = 0x4000;
    private const int HeaderSize = 0x150;           // GbBuilder offset 0 is ROM address $0150.
    private const int FixedPayload = BankSize - HeaderSize;
    private const ushort Marker = 0xC004;

    [Theory]
    [InlineData((byte)0xC3)]
    [InlineData((byte)0xDA)]
    public void Cross_bank_jump_preserves_a_hl_and_flags(byte opcode)
    {
        var builder = new GbBuilder();
        builder.Mbc1!.EnableBankedAddressing(fixedPayloadLimit: FixedPayload, bankSize: BankSize);
        builder.Mbc1!.EnableProgramMainJumpFixups();
        builder.Emit(0x21, 0x34, 0x12);             // LD HL,$1234
        builder.Emit(0x3E, 0x56);                   // LD A,$56
        builder.Emit(0x37);                         // SCF: the conditional form jumps on carry
        builder.JumpAbsolute(opcode, "target");
        builder.Label("not_taken");
        builder.Emit(0x18, 0xFE);                   // JR not_taken
        builder.Mbc1!.EmitContinuationHelper();
        builder.Mbc1!.EmitFarJumpHelper();
        builder.Emit(new byte[FixedPayload - 11 - builder.Length]);     // the fixed region, but for the jump's veneer
        builder.Emit(new byte[BankSize - 6]);       // bank 1
        builder.Label("target");                    // bank 2, address $4000
        builder.Emit(0xF5);                         // PUSH AF
        builder.Emit(0xC1);                         // POP BC: B=A, C=F
        builder.Emit(0x78, 0xEA, 0x00, 0xC0);       // LD A,B; LD ($C000),A
        builder.Emit(0x7D, 0xEA, 0x01, 0xC0);       // LD A,L; LD ($C001),A
        builder.Emit(0x7C, 0xEA, 0x02, 0xC0);       // LD A,H; LD ($C002),A
        builder.Emit(0x79, 0xEA, 0x03, 0xC0);       // LD A,C; LD ($C003),A
        builder.Emit(0x3E, 0xAA, 0xEA, 0x04, 0xC0);     // LD A,$AA; LD (marker),A
        builder.Emit(0x18, 0xFE);                   // JR $
        var rom = new byte[HeaderSize + FixedPayload + BankSize * 3];
        builder.Build().CopyTo(rom, HeaderSize);
        rom[0x100] = 0xC3;                          // JP $0150
        rom[0x101] = 0x50;
        rom[0x102] = 0x01;
        rom[0x147] = 0x01;                          // MBC1
        rom[0x148] = 0x01;                          // 64 KiB, four banks

        var cpu = new GameBoyTestCpu(rom);
        cpu.RunUntilWramEquals(Marker, 0xAA, maxInstructions: 10_000);

        Assert.Equal(2, cpu.CurrentRomBank);
        Assert.Equal(0x56, cpu.Wram(0xC000));
        Assert.Equal(0x34, cpu.Wram(0xC001));
        Assert.Equal(0x12, cpu.Wram(0xC002));
        Assert.Equal(0x10, cpu.Wram(0xC003) & 0x10);   // carry survives the transfer
    }
}
