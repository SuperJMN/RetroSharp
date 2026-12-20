namespace RetroSharp.GameBoy.Tests;

using System.Collections.Concurrent;
using RetroSharp.FrameBudget;
using RetroSharp.Sdk;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The frozen copies of runner and runner-lift (<c>benchmarks/</c>) played on the
/// Game Boy with their own input scripts, checked for what a player notices (<see
/// cref="GameplayPerception"/>): Pilot stays on the floor, the sprites on the screen are the live
/// actors, the camera follows him right and the game never freezes. Each frame is read at line 144,
/// where the loop has finished and the OAM still holds the sprites the LCD has just drawn.
/// </summary>
[LongRunning]
public sealed class GameBoyGameplayPerceptionTests(ITestOutputHelper output)
{
    private const int ScreenWidth = 160;
    private const int ScreenHeight = 144;
    private const ushort Lcdc = 0xFF40;

    public static TheoryData<string> Games => new(PerceptionGame.Ids);

    [Theory]
    [MemberData(nameof(Games))]
    public void A_frozen_game_shows_a_player_what_its_script_plays(string id)
    {
        var game = PerceptionGame.Get(id);
        var play = Play(game, Compile(game));
        output.WriteLine(GameplayPerception.Summary(play.Frames));
        GameplayPerception.AssertPlayersSeeTheGame(game, "gb", ScreenWidth, ScreenHeight, play);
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
        Assert.Equal(taken, RunnerCrawlers.StompIsTaken(game, Machine(Compile(game)), "gb", crawlerRight, footDepth));
    }

    private static PerceivedPlay Play(PerceptionGame game, GameBoyRomBuildResult build)
    {
        var machine = Machine(build);
        return PerceptionPlay.Run(
            game,
            machine.Hold,
            machine.RunFrame,
            (frame, step, ran) => machine.Frame(game, frame, step, ran));
    }

    // The build on a Game Boy from power-on, its frames ending at line 144, its variables read as its
    // last finished step left them (FinishedSteps).
    private static PerceptionMachine Machine(GameBoyRomBuildResult build)
    {
        var machine = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var state = new FinishedSteps(machine, build);
        var variables = new GameVariables(
            build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => (int)variable.Address, StringComparer.Ordinal),
            state.Read,
            state.Write);
        var ticks = machine.Wram(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount);
        return new PerceptionMachine(
            variables,
            held =>
            {
                machine.Held.Clear();
                machine.Held.UnionWith(held);
            },
            () =>
            {
                machine.RunPhysicalFrame();
                machine.RunUntilLy(144);
                var now = machine.Wram(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount);
                var ran = (now - ticks + 256) & 0xFF;
                ticks = now;
                return ran;
            },
            // A step begins once the frame boundary before it has counted it, before its code reads the state.
            () => machine.RunUntilWramEquals(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount, (byte)(machine.Wram(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount) + 1)),
            () => GameBoyShownCamera.Read(machine, build),
            () => Sprites(machine));
    }

    /// <summary>
    /// The work RAM as the game's last finished step left it (<see cref="FinishedStepRam"/>). A step
    /// begins when the frame boundary before it counts it, last, and finishes where it enters its
    /// next frame wait (<see cref="GameBoySdkOperationLowerer.FrameWaitLabel"/>), which every frame
    /// wait passes, even one whose packed camera commit enters a vertical blank already begun and so
    /// skips its loops on LY.
    /// </summary>
    private sealed class FinishedSteps
    {
        private const int WorkRam = 0xC000;
        private const int WorkRamBytes = 0x2000;
        private readonly GameBoyTestCpu cpu;
        private readonly FinishedStepRam ram;
        private readonly HashSet<(ushort Address, int? Bank)> boundaries;
        private byte ticks;
        private bool stepRunning;

        public FinishedSteps(GameBoyTestCpu cpu, GameBoyRomBuildResult build)
        {
            this.cpu = cpu;
            ram = new FinishedStepRam(
                WorkRam,
                () => Enumerable.Range(WorkRam, WorkRamBytes).Select(address => cpu.Wram((ushort)address)).ToArray(),
                address => cpu.Wram((ushort)address),
                (address, value) => cpu.SetWram((ushort)address, value),
                () => stepRunning);
            boundaries = build.Report.CodeSymbols
                .Where(symbol => symbol.Name.StartsWith(GameBoySdkOperationLowerer.FrameWaitLabel, StringComparison.Ordinal))
                .Select(symbol => (symbol.Address, symbol.Bank))
                .ToHashSet();
            Assert.True(
                boundaries.Count > 0,
                "The game's frame wait no longer carries the labels the test knows, so it cannot tell a finished step from one still running.");
            ticks = cpu.Wram(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount);
            cpu.OnStep = Observe;
        }

        public byte Read(int address) => ram.Read(address);

        public void Write(int address, byte value) => ram.Write(address, value);

        private void Observe(GameBoyCpuStep step)
        {
            var now = cpu.Wram(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount);
            if (now != ticks)
            {
                ticks = now;
                ram.Keep();
                stepRunning = true;
            }
            else if (stepRunning && boundaries.Contains((step.ProgramCounter, step.ProgramCounter >= 0x4000 ? (int?)step.RomBank : null)))
            {
                stepRunning = false;
            }
        }
    }

    // The sprites the LCD shows: OAM entries whose 8x8 or 8x16 piece reaches the screen.
    internal static List<PixelBox> Sprites(GameBoyTestCpu cpu)
    {
        var height = (cpu.IoRegister(Lcdc) & 0x04) != 0 ? 16 : 8;
        var sprites = new List<PixelBox>();
        if ((cpu.IoRegister(Lcdc) & 0x82) != 0x82)
        {
            return sprites;
        }

        for (var slot = 0; slot < 40; slot++)
        {
            var piece = new PixelBox(cpu.Oam((ushort)(0xFE01 + (slot * 4))) - 8, cpu.Oam((ushort)(0xFE00 + (slot * 4))) - 16, 8, height);
            if (piece.X + 8 > 0 && piece.X < ScreenWidth && piece.Y + height > 0 && piece.Y < ScreenHeight)
            {
                sprites.Add(piece);
            }
        }

        return sprites;
    }

    private static readonly ConcurrentDictionary<string, Lazy<GameBoyRomBuildResult>> Builds = new(StringComparer.Ordinal);

    // The copy's project as the CLI composes it, compiled in-process.
    internal static GameBoyRomBuildResult Compile(PerceptionGame game) =>
        Builds.GetOrAdd(game.Id, _ => new(() =>
        {
            var (source, libraries, directories) = game.ComposedProject();
            return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                source,
                game.Directory,
                sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories(directories),
                sdkLibraryImports: libraries);
        })).Value;
}
