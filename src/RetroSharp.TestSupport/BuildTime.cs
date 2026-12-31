namespace RetroSharp.TestSupport;

using System.Diagnostics;
using Xunit;

/// <summary>
/// That a large case's build stays in proportion with a small case's, timed in a form the machine's load does not
/// change (#3226). An absolute limit measured the load as well and failed correct changes in the merge gate.
/// <para>
/// Each case's time is the fastest of three runs taken in turn, since load only adds time and a first run also pays
/// for compiling the compiler's own code, and the large case's is compared with the small case's, which the same load
/// slows alike. An action gets the number of its run, to build a different text in each: the test hosts build an equal
/// one only once (<see cref="SharedBuilds{T}"/>). In November 2026 the cases built in 0.7 to 1.8 times the small case's
/// time, at rest and with the test process held to a tenth of a core; a trigger layer whose build had grown quadratic
/// took 70 times.
/// </para>
/// </summary>
public static class BuildTime
{
    private const int Runs = 3;
    private const double MaxRatio = 5;

    public static void StaysInProportion(Action<int> small, Action<int> large, string what)
    {
        var fastestSmall = TimeSpan.MaxValue;
        var fastestLarge = TimeSpan.MaxValue;
        for (var run = 0; run < Runs; run++)
        {
            fastestSmall = Min(fastestSmall, Time(() => small(run)));
            fastestLarge = Min(fastestLarge, Time(() => large(run)));
        }

        Assert.True(fastestLarge <= fastestSmall * MaxRatio,
            $"{what} took {fastestLarge.TotalSeconds:0.00} s against {fastestSmall.TotalSeconds:0.00} s for the small case, over {MaxRatio} times as long.");
    }

    // The one clock of the tests (#3667): it asserts no seconds, only a ratio of two times taken under the same load.
    // The compiler counts no work of a build to compare instead, and allocations miss a quadratic loop that allocates
    // nothing.
#pragma warning disable RS0030
    private static TimeSpan Time(Action action)
    {
        var watch = Stopwatch.StartNew();
        action();
        return watch.Elapsed;
    }
#pragma warning restore RS0030

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;
}
