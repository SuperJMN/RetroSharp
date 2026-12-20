namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy.Testing;
using Xunit;

/// <summary>
/// The frame the display last showed (#4664): the display does not show the frame during which the LCD came on, so
/// that frame publishes no lines, though a whole frame was shown before the LCD went off and whatever line the LCD came
/// on at; the next frame, drawn whole, does.
/// </summary>
public sealed class GameBoyTestCpuShownFrameTests
{
    private const ushort CompletionAddress = 0xC000;

    [Fact]
    public void The_frame_during_which_the_lcd_came_on_is_not_shown_and_the_next_one_is()
    {
        var rom = new byte[0x8000];
        byte[] program =
        [
            0x3E, 0x91,                                           // LD A,$91
            0xE0, 0x40,                                           // LDH (LCDC),A: the LCD on, during the first frame
            0xF0, 0x44, 0xFE, 0x91, 0x20, 0xFA,                   // LDH A,(LY); CP 145; JR NZ,-6: the first frame's end
            0xF0, 0x44, 0xFE, 0x90, 0x30, 0xFA,                   // LDH A,(LY); CP 144; JR NC,-6: the next frame's line 0
            0xF0, 0x44, 0xFE, 0x91, 0x20, 0xFA,                   // LDH A,(LY); CP 145; JR NZ,-6: a whole frame drawn
            0x3E, 0x11,                                           // LD A,$11
            0xE0, 0x40,                                           // LDH (LCDC),A: the LCD off, in the vertical blank
            0x0E, 0x04,                                           // LD C,4
            0x06, 0x00,                                           // outer: LD B,0
            0x05,                                                 // inner: DEC B
            0x20, 0xFD,                                           // JR NZ,inner
            0x0D,                                                 // DEC C
            0x20, 0xF8,                                           // JR NZ,outer: about 36 lines
            0x3E, 0x91,                                           // LD A,$91
            0xE0, 0x40,                                           // LDH (LCDC),A: the LCD on, mid-frame
            0x3E, 0x01,                                           // LD A,1
            0xEA, 0x00, 0xC0,                                     // LD (CompletionAddress),A
            0x18, 0xFE,                                           // JR -2
        ];
        program.CopyTo(rom, 0x0100);
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        cpu.RunUntilWramEquals(CompletionAddress, 1, maxInstructions: 100_000);
        var cameOnAt = Line(cpu);
        Assert.True(cameOnAt is > 0 and < 144, $"The LCD came on at line {cameOnAt}, not during a frame's visible lines.");
        Assert.True(cpu.ShownLines is not null, "No whole frame was shown before the LCD went off.");

        RunToLine144(cpu);
        Assert.Null(cpu.ShownLines);
        Assert.Throws<InvalidOperationException>(() => cpu.ShownOam(0xFE00));

        RunToLine144(cpu);
        Assert.Equal(Enumerable.Repeat(new GameBoyTestCpu.LineRegisters(0x91, 0, 0), 144), cpu.ShownLines);
    }

    private static long Line(GameBoyTestCpu cpu) => cpu.Cycles / 456 % 154;

    // Runs until the clock has passed the start of the next line 144.
    private static void RunToLine144(GameBoyTestCpu cpu)
    {
        while (Line(cpu) >= 144)
        {
            cpu.StepInstruction();
        }

        while (Line(cpu) < 144)
        {
            cpu.StepInstruction();
        }

        cpu.StepInstruction();
    }
}
