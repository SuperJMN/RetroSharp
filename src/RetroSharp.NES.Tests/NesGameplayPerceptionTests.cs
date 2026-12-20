namespace RetroSharp.NES.Tests;

using System.Collections.Concurrent;
using RetroSharp.FrameBudget;
using RetroSharp.Sdk;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The frozen copies of runner and runner-lift (<c>benchmarks/</c>) played on the NES
/// with their own input scripts, checked for what a player notices (<see
/// cref="GameplayPerception"/>): Pilot stays on the floor, the sprites on the screen are the live
/// actors, the camera follows him right and the game never freezes. Each frame is read at the
/// post-render line 240, where OAM still holds the sprites the PPU has just drawn, and the game's
/// variables as its last finished step left them.
/// </summary>
[LongRunning]
public sealed class NesGameplayPerceptionTests(ITestOutputHelper output)
{
    private const int ScreenWidth = 256;
    private const int ScreenHeight = 240;

    public static TheoryData<string> Games => new(PerceptionGame.Ids);

    private static readonly ConcurrentDictionary<string, Lazy<NesRomBuildResult>> Builds = new(StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(Games))]
    public void A_frozen_game_shows_a_player_what_its_script_plays(string id)
    {
        var game = PerceptionGame.Get(id);
        var play = Play(game, Compile(game));
        output.WriteLine(GameplayPerception.Summary(play.Frames));
        GameplayPerception.AssertPlayersSeeTheGame(game, "nes", ScreenWidth, ScreenHeight, play);
    }

    /// <summary>
    /// The first frame a copy shows, once its boot turns rendering on, already shows the world where the
    /// game's camera is, the camera the next frame shows: the screen does not flash another part of the
    /// world and then jump (#1713).
    /// </summary>
    [Theory]
    [MemberData(nameof(Games))]
    public void The_first_frame_shown_is_where_the_camera_is(string id)
    {
        var build = Compile(PerceptionGame.Get(id));
        var cpu = new NesTestCpu(build.Rom);
        while (!cpu.RenderingEnabled)
        {
            Assert.True(cpu.PhysicalFrames < PerceptionPlay.FramesWithoutStep, $"{id} never turned rendering on.");
            RunToPicture(cpu);
        }

        var first = NesShownCamera.Read(cpu, build.Report);
        RunToPicture(cpu);
        var next = NesShownCamera.Read(cpu, build.Report);
        Assert.True(
            first == next,
            $"{id}'s first frame shows the scene at {first}, and the next frame jumps to its camera at {next}.");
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
        Assert.Equal(taken, RunnerCrawlers.StompIsTaken(game, Machine(Compile(game)), "nes", crawlerRight, footDepth));
    }

    private static PerceivedPlay Play(PerceptionGame game, NesRomBuildResult build)
    {
        var machine = Machine(build);
        return PerceptionPlay.Run(
            game,
            machine.Hold,
            machine.RunFrame,
            (frame, step, ran) => machine.Frame(game, frame, step, ran));
    }

    // The build on a NES from power-on, its frames ending at the post-render line 240, its variables read as
    // its last finished step left them (FinishedSteps).
    private static PerceptionMachine Machine(NesRomBuildResult build)
    {
        var cpu = new NesTestCpu(build.Rom);
        var state = new FinishedSteps(cpu, build);
        var variables = new GameVariables(
            build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => (int)variable.Address, StringComparer.Ordinal),
            address => state.Ram((ushort)address),
            (address, value) => state.SetRam((ushort)address, value));
        var ticks = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
        return new PerceptionMachine(
            variables,
            held =>
            {
                cpu.Held.Clear();
                cpu.Held.UnionWith(held);
            },
            () =>
            {
                RunToPicture(cpu);
                var now = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
                var ran = (now - ticks + 256) & 0xFF;
                ticks = now;
                return ran;
            },
            // A step begins once the frame boundary before it has counted it, before its code reads the state.
            () => cpu.RunUntilRamEquals(NesRuntimeMemoryLayout.Runtime.GameplayTickCount, (byte)(cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount) + 1)),
            () => NesShownCamera.Read(cpu, build.Report),
            () => Sprites(cpu));
    }

    // Runs to the end of the next displayed frame, the post-render line 240.
    private static void RunToPicture(NesTestCpu cpu)
    {
        cpu.RunFrames(cpu.PhysicalFrames + 1);
        cpu.RunUntilScanline(240);
    }

    /// <summary>
    /// The RAM as the game's last finished step left it (<see cref="FinishedStepRam"/>). A step
    /// begins when the frame boundary before it counts it, last, and finishes at its own frame
    /// boundary, where it waits for a fresh vertical blank.
    /// </summary>
    private sealed class FinishedSteps
    {
        private const int RamBytes = 0x800;
        private const string FrameBoundaryLabel = "nes_await_fresh_nmi_";
        private readonly NesTestCpu cpu;
        private readonly FinishedStepRam ram;
        private readonly HashSet<(ushort Address, int? Bank)> boundaries;
        private byte ticks;
        private bool stepRunning;

        public FinishedSteps(NesTestCpu cpu, NesRomBuildResult build)
        {
            this.cpu = cpu;
            ram = new FinishedStepRam(
                0,
                () => Enumerable.Range(0, RamBytes).Select(address => cpu.Ram((ushort)address)).ToArray(),
                address => cpu.Ram((ushort)address),
                (address, value) => cpu.SetRam((ushort)address, value),
                () => stepRunning);
            var symbols = build.Report.CodeSymbols
                .Where(symbol => symbol.Key.StartsWith(FrameBoundaryLabel, StringComparison.Ordinal))
                .Select(symbol => symbol.Value)
                .ToArray();
            Assert.True(
                symbols.Length > 0,
                "The game's frame boundary no longer carries the labels the test knows, so it cannot tell a finished step from one still running.");
            boundaries = symbols
                .Select(symbol => (symbol.CpuAddress, symbol.Residence is NesPrgResidence.ProgramR6 ? symbol.Location.PhysicalBank : null))
                .ToHashSet();
            ticks = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
            cpu.OnStep = Observe;
        }

        public byte Ram(ushort address) => ram.Read(address % RamBytes);

        public void SetRam(ushort address, byte value) => ram.Write(address % RamBytes, value);

        // The program bank MMC3 maps at an R6 address, or none for always-mapped code (fixed PRG and the
        // shared pinned R7 bank).
        private int? Bank(ushort address) => address is >= 0x8000 and <= 0x9FFF ? cpu.CurrentR6Bank : null;

        private void Observe(NesCpuStep step)
        {
            var now = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
            if (now != ticks)
            {
                Assert.False(
                    stepRunning,
                    $"Step {now} began before the step before it reached a frame boundary the test knows, so the test cannot tell a finished step from one still running.");
                ticks = now;
                ram.Keep();
                stepRunning = true;
            }
            else if (stepRunning && boundaries.Contains((step.ProgramCounter, Bank(step.ProgramCounter))))
            {
                stepRunning = false;
            }
        }
    }

    // The sprites the PPU shows: OAM entries whose 8x8 or 8x16 piece starts on a picture line.
    internal static List<PixelBox> Sprites(NesTestCpu cpu)
    {
        var sprites = new List<PixelBox>();
        if ((cpu.PpuMask & 0x10) == 0)
        {
            return sprites;
        }

        var height = (cpu.PpuControl & 0x20) != 0 ? 16 : 8;
        for (var slot = 0; slot < 64; slot++)
        {
            var y = cpu.Oam((byte)(slot * 4)) + 1;
            if (y < ScreenHeight)
            {
                sprites.Add(new PixelBox(cpu.Oam((byte)((slot * 4) + 3)), y, 8, height));
            }
        }

        return sprites;
    }

    internal static NesRomBuildResult Compile(PerceptionGame game) =>
        Builds.GetOrAdd(game.Id, _ => new(() =>
        {
            var (source, libraries, directories) = game.ComposedProject();
            return ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                game.Directory,
                sdkLibraryRegistry: SdkLibraryRegistry.FromDirectories(directories),
                sdkLibraryImports: libraries);
        })).Value;
}
