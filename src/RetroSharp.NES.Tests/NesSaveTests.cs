extern alias targetNes;

namespace RetroSharp.NES.Tests;

using System.Text.Json;
using RetroSharp.NES.Testing;
using RetroSharp.TestSupport;
using Xunit;
using NesBuildReportProjection = targetNes::RetroSharp.NES.NesBuildReportProjection;

/// <summary>
/// Portable2D's <c>Save</c> on the NES, over the MMC3's battery-backed PRG-RAM at <c>$6000-$7FFF</c>: the board the build
/// selects and reports, its routines in the pinned R7 bank, the RAM disabled at boot and after each piece of the
/// hardware work, and a game's step on every frame around a store. <see cref="SaveTests"/> holds what every target with
/// the cartridge does.
/// </summary>
public sealed class NesSaveTests : SaveTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    private const string SavingGame = $$"""
        import RetroSharp.Portable2D;

        {{Progress}}

        void Main()
        {
            Progress progress;
            bool loaded = Save.Load(ref progress);
            progress.hearts = 3;
            Save.Store(progress);
            u8 done = 1;
            while (true) { }
        }
        """;

    // The routines a call of the hardware work enters.
    private static readonly string[] Routines = ["battery_ram_read_byte", "battery_ram_write_byte", "battery_ram_copy_out", "battery_ram_copy_in"];

    [Fact]
    public void A_program_that_saves_gets_the_mmc3_with_battery_prg_ram_and_its_routines_in_the_pinned_r7_bank()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(SavingGame);

        // Mapper 4, four-screen nametables and the battery.
        Assert.Equal(0x4A, build.Rom[6]);
        using var report = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        var batteryRam = report.RootElement.GetProperty("batteryRam");
        Assert.Equal("mmc3+prg-ram", batteryRam.GetProperty("cartridge").GetString());
        Assert.Equal(8192, batteryRam.GetProperty("bytes").GetInt32());
        // The value's 9 bytes, out to each of the two copies and in from each.
        Assert.Equal(
            ["battery_ram_in 9", "battery_ram_out 9", "battery_ram_in 9", "battery_ram_out 9"],
            batteryRam.GetProperty("storages").EnumerateArray().Select(storage => $"{storage.GetProperty("work").GetString()} {storage.GetProperty("bytes").GetInt32()}"));
        var symbols = report.RootElement.GetProperty("symbols").EnumerateArray()
            .ToDictionary(symbol => symbol.GetProperty("name").GetString()!, symbol => symbol.GetProperty("address").GetInt32());
        Assert.All(Routines, routine => Assert.InRange(symbols[routine], 0xA000, 0xBFFF));
    }

    [Fact]
    public void A_program_that_never_saves_keeps_mapper_0_and_reports_no_battery_ram()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport("""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                u8 done = 1;
                while (true)
                {
                    Video.WaitVBlank();
                    Input.Poll();
                }
            }
            """);

        Assert.Equal(0x01, build.Rom[6]);
        using var report = JsonDocument.Parse(NesBuildReportProjection.Serialize(build));
        Assert.False(report.RootElement.TryGetProperty("batteryRam", out _));
    }

    [Fact]
    public void The_prg_ram_is_disabled_from_boot_on_and_after_each_piece_of_the_hardware_work()
    {
        var build = Target.Build($$"""
            {{RawWork}}

            void Main()
            {
                u8 phase = 1;
                Pair pair;
                pair.first = 5;
                ram_write(0, 9);
                phase = 2;
                u8 read = ram_read(0);
                // The read of the value takes the place's scratch while the write's place waits.
                ram_write(4, ram_read(0));
                phase = 3;
                ram_out(2, pair);
                phase = 4;
                ram_in(2, ref pair);
                phase = 5;
                u8 done = 1;
                while (true) { }
            }
            """);
        var run = Target.Run(build);
        var cpu = NesUnderTest.Cpu(run);
        var phase = (ushort)build.Variables.Single(variable => variable.Name == "phase").Address;
        cpu.TracedRamBytes.Add(phase);

        run.RunUntil("done", 1);

        // The boot's RAM clear writes 0 first.
        var phases = cpu.RamByteWrites.Where(write => write.Address == phase && write.Value != 0).Select(write => write.Value).ToArray();
        Assert.Equal([1, 2, 3, 4, 5], phases.Select(value => (int)value));
        Assert.Equal([(0, 9), (4, 9), (2, 5), (3, 0)], run.BatteryWrites);
        // Disabled at boot; then for each piece enabled, writable for a write and write-protected for a read, and disabled.
        Assert.Equal(
            [0x00, 0x80, 0x00, 0xC0, 0x00, 0xC0, 0x00, 0x80, 0x00, 0x80, 0x00, 0xC0, 0x00],
            cpu.PrgRamProtectWrites.Select(write => (int)write.Value));
        Assert.Equal(
            Enumerable.Repeat(false, 5),
            Enumerable.Range(1, 5).Select(value => EnabledWhenPhaseWritten(cpu, phase, (byte)value)));
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void The_frames_around_a_store_keep_one_game_step_each()
    {
        // A value of 41 bytes, stored twice, after a load that read both copies.
        var run = Target.Run(Target.Build("""
            import RetroSharp.Portable2D;

            struct Kept
            {
                u8 first;
                u8 rest[40];
            }

            void Main()
            {
                Kept kept;
                bool loaded = Save.Load(ref kept);
                u8 steps = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    steps += 1;
                    if (steps == 10 || steps == 11)
                    {
                        kept.first = steps;
                        Save.Store(kept);
                    }
                }
            }
            """));
        var steps = new List<int>();
        for (var frame = 1; frame <= 40; frame++)
        {
            run.RunFrames(frame);
            steps.Add(run.Byte("steps"));
        }

        var counted = steps.SkipWhile(step => step == 0).Take(16).ToArray();
        Assert.True(counted.Length == 16 && counted[0] < 10, $"The game took its steps {string.Join(", ", steps)}: this test no longer watches the frames around its stores.");
        Assert.Equal(Enumerable.Range(counted[0], 16), counted);
        Assert.Equal(0, run.Resets);
    }

    // Whether the PRG-RAM was enabled when the program wrote value to phase: the last $A001 write before it set bit 7, or
    // none came and the RAM is as it powers on, enabled.
    private static bool EnabledWhenPhaseWritten(NesTestCpu cpu, ushort phase, byte value)
    {
        var cycle = cpu.RamByteWrites.First(write => write.Address == phase && write.Value == value).Cycle;
        var last = cpu.PrgRamProtectWrites.LastOrDefault(write => write.Cycle < cycle, (Value: (byte)0x80, Cycle: 0L));
        return (last.Value & 0x80) != 0;
    }
}
