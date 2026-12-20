namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// samples/tile-pieces on the NES: the game's Vine, Spring and Spikes tile kinds call the
/// RetroSharp.Kinematics climb, spring and spikes pieces. What a player sees (<see cref="TilePiecesSampleScenario"/>):
/// the hero climbs the vine without gravity onto the ledge at its top and jumps off it, the spring launches it
/// above a ledge no jump reaches, and the spikes hurt only from above, once per cooldown; the game never
/// resets and writes video memory only in vertical blank.
/// </summary>
public sealed class TilePiecesSampleTests
{
    private static readonly Lazy<(byte[] Rom, IReadOnlyDictionary<string, ushort> Variables)> Build = new(() =>
    {
        var directory = TestRepository.Directory("samples/tile-pieces");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, "src", "main.rcs")),
            directory,
            sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories([
                TestRepository.Directory("sdk/RetroSharp.Portable2D"),
                TestRepository.Directory("sdk/RetroSharp.Kinematics")]),
            sdkLibraryImports: [Portable2DTestLibrary.Import, "RetroSharp.Kinematics"]);
        return (build.Rom, build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal));
    });

    [Fact]
    public void The_hero_climbs_the_vine_to_the_ledge_without_gravity() => Play(scenario => scenario.ClimbsTheVineToTheLedgeWithoutGravity());

    [Fact]
    public void Jumping_off_the_vine_lets_go() => Play(scenario => scenario.JumpingOffTheVineLetsGo());

    [Fact]
    public void The_spring_launches_higher_than_a_jump() => Play(scenario => scenario.TheSpringLaunchesHigherThanAJump());

    [Fact]
    public void Spikes_hurt_from_above_once_per_cooldown() => Play(scenario => scenario.SpikesHurtFromAboveOncePerCooldown());

    private static void Play(Action<TilePiecesSampleScenario> story)
    {
        var (rom, variables) = Build.Value;
        var cpu = new NesTestCpu(rom);
        story(new TilePiecesSampleScenario(new Machine(cpu, variables)));
        Assert.Equal(1, cpu.ResetCount);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }

    private sealed class Machine(NesTestCpu cpu, IReadOnlyDictionary<string, ushort> variables) : ITilePiecesPlay
    {
        public int Byte(string variable) => cpu.Ram(variables[variable]);

        public int Word(string variable) => (short)(cpu.Ram(variables[variable]) | cpu.Ram((ushort)(variables[variable] + 1)) << 8);

        public void Frame(IReadOnlyCollection<string> held)
        {
            cpu.Held.Clear();
            foreach (var button in held)
            {
                cpu.Held.Add(button);
            }

            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }
    }
}
