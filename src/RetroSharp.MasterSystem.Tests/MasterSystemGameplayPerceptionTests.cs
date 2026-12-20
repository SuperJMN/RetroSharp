namespace RetroSharp.MasterSystem.Tests;

using System.Collections.Concurrent;
using RetroSharp.FrameBudget;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// The frozen copies of runner and runner-lift (<c>benchmarks/</c>) played on the
/// Master System, and in <see cref="GameGear"/> on the Game Gear, with their own input scripts,
/// checked for what a player notices (<see cref="GameplayPerception"/>): Pilot stays on the floor,
/// the sprites on the screen are the live actors, the camera follows him right and the game never
/// freezes. Each frame is read at the quiet line, where the SAT holds the sprites just shown and the
/// game's variables read as its last finished step left them; on the Game Gear, the screen is the
/// LCD window, and a sprite counts when it reaches it.
/// </summary>
[LongRunning]
public sealed class MasterSystemGameplayPerceptionTests(ITestOutputHelper output)
{
    public static TheoryData<string> Games => new(PerceptionGame.Ids);

    [Theory]
    [MemberData(nameof(Games))]
    public void A_frozen_game_shows_a_player_what_its_script_plays(string id) => Plays(id, MasterSystemProfile.MasterSystem, output);

    [Theory]
    [MemberData(nameof(Games))]
    public void A_frozen_game_shows_a_game_gear_player_what_its_script_plays(string id) => Plays(id, MasterSystemProfile.GameGear, output);

    private static void Plays(string id, MasterSystemProfile profile, ITestOutputHelper output)
    {
        var game = PerceptionGame.Get(id);
        var play = Play(game, profile);
        var screen = profile.Capabilities.ScreenPixels;
        output.WriteLine(GameplayPerception.Summary(play.Frames));
        GameplayPerception.AssertPlayersSeeTheGame(game, profile.Id, screen.Width, screen.Height, play);
    }

    /// <summary>
    /// runner takes a stomp at the edges of the V1 actor pool's, which it used before ActorSlots,
    /// and refuses it one pixel past them (<see cref="RunnerCrawlers.StompIsTaken"/>).
    /// </summary>
    [Theory]
    [MemberData(nameof(RunnerCrawlers.StompEdges), MemberType = typeof(RunnerCrawlers))]
    public void Runner_takes_a_stomp_where_the_V1_actor_pool_did(int crawlerRight, int footDepth, bool taken)
    {
        var game = PerceptionGame.Get("runner");
        var (machine, _) = Machine(game, MasterSystemProfile.MasterSystem);
        Assert.Equal(taken, RunnerCrawlers.StompIsTaken(game, machine, "sms", crawlerRight, footDepth));
    }

    // Plays the copy's script from power-on; every step must be safe.
    private static PerceivedPlay Play(PerceptionGame game, MasterSystemProfile profile)
    {
        var (machine, unsafeSteps) = Machine(game, profile);
        var play = PerceptionPlay.Run(
            game,
            machine.Hold,
            machine.RunFrame,
            (frame, step, ran) => machine.Frame(game, frame, step, ran));
        Assert.All(unsafeSteps, step => AssertSafe(step, $"{game.Id} on {profile.Id}"));
        return play;
    }

    // The copy on the profile from power-on, each frame ending at the quiet line, its variables read
    // as its last finished step left them, and the frames that reset or wrote video unsafely, which
    // the caller checks.
    private static (PerceptionMachine Machine, List<ManagedFrame> UnsafeSteps) Machine(PerceptionGame game, MasterSystemProfile profile)
    {
        var compiled = Builds.GetOrAdd((game.Id, profile.Id), _ => new(() => CompileProject(game.Project, profile: profile))).Value;
        var machine = NewMachine(compiled, profile.IsGameGear);
        var state = FinishedSteps(machine);
        var variables = new GameVariables(
            Variables(compiled).ToDictionary(variable => variable.Key, variable => (int)variable.Value, StringComparer.Ordinal),
            state.Read,
            state.Write);
        var unsafeSteps = new List<ManagedFrame>();
        var stepRunning = false;
        return (new PerceptionMachine(
            variables,
            held =>
            {
                machine.Held.Clear();
                machine.Held.UnionWith(held.Select(PadButton));
            },
            () =>
            {
                var step = Step(machine, QuietLine);
                if (step.Resets != 0 || !step.VideoWrites.All(write => write.Safe))
                {
                    unsafeSteps.Add(step);
                }

                // The steps that began in the frame, which read the buttons it held: each frame wait
                // ends one, and a step still running at the quiet line began without ending yet.
                var wasRunning = stepRunning;
                stepRunning = machine.Peek(Layout.Interrupts.FramePending) != 0;
                return step.FrameWaits + (stepRunning ? 1 : 0) - (wasRunning ? 1 : 0);
            },
            () =>
            {
                // A step ends clearing the frame flag, which the frame interrupt sets again.
                if (machine.Peek(Layout.Interrupts.FramePending) == 0)
                {
                    RunUntil(machine, Layout.Interrupts.FramePending, 1);
                }

                RunUntil(machine, Layout.Interrupts.FramePending, 0);
                state.Keep();
                stepRunning = false;
            },
            () => MasterSystemCameraTests.ShownCamera(machine, compiled),
            () => Sprites(machine, profile)), unsafeSteps);
    }

    /// <summary>
    /// The work RAM as the game's last finished step left it (<see cref="FinishedStepRam"/>): a step
    /// finishes where its frame wait clears the frame flag, and runs on while the frame interrupt has
    /// set the flag since.
    /// </summary>
    private static FinishedStepRam FinishedSteps(MasterSystemTestMachine machine)
    {
        const ushort workRam = 0xC000;
        const int workRamBytes = 0x2000;
        var ram = new FinishedStepRam(
            workRam,
            () => machine.Debugger.ReadMemory(workRam, workRamBytes).Bytes,
            address => machine.Peek((ushort)address),
            (address, value) => machine.Debugger.WriteMemory((ushort)address, [value]),
            () => machine.Peek(Layout.Interrupts.FramePending) != 0);
        machine.OnTracedWrite = write =>
        {
            if (write.Address == Layout.Interrupts.FramePending && write.Value == 0)
            {
                ram.Keep();
            }
        };
        return ram;
    }

    // The machine's own breakpoints and watchpoints also stop a run, so resume until the value lands.
    private static void RunUntil(MasterSystemTestMachine machine, ushort address, byte value)
    {
        for (var attempt = 0; attempt < 64 && machine.Peek(address) != value; attempt++)
        {
            machine.RunUntilCondition($"[0x{address:X4}] == {value}");
        }

        Assert.Equal(value, machine.Peek(address));
    }

    private static readonly ConcurrentDictionary<(string Id, string Profile), Lazy<MasterSystemCompileResult>> Builds = new();

    // The sprites the screen shows, in the program's screen pixels: on the Game Gear, those that
    // reach the LCD window, moved by its offset in the VDP's image.
    private static List<PixelBox> Sprites(MasterSystemTestMachine machine, MasterSystemProfile profile)
    {
        if (!machine.DisplayEnabled)
        {
            return [];
        }

        var screen = profile.Capabilities.ScreenPixels;
        var height = (machine.VdpRegister(1) & 0x02) != 0 ? 16 : 8;
        return ShownPieces(machine)
            .Select(piece => new PixelBox(piece.X - profile.WindowX, piece.Y - profile.WindowY, 8, height))
            .Where(piece => piece.X + 8 > 0 && piece.X < screen.Width && piece.Y + height > 0 && piece.Y < screen.Height)
            .ToList();
    }
}
