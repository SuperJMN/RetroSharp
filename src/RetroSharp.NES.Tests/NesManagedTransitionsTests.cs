namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// World transitions of a managed game on the NES: the cases every target shares come from
/// <see cref="ManagedTransitionsTests"/>; this is how the NES loads its first world and polls the input, and the
/// banked world reads with music, which only it has.
/// </summary>
public sealed class NesManagedTransitionsTests : ManagedTransitionsTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    internal override SdkWorldActivationProgram PrepareWorlds(string source, string directory) =>
        ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory, null, ["RetroSharp.Portable2D"], null).FrontendProgram.WorldActivationProgram;

    internal override bool WorldLoading(ProgramRun run) => run.ByteAt(NesUnderTest.SymbolAddress(run, "world activation.NextNameTableChunk")) != 255;

    // The first world loads from the first frames, its nametables a few chunks a frame while the follow holds
    // rendering off (#1509). B is down from power-on; once a poll of the loading has seen it, Select goes down for a
    // frame, which the loading's last poll sees, and comes up again while the follow settles on the room with
    // rendering still off, before the first callback, which the caller checks: the room loads in two frames once B
    // is seen (#3429). The activation's chunk byte reads 0 in power-on RAM, so the loading is only known to run once
    // the program's own poll has run.
    internal override int PressButtonsBeforeTheFirstCallback(ProgramRun run)
    {
        int Buttons() => run.Byte(InputState.Held);
        run.Held.Add("b");
        var frame = 0;
        while (frame < 60 && Buttons() == 0) run.RunFrames(++frame);
        var bOnly = Buttons();
        Assert.True(bOnly != 0 && WorldLoading(run), $"by frame {frame} no poll saw B while the first scene loaded, so the test does not press during the loading");
        run.Held.Add("select");
        run.RunFrames(++frame);
        var selectSeen = Buttons() != bOnly;
        run.Held.Remove("select");
        run.RunFrames(++frame);
        Assert.True(selectSeen, "no poll saw Select down, so its press never reached the loading");
        return frame;
    }

    [Fact]
    public void Banked_world_reads_with_music_keep_gameplay_running_after_commit_and_transition()
    {
        var directory = ManagedGameFixture.DirectoryPath("transitions");
        var source = File.ReadAllText(Path.Combine(directory, "audio.rcs"))
            .Replace("Player player;", "Player player; i16 updates;", StringComparison.Ordinal)
            .Replace("void Update()\n    {", "void Update()\n    {\n        updates += 1;", StringComparison.Ordinal)
            // Camera.SetY enables four-screen nametables over the 30-row rooms (#3654); force MMC3 so the two rooms
            // live in switchable R6 banks and exercise the banked read helpers even now that shared SDK bodies fit
            // the program into mapper 0.
            .Replace("Music.Play(Theme);", "Music.Play(Theme);\n        Camera.SetY(player.y - 64);", StringComparison.Ordinal);
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(source, directory);
        var cpu = new NesTestCpu(build.Rom);
        var pendingWorld = build.RamAddress("world activation.PendingWorld");
        cpu.TracedRamBytes.Add(pendingWorld);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name);
        int ReadWord(string name)
        {
            var address = variables["game." + name].Address;
            return cpu.Ram(address) | cpu.Ram((ushort)(address + 1)) << 8;
        }

        Assert.Null(build.Report.CodeSymbols["nes_world_activation_read_indexed_helper"].Location.PhysicalBank);
        Assert.Null(build.Report.CodeSymbols["nes_world_activation_read_pointer_helper"].Location.PhysicalBank);
        cpu.RunFrames(240);
        var firstUpdates = ReadWord("updates");
        Assert.True(firstUpdates > 0);
        cpu.Held.Add("right");
        cpu.RunFrames(300);
        cpu.Held.Clear();
        Assert.InRange(ReadWord("updates") - firstUpdates, 50, 60);
        Assert.InRange(ReadWord("player.x"), 122, 132);

        cpu.Held.Add("a");
        cpu.RunFrames(302);
        cpu.Held.Clear();
        cpu.RunFrames(560);
        Assert.Equal(1, cpu.Ram(build.RamAddress("world activation.ActiveWorld")));
        Assert.Equal(72, ReadWord("player.x"));
        var secondUpdates = ReadWord("updates");
        cpu.Held.Add("right");
        cpu.RunFrames(620);
        cpu.Held.Clear();
        Assert.InRange(ReadWord("updates") - secondUpdates, 50, 60);
        Assert.InRange(ReadWord("player.x"), 122, 132);
        Assert.Equal(1, cpu.ResetCount);
        Assert.Single(cpu.RamByteWrites.Where(write =>
            write.Address == pendingWorld && write.Value == 0xFF));
        Assert.DoesNotContain(cpu.PpuWrites, write => write.Register == 0x2007 && cpu.IsUnsafe(write));
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }
}
