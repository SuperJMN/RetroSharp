namespace RetroSharp.MasterSystem.Tests;

using System.Text.Json;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Portable2D's <c>Save</c> on the Master System and the Game Gear, over the Sega mapper's cartridge RAM: the mapper the
/// build selects and reports whatever the program's size, slot 2 as it was and the RAM closed after each piece of the
/// hardware work, and a game's step on every frame around a store. <see cref="SaveTests"/> holds what every target with
/// the cartridge does.
/// </summary>
public abstract class MasterSystemFamilySaveTests : SaveTests
{
    private protected abstract MasterSystemProfile Profile { get; }

    internal override ITargetUnderTest Target => Profile.IsGameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;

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

    protected override string StartButton => Profile.IsGameGear ? "start" : "pause";

    [Fact]
    public void A_program_that_saves_gets_the_sega_mapper_with_its_ram_whatever_its_size_and_its_reports_say_so()
    {
        var build = Compile(SavingGame);

        Assert.True(build.Rom.Length > 0x8000, $"A program that saves built a ROM of {build.Rom.Length} bytes, without the Sega mapper.");
        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(build, Profile));
        var batteryRam = report.RootElement.GetProperty("batteryRam");
        Assert.Equal("sega-mapper+ram", batteryRam.GetProperty("cartridge").GetString());
        Assert.Equal(8192, batteryRam.GetProperty("bytes").GetInt32());
        // The value's 9 bytes, out to each of the two copies and in from each.
        Assert.Equal(
            ["battery_ram_in 9", "battery_ram_out 9", "battery_ram_in 9", "battery_ram_out 9"],
            batteryRam.GetProperty("storages").EnumerateArray().Select(storage => $"{storage.GetProperty("work").GetString()} {storage.GetProperty("bytes").GetInt32()}"));
        var capacity = MasterSystemCapacityReportProjection.Create(build, Profile);
        Assert.Equal(MasterSystemCapacityReportProjection.SegaMapperProfile, capacity.SelectedProfile);
        var cartridgeRam = Assert.Single(capacity.Resources, resource => resource.Name == "cartridge RAM");
        Assert.Equal(18, cartridgeRam.Used);
        Assert.Equal(8192, cartridgeRam.Capacity);
    }

    [Fact]
    public void A_program_that_never_saves_keeps_the_cartridge_without_the_mapper_and_reports_no_cartridge_ram()
    {
        // It calls the target's other hardware work, which selects no cartridge RAM.
        var build = Compile("""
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

        Assert.Equal(0x8000, build.Rom.Length);
        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(build, Profile));
        Assert.False(report.RootElement.TryGetProperty("batteryRam", out _));
        Assert.DoesNotContain(MasterSystemCapacityReportProjection.Create(build, Profile).Resources, resource => resource.Name == "cartridge RAM");
    }

    [Fact]
    public void After_each_piece_of_the_hardware_work_slot_2_shows_its_bank_again_and_the_ram_is_closed()
    {
        // Main runs from a code bank in slot 2, the slot the open RAM hides.
        var compiled = MasterSystemBankCrossing.Compile($$"""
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
                u8 done = 1;
                while (true) { }
            }
            """,
            profile: Profile);
        MasterSystemBankCrossing.AssertMainInCodeBank(compiled);
        var phase = (ushort)compiled.UserVariables.Single(variable => variable.Name == "phase").Address;
        var done = (ushort)compiled.UserVariables.Single(variable => variable.Name == "done").Address;
        var machine = new MasterSystemTestMachine(compiled.Rom, Profile.IsGameGear);
        machine.WatchCartridgeRamWrites();
        var seen = new List<string>();
        machine.TraceWritesTo(phase);
        machine.OnTracedWrite = write =>
        {
            var bank = machine.Peek(0xDFFF);
            var shown = Enumerable.Range(0, 16).Select(offset => machine.Peek((ushort)(0x8000 + offset)));
            var inBank = compiled.Rom.Skip(bank * 0x4000).Take(16);
            seen.Add($"phase {write.Value}: open={machine.CartridgeRamOpen} bank {bank} shown={shown.SequenceEqual(inBank)}");
        };

        for (var frame = 0; frame < 20 && machine.Peek(done) != 1; frame++)
        {
            machine.RunFrame();
        }

        var codeBank = machine.Peek(0xDFFF);
        Assert.True(codeBank >= 2, $"Main ran from bank {codeBank}, which is no code bank in slot 2.");
        Assert.Equal(
            Enumerable.Range(1, 4).Select(value => $"phase {value}: open=False bank {codeBank} shown=True"),
            seen.Where(line => !line.StartsWith("phase 0:", StringComparison.Ordinal)));
        Assert.Equal([(0, 9), (2, 5), (3, 0)], machine.CartridgeRamWrites);
        Assert.Equal(0, machine.ResetCount);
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

    private MasterSystemCompileResult Compile(string source) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: Profile);
}

public sealed class MasterSystemSaveTests : MasterSystemFamilySaveTests
{
    private protected override MasterSystemProfile Profile => MasterSystemProfile.MasterSystem;
}

public sealed class GameGearSaveTests : MasterSystemFamilySaveTests
{
    private protected override MasterSystemProfile Profile => MasterSystemProfile.GameGear;
}
