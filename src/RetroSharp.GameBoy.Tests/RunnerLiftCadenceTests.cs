namespace RetroSharp.GameBoy.Tests;

using System.Text.Json;
using RetroSharp.Sdk;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The frozen copy of runner-lift (<c>benchmarks/runner-lift</c>) on the Game Boy: riding a moving
/// crawler through the Kinematics support methods, and the fall recovery of <c>RespawnMotion</c>, with
/// the music served on every frame of it. That a scene with both crawlers keeps one step per frame is
/// <c>FrozenBenchmarkTests</c>', which plays the same copy.
/// </summary>
[LongRunning]
public sealed class RunnerLiftCadenceTests
{
    [Fact]
    public void Riding_a_moving_enemy_carries_the_player_until_walking_off()
    {
        var (cpu, variables) = CreateScene(386, 480);
        // Both crawlers walk from the first frame the camera shows them, so where the second has got to
        // by now depends on the boot; it starts the ride well ahead, clear of the ground Pilot walks off onto.
        SetWord(cpu, variables, "enemies.slots[1].x", 480);
        SetWord(cpu, variables, "enemies.slots[0].x", 386);
        SetWord(cpu, variables, "enemies.slots[0].y", 192);
        SetWord(cpu, variables, "player.x", 386);
        SetWord(cpu, variables, "player.vertical.y", 161);
        cpu.SetWram(Var(variables, "enemies.slots[0].facingLeft"), 0);
        cpu.SetWram(Var(variables, "player.onEnemy"), 0);
        var start = Word("player.x");
        Advance(12);
        Assert.Equal(0, cpu.Wram(Var(variables, "player.onEnemy")));
        Assert.NotEqual(start, Word("player.x"));
        Assert.InRange(Math.Abs(Word("player.x") - Word("enemies.slots[0].x")), 0, 1);
        Assert.Equal(Word("enemies.slots[0].y") - 31, Word("player.vertical.y"));
        cpu.Held.Add("left");
        Advance(60);
        Assert.Equal(255, cpu.Wram(Var(variables, "player.onEnemy")));
        Assert.True(Word("player.x") + 15 < Word("enemies.slots[0].x"));
        AssertSafe(cpu);

        void Advance(int frames) => cpu.RunUntilVBlankWaitCompletions(cpu.VBlankWaitCompletions + frames);
        int Word(string name) => cpu.Wram(Var(variables, name)) | (cpu.Wram((ushort)(Var(variables, name) + 1)) << 8);
    }

    [Fact]
    public void Fall_recovery_returns_the_registered_target_while_audio_and_frames_continue()
    {
        var (cpu, variables) = CreateScene(-397, -301);
        SetWord(cpu, variables, "player.x", 700);
        SetWord(cpu, variables, "player.vertical.y", 225);
        cpu.SetWram(Var(variables, "player.vertical.grounded"), 0);
        var audio = cpu.AudioUpdateCalls;

        cpu.RunUntilVBlankWaitCompletions(cpu.VBlankWaitCompletions + 3);
        Assert.NotEqual(0, cpu.Wram(Var(variables, "frame.respawn.phase")));
        cpu.RunUntilVBlankWaitCompletions(cpu.VBlankWaitCompletions + 220);

        Assert.Equal(0, cpu.Wram(Var(variables, "frame.respawn.phase")));
        Assert.Equal(386, Word("player.x"));
        Assert.Equal(177, Word("player.vertical.y"));
        Assert.InRange(cpu.AudioUpdateCalls - audio, 220, 226);
        AssertSafe(cpu);

        int Word(string name) => cpu.Wram(Var(variables, name)) | (cpu.Wram((ushort)(Var(variables, name) + 1)) << 8);
    }

    private static (GameBoyTestCpu Cpu, Dictionary<string, ushort> Variables) CreateScene(int firstX, int secondX)
    {
        var root = TestRepository.Root();
        var sample = Path.Combine(root, "benchmarks/runner-lift");
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(sample, "runner-lift.retrosharp.json")));
        var files = manifest.RootElement.GetProperty("sources").EnumerateArray().Select(item =>
        {
            var path = Path.Combine(sample, item.GetString()!);
            // Author the scene's initial target position before SDK preparation.
            // Do not seed or mutate generated camera storage in the emulator.
            var text = File.ReadAllText(path);
            if (item.GetString() == "src/level/constants.rcs")
                text = text.Replace("const i16 StartX = 72;", "const i16 StartX = 386;", StringComparison.Ordinal);
            return new PhysicalNamespaceSourceFile(path, text);
        }).ToArray();
        var source = SdkProjectSources.InNamespaces(files, "RunnerLift", Path.Combine(sample, "src"));
        var registry = SdkLibraryRegistry.FromDirectories([Path.Combine(root, "sdk/RetroSharp.Portable2D"),
            Path.Combine(root, "sdk/RetroSharp.Kinematics")]);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, sample,
            sdkLibraryRegistry: registry, sdkLibraryImports: [Portable2DTestLibrary.Import, "RetroSharp.Kinematics"]);
        var variables = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            AudioUpdateAddress = build.AudioUpdateAddress(),
            Marks = build.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            EnforceProgramBankCoherence = true,
        };
        cpu.RunUntilVBlankWaitCompletions(3);
        SetWord(cpu, variables, "enemies.slots[0].x", firstX);
        SetWord(cpu, variables, "enemies.slots[1].x", secondX);
        cpu.RunUntilVBlankWaitCompletions(200);
        Assert.Equal(0, cpu.Wram(Var(variables, "frame.respawn.phase")));
        var playerY = Var(variables, "player.vertical.y");
        Assert.Equal(177, cpu.Wram(playerY) | cpu.Wram((ushort)(playerY + 1)) << 8);
        return (cpu, variables);
    }

    private static void AssertSafe(GameBoyTestCpu cpu)
    {
        Assert.DoesNotContain(cpu.VramWrites, w => w.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, w => w.Unsafe);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.Equal(0, cpu.ResetCount);
    }

    private static ushort Var(Dictionary<string, ushort> variables, string name) =>
        variables.TryGetValue(name, out var addr) ? addr : variables[$"game.{name}"];

    private static void SetWord(GameBoyTestCpu cpu, Dictionary<string, ushort> variables, string name, int value)
    {
        var addr = Var(variables, name);
        cpu.SetWram(addr, (byte)value);
        cpu.SetWram((ushort)(addr + 1), (byte)(value >> 8));
    }
}
