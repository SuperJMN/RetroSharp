namespace RetroSharp.NES.Tests;

using RetroSharp.FrameBudget;
using RetroSharp.Sdk;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The frozen runner-lift copy (<c>benchmarks/runner-lift</c>) played on the NES, checked for the
/// background a player sees on every frame: each column of the screen, the two partly visible ones
/// included (the NES shows the left 8 pixels), shows the level's tiles with the level's palettes, and
/// the animated cells, the waterfall among them, show their current animation frame. The camera
/// streams the columns entering the screen into a ring of 64 nametable columns, so a column it skips
/// keeps the tiles and the attribute block of the world column 64 away.
/// </summary>
/// <remarks>
/// ADR 0015 (migration steps 2 and 7): the camera moves only inside the window of columns the nametables
/// hold, so no column on the screen, the partly visible column entering it included, ever shows the
/// ring's previous contents (the strip the camera showed while it published the scroll that brought a
/// column into view in the frame it queued that column). These tests accept no wrong column.
/// </remarks>
[LongRunning]
public sealed class NesStreamedBackgroundTests(ITestOutputHelper output)
{

    // The green hill next to the waterfall, and the waterfall area from the hill's foot to the
    // water's far edge, in world columns of 8 pixels.
    private const int GreenHillColumn = 106;
    private const int WaterfallAreaFirstColumn = 102;
    private const int WaterfallAreaLastColumn = 133;
    private const int ScreenColumns = NesNameTableRing.ScreenColumns;

    // Runs right with B held and jumps, until Pilot stops at the pillar before the waterfall with
    // the green hill just off the right edge of the screen. There he turns back twice for eight
    // steps, then runs on over the hill to the waterfall.
    private const string TurnBackScript = """
        {
          "warmupSteps": 0,
          "measuredSteps": 700,
          "hold": [
            { "buttons": ["right", "b"], "from": 60, "to": 411 },
            { "buttons": ["left"], "from": 412, "to": 419 },
            { "buttons": ["right", "b"], "from": 420, "to": 435 },
            { "buttons": ["left"], "from": 436, "to": 443 },
            { "buttons": ["right", "b"], "from": 444, "to": 699 },
            { "buttons": ["a"], "start": 60, "every": 30, "from": 0, "to": 19 }
          ]
        }
        """;

    // Runs right with B held, jumping, then runs back left for 80 steps and right again.
    private const string RunScript = """
        {
          "warmupSteps": 0,
          "measuredSteps": 840,
          "hold": [
            { "buttons": ["right", "b"], "from": 60, "to": 459 },
            { "buttons": ["left", "b"], "from": 460, "to": 539 },
            { "buttons": ["right", "b"], "from": 540, "to": 839 },
            { "buttons": ["a"], "start": 60, "every": 30, "from": 0, "to": 19 }
          ]
        }
        """;

    // Runs right with B held for 50 steps and back left for 25, over and over, jumping.
    private const string ZigzagScript = """
        {
          "warmupSteps": 0,
          "measuredSteps": 900,
          "hold": [
            { "buttons": ["right", "b"], "start": 75, "every": 75, "from": 0, "to": 49 },
            { "buttons": ["left", "b"], "start": 75, "every": 75, "from": 50, "to": 74 },
            { "buttons": ["a"], "start": 75, "every": 30, "from": 0, "to": 19 }
          ]
        }
        """;

    // Walks right without B, jumping.
    private const string WalkScript = """
        {
          "warmupSteps": 0,
          "measuredSteps": 760,
          "hold": [
            { "buttons": ["right"], "from": 60, "to": 759 },
            { "buttons": ["a"], "start": 60, "every": 30, "from": 0, "to": 19 }
          ]
        }
        """;

    public static TheoryData<string> Scripts => new(["run", "zigzag", "walk"]);

