namespace RetroSharp.FrameBudget.Tests;

using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using RetroSharp.GameBoy.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Each target's safety counts on hand-assembled ROMs that wait for every frame as the runtime does:
/// a clean loop that writes video memory only in the vertical blank, one that writes it while the
/// picture is drawn, and one that jumps to its reset vector every 32 frames. The compiler never
/// emits the last two, so only such ROMs show that the counts can rise. On the Master System and
/// the Game Gear, loops also change a color and the scroll while the picture is drawn, and write
/// there with the display turned off; on the NES an MMC3 IRQ handler writes a split there.
/// </summary>
public sealed class FrameBudgetSafetyTests
{
    private static readonly InputScript Script = InputScript.Parse("""{ "warmupSteps": 5, "measuredSteps": 70 }""", "safety script");

    public enum Loop
    {
        Clean,
        UnsafeWrite,
        UnsafeRegisterWrite,
        IrqSplit,
        WriteWithDisplayOff,
        Reset,
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    [InlineData("md")]
    public void A_loop_that_writes_video_memory_only_in_the_vertical_blank_reports_no_unsafe_write_and_no_reset(string target)
    {
        var safety = Measure(target, Loop.Clean);

        Assert.Equal(0, safety.Resets);
        Assert.Equal(0, safety.UnsafeVideoWrites);
    }

    [Theory]
    [InlineData("gb", "VRAM $9800 on line 0")]
    [InlineData("nes", "PPU $2007 on scanline")]
    [InlineData("sms", "VRAM $3800 on line")]
    [InlineData("gg", "VRAM $3800 on line")]
    [InlineData("md", "VRAM $0000 on line")]
    public void A_video_write_while_the_picture_is_drawn_is_counted_and_described(string target, string example)
    {
        var safety = Measure(target, Loop.UnsafeWrite);

        Assert.True(safety.UnsafeVideoWrites >= Script.MeasuredSteps, $"{target}: {safety.UnsafeVideoWrites} unsafe video writes, one per frame expected.");
        Assert.Contains(safety.Examples, text => text.StartsWith(example, StringComparison.Ordinal));
        Assert.Equal(0, safety.Resets);
    }

    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_master_system_video_write_is_described_with_the_picture_line_it_landed_on(string target)
    {
        var safety = Measure(target, Loop.UnsafeWrite);

        // The loop writes after a delay that ends on line 64 of the picture.
        Assert.NotEmpty(safety.Examples);
        Assert.All(safety.Examples, text => Assert.InRange(LineOf(text), 64, 65));
    }

    [Theory]
    [InlineData("sms", "CRAM $00", "VDP register 8")]
    [InlineData("gg", "CRAM $00", "VDP register 8")]
    [InlineData("md", "CRAM $0000", "VSRAM $0000")]
    public void A_color_or_scroll_change_while_the_picture_is_drawn_is_counted_and_described(string target, string color, string scroll)
    {
        var safety = Measure(target, Loop.UnsafeRegisterWrite);

        Assert.True(
            safety.UnsafeVideoWrites >= 2 * Script.MeasuredSteps,
            $"{target}: {safety.UnsafeVideoWrites} unsafe video writes, a color and a scroll write per frame expected.");
        Assert.Contains(safety.Examples, text => text.StartsWith(color + " on line", StringComparison.Ordinal));
        Assert.Contains(safety.Examples, text => text.StartsWith(scroll + " on line", StringComparison.Ordinal));
        Assert.Equal(0, safety.Resets);
    }

