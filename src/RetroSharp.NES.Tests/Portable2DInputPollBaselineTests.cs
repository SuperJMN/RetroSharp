namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.NES;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

public sealed class Portable2DInputPollBaselineTests
{
    // The poll in Portable2D source over pad_read (#3347) measured 403 when holdTicks[8] sat in zero page; moving
    // arrays to page-1 user-storage ($0107-$01BF, #3754) adds one cycle per absolute access (436 total), a cost no
    // benchmark shows as a lost frame step.
    private const long MaximumPollCpuCycles = 436;
    private const long MaximumPackedPollCpuCycles = 1_200;
    private const long MaximumCompleteQueryFamilyCpuCycles = 150;

    [Fact]
    public void Explicit_portable2d_input_poll_preserves_edges_holds_and_hardware_safety()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-input-poll-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories(
            [TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = RetroSharp.NES.NesRomCompiler.CompileSourceWithReport(
            Portable2DFrontend.Instance,
            source,
            fixture,
            registry,
            sdkPluginRegistry: new SdkPluginRegistry([Portable2DPlugin.Create()]));
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var inputState = Enumerable.Range(0, 8).Select(button => (int)variables[InputState.Hold(button)].Address)
            .Append((int)variables[InputState.Held].Address)
            .Append((int)variables[InputState.Previous].Address)
            .ToHashSet();
        var cpu = new NesTestCpu(build.Rom) { TraceIoReads = true };
        cpu.TracedRamBytes.Add(variables[InputState.Previous].Address);
        cpu.TracedRamBytes.Add(variables[InputState.Held].Address);
        for (var offset = 0; offset < 8; offset++)
        {
            cpu.TracedRamBytes.Add(variables[InputState.Hold(offset)].Address);
        }

        cpu.TracedRamBytes.Add(variables["pollCount"].Address);

        PollAndObserve(1, down: 0, pressed: 0, released: 0, holdTicks: 0);

        cpu.Held.Add("a");
        PollAndObserve(2, down: 1, pressed: 1, released: 0, holdTicks: 1);
        PollAndObserve(3, down: 1, pressed: 0, released: 0, holdTicks: 2);

        cpu.Held.Clear();
        PollAndObserve(4, down: 0, pressed: 0, released: 1, holdTicks: 0);

        foreach (var button in new[] { "a", "b", "select", "start", "right", "left", "up", "down" })
        {
            cpu.Held.Add(button);
        }

        PollAndObserve(5, down: 1, pressed: 1, released: 0, holdTicks: 1);

        Assert.Equal(0xFF, cpu.Ram(variables[InputState.Held].Address));
        Assert.Equal(0x00, cpu.Ram(variables[InputState.Previous].Address));
        for (var offset = 0; offset < 8; offset++)
        {
            Assert.Equal(1, cpu.Ram(variables[InputState.Hold(offset)].Address));
        }

        var currentWrite = cpu.RamByteWrites.Last(write =>
            write.Address == variables[InputState.Held].Address && write.Value == 0xFF);
        var previousWrite = cpu.RamByteWrites.Last(write =>
            write.Address == variables[InputState.Previous].Address && write.Cycle < currentWrite.Cycle);
        var lastHoldWrite = cpu.RamByteWrites.Last(write =>
            write.Address == variables[InputState.Hold(7)].Address &&
            write.Cycle > currentWrite.Cycle);
        var pollStart = previousWrite.Cycle - 3;
        var pollEnd = lastHoldWrite.Cycle + 3;

        Assert.InRange(pollEnd - pollStart, 1, MaximumPollCpuCycles);
        Assert.DoesNotContain(cpu.PpuWrites, write => write.Cycle >= pollStart && write.Cycle <= pollEnd);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycle >= pollStart && write.Cycle <= pollEnd);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.Cycle >= pollStart && transfer.Cycle <= pollEnd);
        Assert.All(
            cpu.ApuWrites.Where(write => write.Cycle >= pollStart && write.Cycle <= pollEnd),
            write => Assert.Equal(0x4016, write.Register));

        var queryEnd = cpu.RamByteWrites.Last(write =>
            write.Address == variables["pollCount"].Address && write.Value == 5).Cycle;
        Assert.InRange(queryEnd - pollEnd, 1, MaximumCompleteQueryFamilyCpuCycles);
        Assert.DoesNotContain(cpu.RamByteWrites, write =>
            write.Cycle > pollEnd && write.Cycle < queryEnd &&
            inputState.Contains(write.Address));
        Assert.DoesNotContain(cpu.ApuWrites, write => write.Cycle > pollEnd && write.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.IoReads, read => read.Cycle > pollEnd && read.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.PpuWrites, write => write.Cycle > pollEnd && write.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycle > pollEnd && write.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.Cycle > pollEnd && transfer.Cycle < queryEnd);
        Assert.Equal(1, cpu.ResetCount);

        void PollAndObserve(byte count, byte down, byte pressed, byte released, byte holdTicks)
        {
            for (var attempts = 0; Value("pollCount") != count && attempts < 4; attempts++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            Assert.Equal(count, Value("pollCount"));
            Assert.Equal(down, Value("sampledDown"));
            Assert.Equal(pressed, Value("sampledPressed"));
            Assert.Equal(released, Value("sampledReleased"));
            Assert.Equal(holdTicks, Value("sampledHoldTicks"));
        }

        byte Value(string name) => cpu.Ram(variables[name].Address);
    }

