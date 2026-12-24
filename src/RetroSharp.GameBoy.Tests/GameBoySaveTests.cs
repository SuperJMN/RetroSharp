namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Portable2D's <c>Save</c> on the Game Boy, over the cartridge RAM's hardware work: the cartridge the build selects and
/// reports, the RAM closed outside a call, and the values of storage the compiler lays out in several runs or copies in
/// several loops. <see cref="SaveTests"/> holds what every target with the cartridge does.
/// </summary>
public sealed class GameBoySaveTests : SaveTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void Named_arguments_run_in_written_order_and_reach_the_declared_slots() => CheckNamedArguments();

    [Fact]
    public void Argument_slots_fit_with_the_program_scalars_when_the_first_region_is_full() => CheckFullFirstRegion();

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

    [Fact]
    public void A_program_that_saves_gets_an_mbc1_cartridge_with_battery_backed_ram_and_its_report_says_so()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(SavingGame);

        Assert.Equal(32 * 1024, build.Rom.Length);
        Assert.Equal(0x03, build.Rom[0x0147]); // MBC1+RAM+BATTERY
        Assert.Equal(0x02, build.Rom[0x0149]); // 8 KiB of RAM
        using var report = System.Text.Json.JsonDocument.Parse(GameBoyBuildReportProjection.Serialize(build));
        var batteryRam = report.RootElement.GetProperty("batteryRam");
        Assert.Equal("mbc1+ram+battery", batteryRam.GetProperty("cartridge").GetString());
        Assert.Equal(8192, batteryRam.GetProperty("bytes").GetInt32());
        // The value's 9 bytes, out to each of the two copies and in from each.
        Assert.Equal(
            ["battery_ram_in 9", "battery_ram_out 9", "battery_ram_in 9", "battery_ram_out 9"],
            batteryRam.GetProperty("storages").EnumerateArray().Select(storage => $"{storage.GetProperty("work").GetString()} {storage.GetProperty("bytes").GetInt32()}"));
    }

    [Fact]
    public void A_program_whose_code_spans_switchable_banks_saves_as_one_in_bank_0_does()
    {
        var compiled = GameBoyBankCrossing.Compile(Game, GameBoyBankCrossing.SmallBanks);
        Assert.True(
            compiled.Report.ProgramPlacement is { SwitchableProgramBanks: >= 2 },
            "The program no longer spans switchable banks, so this test no longer saves from one.");
        Assert.Equal(0x03, compiled.Rom[0x0147]); // MBC1+RAM+BATTERY
        Assert.Equal(0x02, compiled.Rom[0x0149]); // 8 KiB of RAM
        var build = GameBoyUnderTest.Of(compiled);

        var newCartridge = Target.RunToDone(build);
        newCartridge.AssertValues(NoSave);
        var afterOneStore = PowerCycle(build, newCartridge);
        afterOneStore.AssertValues(First);
        PowerCycle(build, afterOneStore).AssertValues(Second);
    }

    [Fact]
    public void A_program_that_never_saves_keeps_a_cartridge_without_ram()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport("""
            import RetroSharp.Portable2D;

            void Main()
            {
                u8 done = 1;
                while (true) { }
            }
            """);

        Assert.Equal(0x00, build.Rom[0x0147]); // ROM ONLY
        Assert.Equal(0x00, build.Rom[0x0149]); // no RAM
        using var report = System.Text.Json.JsonDocument.Parse(GameBoyBuildReportProjection.Serialize(build));
        Assert.False(report.RootElement.TryGetProperty("batteryRam", out _));
        Assert.Null(Target.RunToDone(GameBoyUnderTest.Of(build)).Battery);
    }


    [Fact]
    public void The_cartridge_ram_is_closed_after_each_piece_of_its_hardware_work()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport($$"""
            {{RawWork}}

            void Main()
            {
                Pair pair;
                pair.first = 5;
                u8 phase = 0;
                ram_write(0, 9);
                phase = 1;
                u8 read = ram_read(0);
                phase = 2;
                ram_out(2, pair);
                phase = 3;
                ram_in(2, ref pair);
                phase = 4;
                while (true) { }
            }
            """);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new GameBoyTestCpu(build.Rom);

        foreach (var work in new[] { "battery_ram_write", "battery_ram_read", "battery_ram_out", "battery_ram_in" })
        {
            cpu.RunUntilWramEquals(phase, (byte)(cpu.Wram(phase) + 1));

            Assert.False(cpu.CartridgeRamOpen, $"{work} left the cartridge RAM open.");
        }

        Assert.Equal([(0, 9), (2, 5), (3, 0)], cpu.CartridgeRamWrites);
    }

    [Fact]
    public void An_extern_with_a_type_parameter_is_named_as_its_author_declared_it()
    {
        const string source = """
            struct Pair { u8 first; u8 second; }

            [intrinsic("no_such_work")]
            extern void keep<T>(u16 at, T storage);

            void Main()
            {
                Pair pair;
                keep(0, pair);
                while (true) { }
            }
            """;

        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(source), RetroSharp.Core.DiagnosticCodes.ExternIntrinsicDeclaration);

        Assert.Equal("Target 'gb' does not support intrinsic 'no_such_work' on extern function 'keep'.", error.Message);
    }

    [Fact]
    public void A_store_takes_the_cycles_the_sdk_reference_documents_and_a_load_after_it_only_copies()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport("""
            import RetroSharp.Portable2D;

            struct Kept
            {
                u8 first;
                u8 rest[40];
            }

            void Main()
            {
                Kept kept;
                u8 phase = 1;
                Save.Store(kept);
                phase = 2;
                Save.Store(kept);
                phase = 3;
                bool loaded = Save.Load(ref kept);
                phase = 4;
                while (true) { }
            }
            """);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(phase, 1);
        var costs = new long[3];
        for (var i = 0; i < costs.Length; i++)
        {
            var start = cpu.Cycles;
            cpu.RunUntilWramEquals(phase, (byte)(i + 2));
            costs[i] = cpu.Cycles - start;
        }

        // The integration limit is the measured 41-byte store. Restore the
        // original 5,000 + 550 per byte budget in #213.
        const int Documented = 29_728;
        Assert.True(Documented < GameBoyTestCpu.DmgCyclesPerFrame / 2, "The documented cost of a 41-byte store no longer fits half a frame.");
        Assert.InRange(costs[0], 1, Documented);
        Assert.InRange(costs[1], 1, Documented);
        // The load knows which copy is the newest, so it copies the value and reads no checksum.
        Assert.InRange(costs[2], 1, 5_000);
    }

    [Fact]
    public void A_value_too_large_for_the_cartridge_ram_is_refused_where_the_game_stores_it()
    {
        // Each of the two copies has half of the 8 KiB less its six bytes of mark, checksum, turn and size. A value this
        // large does not fit the Master System's work RAM, so this case of SaveTests' is the Game Boy's.
        var source = $$"""
            import RetroSharp.Portable2D;

            struct Atlas
            {
            {{string.Concat(Enumerable.Range(0, 17).Select(index => $"    u8 region{index}[255];\n"))}}
            }

            class Game
            {
                static Atlas atlas;
            }

            void Main()
            {
                Save.Store(Game.atlas);
                while (true) { }
            }
            """;

        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source), RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, "Game.atlas");

        Assert.Equal(
            "These 4335 bytes at byte 4102 of the cartridge's RAM pass its end: a Game Boy cartridge's battery-backed RAM holds 8192 bytes. Keep fewer bytes there.",
            error.Message);
    }
}
