namespace RetroSharp.TestSupport;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A target's build with its capacity report: the shared reading, the bytes of the program's code when
/// one figure of the report measures all of it, and the build to run.
/// </summary>
internal sealed record ProgramCapacityReading(CapacityReading Capacity, int? ProgramBytes, TargetBuild Build);

/// <summary>
/// The capacity report of a target that measures its program's code and runs as an
/// <see cref="ITargetUnderTest"/>, the same on every such target: what a near-full reserve warns and
/// how the build fails one byte past it, and what a world activation's reset of an actor pool costs.
/// </summary>
public abstract class ProgramCapacityReportTests : CapacityReportTests
{
    internal abstract ITargetUnderTest Target { get; }

    internal override string TargetName => Target.Name;

    /// <inheritdoc cref="CapacityReportTests.Capacity"/>
    internal abstract ProgramCapacityReading Program(string source, string? directory = null);

    internal override CapacityReading Capacity(string source, string? directory = null) => Program(source, directory).Capacity;

    [Fact]
    public void Near_limit_fixture_shows_what_one_more_local_and_the_general_follow_runtime_cost()
    {
        using var fixture = new CameraFollowFixture();
        var compact = Capacity(CameraFollowFixture.PaddedFollowProfile(general: false, 0), fixture.DirectoryPath);
        var general = Capacity(CameraFollowFixture.PaddedFollowProfile(general: true, 0), fixture.DirectoryPath);

        // Losing the setup-position specialization keeps the follow policy in named follow state
        // (in user-storage on two-region targets, in user-locals on single-region targets).
        var runtimeCost = general.TotalUserBytes - compact.TotalUserBytes;
        var poolCost = general.PoolRegion.UsedBytes - compact.PoolRegion.UsedBytes;
        Assert.True(runtimeCost > 1, "the general follow runtime must cost more than one user RAM byte");
        Assert.True(poolCost > 1, "the general follow runtime must cost more than one pool-region RAM byte");
        static int SdkBytes(CapacityReading reading) =>
            reading.PoolRegion.Breakdown.States.Where(state => state.Group == "SDK state").Sum(state => state.Bytes);
        Assert.True(SdkBytes(general) > SdkBytes(compact), "The general follow policy costs more SDK state.");
        Assert.Equal(compact.PoolRegion.HeadroomBytes - poolCost, general.PoolRegion.HeadroomBytes);

        // Calibrate the padding from those builds so the compact variant leaves less user-locals headroom
        // than the overflow step needs.
        var headroom = Math.Min(3, runtimeCost - 1);
        var padding = compact.Locals.HeadroomBytes - headroom;
        var near = Program(CameraFollowFixture.PaddedFollowProfile(general: false, padding), fixture.DirectoryPath);
        var nearReport = near.Capacity;
        var oneMore = Capacity(CameraFollowFixture.PaddedFollowProfile(general: false, padding + 1), fixture.DirectoryPath);

        Assert.InRange(nearReport.Locals.HeadroomBytes, 1, runtimeCost - 1);
        Assert.Equal(nearReport.Locals.HeadroomBytes - 1, oneMore.Locals.HeadroomBytes);
        Assert.Equal(CapacityResources.UserLocalsName, nearReport.BindingConstraint.Name);
        var warning = Assert.Single(nearReport.Warnings, warning => warning.Resource == CapacityResources.UserLocalsName);
        Assert.Contains("warning, not an error", warning.Message, StringComparison.Ordinal);

        // Crossing user-locals fails naming the resource and capacity the report showed rather than CPU work:
        // on single-region targets the general follow runtime crosses it; on two-region targets follow state lives
        // in user-storage while Start's locals stay in user-locals, so exceeding capacity even after WhereTheyFit
        // releases shared-body parameter slots crosses it.
        var overflowSource = compact.UserStorage is null
            ? CameraFollowFixture.PaddedFollowProfile(general: true, padding)
            : CameraFollowFixture.PaddedFollowProfile(general: false, nearReport.Locals.CapacityBytes + 1);
        var exception = Assert.Throws<CapacityExceededException>(() => Capacity(overflowSource, fixture.DirectoryPath));
        DiagnosticAssert.Program(exception, RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Equal(CapacityResources.UserLocalsName, exception.Resource);
        Assert.Equal(nearReport.Locals.CapacityBytes, exception.Capacity);
        Assert.True(exception.Requested > exception.Capacity);
        Assert.Contains($"{TargetName} user-locals", exception.Message, StringComparison.Ordinal);
        Assert.Contains($"capacity is {nearReport.Locals.CapacityBytes} bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("SDK state ", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("cpu", exception.Message, StringComparison.OrdinalIgnoreCase);

        // The near-limit ROM still behaves: the follow program finishes and the last padding local holds.
        var run = Target.Run(near.Build);
        run.RunFrames(650);
        Assert.Equal(1, run.Byte("game.done"));
        Assert.Equal(CameraFollowFixture.PaddedFollowProfileLastValue(padding), run.Byte("game.padLast"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void A_world_activation_stores_zero_over_a_small_pool_directly()
    {
        var directory = ActorSlotsEmptyingCases.Directory();
        var activating = Program(ActorSlotsEmptyingCases.Source(), directory);
        var activatingPadded = Program(ActorSlotsEmptyingCases.Source(padding: ActorSlotsEmptyingCases.Padding), directory);

        ActorSlotsEmptyingCases.AssertResetIsWrittenOut(
            AllCode(activating),
            AllCode(activatingPadded),
            AllCode(Program(ActorSlotsEmptyingCases.Source(activates: false), directory)),
            AllCode(Program(ActorSlotsEmptyingCases.Source(padding: ActorSlotsEmptyingCases.Padding, activates: false), directory)),
            Assert.Single(activating.Capacity.PoolRegion.Breakdown.Pools),
            Assert.Single(activatingPadded.Capacity.PoolRegion.Breakdown.Pools),
            CodeBytesPerClearedByte,
            TargetName);
    }

    [Fact]
    public void A_world_activation_clears_a_spawn_state_past_the_threshold_in_loops()
    {
        var sites = new List<int>();
        var states = new List<int>();
        foreach (var state in ActorSlotsEmptyingCases.ThresholdStates)
        {
            var directory = ActorSlotsEmptyingCases.Directory(ActorSlotsEmptyingCases.SpawnsForState(state));
            var activating = Program(ActorSlotsEmptyingCases.Source(), directory);
            var still = Program(ActorSlotsEmptyingCases.Source(activates: false), directory);
            sites.Add(AllCode(activating) - AllCode(still));
            states.Add(Assert.Single(activating.Capacity.PoolRegion.Breakdown.States, item => item.Group == "Tiled spawn state").Bytes);
        }

        ActorSlotsEmptyingCases.AssertSpawnStateResetChangesAtTheThreshold(sites, states, TargetName);
    }

    /// <summary>The most bytes of code the target's reset of a small pool takes per byte it clears.</summary>
    private protected abstract int CodeBytesPerClearedByte { get; }

    private protected static string ArithmeticProgram(string expression) =>
        $"void Main() {{\n  u8 a = 7;\n  u8 b = 3;\n  a = a + b;\n  b = b + 1;\n  u8 c = {expression};\n}}\n";

    /// <summary>
    /// A program whose emitted size grows linearly with <paramref name="statements"/>, so a test can
    /// calibrate how much logic it takes to fill a region instead of pinning a size.
    /// </summary>
    private protected static string Filler(int statements)
    {
        var body = string.Join(
            "\n",
            Enumerable.Range(0, statements).Select(index => $"  a = a + {index % 7 + 1}; b = b + a;"));
        return $"void Main() {{\n  u8 a = 1;\n  u8 b = 2;\n{body}\n}}\n";
    }

    private static int AllCode(ProgramCapacityReading reading)
    {
        Assert.True(reading.ProgramBytes is not null, "The report no longer measures all of the program's code in one figure, so its size no longer measures the reset.");
        return reading.ProgramBytes.Value;
    }
}