    [Theory]
    [MemberData(nameof(Scripts))]
    public void Every_column_on_the_screen_shows_the_level(string script)
    {
        var play = Play(script switch
        {
            "run" => RunScript,
            "zigzag" => ZigzagScript,
            "walk" => WalkScript,
            _ => throw new ArgumentOutOfRangeException(nameof(script)),
        });

        var turns = Turns(play.Screens);
        var fastest = play.Screens.Zip(play.Screens.Skip(1), (before, after) => Math.Abs(after.X - before.X)).Max();
        var (turnsLeft, turnsRight, speed) = script switch
        {
            "run" => (1, 1, 2),
            "zigzag" => (5, 5, 2),
            _ => (0, 0, 1),
        };
        Assert.True(
            turns.Count(turn => turn.Direction < 0) >= turnsLeft && turns.Count(turn => turn.Direction > 0) >= turnsRight && fastest >= speed,
            $"The {script} script now turns the camera left {turns.Count(turn => turn.Direction < 0)} times and right " +
            $"{turns.Count(turn => turn.Direction > 0)} times, at up to {fastest} pixels a frame; it no longer plays what it is named for " +
            $"(at least {turnsLeft} and {turnsRight} turns, {speed} pixels a frame).");
        play.AssertTheLevelIsShown(script);
    }

    [Fact]
    public void Turning_back_before_the_waterfall_leaves_no_stale_column_on_the_screen()
    {
        var play = Play(TurnBackScript);

        var turns = Turns(play.Screens).Where(turn => turn.Direction > 0).ToArray();
        Assert.True(
            turns.Any(turn => Math.Abs(turn.X / 8 + ScreenColumns - GreenHillColumn) <= 2),
            $"The camera no longer turns back right while scene column {GreenHillColumn}, the green hill by the waterfall, " +
            "enters the screen, so the script no longer exercises a column a reversal released before its commit.");
        Assert.True(
            play.Screens.Max(screen => screen.X) / 8 + ScreenColumns - 1 >= WaterfallAreaLastColumn,
            $"The camera no longer scrolls on until scene columns {WaterfallAreaFirstColumn} to {WaterfallAreaLastColumn}, " +
            "from the green hill to the far edge of the water, have all been on the screen.");
        play.AssertTheLevelIsShown("turn-back");
    }

