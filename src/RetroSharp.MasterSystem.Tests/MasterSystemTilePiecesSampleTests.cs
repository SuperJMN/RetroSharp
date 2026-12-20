namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>
/// samples/tile-pieces on the Master System and the Game Gear: the game's Vine, Spring and Spikes tile kinds
/// call the RetroSharp.Kinematics climb, spring and spikes pieces. What a player sees
/// (<see cref="TilePiecesSampleScenario"/>): the hero climbs the vine without gravity onto the ledge at its
/// top and jumps off it, the spring launches it above a ledge no jump reaches, and the spikes hurt only from
/// above, once per cooldown; the game never resets and writes video memory and registers only off the
/// picture.
/// </summary>
public sealed class MasterSystemTilePiecesSampleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_hero_climbs_the_vine_to_the_ledge_without_gravity(bool gameGear) =>
        Play(gameGear, scenario => scenario.ClimbsTheVineToTheLedgeWithoutGravity());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Jumping_off_the_vine_lets_go(bool gameGear) => Play(gameGear, scenario => scenario.JumpingOffTheVineLetsGo());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_spring_launches_higher_than_a_jump(bool gameGear) => Play(gameGear, scenario => scenario.TheSpringLaunchesHigherThanAJump());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Spikes_hurt_from_above_once_per_cooldown(bool gameGear) => Play(gameGear, scenario => scenario.SpikesHurtFromAboveOncePerCooldown());

    private static void Play(bool gameGear, Action<TilePiecesSampleScenario> story)
    {
        var compiled = CompileProject("samples/tile-pieces", profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
        var machine = NewMachine(compiled, gameGear);
        story(new TilePiecesSampleScenario(new Machine(machine, Variables(compiled))));
        Assert.Equal(0, machine.ResetCount);
    }

    private sealed class Machine(MasterSystemTestMachine machine, IReadOnlyDictionary<string, ushort> variables) : ITilePiecesPlay
    {
        private int frame;

        public int Byte(string variable) => machine.Peek(variables[variable]);

        public int Word(string variable) => SignedWord(machine, variables[variable]);

        public void Frame(IReadOnlyCollection<string> held)
        {
            machine.Held.Clear();
            foreach (var button in held)
            {
                machine.Held.Add(PadButton(button));
            }

            AssertSafe(Step(machine, QuietLine), $"frame {frame++}");
        }
    }
}
