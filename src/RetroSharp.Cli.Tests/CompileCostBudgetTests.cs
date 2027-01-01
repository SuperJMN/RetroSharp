namespace RetroSharp.Cli.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Compiling each frozen game copy in <c>benchmarks/</c>, and the validation fixtures that reach
/// the costliest lowering paths, stays under an upper bound of managed allocations. A compiler change
/// that makes a compile explode, such as one that emits every policy branch of a runtime (which once
/// grew a compile from 171 MB peak working set to 3.6 GB) or expands a chain exponentially, then
/// fails here in seconds instead of exhausting the machine's memory during the test suite.
/// <para>
/// Each compile runs in-process, once for every test that reads its build (<see cref="ManifestBuilds.Build"/>), sidecars
/// included, and is measured with <see cref="GC.GetAllocatedBytesForCurrentThread"/>. The compiler pipeline runs
/// on the calling thread, so that counter measures only what the compile itself allocates, independent
/// of GC collection timing, the server collector <c>suite.py</c> gives test hosts (#3771), other xUnit
/// threads, or other load on the machine. Peak working set (<c>Process.PeakWorkingSet64</c>) of a child
/// CLI process jumped from ~330 MB alone to 2.0–2.3 GB under machine load even with a 1 GiB managed
/// heap hard limit (#3917).
/// </para>
/// <para>
/// Measured in December 2026 (#4204), the heaviest cold compiles (<c>emberwick</c>, first compile in the process)
/// allocate 3,358–3,384 MB on <c>nes</c>, 3,251–3,277 MB on <c>gb</c>, 2,500–2,507 MB on <c>sms</c>, and
/// 2,500–2,508 MB on <c>gg</c>, down from 4,533 MB (NES) and 4,417 MB (Game Boy) once
/// substitution and folding stopped re-walking subtrees at every enclosing operation, building unused
/// <c>NotLiteral</c> diagnostics, and allocating per-literal suffix arrays; the other single-region benchmarks and fixtures stay
/// well below them, and share the 4 GiB bound. Runaway live-memory retention and infinite
/// loops without allocations are bounded by <c>suite.py</c>'s <c>DOTNET_GCHeapHardLimit</c> and
/// <c>--hang-minutes</c> (#3667).
/// </para>
/// <para>
/// The multi-region benchmark (<c>emberwick-regions</c>, #4574: 9 scenes, 26 per-scene enemy sprite assets, 76-frame
/// paged hero) allocated 3,682 MiB cold and 3,055 MiB on the second build for <c>nes</c>, including all sidecars,
/// after #470 shared call expansions across analyses. It once allocated 10,355 MB before #4599 deferred
/// battery-RAM constant folding to target emission, reused frontend operations, replanned shared bodies in place,
/// cached MMC3 PRG emission across board escalations, and removed inner-loop allocation hotspots. It carries a
/// 5 GiB bound on <c>nes</c> and 6 GiB elsewhere.
/// </para>
/// </summary>
[LongRunning]
public sealed class CompileCostBudgetTests
{
    private const long AllocationBudget = 4L << 30;

    private static long BudgetFor(string id, string target) => (id, target) switch
    {
        ("emberwick-regions", "nes") => 5L << 30,
        ("emberwick-regions", _) => 6L << 30,
        _ => AllocationBudget,
    };

    // Measured in November 2026, each fixture's compile allocates 0.8 to 1.3 GiB cold per target.
    private static readonly string[] CoveredFixtures =
    [
        // The follow camera, whose dynamic runtime once grew a compile from 5.5 s and 171 MB to 95 s and 3.6 GB.
        "portable2d-camera-follow-v1",
        // A diagonally streamed world.
        "diagonal-scroll-v1",
        // A frozen runner-lift stage with its actors and lift: the heaviest fixture compile.
        "runner-lift-v1",
        // The kinematic controller library.
        "kinematic-controller-v1",
    ];

    public static TheoryData<string, string> Programs()
    {
        var data = new TheoryData<string, string>();
        foreach (var target in SupportedTargets.Ids)
        {
            foreach (var program in BudgetedPrograms().Where(program => program.Targets.Contains(target, StringComparer.Ordinal)))
            {
                data.Add(program.Id, target);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void Compiling_stays_within_its_memory_budget(string id, string target)
    {
        var allocated = ManifestBuilds.Build(BudgetedPrograms().Single(candidate => candidate.Id == id), target).Allocated;

        var cost = $"Compiling {id} for {target} allocated {allocated >> 20} MB";
        Assert.True(allocated > 0, $"{cost}: no managed allocation was recorded, so the budget measured nothing.");
        var budget = BudgetFor(id, target);
        Assert.True(allocated <= budget, $"{cost}, over its allocation budget of {budget >> 20} MB.");
    }

    private static IEnumerable<ManifestEntry> BudgetedPrograms() =>
        ManifestBuilds.Benchmarks().Concat(ManifestBuilds.Fixtures().Where(fixture => CoveredFixtures.Contains(fixture.Id, StringComparer.Ordinal)));
}
