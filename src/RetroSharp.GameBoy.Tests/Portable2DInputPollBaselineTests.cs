namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D;
using RetroSharp.GameBoy;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class Portable2DInputPollBaselineTests
{
    private const long MaximumPollTCycles = 1_204;
    private const long MaximumCompleteQueryFamilyTCycles = 500;

    [Fact]
    public void Explicit_portable2d_input_poll_preserves_edges_holds_and_hardware_safety()
    {
        var fixture = TestRepository.Path("validation/fixtures/portable2d-input-poll-v1");
        var source = File.ReadAllText(Path.Combine(fixture, "src/main.rcs"));
        var registry = SdkLibraryRegistry.FromDirectories(
            [TestRepository.Path("sdk/RetroSharp.Portable2D")]);
        var build = RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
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
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            TraceIoReads = true,
        };
        cpu.TracedWramBytes.Add(variables[InputState.Previous].Address);
        cpu.TracedWramBytes.Add(variables[InputState.Held].Address);
        for (var offset = 0; offset < 8; offset++)
        {
            cpu.TracedWramBytes.Add(variables[InputState.Hold(offset)].Address);
        }

        cpu.TracedWramBytes.Add(variables["pollCount"].Address);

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

        Assert.Equal(0xFF, cpu.Wram(variables[InputState.Held].Address));
        Assert.Equal(0x00, cpu.Wram(variables[InputState.Previous].Address));
        for (var offset = 0; offset < 8; offset++)
        {
            Assert.Equal(1, cpu.Wram(variables[InputState.Hold(offset)].Address));
        }

        var currentWrite = cpu.WramByteWrites.Last(write =>
            write.Address == variables[InputState.Held].Address && write.Value == 0xFF);
        var previousWrite = cpu.WramByteWrites.Last(write =>
            write.Address == variables[InputState.Previous].Address && write.Cycles < currentWrite.Cycles);
        var lastHoldWrite = cpu.WramByteWrites.Last(write =>
            write.Address == variables[InputState.Hold(7)].Address &&
            write.Cycles > currentWrite.Cycles);
        var pollStart = previousWrite.Cycles - 16;
        var pollEnd = lastHoldWrite.Cycles + 16;
        var joypWrites = cpu.IoWrites
            .Where(write => write.Cycles >= pollStart && write.Cycles <= pollEnd)
            .ToArray();

        Assert.InRange(pollEnd - pollStart, 1, MaximumPollTCycles);
        Assert.True(
            ContainsSequence(
                build.Rom,
                [0x3E, 0x10, 0xE0, 0x00, 0xF0, 0x00, 0xF0, 0x00, 0xF0, 0x00, 0xF0, 0x00, 0x2F, 0xE6, 0x0F, 0x47]),
            "Input.Poll must retain four settling reads for the action-button JOYP row.");
        Assert.True(
            ContainsSequence(
                build.Rom,
                [0x3E, 0x20, 0xE0, 0x00, 0xF0, 0x00, 0xF0, 0x00, 0xF0, 0x00, 0xF0, 0x00, 0x2F, 0xE6, 0x0F, 0xCB, 0x37]),
            "Input.Poll must retain four settling reads for the direction-button JOYP row.");
        Assert.Equal([0x10, 0x20, 0x30], joypWrites.Select(write => write.Value));
        Assert.Equal(0x30, cpu.IoRegister(0xFF00));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Cycles >= pollStart && write.Cycles <= pollEnd);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycles >= pollStart && write.Cycles <= pollEnd);
        Assert.DoesNotContain(
            cpu.OamDmaTransfers,
            transfer => transfer.StartCycle <= pollEnd && transfer.EndCycle >= pollStart);
        Assert.All(
            cpu.IoWrites.Where(write => write.Cycles >= pollStart && write.Cycles <= pollEnd),
            write => Assert.Equal(0xFF00, write.Register));

        var queryEnd = cpu.WramByteWrites.Last(write =>
            write.Address == variables["pollCount"].Address && write.Value == 5).Cycles;
        Assert.InRange(queryEnd - pollEnd, 1, MaximumCompleteQueryFamilyTCycles);
        Assert.DoesNotContain(cpu.WramByteWrites, write =>
            write.Cycles > pollEnd && write.Cycles < queryEnd &&
            inputState.Contains(write.Address));
        Assert.DoesNotContain(cpu.IoReads, read => read.Cycle > pollEnd && read.Cycle < queryEnd);
        Assert.DoesNotContain(cpu.IoWrites, write => write.Cycles > pollEnd && write.Cycles < queryEnd);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Cycles > pollEnd && write.Cycles < queryEnd);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycles > pollEnd && write.Cycles < queryEnd);
        Assert.DoesNotContain(cpu.OamDmaTransfers, transfer => transfer.StartCycle < queryEnd && transfer.EndCycle > pollEnd);
        Assert.Equal(0, cpu.ResetCount);

        void PollAndObserve(byte count, byte down, byte pressed, byte released, byte holdTicks)
        {
            cpu.RunUntilWramEquals(variables["pollCount"].Address, count);
            Assert.Equal(down, Value("sampledDown"));
            Assert.Equal(pressed, Value("sampledPressed"));
            Assert.Equal(released, Value("sampledReleased"));
            Assert.Equal(holdTicks, Value("sampledHoldTicks"));
        }

        byte Value(string name) => cpu.Wram(variables[name].Address);
    }

    [Fact]
    public void Button_state_answers_each_button_alone_together_and_held_past_255_polls()
    {
        ITargetUnderTest target = GameBoyUnderTest.Instance;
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
}