    private Observed Play(string scriptJson)
    {
        var game = PerceptionGame.Get("runner-lift");
        var (source, libraries, directories) = game.ComposedProject();
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            game.Directory,
            SdkLibraryRegistry.FromDirectories(directories),
            libraries,
            null).VideoProgram;
        var packed = program.LibraryMap()
                     ?? throw new InvalidOperationException("runner-lift no longer packs its scene, so its camera no longer streams packed columns.");
        var world = packed.LoweredWorld;
        var animation = BankedAnimation.Of(packed.Animations, world);
        var build = NesGameplayPerceptionTests.Compile(game);
        var cpu = new NesTestCpu(build.Rom);
        var variables = new GameVariables(
            build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => (int)variable.Address, StringComparer.Ordinal),
            address => cpu.Ram((ushort)address));
        var ticks = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
        var observed = new Observed(output, world, animation, build.Report);
        var play = PerceptionPlay.Run(
            game,
            held =>
            {
                cpu.Held.Clear();
                cpu.Held.UnionWith(held);
            },
            () =>
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
                cpu.RunUntilScanline(240);
                var now = cpu.Ram(NesRuntimeMemoryLayout.Runtime.GameplayTickCount);
                var ran = (now - ticks + 256) & 0xFF;
                ticks = now;
                return ran;
            },
            (frame, step, ran) =>
            {
                observed.Check(cpu, frame, step);
                return game.Frame(frame, step, ran, variables, NesShownCamera.Read(cpu, build.Report), NesGameplayPerceptionTests.Sprites(cpu));
            },
            InputScript.Parse(scriptJson, nameof(NesStreamedBackgroundTests)));

        Assert.True(play.Stopped is null, play.Stopped);
        Assert.True(cpu.ResetCount <= 1, $"runner-lift reset {cpu.ResetCount - 1} times after power-on.");
        return observed;
    }

    // The frames where the camera turns: the direction it moves on after the turn, and where it turned.
    private static List<(int Direction, int X)> Turns(IReadOnlyList<(int Frame, int Step, int X)> screens)
    {
        var turns = new List<(int Direction, int X)>();
        var lastDirection = 0;
        for (var index = 1; index < screens.Count; index++)
        {
            var direction = Math.Sign(screens[index].X - screens[index - 1].X);
            if (direction != 0 && lastDirection != 0 && direction != lastDirection)
            {
                turns.Add((direction, screens[index - 1].X));
            }

            lastDirection = direction == 0 ? lastDirection : direction;
        }

        return turns;
    }

    /// <summary>
    /// What a play showed, checked frame by frame at the post-render line 240, where the picture just
    /// drawn still holds: the columns on the screen against the world, and the animations' CHR page
    /// against its animation frame.
    /// </summary>
    private sealed class Observed(ITestOutputHelper output, NesTiledWorld world, BankedAnimation animation, NesRomBuildReport report)
    {
        private readonly List<string> wrong = [];
        private readonly HashSet<string> animationFramesShown = [];
        private int? previousX;
        private int previousFrame = -2;
        private EnteringColumn? leftEntering;
        private EnteringColumn? rightEntering;
        private int[]? previousFrameIndices;
        private int framesShowingAnimatedCells;
        private int columnsEntered;
        private int longestLeadRight;
        private int longestLeadLeft;

        public List<(int Frame, int Step, int X)> Screens { get; } = [];

        public void Check(NesTestCpu cpu, int frame, int step)
        {
            if ((cpu.PpuMask & 0x08) == 0)
            {
                previousX = null;
                previousFrameIndices = null;
                leftEntering = null;
                rightEntering = null;
                return;
            }

            var x = NesNameTableRing.VisibleCameraX(cpu, NesNameTableRing.CameraX(cpu, report));
            var moved = previousX is { } before && previousFrame == frame - 1 ? Math.Sign(x - before) : 0;
            Screens.Add((frame, step, x));

            // The columns the camera's lead holds past the screen in the direction it moves (ADR 0015, migration step 6),
            // once the camera has passed the uploaded nametables' 64 columns.
            if (moved > 0 && NesNameTableRing.CameraColumn(cpu, report) >= ScreenColumns)
            {
                longestLeadRight = Math.Max(longestLeadRight, NesNameTableRing.LeadRight(cpu, report));
            }
            else if (moved < 0)
            {
                longestLeadLeft = Math.Max(longestLeadLeft, NesNameTableRing.LeadLeft(cpu, report));
            }

            var first = x / 8;
            var partly = x % 8 != 0;
            var lastColumn = first + (partly ? ScreenColumns : ScreenColumns - 1);
            framesShowingAnimatedCells += animation.Columns.Any(column => column >= first && column <= lastColumn) ? 1 : 0;

            // A partly visible column at an edge is entering while it stays there from the frame the camera
            // moved towards it and brought it in.
            leftEntering = Entering(leftEntering, partly ? first : null, moved < 0);
            rightEntering = Entering(rightEntering, partly ? lastColumn : null, moved > 0);
            for (var column = Math.Max(first, 0); column <= Math.Min(lastColumn, world.Width - 1); column++)
            {
                if (NesNameTableRing.Difference(cpu, world, column) is { } difference)
                {
                    var entering = column == leftEntering?.Column || column == rightEntering?.Column ? ", entering the screen" : string.Empty;
                    wrong.Add($"frame {frame} (step {step}, camera x {x}): scene column {column} (screen column {column - first}) {difference}{entering}");
                }
            }

            CheckAnimation(cpu, frame, step);
            previousX = x;
            previousFrame = frame;
        }

        // A column the camera brought in at an edge.
        private sealed class EnteringColumn(int column)
        {
            public int Column { get; } = column;
        }

        private EnteringColumn? Entering(EnteringColumn? entering, int? partlyVisible, bool movedTowards) =>
            partlyVisible is not { } column ? null
            : entering?.Column == column ? entering
            : movedTowards ? Entered(column)
            : null;

        private EnteringColumn Entered(int column)
        {
            columnsEntered++;
            return new EnteringColumn(column);
        }

        // The animations' frames are the CHR page behind their anchor tiles, which the vertical blank selects
        // from the frame indices the main thread advanced: a page that shows another frame than the
        // indices say, or, while a commit is pending, than they said on the frame before, is stale.
        private void CheckAnimation(NesTestCpu cpu, int frame, int step)
        {
            if (cpu.Ram(report.AnimationPaused()) != 0)
            {
                previousFrameIndices = null;
                return;
            }

            var indices = animation.FrameIndices(cpu, report);
            var expected = cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) == 0 ? indices : previousFrameIndices;
            previousFrameIndices = indices;
            if (expected is null)
            {
                return;
            }

            animationFramesShown.Add(string.Join(", ", expected));
            if (!animation.Shows(cpu, expected))
            {
                wrong.Add(
                    $"frame {frame} (step {step}): the animated tiles do not show frames {string.Join(", ", expected)}, " +
                    $"but CHR page {animation.ShownPage(cpu)?.ToString() ?? "none"} of the scene's");
            }
        }

        public void AssertTheLevelIsShown(string script)
        {
            output.WriteLine(
                $"{script}: {Screens.Count} frames checked; camera x from {Screens.Min(screen => screen.X)} to {Screens.Max(screen => screen.X)}; " +
                $"{columnsEntered} columns entered; " +
                $"{animationFramesShown.Count} combinations of animation frames shown; animated cells on screen on {framesShowingAnimatedCells} frames; " +
                $"the lead reached {longestLeadRight} columns to the right and {longestLeadLeft} to the left.");
            Assert.True(
                longestLeadRight >= Portable2DNesCamera.LeadColumns,
                $"The camera's lead reached only {longestLeadRight} columns past the screen while it moved right, short of {Portable2DNesCamera.LeadColumns}; the {script} script no longer plays with a lead.");
            Assert.True(
                animationFramesShown.Count >= 2,
                $"The background showed {animationFramesShown.Count} combinations of animation frames during the {script} script, so the test no longer checks its animation frames.");
            Assert.True(
                Screens.Count > 300 && columnsEntered >= 40,
                $"The {script} script showed only {Screens.Count} frames and brought {columnsEntered} columns onto the screen, " +
                "so it no longer exercises the columns entering it.");
            Assert.True(
                wrong.Count == 0,
                $"{wrong.Count} times the screen showed a column or an animation frame that is not the level's:{Environment.NewLine}{string.Join(Environment.NewLine, wrong.Take(12))}");
        }
    }

    /// <summary>
    /// Dense animated tiles, such as runner-lift's waterfall, animate through MMC3 CHR banks: their cells
    /// hold fixed anchor tiles, which the world's tile ids already name, and the vertical blank selects
    /// the 1 KiB page that draws the current frame of every animation behind them.
    /// </summary>
    internal sealed record BankedAnimation(NesTiledAnimationPlan Plan, NesTiledWorld World, HashSet<int> Columns, int FirstAnchor, int AnchorBytes)
    {
        private const int PageBytes = 1_024;
        private const int TileBytes = 16;

        public static BankedAnimation Of(NesTiledAnimationPlan plan, NesTiledWorld world)
        {
            Assert.True(
                plan is { IsEmpty: false, UsesChrBanks: true, BankedChrPages: not null },
                "The background no longer animates through CHR banks; the test must compare its animated cells with the frame's tiles instead.");
            var cells = plan.Runs
                .SelectMany(run => Enumerable.Range(run.HardwareX, run.SubcellIndices.Count).Select(column => (Column: column, Row: run.HardwareY)))
                .ToArray();
            return new BankedAnimation(
                plan,
                world,
                cells.Select(cell => cell.Column).ToHashSet(),
                cells.Min(cell => world.WorldTileIds[(cell.Row * world.Width) + cell.Column]),
                plan.Definitions.Sum(definition => definition.Frames[0].TileIds.Length) * TileBytes);
        }

        public int[] FrameIndices(NesTestCpu cpu, NesRomBuildReport report) =>
            Plan.Definitions.Select(definition => (int)cpu.Ram(report.AnimationFrame(definition.Id))).ToArray();

        // Whether the background's anchor tiles show the patterns of a combination of frames: each animation's frame
        // tiles, in the order of the animations' anchors.
        public bool Shows(NesTestCpu cpu, int[] frameIndices) =>
            Plan.Definitions.SelectMany((definition, index) => definition.Frames[frameIndices[index]].TileIds)
                .SelectMany(tile => tile == 0
                    ? new byte[TileBytes]
                    : World.GeneratedTileData.AsSpan((tile - NesBackgroundPatternTable.FirstTile) * TileBytes, TileBytes).ToArray())
                .SequenceEqual(Anchors(cpu));

        // The first of the world's pages whose patterns the anchor tiles show, for the failure message.
        public int? ShownPage(NesTestCpu cpu) =>
            Enumerable.Range(0, Plan.BankedChrPages!.Length / PageBytes).Cast<int?>()
                .FirstOrDefault(page => Plan.BankedChrPages.AsSpan(page!.Value * PageBytes, AnchorBytes).SequenceEqual(Anchors(cpu)));

        private byte[] Anchors(NesTestCpu cpu)
        {
            var table = (cpu.PpuControl & 0x10) != 0 ? 0x1000 : 0x0000;
            return Enumerable.Range(0, AnchorBytes).Select(offset => cpu.PpuVram((ushort)(table + (FirstAnchor * 16) + offset))).ToArray();
        }
    }
}
