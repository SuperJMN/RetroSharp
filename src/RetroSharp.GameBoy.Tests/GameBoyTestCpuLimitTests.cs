namespace RetroSharp.GameBoy.Tests;

using Xunit;

/// <summary>
/// A program that never reaches the state a test waits for ends in a failure that says what it was
/// waiting for, not in a test that never finishes.
/// </summary>
public sealed class GameBoyTestCpuLimitTests
{
    [Fact]
    public void A_program_that_loops_forever_fails_with_what_the_test_waited_for()
    {
        var rom = new byte[0x8000];
        rom[0x0100] = 0x18; // JR -2: jump to itself.
        rom[0x0101] = 0xFE;
        var cpu = new GameBoyTestCpu(rom);

        var failure = Assert.Throws<InvalidOperationException>(() => cpu.RunUntilWramEquals(0xC000, 0x01));

        Assert.Contains("WRAM 0xC000 remained 0x00 instead of 0x01", failure.Message);
    }
}