    [Fact]
    public void Button_state_answers_each_button_alone_together_and_held_past_255_polls()
    {
        ITargetUnderTest target = NesUnderTest.Instance;
        var run = target.Run(ButtonStateScenario.Program);
        var pad = new ButtonStatePad(
            ButtonStateScenario.Buttons,
            held =>
            {
                run.Held.Clear();
                run.Held.UnionWith(held);
            },
            polls => run.RunUntil("polls", polls),
            run.Unsigned);

        ButtonStateScenario.Run(pad);

        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void Explicit_portable2d_input_poll_preserves_packed_snapshots_retries_and_hardware_safety()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-input-poll-v1");
        var worldFixture = TestRepository.Path("validation/fixtures/full-stage1-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/packed.rcs"));
        var packedWorld = NesTiledWorldImporter.CompileWorldPack(
            Path.Combine(worldFixture, "assets/stage1.tmx"),
            NesVideoProgram.FirstSpriteTile);
        var registry = SdkLibraryRegistry.FromDirectories(
            [TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = RetroSharp.NES.NesRomCompiler.Compile(
            Portable2DFrontend.Instance,
            source,
            new NesCompileOptions
            {
                BaseDirectory = worldFixture,
                SdkLibraryRegistry = registry,
                SdkPluginRegistry = new SdkPluginRegistry([Portable2DPlugin.Create()]),
                MachineExtensions = Portable2DNesLowering.CreateExtensions(),
                Build = new NesRomBuildOptions { PayloadOverride = packedWorld.SerializedBytes },
            });
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        cpu.TracedRamBytes.Add(variables[InputState.Previous].Address);
        cpu.TracedRamBytes.Add(variables[InputState.Held].Address);
        for (var offset = 0; offset < 8; offset++)
        {
            cpu.TracedRamBytes.Add(variables[InputState.Hold(offset)].Address);
        }

        StablePollAndObserve(1, down: 0, pressed: 0, released: 0, holdTicks: 0);

        cpu.Held.Add("a");
        StablePollAndObserve(2, down: 1, pressed: 1, released: 0, holdTicks: 1);
        StablePollAndObserve(3, down: 1, pressed: 0, released: 0, holdTicks: 2);

        cpu.Held.Clear();
        StablePollAndObserve(4, down: 0, pressed: 0, released: 1, holdTicks: 0);

        foreach (var button in new[] { "b", "select", "start", "right", "left", "up", "down" })
        {
            cpu.Held.Add(button);
        }

        var snapshotsBeforeRetryPoll = ControllerSnapshotCount();
        cpu.OnStep = _ =>
        {
            switch (ControllerSnapshotCount() - snapshotsBeforeRetryPoll)
            {
                case 1:
                    cpu.Held.Add("a");
                    break;
                case 2:
                    cpu.Held.Remove("a");
                    break;
                case >= 3:
                    cpu.Held.Add("a");
                    break;
            }
        };

        RunUntilPollCount(5);
        cpu.OnStep = null;

        Assert.Equal(6, ControllerSnapshotCount() - snapshotsBeforeRetryPoll);
        Assert.Equal(1, Value("sampledDown"));
        Assert.Equal(1, Value("sampledPressed"));
        Assert.Equal(0, Value("sampledReleased"));
        Assert.Equal(1, Value("sampledHoldTicks"));
        Assert.Equal(0xFF, cpu.Ram(variables[InputState.Held].Address));
        Assert.Equal(0x00, cpu.Ram(variables[InputState.Previous].Address));
        for (var offset = 0; offset < 8; offset++)
        {
            Assert.Equal(1, cpu.Ram(variables[InputState.Hold(offset)].Address));
        }

        var currentWrite = cpu.RamByteWrites.Last(write =>
            write.Address == variables[InputState.Held].Address && write.Value == 0xFF);
        var previousWrite = cpu.RamByteWrites.Last(write =>
            write.Address == variables[InputState.Previous].Address && write.Cycle < currentWrite.Cycle);
        var lastHoldWrite = cpu.RamByteWrites.Last(write =>
            write.Address == variables[InputState.Hold(7)].Address &&
            write.Cycle > currentWrite.Cycle);
        var pollStart = previousWrite.Cycle - 3;
        var pollEnd = lastHoldWrite.Cycle + 3;

        Assert.InRange(pollEnd - pollStart, 1, MaximumPackedPollCpuCycles);
        Assert.DoesNotContain(cpu.PpuWrites, write => write.Cycle >= pollStart && write.Cycle <= pollEnd);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycle >= pollStart && write.Cycle <= pollEnd);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.Cycle >= pollStart && transfer.Cycle <= pollEnd);
        Assert.All(
            cpu.ApuWrites.Where(write => write.Cycle >= pollStart && write.Cycle <= pollEnd),
            write => Assert.Equal(0x4016, write.Register));
        Assert.Equal(1, cpu.ResetCount);

        void StablePollAndObserve(byte count, byte down, byte pressed, byte released, byte holdTicks)
        {
            var snapshotsBefore = ControllerSnapshotCount();

            RunUntilPollCount(count);

            Assert.Equal(2, ControllerSnapshotCount() - snapshotsBefore);
            Assert.Equal(down, Value("sampledDown"));
            Assert.Equal(pressed, Value("sampledPressed"));
            Assert.Equal(released, Value("sampledReleased"));
            Assert.Equal(holdTicks, Value("sampledHoldTicks"));
        }

        void RunUntilPollCount(byte count)
        {
            for (var attempts = 0; Value("pollCount") != count && attempts < 128; attempts++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            Assert.Equal(count, Value("pollCount"));
        }

        int ControllerSnapshotCount() => cpu.ApuWrites.Count(write => write.Register == 0x4016 && write.Value == 0);

        byte Value(string name) => cpu.Ram(variables[name].Address);
    }
}
