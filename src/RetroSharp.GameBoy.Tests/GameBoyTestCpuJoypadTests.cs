namespace RetroSharp.GameBoy.Tests;

using Xunit;

public sealed class GameBoyTestCpuJoypadTests
{
    private const ushort ResultAddress = 0xC000;
    private const ushort CompletionAddress = 0xC001;

    public static TheoryData<byte, byte> UnpressedSelections => new()
    {
        { 0x00, 0xCF },
        { 0x10, 0xDF },
        { 0x20, 0xEF },
        { 0x30, 0xFF },
    };

    [Theory]
    [MemberData(nameof(UnpressedSelections))]
    public void Unpressed_joypad_preserves_selection_and_unused_high_bits(byte selection, byte expected)
    {
        var rom = new byte[0x8000];
        byte[] program =
        [
            0x3E, selection,                                      // LD A,selection
            0xE0, 0x00,                                           // LDH ($00),A
            0xF0, 0x00,                                           // LDH A,($00)
            0xEA, Low(ResultAddress), High(ResultAddress),       // LD (ResultAddress),A
            0x3E, 0x01,                                           // LD A,1
            0xEA, Low(CompletionAddress), High(CompletionAddress),
        ];
        program.CopyTo(rom, 0x0100);
        var cpu = new GameBoyTestCpu(rom);

        cpu.RunUntilWramEquals(CompletionAddress, 1, maxInstructions: 20);

        Assert.Equal(expected, cpu.Wram(ResultAddress));
    }

    private static byte Low(ushort value) => (byte)value;

    private static byte High(ushort value) => (byte)(value >> 8);
}