    // The handler's two $2006 writes are the split and not counted; its PPUDATA write after them is.
    [Fact]
    public void A_nes_irq_handlers_split_is_no_unsafe_write_but_its_vram_write_is()
    {
        var safety = Measure("nes", Loop.IrqSplit);

        Assert.True(safety.UnsafeVideoWrites >= Script.MeasuredSteps, $"{safety.UnsafeVideoWrites} unsafe video writes, one per frame expected.");
        Assert.All(safety.Examples, text => Assert.StartsWith("PPU $2007 on scanline", text, StringComparison.Ordinal));
        Assert.Equal(0, safety.Resets);
    }

    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void A_master_system_write_while_the_display_is_off_is_safe_on_any_line(string target)
    {
        var report = Report(target, Loop.WriteWithDisplayOff);

        Assert.True(
            report.Summary.DisplayOffSteps.Count >= Script.MeasuredSteps / 3,
            $"{target}: the display was off on {report.Summary.DisplayOffSteps.Count} steps, so the loop no longer writes with it off.");
        Assert.Equal(0, report.Safety.Resets);
        Assert.Equal(0, report.Safety.UnsafeVideoWrites);
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    [InlineData("md")]
    public void A_jump_to_the_reset_vector_after_power_on_is_counted_as_a_reset(string target)
    {
        // 75 steps with a reset every 32 frames: two resets, give or take the frames a reset takes.
        Assert.InRange(Measure(target, Loop.Reset).Resets, 1, 3);
    }

    private static int LineOf(string example) =>
        int.Parse(Regex.Match(example, " on line ([0-9]+)$").Groups[1].Value, CultureInfo.InvariantCulture);

    private static FrameBudgetSafety Measure(string target, Loop loop) => Report(target, loop).Safety;

    private static FrameBudgetReport Report(string target, Loop loop)
    {
        string? buildReport = target == "gb" ? FrameBudgetBuilds.WithMarks([
            new(GameBoyTestCpu.FrameVBlankPollMark, null, GameBoySafetyLoopRom.FrameWaitPoll),
            new(GameBoyTestCpu.FrameWaitEndMark, null, GameBoySafetyLoopRom.FrameWaitEnd),
        ]) : null;
        var rom = target switch
        {
            "gb" => GameBoySafetyLoopRom.Build(unsafeWrite: loop == Loop.UnsafeWrite, reset: loop == Loop.Reset),
            "nes" => NesRom(loop),
            "md" => MegaDriveRom(loop, out buildReport),
            _ => MasterSystemSafetyLoopRom.Build(
                loop switch
                {
                    Loop.UnsafeWrite => MasterSystemSafetyLoopRom.Writes.VramOnLine64,
                    Loop.UnsafeRegisterWrite => MasterSystemSafetyLoopRom.Writes.RegistersOnLine64,
                    Loop.WriteWithDisplayOff => MasterSystemSafetyLoopRom.Writes.OnLine64WithTheDisplayOff,
                    _ => MasterSystemSafetyLoopRom.Writes.VerticalBlank,
                },
                reset: loop == Loop.Reset,
                MasterSystemFrameTarget.FramePending),
        };
        try
        {
            var report = FrameBudgetMeasurement.Measure(FrameTarget.Create(target, runtimeAbiPath: null), rom, buildReport, Script, 0, checkInput: false);
            Assert.Equal(Script.MeasuredSteps, report.Steps.Count);
            return report;
        }
        finally
        {
            if (buildReport is not null)
            {
                File.Delete(buildReport);
            }
        }
    }

    // Place both marks above 64 KiB so a truncated PC cannot find the wait.
    private static byte[] MegaDriveRom(Loop loop, out string report)
    {
        const int reset = 0x10200;
        var rom = new byte[0x20000];
        BinaryPrimitives.WriteInt32BigEndian(rom, 0x00FFFFFC);
        BinaryPrimitives.WriteInt32BigEndian(rom.AsSpan(4), reset);
        "SEGA MEGA DRIVE "u8.CopyTo(rom.AsSpan(0x100));
        int pc = reset;
        void Emit(params int[] words)
        {
            foreach (var word in words)
            {
                BinaryPrimitives.WriteUInt16BigEndian(rom.AsSpan(pc), (ushort)word);
                pc += 2;
            }
        }

        Emit(0x41F9, 0xC0, 0, 0x43E8, 4); // A0 data, A1 control
        Emit(0x22BC, 0xC002, 0, 0x30BC, 0x0EEE); // white ink for tile zero
        Emit(0x32BC, 0x8144, 0x741F); // display on, 32 iterations
        int entry = pc;
        Emit(0x3011, 0x0800, 3, 0x66F8, 0x3011, 0x0800, 3, 0x67F8); // wait for a rising edge
        report = FrameBudgetBuilds.WithMarks([
            new(BuildReportMark.FrameWaitEntry, null, entry),
            new(BuildReportMark.FrameWaitEnd, null, pc),
        ], rom.Length);
        if (loop is Loop.UnsafeWrite or Loop.UnsafeRegisterWrite)
            Emit(0x323C, 2600, 0x51C9, -2); // DBRA past the end of VBlank
        if (loop == Loop.UnsafeRegisterWrite)
        {
            Emit(0x22BC, 0xC000, 0, 0x3082); // backdrop
            Emit(0x22BC, 0x4000, 0x10, 0x3082); // scroll
        }
        else Emit(0x22BC, 0x4000, 0, 0x3082); // tile zero
        Emit(0x51CA, entry - pc - 2); // DBRA D2,entry
        int again = loop == Loop.Reset ? reset : entry;
        Emit(0x4EF9, again >> 16, again);
        return rom;
    }

    // NROM, 16 KiB of PRG at $C000 (mirrored at $8000), CHR RAM. The loop polls PPUSTATUS for the
    // vertical blank, then writes PPUDATA at once (safe) or after about 2,600 cycles, past the
    // vertical blank's 2,273, while rendering. For the split the board is an MMC3 (its two 8 KiB
    // banks at $C000 and $E000) and the loop reloads the IRQ counter in the vertical blank, whose
    // handler writes the split and PPUDATA around line 200.
    private static byte[] NesRom(Loop loop)
    {
        const ushort start = 0xC000;
        var rom = new byte[16 + 0x4000];
        Put(rom, 0, (byte)'N', (byte)'E', (byte)'S', 0x1A, 1, 0, loop == Loop.IrqSplit ? 0x40 : 0x00);
        byte[] waitVblank = [0x2C, 0x02, 0x20, 0x10, 0xFB];            // bit $2002; bpl -5
        byte[] write = [0xA9, 0x20, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, 0x8D, 0x07, 0x20]; // $2006 = $2000; $2007 = 0
        byte[] delay = [0xA2, 0x00, 0xCA, 0xD0, 0xFD, 0xA2, 0x00, 0xCA, 0xD0, 0xFD]; // twice: ldx #0; dex; bne
        byte[] lateWrite = [0xA9, 0x00, 0x8D, 0x07, 0x20];             // lda #0; sta $2007
        byte[] irqSetup = [0xA9, 0x10, 0x8D, 0x00, 0x20, 0xA9, 0xC8, 0x8D, 0x00, 0xC0, 0x58]; // background at $1000; latch 200; cli
        byte[] irqReload = [0x8D, 0x01, 0xC0, 0x8D, 0x01, 0xE0];       // reload; enable
        byte[] irqHandler = [0x48, 0x8D, 0x00, 0xE0, 0xA9, 0x28, 0x8D, 0x06, 0x20, 0xA9, 0x00, 0x8D, 0x06, 0x20, 0x8D, 0x07, 0x20, 0x68, 0x40]; // pha; ack; $2006 = $2800; $2007 = 0; pla; rti
        byte[] count = [0xEE, 0x00, 0x03, 0xAD, 0x00, 0x03, 0x29, 0x1F, 0xD0, 0x03]; // inc $0300; lda $0300; and #$1F; bne +3
        byte[] reset = loop == Loop.Reset ? [0x4C, start & 0xFF, start >> 8] : [0x2C, 0x00, 0x03]; // jmp reset, or bit $0300
        List<byte> code =
        [
            0x78, 0xD8, 0xA2, 0xFF, 0x9A,                               // sei; cld; ldx #$FF; txs
            .. waitVblank,
            0xA9, 0x18, 0x8D, 0x01, 0x20,                               // rendering on, in the vertical blank
            .. (loop == Loop.IrqSplit ? irqSetup : []),
        ];
        var loopAddress = start + code.Count;
        code.AddRange(waitVblank);
        code.AddRange(loop switch
        {
            Loop.UnsafeWrite => [.. delay, .. lateWrite],
            Loop.IrqSplit => [.. write, .. irqReload],
            _ => write,
        });
        code.AddRange(count);
        code.AddRange(reset);
        code.AddRange([0x4C, (byte)loopAddress, (byte)(loopAddress >> 8)]); // jmp loop
        var irq = start + code.Count;
        PutBytes(rom, 16, [.. code, .. irqHandler]);
        Put(rom, 16 + 0x3FFA, start & 0xFF, start >> 8, start & 0xFF, start >> 8, irq & 0xFF, irq >> 8);
        return rom;
    }

    private static void Put(byte[] rom, int offset, params int[] bytes)
    {
        for (var index = 0; index < bytes.Length; index++)
        {
            rom[offset + index] = (byte)bytes[index];
        }
    }

    private static void PutBytes(byte[] rom, int offset, byte[] bytes) => bytes.CopyTo(rom, offset);
}
